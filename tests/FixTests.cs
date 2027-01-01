using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Fixes;
using AmdDriverDoctor.Scanning;
using Microsoft.Win32;

namespace AmdDriverDoctor.Tests
{
    internal sealed class FixBench : IDisposable
    {
        public readonly TempFolder Temp = new TempFolder();
        public readonly FakeRegistry Registry = new FakeRegistry();
        public readonly FakeCommands Commands = new FakeCommands();
        public readonly BackupStore Machine;
        public readonly BackupStore User;
        public readonly CacheLocations Caches;
        public DateTime Clock = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);

        public FixBench()
        {
            Machine = new BackupStore(Temp.Path + @"\machine", FixScope.Machine);
            User = new BackupStore(Temp.Path + @"\user", FixScope.User);
            Caches = new CacheLocations(Temp.Path + @"\Local", Temp.Path + @"\Low");
        }

        public FixEngine Engine(FixScope scope)
        {
            return new FixEngine(Registry, scope == FixScope.Machine ? Machine : User, Caches, Commands, delegate
            {
                Clock = Clock.AddMinutes(1);
                return Clock;
            });
        }

        public FixResult ApplyOne(string id)
        {
            return Engine(FixCatalog.Find(id).Scope).Apply(new[] { id }, null)[0];
        }

        public long? Value(string path, string name)
        {
            RegValue value = Registry.Read(RegRoot.LocalMachine, path, name);
            return value == null ? null : value.AsNumber();
        }

