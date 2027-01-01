using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Scanning;

namespace AmdDriverDoctor.Fixes
{
    /// <summary>What the administrator helper reports back. Rewritten as it makes progress.</summary>
    [DataContract]
    public sealed class RunReport
    {
        [DataMember(Order = 1)] public bool Finished;
        [DataMember(Order = 2)] public string Step = "";
        [DataMember(Order = 3)] public List<FixResult> Results = new List<FixResult>();
        [DataMember(Order = 4)] public UndoResult Undo;
        [DataMember(Order = 5)] public string Error;
        /// <summary>Null when no restore point was asked for.</summary>
        [DataMember(Order = 6)] public bool? RestorePointMade;
    }

    /// <summary>Folders the app keeps its own files in.</summary>
    public static class AppFolders
    {
        private const string Name = "AMDDriverDoctor";

        public static string User
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name); }
        }

        public static string Machine
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Name); }
        }

        public static BackupStore UserBackups()
        {
            return new BackupStore(Path.Combine(User, "backups"), FixScope.User);
        }

        public static BackupStore MachineBackups()
        {
            return new BackupStore(Path.Combine(Machine, "backups"), FixScope.Machine);
        }

        public static string RunFile(Guid run)
        {
            return Path.Combine(Path.Combine(Machine, "runs"), run.ToString("N") + ".json");
        }

        /// <summary>
        /// Creates the machine folder so that only administrators can write to it. ProgramData lets
        /// any user create folders, so one that already exists is checked and gets the same rights again.
        /// </summary>
        public static void PrepareMachineFolder()
        {
            string path = Machine;
            if (Directory.Exists(path)) CheckExisting(path);

            SecurityIdentifier administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            SecurityIdentifier system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            SecurityIdentifier users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

            DirectorySecurity security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            security.SetOwner(administrators);
            security.AddAccessRule(new FileSystemAccessRule(administrators, FileSystemRights.FullControl, Inherit,
                PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, Inherit,
                PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, Inherit,
                PropagationFlags.None, AccessControlType.Allow));

            if (Directory.Exists(path)) Directory.SetAccessControl(path, security);
            else Directory.CreateDirectory(path, security);

            foreach (string child in new[] { "backups", "runs" })
            {
                string folder = Path.Combine(path, child);
                if (Directory.Exists(folder))
                {
                    CheckExisting(folder);
                    Directory.SetAccessControl(folder, security);
                }
                else
                {
                    Directory.CreateDirectory(folder, security);
                }
            }
        }

        /// <summary>
        /// Refuses a folder that another user owns. Its owner could swap it for a link while the
        /// rights are being set, and aim the change at a folder that matters.
        /// </summary>
        internal static void CheckExisting(string path)
        {
            if (Links.IsLink(path)) throw new IOException(path + " is a link to another folder. Delete it and try again.");
            SecurityIdentifier owner = Directory.GetAccessControl(path, AccessControlSections.Owner)
                .GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            bool trusted = owner != null && (owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
                                             owner.IsWellKnown(WellKnownSidType.LocalSystemSid));
            if (!trusted) throw new IOException(path + " was made by something else. Delete it and try again.");
        }

        public static void DeleteOldRuns(DateTime utcNow)
        {
            string folder = Path.Combine(Machine, "runs");
            if (!Directory.Exists(folder)) return;
            foreach (string file in Directory.GetFiles(folder, "*.json"))
            {
                try
                {
                    if (utcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromDays(1)) File.Delete(file);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    /// <summary>A request for the administrator helper, as command line arguments.</summary>
    public sealed class HelperRequest
    {
        public const string Switch = "--helper";

        public bool IsUndo;
        public Guid Run;
        public List<string> FixIds = new List<string>();
        public string BackupId;
        public bool MakeRestorePoint;

        public string ToArguments()
        {
            return IsUndo
                ? Switch + " undo " + Run.ToString("N") + " " + BackupId
                : Switch + " apply " + Run.ToString("N") + " " + string.Join(",", FixIds.ToArray()) +
                  (MakeRestorePoint ? " restore-point" : "");
        }

        /// <summary>Returns null for anything malformed. The caller must then do nothing.</summary>
        public static HelperRequest Parse(string[] args)
        {
            if (args == null || args.Length < 4 || args.Length > 5 || args[0] != Switch) return null;
            HelperRequest request = new HelperRequest();
            if (!Guid.TryParseExact(args[2], "N", out request.Run)) return null;

            if (args[1] == "undo" && args.Length == 4)
            {
                request.IsUndo = true;
                request.BackupId = args[3];
                return request;
            }
            if (args[1] != "apply") return null;
            if (args.Length == 5)
            {
                if (args[4] != "restore-point") return null;
                request.MakeRestorePoint = true;
            }
            try
            {
                foreach (Fix fix in FixEngine.Resolve(args[3].Split(','), FixScope.Machine)) request.FixIds.Add(fix.Id);
            }
            catch (ArgumentException)
            {
                return null;
            }
            return request.FixIds.Count == 0 ? null : request;
        }
    }

    /// <summary>Does the machine-wide work. Runs inside the elevated copy of the app.</summary>
    public static class MachineWork
    {
        /// <summary>Exit code for a backup folder that can't be trusted or written. Nothing was changed.</summary>
        public const int FolderNotReady = 1;

        public static RunReport Perform(HelperRequest request, FixEngine engine, IRestorePoints restorePoints, Action<RunReport> publish)
        {
            RunReport report = new RunReport();
            Action<string> say = delegate(string step)
            {
                if (report.Step == step) return;
                report.Step = step;
                publish(report);
            };
            try
            {
                if (request.IsUndo)
                {
                    say("Putting your settings back");
                    report.Undo = engine.Undo(request.BackupId);
                }
                else
                {
                    if (request.MakeRestorePoint)
                    {
                        say("Making a Windows restore point");
                        report.RestorePointMade = restorePoints.Create("Before AMD Driver Doctor fixes");
                    }
                    report.Results = engine.Apply(request.FixIds, say);
                }
            }
            catch (InvalidDataException error)
            {
                report.Error = error.Message;
            }
            catch (Exception error)
            {
                if (!FixEngine.IsExpected(error)) throw;
                report.Error = error.Message;
            }
            report.Finished = true;
            publish(report);
            return report;
        }

        public static FixEngine NewEngine()
        {
            return new FixEngine(new WindowsRegistry(), AppFolders.MachineBackups(), null, new WindowsCommands(),
                delegate { return DateTime.UtcNow; });
        }

        /// <summary>Entry point of the elevated copy. Returns the process exit code.</summary>
        public static int RunHelper(string[] args)
        {
            HelperRequest request = HelperRequest.Parse(args);
            if (request == null || !Administrator.IsElevated) return 2;
            try
            {
                AppFolders.PrepareMachineFolder();
            }
            catch (Exception error)
            {
                if (!FixEngine.IsExpected(error)) throw;
                return FolderNotReady;
            }
            AppFolders.DeleteOldRuns(DateTime.UtcNow);
            string file = AppFolders.RunFile(request.Run);
            Perform(request, NewEngine(), new WindowsRestorePoints(), delegate(RunReport report) { WriteReport(file, report); });
            return 0;
        }

        /// <summary>
        /// Tells the window how far the work is. A write can fail while the window or a virus
        /// scanner has the file open, and that must never stop a repair halfway.
        /// </summary>
        internal static void WriteReport(string file, RunReport report)
        {
            int attempts = report.Finished ? 10 : 1;
            for (int attempt = 1; attempt <= attempts; attempt++)
            {
                try
                {
                    JsonFile.Write(file, report);
                    return;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
                if (attempt < attempts) Thread.Sleep(200);
            }
        }
    }

    public static class Administrator
    {
        private const int CancelledByUser = 1223;

        public static bool IsElevated
        {
            get
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        /// <summary>
        /// Carries out a machine-wide request, asking for administrator rights when the app does
        /// not have them. Blocks, so call it from a background thread.
        /// </summary>
        public static RunReport Carry(HelperRequest request, Action<string> progress)
        {
            if (IsElevated)
            {
                try
                {
                    AppFolders.PrepareMachineFolder();
                }
                catch (Exception error)
                {
                    if (!FixEngine.IsExpected(error)) throw;
                    return new RunReport { Finished = true, Error = "The backup folder couldn't be prepared, so nothing was changed. " + error.Message };
                }
                return MachineWork.Perform(request, MachineWork.NewEngine(), new WindowsRestorePoints(),
                    delegate(RunReport report) { progress(report.Step); });
            }

            ProcessStartInfo start = new ProcessStartInfo(Assembly.GetEntryAssembly().Location, request.ToArguments());
            start.UseShellExecute = true;
            start.Verb = "runas";

            Process helper;
            try
            {
                helper = Process.Start(start);
            }
            catch (Win32Exception error)
            {
                RunReport declined = new RunReport();
                declined.Finished = true;
                declined.Error = error.NativeErrorCode == CancelledByUser
                    ? "Administrator permission wasn't given, so no PC-wide settings were changed."
                    : "Windows couldn't start the administrator step. " + error.Message;
                return declined;
            }

            string file = AppFolders.RunFile(request.Run);
            int exitCode;
            using (helper)
            {
                while (!helper.WaitForExit(400))
                {
                    RunReport partial = TryRead(file);
                    if (partial != null && !string.IsNullOrEmpty(partial.Step)) progress(partial.Step);
                }
                exitCode = ExitCodeOf(helper);
            }

            RunReport final = TryRead(file);
            if (final != null && final.Finished) return final;
            RunReport broken = new RunReport();
            broken.Finished = true;
            broken.Error = exitCode == MachineWork.FolderNotReady
                ? "The backup folder couldn't be used, so nothing was changed. Delete " + AppFolders.Machine + " and try again."
                : "The administrator step closed before it finished. Scan again to see what changed.";
            return broken;
        }

        private static int ExitCodeOf(Process process)
        {
            try
            {
                return process.ExitCode;
            }
            catch (InvalidOperationException)
            {
                return -1;
            }
            catch (Win32Exception)
            {
                return -1;
            }
        }

        private static RunReport TryRead(string file)
        {
            try
            {
                return File.Exists(file) ? JsonFile.Read<RunReport>(file) : null;
            }
            catch (IOException)
            {
                return null;
            }
            catch (InvalidDataException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
