using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Security;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Scanning;

namespace AmdDriverDoctor.Fixes
{
    public enum FixState
    {
        Done,
        AlreadySet,
        Failed
    }

    [DataContract]
    public sealed class FixResult
    {
        [DataMember(Order = 1)] public string FixId;
        [DataMember(Order = 2)] public string StateName;
        [DataMember(Order = 3)] public string Message;

        public FixState State
        {
            get
            {
                FixState state;
                return Enum.TryParse(StateName, out state) ? state : FixState.Failed;
            }
        }

        public static FixResult Of(string fixId, FixState state, string message)
        {
            FixResult result = new FixResult();
            result.FixId = fixId;
            result.StateName = state.ToString();
            result.Message = message;
            return result;
        }
    }

    [DataContract]
    public sealed class UndoResult
    {
        [DataMember(Order = 1)] public int Restored;
        /// <summary>Settings left alone because something else changed them after the fix.</summary>
        [DataMember(Order = 2)] public List<string> LeftAlone = new List<string>();
        [DataMember(Order = 3)] public List<string> Errors = new List<string>();
    }

    /// <summary>Applies fixes of one scope and can take them back.</summary>
    public sealed class FixEngine
    {
        private readonly IRegistry registry;
        private readonly BackupStore backups;
        private readonly CacheLocations caches;
        private readonly ICommandRunner commands;
        private readonly Func<DateTime> utcNow;

        public FixEngine(IRegistry registry, BackupStore backups, CacheLocations caches, ICommandRunner commands, Func<DateTime> utcNow)
        {
            this.registry = registry;
            this.backups = backups;
            this.caches = caches;
            this.commands = commands;
            this.utcNow = utcNow;
        }

        /// <summary>Checks a request before anything is touched.</summary>
        public static List<Fix> Resolve(IEnumerable<string> ids, FixScope scope)
        {
            List<Fix> fixes = new List<Fix>();
            foreach (string id in ids)
            {
                Fix fix = FixCatalog.Find(id);
                if (fix == null) throw new ArgumentException("Unknown fix: " + id);
                if (fix.Scope != scope) throw new ArgumentException("The fix " + id + " can't run here.");
                if (fixes.Contains(fix)) continue;
                foreach (Fix other in fixes)
                {
                    if (FixCatalog.Conflict(fix, other))
                        throw new ArgumentException("\"" + fix.Title + "\" and \"" + other.Title + "\" can't be used together.");
                }
                fixes.Add(fix);
            }
            return fixes;
        }

        public List<FixResult> Apply(IEnumerable<string> ids, Action<string> progress)
        {
            List<Fix> fixes = Resolve(ids, backups.Scope);
            Action<string> say = progress ?? delegate { };
            List<FixResult> results = new List<FixResult>();

            List<Fix> settings = new List<Fix>();
            foreach (Fix fix in fixes)
            {
                if (fix.Changes.Count > 0) settings.Add(fix);
            }
            if (settings.Count > 0) ApplySettings(settings, results, say);

            foreach (Fix fix in fixes)
            {
                if (fix.Changes.Count > 0) continue;
                say(fix.Title);
                results.Add(ApplyTask(fix, say));
            }
            return results;
        }

        private void ApplySettings(List<Fix> fixes, List<FixResult> results, Action<string> say)
        {
            say("Backing up your current settings");
            BackupRecord record = BackupRecord.New(backups.Scope, utcNow());
            List<RegistryChange> pending = new List<RegistryChange>();
            List<Fix> changing = new List<Fix>();

            try
            {
                foreach (Fix fix in fixes)
                {
                    int before = pending.Count;
                    foreach (RegistryChange change in fix.Changes)
                    {
                        if (IsSet(change)) continue;
                        record.Entries.Add(BackupEntry.Capture(registry, fix, change));
                        pending.Add(change);
                    }
                    if (pending.Count > before)
                    {
                        changing.Add(fix);
                        record.FixIds.Add(fix.Id);
                    }
                    else
                    {
                        results.Add(FixResult.Of(fix.Id, FixState.AlreadySet, "This was already set."));
                    }
                }
                if (pending.Count == 0) return;
                backups.Save(record);
            }
            catch (Exception error)
            {
                if (!IsExpected(error)) throw;
                foreach (Fix fix in fixes)
                {
                    if (!HasResult(results, fix.Id))
                        results.Add(FixResult.Of(fix.Id, FixState.Failed,
                            "Your settings couldn't be backed up, so nothing was changed. " + error.Message));
                }
                return;
            }

            try
            {
                foreach (RegistryChange change in pending)
                {
                    say("Changing " + change.Name);
                    if (change.Desired == null) registry.DeleteValue(change.Root, change.Path, change.Name);
                    else registry.Write(change.Root, change.Path, change.Name, change.Desired);
                    if (!IsSet(change)) throw new IOException("Windows did not keep the new value of " + change.Name + ".");
                }
            }
            catch (Exception error)
            {
                if (!IsExpected(error)) throw;
                string outcome = RollBack(record);
                foreach (Fix fix in changing)
                    results.Add(FixResult.Of(fix.Id, FixState.Failed, error.Message + " " + outcome));
                return;
            }

            foreach (Fix fix in changing)
            {
                results.Add(FixResult.Of(fix.Id, FixState.Done,
                    fix.NeedsRestart ? "Done. Restart the PC for it to take effect." : "Done."));
            }
        }

