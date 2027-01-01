using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using AmdDriverDoctor.Core;

namespace AmdDriverDoctor.Fixes
{
    /// <summary>One registry value before and after a fix.</summary>
    [DataContract]
    public sealed class BackupEntry
    {
        [DataMember(Order = 1)] public string FixId;
        [DataMember(Order = 2)] public string Root;
        [DataMember(Order = 3)] public string Path;
        [DataMember(Order = 4)] public string Name;
        [DataMember(Order = 5)] public bool HadKey;
        [DataMember(Order = 6)] public bool HadValue;
        [DataMember(Order = 7, EmitDefaultValue = false)] public string OldKind;
        [DataMember(Order = 8, EmitDefaultValue = false)] public string OldData;
        [DataMember(Order = 9)] public bool SetsValue;
        [DataMember(Order = 10, EmitDefaultValue = false)] public string NewKind;
        [DataMember(Order = 11, EmitDefaultValue = false)] public string NewData;

        public RegRoot RootKey()
        {
            if (Root == "HKLM") return RegRoot.LocalMachine;
            if (Root == "HKCU") return RegRoot.CurrentUser;
            throw new InvalidDataException("The backup names an unknown registry root.");
        }

        public RegValue OldValue()
        {
            return HadValue ? RegValueText.Decode(OldKind, OldData) : null;
        }

        public RegValue NewValue()
        {
            return SetsValue ? RegValueText.Decode(NewKind, NewData) : null;
        }

        public static BackupEntry Capture(IRegistry registry, Fix fix, RegistryChange change)
        {
            BackupEntry entry = new BackupEntry();
            entry.FixId = fix.Id;
            entry.Root = change.Root == RegRoot.LocalMachine ? "HKLM" : "HKCU";
            entry.Path = change.Path;
            entry.Name = change.Name;
            entry.HadKey = registry.KeyExists(change.Root, change.Path);

            RegValue old = registry.Read(change.Root, change.Path, change.Name);
            entry.HadValue = old != null;
            if (old != null)
            {
                entry.OldKind = old.Kind.ToString();
                entry.OldData = RegValueText.Encode(old);
            }

            entry.SetsValue = change.Desired != null;
            if (change.Desired != null)
            {
                entry.NewKind = change.Desired.Kind.ToString();
                entry.NewData = RegValueText.Encode(change.Desired);
            }
            return entry;
        }
    }

    /// <summary>Everything one run of fixes changed.</summary>
    [DataContract]
    public sealed class BackupRecord
    {
        [DataMember(Order = 1)] public int Format = 1;
        [DataMember(Order = 2)] public string Id;
        /// <summary>UTC, in round-trip format.</summary>
        [DataMember(Order = 3)] public string Created;
        [DataMember(Order = 4)] public string Scope;
        [DataMember(Order = 5)] public List<string> FixIds = new List<string>();
        [DataMember(Order = 6)] public List<BackupEntry> Entries = new List<BackupEntry>();
        [DataMember(Order = 7)] public bool Undone;

        public DateTime CreatedLocal()
        {
            DateTime time;
            return DateTime.TryParse(Created, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out time)
                ? time.ToLocalTime()
                : DateTime.MinValue;
        }

        public static BackupRecord New(FixScope scope, DateTime utcNow)
        {
            BackupRecord record = new BackupRecord();
            record.Id = utcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" +
                        Guid.NewGuid().ToString("N").Substring(0, 8);
            record.Created = utcNow.ToString("o", CultureInfo.InvariantCulture);
            record.Scope = scope.ToString();
            return record;
        }
    }

    /// <summary>Reads and writes small JSON files. A write either finishes or leaves the old file alone.</summary>
    public static class JsonFile
    {
        private const long MaxBytes = 4L * 1024L * 1024L;

