using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Management;
using System.Text.RegularExpressions;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Scanning;

namespace AmdDriverDoctor.Fixes
{
    /// <summary>Empties the known shader cache folders and keeps the folders themselves.</summary>
    public static class CacheCleaner
    {
        private sealed class Tally
        {
            public long Bytes;
            public int Files;
            public int Skipped;
        }

        public static FixResult Clear(CacheLocations locations)
        {
            Tally tally = new Tally();
            foreach (CacheFolder folder in locations.All())
            {
                if (!Directory.Exists(folder.Path)) continue;
                if (Links.IsLink(folder.Path))
                {
                    tally.Skipped++;
                    continue;
                }
                Empty(new DirectoryInfo(folder.Path), tally);
            }

            if (tally.Files == 0 && tally.Skipped == 0)
                return FixResult.Of(FixIds.ClearCache, FixState.AlreadySet, "The caches were already empty.");

            string message = "Freed " + Text.Size(tally.Bytes) + ".";
            if (tally.Skipped > 0)
                message += " " + Text.Count(tally.Skipped, "item") + " in use " + (tally.Skipped == 1 ? "was" : "were") + " left alone.";
            FixState state = tally.Files == 0 ? FixState.Failed : FixState.Done;
            if (state == FixState.Failed)
                message = "Every cache file is in use. Close your games and apps, then try again.";
            return FixResult.Of(FixIds.ClearCache, state, message);
        }

        private static void Empty(DirectoryInfo directory, Tally tally)
        {
            FileInfo[] files;
            DirectoryInfo[] children;
            try
            {
                files = directory.GetFiles();
                children = directory.GetDirectories();
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
            catch (UnauthorizedAccessException)
            {
                tally.Skipped++;
                return;
            }

            foreach (FileInfo file in files)
            {
                try
                {
                    long length = file.Length;
                    if (file.IsReadOnly) file.IsReadOnly = false;
                    file.Delete();
                    tally.Bytes += length;
                    tally.Files++;
                }
                catch (FileNotFoundException)
                {
                    // Already gone.
                }
                catch (IOException)
                {
                    tally.Skipped++;
                }
                catch (UnauthorizedAccessException)
                {
                    tally.Skipped++;
                }
            }

            foreach (DirectoryInfo child in children)
            {
                if (Links.IsLink(child.FullName))
                {
                    tally.Skipped++;
                    continue;
                }
                Empty(child, tally);
                try
                {
                    child.Delete(false);
                }
                catch (IOException)
                {
                    // Still holds a file that is in use.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    /// <summary>Runs Microsoft's repair tools one after the other.</summary>
    public static class WindowsRepair
    {
        private const int Success = 0;
        private const int SuccessNeedsRestart = 3010;

        private static readonly Regex Percent = new Regex(@"(\d{1,3})(?:\.\d+)?\s*%", RegexOptions.CultureInvariant);

        public static FixResult Run(ICommandRunner commands, Action<string> say)
        {
            string system = Environment.GetFolderPath(Environment.SpecialFolder.System);

            say("Checking the Windows image");
            CommandResult image = commands.Run(
                Path.Combine(system, "dism.exe"), "/Online /Cleanup-Image /RestoreHealth",
                delegate(string line) { Report(line, "Repairing the Windows image", say); });
            bool imageOk = image.ExitCode == Success || image.ExitCode == SuccessNeedsRestart;

            say("Checking system files");
            CommandResult files = commands.Run(
                Path.Combine(system, "sfc.exe"), "/scannow",
                delegate(string line) { Report(line, "Checking system files", say); });

            string restart = image.ExitCode == SuccessNeedsRestart ? " Restart the PC to finish." : "";
            string output = files.Output ?? "";

            if (Contains(output, "unable to fix some"))
                return Failed("Windows found damaged files but couldn't repair all of them." + restart);
            if (!imageOk)
                return Failed("The Windows image repair stopped with code 0x" +
                              image.ExitCode.ToString("X8", CultureInfo.InvariantCulture) +
                              ". Check your internet connection and try again.");
            if (Contains(output, "successfully repaired"))
                return Done("Windows found damaged files and repaired them." + restart);
            if (Contains(output, "did not find any integrity violations"))
                return Done("No damaged system files were found." + restart);
            if (files.ExitCode != Success)
                return Failed("The system file check stopped with code " + files.ExitCode + ".");

            // On other Windows languages the wording is unknown, so claim no more than the exit codes do.
            return Done("The repair tools finished. Details are in C:\\Windows\\Logs\\CBS\\CBS.log." + restart);
        }

        internal static int? PercentIn(string line)
        {
            Match match = Percent.Match(line ?? "");
            int value;
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out value) || value > 100) return null;
            return value;
        }

        private static void Report(string line, string label, Action<string> say)
        {
            int? percent = PercentIn(line);
            if (percent.HasValue) say(label + ": " + percent.Value + "%");
        }

        private static bool Contains(string text, string part)
        {
            return text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static FixResult Done(string message)
        {
            return FixResult.Of(FixIds.RepairWindows, FixState.Done, message);
        }

        private static FixResult Failed(string message)
        {
            return FixResult.Of(FixIds.RepairWindows, FixState.Failed, message);
        }
    }

    public interface IRestorePoints
    {
        /// <summary>Returns true only when a new restore point really exists afterwards.</summary>
        bool Create(string description);
    }

    public sealed class WindowsRestorePoints : IRestorePoints
    {
        private const int ModifySettings = 12;
        private const int BeginSystemChange = 100;

        public bool Create(string description)
        {
            try
            {
                long before = NewestNumber();
                using (ManagementClass restore = new ManagementClass(@"\\.\root\default", "SystemRestore", null))
                using (ManagementBaseObject input = restore.GetMethodParameters("CreateRestorePoint"))
                {
                    input["Description"] = description;
                    input["RestorePointType"] = ModifySettings;
                    input["EventType"] = BeginSystemChange;
                    using (ManagementBaseObject output = restore.InvokeMethod("CreateRestorePoint", input, null))
                    {
                        if (Convert.ToInt64(output["ReturnValue"], CultureInfo.InvariantCulture) != 0) return false;
                    }
                }
                // Windows reports success even when it skips the request, so look for a new one.
                return NewestNumber() > before;
            }
            catch (ManagementException)
            {
                return false;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static long NewestNumber()
        {
            long newest = 0;
            foreach (IDictionary<string, object> row in new WindowsWmi().Query(@"root\default", "SELECT SequenceNumber FROM SystemRestore"))
            {
                long number = Convert.ToInt64(row["SequenceNumber"], CultureInfo.InvariantCulture);
                if (number > newest) newest = number;
            }
            return newest;
        }
    }
}