        private string RollBack(BackupRecord record)
        {
            UndoResult undo = Restore(record, false);
            if (undo.Errors.Count > 0)
                return "Some settings couldn't be put back. The backup was kept, so you can try Undo.";
            backups.Delete(record);
            return "All settings were put back the way they were.";
        }

        private FixResult ApplyTask(Fix fix, Action<string> say)
        {
            try
            {
                switch (fix.Id)
                {
                    case FixIds.ClearCache:
                        return CacheCleaner.Clear(caches);
                    case FixIds.RepairWindows:
                        return WindowsRepair.Run(commands, say);
                    default:
                        throw new ArgumentException("No action is defined for " + fix.Id + ".");
                }
            }
            catch (Exception error)
            {
                if (!IsExpected(error)) throw;
                return FixResult.Of(fix.Id, FixState.Failed, error.Message);
            }
        }

        /// <summary>Puts back the settings from one backup.</summary>
        public UndoResult Undo(string backupId)
        {
            BackupRecord record = backups.Load(backupId);
            if (record.Undone) throw new InvalidDataException("These changes were already undone.");
            BackupRecord newer = NewerChangeTo(record);
            if (newer != null)
                throw new InvalidDataException("Undo the changes from " + Text.DayAndTime(newer.CreatedLocal()) +
                                               " first. They changed the same setting again.");
            UndoResult result = Restore(record, true);
            if (result.Errors.Count == 0)
            {
                record.Undone = true;
                backups.Save(record);
            }
            return result;
        }

        /// <summary>The newest later run that changed one of the same settings and is still in effect.</summary>
        private BackupRecord NewerChangeTo(BackupRecord record)
        {
            foreach (BackupRecord other in backups.List())
            {
                if (other.Undone || string.CompareOrdinal(other.Id, record.Id) <= 0) continue;
                foreach (BackupEntry mine in record.Entries)
                {
                    foreach (BackupEntry theirs in other.Entries)
                    {
                        if (string.Equals(mine.Path, theirs.Path, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(mine.Name, theirs.Name, StringComparison.OrdinalIgnoreCase)) return other;
                    }
                }
            }
            return null;
        }

        /// <param name="record">A checked backup.</param>
        /// <param name="respectLaterChanges">Leave a value alone when it no longer holds what the fix wrote.</param>
        private UndoResult Restore(BackupRecord record, bool respectLaterChanges)
        {
            UndoResult result = new UndoResult();
            for (int i = record.Entries.Count - 1; i >= 0; i--)
            {
                BackupEntry entry = record.Entries[i];
                try
                {
                    RegRoot root = entry.RootKey();
                    RegValue old = entry.OldValue();
                    RegValue current = registry.Read(root, entry.Path, entry.Name);
                    if (Same(current, old))
                    {
                        if (respectLaterChanges) result.Restored++;
                        continue;
                    }
                    if (respectLaterChanges && !Same(current, entry.NewValue()))
                    {
                        result.LeftAlone.Add(entry.Name);
                        continue;
                    }

                    if (old != null) registry.Write(root, entry.Path, entry.Name, old);
                    else registry.DeleteValue(root, entry.Path, entry.Name);
                    if (!entry.HadKey) registry.DeleteKeyIfEmpty(root, entry.Path);
                    result.Restored++;
                }
                catch (Exception error)
                {
                    if (!IsExpected(error)) throw;
                    result.Errors.Add(entry.Name + ": " + error.Message);
                }
            }
            return result;
        }

        private bool IsSet(RegistryChange change)
        {
            return Same(registry.Read(change.Root, change.Path, change.Name), change.Desired);
        }

        private static bool Same(RegValue left, RegValue right)
        {
            return left == null ? right == null : left.SameAs(right);
        }

        private static bool HasResult(List<FixResult> results, string fixId)
        {
            foreach (FixResult result in results)
            {
                if (result.FixId == fixId) return true;
            }
            return false;
        }

        /// <summary>Problems Windows can cause, as opposed to bugs in this app.</summary>
        internal static bool IsExpected(Exception error)
        {
            return error is IOException || error is UnauthorizedAccessException || error is SecurityException ||
                   error is InvalidOperationException || error is NotSupportedException ||
                   error is System.ComponentModel.Win32Exception;
        }
    }
}