        public static void Write<T>(string path, T value)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                using (FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    new DataContractJsonSerializer(typeof(T)).WriteObject(stream, value);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        public static T Read<T>(string path) where T : class
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (stream.Length > MaxBytes) throw new InvalidDataException("The file is too large to be a backup.");
                T value;
                try
                {
                    value = new DataContractJsonSerializer(typeof(T)).ReadObject(stream) as T;
                }
                catch (SerializationException)
                {
                    throw new InvalidDataException("The file is damaged.");
                }
                catch (System.Xml.XmlException)
                {
                    throw new InvalidDataException("The file is damaged.");
                }
                if (value == null) throw new InvalidDataException("The file is empty.");
                return value;
            }
        }
    }

    /// <summary>Keeps one file per run of fixes, for one scope.</summary>
    public sealed class BackupStore
    {
        private static readonly Regex IdPattern = new Regex(@"\A\d{8}-\d{6}-[0-9a-f]{8}\z", RegexOptions.CultureInvariant);

        private readonly string folder;
        private readonly FixScope scope;

        public BackupStore(string folder, FixScope scope)
        {
            this.folder = folder;
            this.scope = scope;
        }

        public FixScope Scope
        {
            get { return scope; }
        }

        public void Save(BackupRecord record)
        {
            Directory.CreateDirectory(folder);
            JsonFile.Write(PathFor(record.Id), record);
        }

        public void Delete(BackupRecord record)
        {
            string path = PathFor(record.Id);
            if (File.Exists(path)) File.Delete(path);
        }

        /// <summary>Loads one backup and refuses anything that does not look like ours.</summary>
        public BackupRecord Load(string id)
        {
            string path = PathFor(id);
            if (!File.Exists(path)) throw new InvalidDataException("That backup no longer exists.");
            BackupRecord record = JsonFile.Read<BackupRecord>(path);
            Check(record, id);
            return record;
        }

        /// <summary>All readable backups, newest first. Damaged files are left out.</summary>
        public List<BackupRecord> List()
        {
            List<BackupRecord> records = new List<BackupRecord>();
            string[] paths;
            try
            {
                if (!Directory.Exists(folder)) return records;
                paths = Directory.GetFiles(folder, "*.json");
            }
            catch (IOException)
            {
                return records;
            }
            catch (UnauthorizedAccessException)
            {
                return records;
            }
            foreach (string path in paths)
            {
                string id = Path.GetFileNameWithoutExtension(path);
                if (!IdPattern.IsMatch(id)) continue;
                try
                {
                    records.Add(Load(id));
                }
                catch (InvalidDataException)
                {
                    // Undo can't use it, so it isn't offered.
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            records.Sort(delegate(BackupRecord a, BackupRecord b) { return string.CompareOrdinal(b.Id, a.Id); });
            return records;
        }

        private void Check(BackupRecord record, string id)
        {
            if (record.Format != 1) throw new InvalidDataException("This backup was made by a newer version of the app.");
            if (record.Id != id) throw new InvalidDataException("The backup doesn't match its file name.");
            if (record.Scope != scope.ToString()) throw new InvalidDataException("The backup belongs somewhere else.");
            if (record.Entries == null || record.FixIds == null) throw new InvalidDataException("The backup is incomplete.");

            foreach (BackupEntry entry in record.Entries)
            {
                if (entry == null || entry.Path == null || entry.Name == null)
                    throw new InvalidDataException("The backup is incomplete.");
                RegRoot root = entry.RootKey();
                bool rootFits = scope == FixScope.Machine ? root == RegRoot.LocalMachine : root == RegRoot.CurrentUser;
                if (!rootFits || !FixCatalog.Manages(root, entry.Path, entry.Name))
                    throw new InvalidDataException("The backup names a setting this app doesn't manage, so it was not used.");
                try
                {
                    // Decode everything now, so a damaged value is found before anything is written.
                    entry.OldValue();
                    entry.NewValue();
                }
                catch (FormatException error)
                {
                    throw new InvalidDataException(error.Message);
                }
                catch (OverflowException)
                {
                    throw new InvalidDataException("The backup holds a number that is out of range.");
                }
            }
        }

        private string PathFor(string id)
        {
            if (id == null || !IdPattern.IsMatch(id)) throw new InvalidDataException("That is not a backup id.");
            return Path.Combine(folder, id + ".json");
        }
    }
}