        public void Dispose()
        {
            Temp.Dispose();
        }
    }

    public static class CatalogTests
    {
        public static void EveryFixIsExplained()
        {
            HashSet<string> ids = new HashSet<string>();
            foreach (Fix fix in FixCatalog.All)
            {
                Check.True(ids.Add(fix.Id), "unique id " + fix.Id);
                Check.False(string.IsNullOrEmpty(fix.Title) || string.IsNullOrEmpty(fix.What) || string.IsNullOrEmpty(fix.Note),
                    "missing words for " + fix.Id);
                Check.Equal(fix.Changes.Count > 0, fix.CanUndo, fix.Id + " can be undone exactly when it changes settings");
                foreach (RegistryChange change in fix.Changes)
                    Check.Equal(fix.Scope == FixScope.Machine, change.Root == RegRoot.LocalMachine, fix.Id + " writes where its scope allows");
            }
        }

        public static void OppositeFixesConflict()
        {
            Check.True(FixCatalog.Conflict(FixCatalog.Find(FixIds.SchedulingOn), FixCatalog.Find(FixIds.SchedulingOff)), "a conflict");
            Check.False(FixCatalog.Conflict(FixCatalog.Find(FixIds.OverlayOff), FixCatalog.Find(FixIds.TimeoutReset)), "a conflict");
            Check.Throws<ArgumentException>(delegate
            {
                FixEngine.Resolve(new[] { FixIds.SchedulingOn, FixIds.SchedulingOff }, FixScope.Machine);
            }, "both at once");
        }

        public static void NoFixSetsATimeout()
        {
            foreach (Fix fix in FixCatalog.All)
            {
                foreach (RegistryChange change in fix.Changes)
                    Check.False(change.Name.StartsWith("Tdr") && change.Desired != null, "a fix that sets " + change.Name);
            }
        }
    }

    public static class EngineTests
    {
        public static void SettingsChangeAndUndoPutsThemBack()
        {
            using (FixBench bench = new FixBench())
            {
                bench.Registry.Machine(Places.GraphicsDrivers, "HwSchMode", 1);
                FixResult result = bench.ApplyOne(FixIds.OverlayOff);
                Check.Equal(FixState.Done, result.State, result.Message);
                Check.Equal<long?>(5, bench.Value(Places.DesktopManager, "OverlayTestMode"), "overlay mode");
                Check.Equal<long?>(1, bench.Value(Places.GraphicsDrivers, "DisableOverlays"), "overlays");

                BackupRecord backup = bench.Machine.List()[0];
                UndoResult undo = bench.Engine(FixScope.Machine).Undo(backup.Id);
                Check.Equal(2, undo.Restored, "restored");
                Check.Equal<long?>(null, bench.Value(Places.DesktopManager, "OverlayTestMode"), "overlay mode after undo");
                Check.False(bench.Registry.KeyExists(RegRoot.LocalMachine, Places.DesktopManager), "a key the fix created");
                Check.Equal<long?>(1, bench.Value(Places.GraphicsDrivers, "HwSchMode"), "an unrelated value");
                Check.True(bench.Machine.List()[0].Undone, "marked as undone");
            }
        }

        public static void TheBackupExistsBeforeTheFirstChange()
        {
            using (FixBench bench = new FixBench())
            {
                int backupsAtFirstWrite = -1;
                bench.Registry.BeforeChange = delegate
                {
                    if (backupsAtFirstWrite < 0) backupsAtFirstWrite = bench.Machine.List().Count;
                };
                bench.ApplyOne(FixIds.OverlayOff);
                Check.Equal(1, backupsAtFirstWrite, "backups on disk at the first write");
            }
        }

        public static void RemovedValuesComeBackWithTheirType()
        {
            using (FixBench bench = new FixBench())
            {
                bench.Registry.Machine(Places.GraphicsDrivers, "TdrDelay", 60);
                bench.Registry.Set(RegRoot.LocalMachine, Places.GraphicsDrivers, "TdrLevel", new RegValue(RegistryValueKind.QWord, 0L));
                Check.Equal(FixState.Done, bench.ApplyOne(FixIds.TimeoutReset).State, "reset");
                Check.Equal<long?>(null, bench.Value(Places.GraphicsDrivers, "TdrDelay"), "delay removed");
                bench.Engine(FixScope.Machine).Undo(bench.Machine.List()[0].Id);
                Check.Equal<long?>(60, bench.Value(Places.GraphicsDrivers, "TdrDelay"), "delay restored");
                Check.Equal(RegistryValueKind.QWord, bench.Registry.Read(RegRoot.LocalMachine, Places.GraphicsDrivers, "TdrLevel").Kind, "type kept");
            }
        }

        public static void AFailurePartWayPutsEverythingBack()
        {
            using (FixBench bench = new FixBench())
            {
                bench.Registry.Machine(Places.GraphicsDrivers, "TdrDelay", 60);
                bench.Registry.FailWritesTo = "ExcludeWUDriversInQualityUpdate";
                List<FixResult> results = bench.Engine(FixScope.Machine).Apply(
                    new[] { FixIds.OverlayOff, FixIds.TimeoutReset, FixIds.KeepDriver }, null);
                foreach (FixResult result in results) Check.Equal(FixState.Failed, result.State, result.FixId);
                Check.Contains("put back", results[0].Message, "message");
                Check.Equal<long?>(null, bench.Value(Places.DesktopManager, "OverlayTestMode"), "first change undone");
                Check.Equal<long?>(60, bench.Value(Places.GraphicsDrivers, "TdrDelay"), "removed value back");
                Check.Equal(0, bench.Machine.List().Count, "nothing is left to undo");
            }
        }

        public static void AChangeThatDoesNotStickIsAFailure()
        {
            using (FixBench bench = new FixBench())
            {
                bench.Registry.IgnoreWritesTo = "HwSchMode";
                Check.Equal(FixState.Failed, bench.ApplyOne(FixIds.SchedulingOn).State, "state");
            }
        }

        public static void WithoutABackupNothingChanges()
        {
            using (FixBench bench = new FixBench())
            {
                // A file where the backup folder should be makes saving impossible.
                bench.Temp.File("machine", 1);
                FixResult result = bench.ApplyOne(FixIds.SchedulingOn);
                Check.Equal(FixState.Failed, result.State, "state");
                Check.Contains("nothing was changed", result.Message, "message");
                Check.Equal(0, bench.Registry.Writes, "writes");
            }
        }

        public static void AlreadySetMakesNoBackup()
        {
            using (FixBench bench = new FixBench())
            {
                bench.Registry.Machine(Places.GraphicsDrivers, "HwSchMode", 2);
                Check.Equal(FixState.AlreadySet, bench.ApplyOne(FixIds.SchedulingOn).State, "state");
                Check.Equal(0, bench.Machine.List().Count, "backups");
            }
        }

        public static void UndoLeavesLaterChangesAlone()
        {
            using (FixBench bench = new FixBench())
            {
                bench.ApplyOne(FixIds.SchedulingOn);
                bench.Registry.Machine(Places.GraphicsDrivers, "HwSchMode", 7);
                UndoResult undo = bench.Engine(FixScope.Machine).Undo(bench.Machine.List()[0].Id);
                Check.Equal(0, undo.Restored, "restored");
                Check.Equal("HwSchMode", undo.LeftAlone[0], "left alone");
                Check.Equal<long?>(7, bench.Value(Places.GraphicsDrivers, "HwSchMode"), "the later value");
            }
        }

        public static void TwoRunsOnOneSettingUndoNewestFirst()
        {
            using (FixBench bench = new FixBench())
            {
                bench.Registry.Machine(Places.GraphicsDrivers, "HwSchMode", 1);
                bench.ApplyOne(FixIds.SchedulingOn);
                bench.ApplyOne(FixIds.SchedulingOff);
                List<BackupRecord> backups = bench.Machine.List();
                FixEngine engine = bench.Engine(FixScope.Machine);
                Check.Throws<InvalidDataException>(delegate { engine.Undo(backups[1].Id); }, "the older run first");
                Check.False(bench.Machine.Load(backups[1].Id).Undone, "the refused run can still be undone");
                engine.Undo(backups[0].Id);
                Check.Equal<long?>(2, bench.Value(Places.GraphicsDrivers, "HwSchMode"), "after the newer run");
                engine.Undo(backups[1].Id);
                Check.Equal<long?>(1, bench.Value(Places.GraphicsDrivers, "HwSchMode"), "the original value");
            }
        }

        public static void RunsOnDifferentSettingsUndoInAnyOrder()
        {
            using (FixBench bench = new FixBench())
            {
                bench.ApplyOne(FixIds.OverlayOff);
                bench.ApplyOne(FixIds.SchedulingOn);
                bench.Engine(FixScope.Machine).Undo(bench.Machine.List()[1].Id);
                Check.Equal<long?>(null, bench.Value(Places.GraphicsDrivers, "DisableOverlays"), "the older run");
                Check.Equal<long?>(2, bench.Value(Places.GraphicsDrivers, "HwSchMode"), "the newer run");
            }
        }

        public static void UndoWorksOnlyOnce()
        {
            using (FixBench bench = new FixBench())
            {
                bench.ApplyOne(FixIds.SchedulingOn);
                string id = bench.Machine.List()[0].Id;
                bench.Engine(FixScope.Machine).Undo(id);
                Check.Throws<InvalidDataException>(delegate { bench.Engine(FixScope.Machine).Undo(id); }, "second undo");
            }
        }

        public static void UnknownOrMisplacedFixesAreRefused()
        {
            using (FixBench bench = new FixBench())
            {
                Check.Throws<ArgumentException>(delegate { bench.Engine(FixScope.Machine).Apply(new[] { "format-c" }, null); }, "unknown");
                Check.Throws<ArgumentException>(delegate { bench.Engine(FixScope.Machine).Apply(new[] { FixIds.GameModeOn }, null); }, "wrong scope");
                Check.Equal(0, bench.Registry.Writes, "writes");
            }
        }

        public static void RegistryTypesSurviveABackup()
        {
            RegValue[] values =
            {
                RegValue.Dword(-1),
                new RegValue(RegistryValueKind.QWord, long.MaxValue),
                new RegValue(RegistryValueKind.String, "quotes \" and \\ and ü"),
                new RegValue(RegistryValueKind.ExpandString, "%PATH%"),
                new RegValue(RegistryValueKind.Binary, new byte[] { 0, 255, 7 }),
                new RegValue(RegistryValueKind.MultiString, new[] { "a|b", "", "c" }),
                new RegValue(RegistryValueKind.MultiString, new string[0])
            };
            foreach (RegValue value in values)
                Check.True(value.SameAs(RegValueText.Decode(value.Kind.ToString(), RegValueText.Encode(value))), value.Kind + " survives");
        }
    }

    public static class BackupSafetyTests
    {
        private static string MakeBackup(FixBench bench)
        {
            bench.ApplyOne(FixIds.SchedulingOn);
            bench.Registry.Writes = 0;
            return bench.Machine.List()[0].Id;
        }

        private static string FileOf(FixBench bench, string id)
        {
            return bench.Temp.Path + @"\machine\" + id + ".json";
        }

        private static void Refused(FixBench bench, string id, string what)
        {
            Check.Throws<InvalidDataException>(delegate { bench.Engine(FixScope.Machine).Undo(id); }, what);
            Check.Equal(0, bench.Registry.Writes, "writes after " + what);
            Check.Equal(0, bench.Machine.List().Count, "listed after " + what);
        }

        private static void Edit(FixBench bench, string id, string from, string to)
        {
            string text = File.ReadAllText(FileOf(bench, id));
            Check.Contains(from, text, "the backup text");
            File.WriteAllText(FileOf(bench, id), text.Replace(from, to));
        }

        public static void ABackupPointingElsewhereIsRefused()
        {
            using (FixBench bench = new FixBench())
            {
                string id = MakeBackup(bench);
                Edit(bench, id, "HwSchMode", "ImagePath");
                Refused(bench, id, "another value");
            }
            using (FixBench bench = new FixBench())
            {
                string id = MakeBackup(bench);
                Edit(bench, id, @"Control\\GraphicsDrivers", @"Services\\Spooler");
                Refused(bench, id, "another key");
            }
            using (FixBench bench = new FixBench())
            {
                string id = MakeBackup(bench);
                Edit(bench, id, "HKLM", "HKCU");
                Refused(bench, id, "another root");
            }
        }

        public static void DamagedBackupsAreRefused()
        {
            using (FixBench bench = new FixBench())
            {
                string id = MakeBackup(bench);
                string text = File.ReadAllText(FileOf(bench, id));
                File.WriteAllText(FileOf(bench, id), text.Substring(0, text.Length / 2));
                Refused(bench, id, "a cut-off file");
                File.WriteAllText(FileOf(bench, id), "");
                Refused(bench, id, "an empty file");
                File.WriteAllText(FileOf(bench, id), "{}");
                Refused(bench, id, "an empty object");
                File.WriteAllText(FileOf(bench, id), text.Replace("DWord", "Nonsense"));
                Refused(bench, id, "an unknown type");
                File.WriteAllText(FileOf(bench, id), text.Replace("\"NewData\":\"2\"", "\"NewData\":\"99999999999\""));
                Refused(bench, id, "a number out of range");
            }
        }

        public static void BackupIdsCannotLeaveTheFolder()
        {
            using (FixBench bench = new FixBench())
            {
                foreach (string id in new[] { @"..\..\evil", "", null, "20260601-100000-XYZ", "20260601-100000-abcdef12\n" })
                    Check.Throws<InvalidDataException>(delegate { bench.Machine.Load(id); }, "id <" + id + ">");
            }
        }

        public static void ARenamedBackupIsRefused()
        {
            using (FixBench bench = new FixBench())
            {
                string id = MakeBackup(bench);
                const string Other = "20200101-000000-00000000";
                File.Move(FileOf(bench, id), FileOf(bench, Other));
                Refused(bench, Other, "a renamed file");
            }
        }
    }

    public static class CacheTests
    {
        public static void OnlyKnownCachesAreEmptied()
        {
            using (FixBench bench = new FixBench())
            {
                string shader = bench.Temp.File(@"Local\AMD\DxcCache\sub\a.bin", 2048);
                string windows = bench.Temp.File(@"Local\D3DSCache\b.bin", 1024);
                string settings = bench.Temp.File(@"Local\AMD\CN\settings.db", 100);
                string other = bench.Temp.File(@"Local\Game\save.dat", 100);
                FixResult result = bench.ApplyOne(FixIds.ClearCache);
                Check.Equal(FixState.Done, result.State, result.Message);
                Check.Equal("Freed 3 KB.", result.Message, "message");
                Check.False(File.Exists(shader) || File.Exists(windows), "cache files left");
                Check.True(File.Exists(settings) && File.Exists(other), "other files are kept");
                Check.True(Directory.Exists(bench.Temp.Path + @"\Local\AMD\DxcCache"), "the cache folder itself stays");
            }
        }

        public static void FilesInUseAreSkipped()
        {
            using (FixBench bench = new FixBench())
            {
                bench.Temp.File(@"Local\AMD\DxCache\free.bin", 1024);
                string locked = bench.Temp.File(@"Local\AMD\DxCache\locked.bin", 1024);
                using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    FixResult result = bench.ApplyOne(FixIds.ClearCache);
                    Check.Equal(FixState.Done, result.State, "state");
                    Check.Equal("Freed 1 KB. 1 item in use was left alone.", result.Message, "message");
                    Check.Equal(FixState.Failed, bench.ApplyOne(FixIds.ClearCache).State, "only locked files left");
                }
            }
        }

        public static void ReadOnlyFilesAreCleared()
        {
            using (FixBench bench = new FixBench())
            {
                string file = bench.Temp.File(@"Local\AMD\VkCache\a.bin", 10);
                File.SetAttributes(file, FileAttributes.ReadOnly);
                bench.ApplyOne(FixIds.ClearCache);
                Check.False(File.Exists(file), "the read-only file");
            }
        }

        public static void LinksAreNeverFollowed()
        {
            using (FixBench bench = new FixBench())
            {
                string precious = bench.Temp.File(@"Documents\precious.txt", 100);
                bench.Temp.File(@"Local\AMD\DxCache\a.bin", 10);
                Link(bench.Temp.Path + @"\Local\AMD\DxCache\link", bench.Temp.Path + @"\Documents");
                Link(bench.Temp.Path + @"\Local\AMD\VkCache", bench.Temp.Path + @"\Documents");
                bench.ApplyOne(FixIds.ClearCache);
                Check.True(File.Exists(precious), "the file behind the links is untouched");

                long measured = 0;
                foreach (CacheFolder folder in CacheProbe.Read(bench.Caches)) measured += folder.Bytes;
                Check.Equal(0L, measured, "measured through links");

                // Remove the links first, so deleting the temporary folder can't follow them.
                Directory.Delete(bench.Temp.Path + @"\Local\AMD\DxCache\link");
                Directory.Delete(bench.Temp.Path + @"\Local\AMD\VkCache");
            }
        }

        public static void EmptyCachesAreNotAFailure()
        {
            using (FixBench bench = new FixBench())
                Check.Equal(FixState.AlreadySet, bench.ApplyOne(FixIds.ClearCache).State, "state");
        }

        private static void Link(string link, string target)
        {
            ProcessStartInfo start = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"");
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.RedirectStandardOutput = true;
            using (Process process = Process.Start(start))
            {
                process.StandardOutput.ReadToEnd();
                process.WaitForExit();
            }
            Check.True(Links.IsLink(link), "the test link was made");
        }
    }

    public static class RepairTests
    {
        private static FixResult Run(int dism, int sfc, string sfcOutput, List<string> steps)
        {
            using (FixBench bench = new FixBench())
            {
                bench.Commands.Returns("dism.exe", dism, "[=== 62.3% ===]").Returns("sfc.exe", sfc, sfcOutput);
                FixResult result = bench.Engine(FixScope.Machine).Apply(new[] { FixIds.RepairWindows }, steps.Add)[0];
                Check.Equal("dism.exe /Online /Cleanup-Image /RestoreHealth", bench.Commands.Ran[0], "first tool");
                Check.Equal("sfc.exe /scannow", bench.Commands.Ran[1], "second tool");
                return result;
            }
        }

        public static void ResultsAreReportedAsTheToolsGaveThem()
        {
            List<string> steps = new List<string>();
            FixResult clean = Run(0, 0, "Windows Resource Protection did not find any integrity violations.", steps);
            Check.Equal(FixState.Done, clean.State, "clean");
            Check.Contains("No damaged system files", clean.Message, "clean message");
            Check.True(steps.Contains("Repairing the Windows image: 62%"), "progress is shown");

            FixResult repaired = Run(3010, 0, "found corrupt files and successfully repaired them.", new List<string>());
            Check.Equal(FixState.Done, repaired.State, "repaired");
            Check.Contains("Restart the PC", repaired.Message, "restart is mentioned");

            Check.Equal(FixState.Failed, Run(0, 1, "found corrupt files but was unable to fix some of them.", new List<string>()).State, "not repaired");
            FixResult offline = Run(unchecked((int)0x800F081F), 0, "did not find any integrity violations", new List<string>());
            Check.Equal(FixState.Failed, offline.State, "image repair failed");
            Check.Contains("0x800F081F", offline.Message, "code");
            Check.Equal(FixState.Failed, Run(0, 5, "", new List<string>()).State, "unknown sfc failure");
        }

        public static void PercentagesAreRead()
        {
            Check.Equal<int?>(62, WindowsRepair.PercentIn("[==== 62.3% ]"), "dism");
            Check.Equal<int?>(7, WindowsRepair.PercentIn("Verification 7% complete."), "sfc");
            Check.Equal<int?>(null, WindowsRepair.PercentIn("The operation completed successfully."), "no number");
            Check.Equal<int?>(null, WindowsRepair.PercentIn(null), "nothing");
        }
    }

    public static class HelperTests
    {
        private static readonly SecurityIdentifier Administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

        private static void SetOwner(string folder, SecurityIdentifier owner)
        {
            DirectorySecurity security = Directory.GetAccessControl(folder);
            security.SetOwner(owner);
            Directory.SetAccessControl(folder, security);
        }

        public static void AFolderSomeoneElseOwnsIsRefused()
        {
            using (TempFolder temp = new TempFolder())
            {
                SetOwner(temp.Path, WindowsIdentity.GetCurrent().User);
                Check.Throws<IOException>(delegate { AppFolders.CheckExisting(temp.Path, Administrators); }, "a folder owned by a user");
            }
            AppFolders.CheckExisting(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Administrators);
        }

        public static void EveryExistingFolderGetsTheStrictRights()
        {
            using (TempFolder temp = new TempFolder())
            {
                // A normal user can't give folders to administrators, so the test user stands in for them.
                SecurityIdentifier me = WindowsIdentity.GetCurrent().User;
                string root = Path.Combine(temp.Path, "app");
                string[] folders = { root, Path.Combine(root, "backups"), Path.Combine(root, "runs") };
                foreach (string folder in folders)
                {
                    Directory.CreateDirectory(folder);
                    SetOwner(folder, me);
                    DirectorySecurity loose = Directory.GetAccessControl(folder);
                    loose.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, AccessControlType.Allow));
                    Directory.SetAccessControl(folder, loose);
                }
                try
                {
                    AppFolders.Protect(root, me);
                    foreach (string folder in folders)
                    {
                        DirectorySecurity now = Directory.GetAccessControl(folder);
                        Check.True(now.AreAccessRulesProtected, "no rights are inherited by " + Path.GetFileName(folder));
                        Check.Equal(3, now.GetAccessRules(true, true, typeof(SecurityIdentifier)).Count, "rules on " + Path.GetFileName(folder));
                    }
                }
                finally
                {
                    foreach (string folder in folders)
                    {
                        // Back to inherited rights, so the temporary folder can be deleted.
                        DirectorySecurity open = new DirectorySecurity();
                        open.SetAccessRuleProtection(false, false);
                        Directory.SetAccessControl(folder, open);
                    }
                }
            }
        }

        public static void AFailedProgressWriteIsNotAnError()
        {
            using (TempFolder temp = new TempFolder())
            {
                string file = temp.File("run.json", 10);
                using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
                    MachineWork.WriteReport(file, new RunReport { Step = "Halfway" });
                MachineWork.WriteReport(file, new RunReport { Step = "Halfway" });
                Check.Equal("Halfway", JsonFile.Read<RunReport>(file).Step, "written once the file is free");
                Check.Equal(1, Directory.GetFiles(temp.Path).Length, "no temporary files are left");
            }
        }

        private sealed class FakeRestorePoints : IRestorePoints
        {
            public int Asked;

            public bool Create(string description)
            {
                Asked++;
                return false;
            }
        }

        public static void RequestsSurviveTheCommandLine()
        {
            HelperRequest request = new HelperRequest { Run = Guid.NewGuid(), MakeRestorePoint = true };
            request.FixIds.Add(FixIds.OverlayOff);
            request.FixIds.Add(FixIds.KeepDriver);
            HelperRequest parsed = HelperRequest.Parse(request.ToArguments().Split(' '));
            Check.Equal(request.Run, parsed.Run, "run");
            Check.Equal(2, parsed.FixIds.Count, "fixes");
            Check.True(parsed.MakeRestorePoint, "restore point");

            HelperRequest undo = HelperRequest.Parse(
                new HelperRequest { IsUndo = true, Run = Guid.NewGuid(), BackupId = "20260601-100000-abcdef12" }.ToArguments().Split(' '));
            Check.True(undo.IsUndo, "undo");
            Check.Equal("20260601-100000-abcdef12", undo.BackupId, "backup id");
        }

        public static void MalformedRequestsAreRefused()
        {
            string run = Guid.NewGuid().ToString("N");
            string[][] bad =
            {
                null,
                new string[0],
                new[] { "--helper" },
                new[] { "--helper", "apply", "not-a-guid", FixIds.OverlayOff },
                new[] { "--helper", "apply", run, "unknown-fix" },
                new[] { "--helper", "apply", run, "" },
                new[] { "--helper", "apply", run, FixIds.ClearCache },
                new[] { "--helper", "apply", run, FixIds.SchedulingOn + "," + FixIds.SchedulingOff },
                new[] { "--helper", "apply", run, FixIds.OverlayOff, "extra" },
                new[] { "--helper", "undo", run, "x", "extra" },
                new[] { "--other", "apply", run, FixIds.OverlayOff }
            };
            foreach (string[] args in bad)
                Check.True(HelperRequest.Parse(args) == null, "refused: " + (args == null ? "null" : string.Join(" ", args)));
        }

        public static void TheHelperReportsEveryOutcome()
        {
            using (FixBench bench = new FixBench())
            {
                List<string> steps = new List<string>();
                FakeRestorePoints points = new FakeRestorePoints();
                HelperRequest request = new HelperRequest { Run = Guid.NewGuid(), MakeRestorePoint = true };
                request.FixIds.Add(FixIds.OverlayOff);
                RunReport report = MachineWork.Perform(request, bench.Engine(FixScope.Machine), points, delegate(RunReport r) { steps.Add(r.Step); });
                Check.True(report.Finished, "finished");
                Check.Equal<bool?>(false, report.RestorePointMade, "a failed restore point is reported");
                Check.Equal(FixState.Done, report.Results[0].State, "the fix still runs, because settings are backed up separately");
                Check.Equal("Making a Windows restore point", steps[0], "first step");

                HelperRequest undo = new HelperRequest { IsUndo = true, Run = Guid.NewGuid(), BackupId = "nope" };
                RunReport failed = MachineWork.Perform(undo, bench.Engine(FixScope.Machine), points, delegate { });
                Check.True(failed.Finished && failed.Error != null, "a bad undo ends with a message");
                Check.Equal(1, points.Asked, "undo makes no restore point");
            }
        }

        public static void ReportsSurviveTheFile()
        {
            using (TempFolder temp = new TempFolder())
            {
                RunReport report = new RunReport { Finished = true, Step = "x", RestorePointMade = true };
                report.Results.Add(FixResult.Of(FixIds.OverlayOff, FixState.Done, "Done."));
                string path = temp.Path + @"\run.json";
                JsonFile.Write(path, new RunReport());
                JsonFile.Write(path, report);
                RunReport read = JsonFile.Read<RunReport>(path);
                Check.Equal(FixState.Done, read.Results[0].State, "state");
                Check.Equal<bool?>(true, read.RestorePointMade, "restore point");
                Check.Equal(1, Directory.GetFiles(temp.Path).Length, "no temporary files are left");
            }
        }
    }

    /// <summary>Uses the real registry, but only a throwaway key under the current user.</summary>
    public static class RealRegistryTests
    {
        public static void TheRealRegistryKeepsValuesAndTypes()
        {
            string path = @"Software\AMDDriverDoctorTests-" + Guid.NewGuid().ToString("N");
            WindowsRegistry registry = new WindowsRegistry();
            try
            {
                Check.False(registry.KeyExists(RegRoot.CurrentUser, path), "the key before the test");
                Check.True(registry.Read(RegRoot.CurrentUser, path, "x") == null, "a missing key reads as null");
                registry.DeleteValue(RegRoot.CurrentUser, path, "x");

                RegValue text = new RegValue(RegistryValueKind.ExpandString, "%TEMP%\\x");
                registry.Write(RegRoot.CurrentUser, path, "number", RegValue.Dword(-5));
                registry.Write(RegRoot.CurrentUser, path, "text", text);
                Check.True(registry.Read(RegRoot.CurrentUser, path, "number").SameAs(RegValue.Dword(-5)), "number");
                Check.True(registry.Read(RegRoot.CurrentUser, path, "text").SameAs(text), "text is not expanded");

                registry.DeleteKeyIfEmpty(RegRoot.CurrentUser, path);
                Check.True(registry.KeyExists(RegRoot.CurrentUser, path), "a key with values is kept");
                registry.DeleteValue(RegRoot.CurrentUser, path, "number");
                registry.DeleteValue(RegRoot.CurrentUser, path, "text");
                registry.DeleteKeyIfEmpty(RegRoot.CurrentUser, path);
                Check.False(registry.KeyExists(RegRoot.CurrentUser, path), "the empty key");
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(path, false);
            }
        }
    }
}
