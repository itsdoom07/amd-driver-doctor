using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Scanning;

namespace AmdDriverDoctor.Tests
{
    public static class TextTests
    {
        public static void CountsUseSingularAndPlural()
        {
            Check.Equal("1 fault", Text.Count(1, "fault"), "one");
            Check.Equal("0 faults", Text.Count(0, "fault"), "none");
            Check.Equal("2 crashes", Text.Count(2, "crash", "crashes"), "irregular");
            Check.Equal("once", Text.Times(1), "once");
            Check.Equal("twice", Text.Times(2), "twice");
            Check.Equal("11 times", Text.Times(11), "many");
        }

        public static void SizesAreRounded()
        {
            Check.Equal("0 bytes", Text.Size(0), "zero");
            Check.Equal("15 MB", Text.Size(15L * 1024 * 1024), "megabytes");
            Check.Equal("4.3 GB", Text.Size(4422L * 1024 * 1024), "gigabytes");
        }

        public static void ListsReadNaturally()
        {
            Check.Equal("", Text.List(new string[0]), "empty");
            Check.Equal("a", Text.List(new[] { "a" }), "one");
            Check.Equal("a and b", Text.List(new[] { "a", "b" }), "two");
            Check.Equal("a, b and c", Text.List(new[] { "a", "b", "c" }), "three");
        }

        public static void VersionsCompareByNumber()
        {
            Check.True(VersionText.Compare("32.0.21000.1001", "32.0.22000.2002") < 0, "older is less");
            Check.Equal<int?>(0, VersionText.Compare("32.0.1.1", " 32.0.1.1 "), "spaces are ignored");
            Check.Equal<int?>(null, VersionText.Compare("unknown", "32.0.1.1"), "unreadable");
            Check.Equal<int?>(null, VersionText.Compare(null, null), "missing");
        }
    }

    public static class EventTests
    {
        private static readonly DateTime Now = new DateTime(2026, 6, 30, 12, 0, 0);

        private static ScanData NewData()
        {
            return new ScanData { Taken = Now };
        }

        private static string Dump(string stamp)
        {
            return "\\\\?\\C:\\WINDOWS\\LiveKernelReports\\WATCHDOG\\WATCHDOG-" + stamp + ".dmp\n\\\\?\\C:\\WINDOWS\\TEMP\\WER-1.sysdata.xml";
        }

        public static void OneReportLoggedManyTimesCountsOnce()
        {
            FakeEvents events = new FakeEvents();
            for (int i = 0; i < 400; i++) events.Fault(Now.AddHours(-i * 0.5), "141", Dump("20260620-1830"), "report-1");
            ScanData data = NewData();
            EventProbe.ReadFaults(events, data);
            Check.Equal(1, data.Faults.Count, "unique faults");
            Check.Equal(new DateTime(2026, 6, 20, 18, 30, 0), data.Faults[0].Time, "time from the dump file");
            Check.True(data.Faults[0].TimeIsExact, "the time is exact");
        }

        public static void OldReportsLoggedAgainAreNotRecentFaults()
        {
            FakeEvents events = new FakeEvents()
                .Fault(Now.AddDays(-3), "141", Dump("20250203-0910"), "old")
                .Fault(Now.AddDays(-3), "117", Dump("20260627-0900"), "new");
            ScanData data = NewData();
            EventProbe.ReadFaults(events, data);
            Check.Equal(1, data.Faults.Count, "recent faults");
            Check.Equal("new", data.Faults[0].ReportId, "the recent one is kept");
            Check.Equal(1, data.OlderFaults, "older faults");
        }

        public static void OtherLiveDumpsAreIgnored()
        {
            FakeEvents events = new FakeEvents()
                .Fault(Now.AddDays(-1), "1d4", "C:\\x\\UcmUcsi-20260629-1000.dmp", "usb")
                .Fault(Now.AddDays(-1), "1cc", "", "resource")
                .Fault(Now.AddDays(-1), "", "", "blank");
            ScanData data = NewData();
            EventProbe.ReadFaults(events, data);
            Check.Equal(0, data.Faults.Count, "faults");
        }

        public static void DumpNamesWithNumbersAreRead()
        {
            Check.Equal<DateTime?>(new DateTime(2026, 1, 2, 3, 4, 0),
                EventProbe.StampOf("\\\\?\\C:\\W\\WATCHDOG1234-20260102-0304.dmp"), "numbered name");
            Check.Equal<DateTime?>(new DateTime(2026, 2, 3, 4, 5, 0),
                EventProbe.StampOf("AMD_REPORT_UM-20260203-0405-01.dmp"), "suffix");
            Check.Equal<DateTime?>(null, EventProbe.StampOf("WATCHDOG-20269999-0913.dmp"), "impossible date");
            Check.Equal<DateTime?>(null, EventProbe.StampOf(""), "no name");
        }

        public static void AFaultWithoutADumpUsesTheLogTime()
        {
            FakeEvents events = new FakeEvents().Fault(Now.AddDays(-2), "141", "", "a");
            ScanData data = NewData();
            EventProbe.ReadFaults(events, data);
            Check.Equal(Now.AddDays(-2), data.Faults[0].Time, "log time");
            Check.False(data.Faults[0].TimeIsExact, "an exact time");
        }

        public static void ADumpDatedInTheFutureIsNotTrusted()
        {
            FakeEvents events = new FakeEvents().Fault(Now.AddDays(-2), "141", Dump("20270101-0000"), "a");
            ScanData data = NewData();
            EventProbe.ReadFaults(events, data);
            Check.Equal(Now.AddDays(-2), data.Faults[0].Time, "falls back to the log time");
        }

        public static void EventsWithMissingFieldsAreSkipped()
        {
            FakeEvents events = new FakeEvents()
                .Add("Application", "Windows Error Reporting", 1001, Now, "LiveKernelEvent")
                .Add("Application", "Application Error", 1000, Now)
                .Add("Application", "Application Error", 1000, Now, "game.exe")
                .AddNamed("Microsoft-Windows-Kernel-PnP/Configuration", "x", 400, Now)
                .Add("System", "Microsoft-Windows-WER-SystemErrorReporting", 1001, Now)
                .Add("System", "Microsoft-Windows-WindowsUpdateClient", 19, Now);
            ScanData data = NewData();
            EventProbe.ReadFaults(events, data);
            EventProbe.ReadCrashes(events, data);
            EventProbe.ReadDriverChanges(events, data);
            EventProbe.ReadUpdateDeliveries(events, data);
            EventProbe.ReadSystemTrouble(events, data);
            Check.Equal(0, data.Faults.Count + data.Crashes.Count + data.DriverChanges.Count +
                           data.UpdateDeliveries.Count + data.BlueScreens.Count, "items read from damaged events");
        }

        public static void OnlyGraphicsCrashesAreKept()
        {
            FakeEvents events = new FakeEvents()
                .Crash(Now.AddDays(-1), "game.exe", "amdxc64.dll", "32.0.1.1", "c0000005", "10")
                .Crash(Now.AddDays(-1), "game.exe", "KERNELBASE.dll", "10.0.1.1", "887a0006", "20")
                .Crash(Now.AddDays(-1), "dwm.exe", "dwmcore.dll", "10.0.1.1", "c00001ad", "30")
                .Crash(Now.AddDays(-1), "notepad.exe", "ntdll.dll", "10.0.1.1", "c0000005", "40");
            ScanData data = NewData();
            EventProbe.ReadCrashes(events, data);
            Check.Equal(3, data.Crashes.Count, "graphics crashes");
        }

        public static void RepeatedDriverVersionsMerge()
        {
            FakeEvents events = new FakeEvents()
                .Driver(Now.AddDays(-5), "32.0.2.1", "oem2.inf")
                .Driver(Now.AddDays(-20), "32.0.1.1", "oem1.inf")
                .Driver(Now.AddDays(-19), "32.0.1.1", "oem1.inf")
                .Driver(Now.AddDays(-6), "10.0.26100.1", "display.inf");
            ScanData data = NewData();
            EventProbe.ReadDriverChanges(events, data);
            Check.Equal(3, data.DriverChanges.Count, "changes");
            Check.Equal("32.0.1.1", data.DriverChanges[0].Version, "oldest first");
            Check.True(data.DriverChanges[1].IsBasicDriver, "the Windows driver is marked");
        }

        public static void OtherDevicesAreNotDriverChanges()
        {
            FakeEvents events = new FakeEvents().AddNamed("Microsoft-Windows-Kernel-PnP/Configuration", "x", 400, Now,
                "DeviceInstanceId", @"HDAUDIO\FUNC_01&VEN_1002", "ClassGuid", "{4d36e96c-e325-11ce-bfc1-08002be10318}",
                "DriverVersion", "10.0.1.30", "DriverName", "oem9.inf", "Status", "0x0");
            ScanData data = NewData();
            EventProbe.ReadDriverChanges(events, data);
            Check.Equal(0, data.DriverChanges.Count, "AMD audio is not a display driver");
        }

        public static void WindowsUpdateTitlesAreRecognised()
        {
            Check.True(EventProbe.IsAmdDisplayUpdate("Advanced Micro Devices, Inc. Display Driver Update (32.0.21000.7)"), "new style");
            Check.True(EventProbe.IsAmdDisplayUpdate("Advanced Micro Devices, Inc. - Display - 27.20.1034.6"), "old style");
            Check.False(EventProbe.IsAmdDisplayUpdate("AMD - System - 22.20.0.0"), "a chipset driver");
            Check.False(EventProbe.IsAmdDisplayUpdate("Intel - Display - 31.0.101.2111"), "another vendor");
            Check.False(EventProbe.IsAmdDisplayUpdate(null), "nothing");
        }

        public static void StopCodesAreRead()
        {
            FakeEvents events = new FakeEvents().Add("System", "Microsoft-Windows-WER-SystemErrorReporting", 1001, Now,
                "0x00000116 (0xffffaf0c, 0xfffff805, 0x0, 0x2)", "C:\\WINDOWS\\MEMORY.DMP", "id");
            ScanData data = NewData();
            EventProbe.ReadSystemTrouble(events, data);
            Check.Equal(0x116u, data.BlueScreens[0].Code, "stop code");
        }

        public static void FiltersAreValidForWindows()
        {
            EventQuery query = new EventQuery
            {
                Log = "Application", Provider = "Windows Error Reporting", Ids = new[] { 1001, 1002 },
                DataEquals = "LiveKernelEvent", Days = 60
            };
            Check.Equal("*[System[Provider[@Name='Windows Error Reporting'] and (EventID=1001 or EventID=1002) and " +
                        "TimeCreated[timediff(@SystemTime) <= 5184000000]] and EventData[Data='LiveKernelEvent']]",
                WindowsEventSource.BuildFilter(query), "filter");
            Check.Equal("*", WindowsEventSource.BuildFilter(new EventQuery()), "empty filter");
        }
    }

    public static class SettingsTests
    {
        public static void MissingSettingsStayEmpty()
        {
            GraphicsSettings settings = SettingsProbe.Read(new FakeRegistry());
            Check.Equal<int?>(null, settings.HwSchMode, "scheduling");
            Check.Equal(0, settings.TimeoutOverrides.Count, "timeouts");
            Check.False(settings.OverlayIsOff || settings.SchedulingIsOn || settings.GameModeIsOff, "anything set");
            Check.False(settings.PagefileDisabled, "a missing value means the default page file");
        }

        public static void SettingsAreRead()
        {
            FakeRegistry registry = new FakeRegistry()
                .Machine(Places.DesktopManager, "OverlayTestMode", 5)
                .Machine(Places.GraphicsDrivers, "DisableOverlays", 1)
                .Machine(Places.GraphicsDrivers, "HwSchMode", 2)
                .Machine(Places.GraphicsDrivers, "TdrDelay", 60)
                .Machine(Places.WindowsVersion, "EditionID", "Core")
                .Machine(Places.WindowsVersion, "CurrentBuildNumber", "26100")
                .Set(RegRoot.CurrentUser, Places.GameBar, "AutoGameModeEnabled", RegValue.Dword(0));
            GraphicsSettings settings = SettingsProbe.Read(registry);
            Check.True(settings.OverlayIsOff, "overlay off");
            Check.True(settings.SchedulingIsOn, "scheduling on");
            Check.True(settings.GameModeIsOff, "game mode off");
            Check.True(settings.IsHomeEdition, "home edition");
            Check.Equal("Windows 11", settings.WindowsName, "name");
            Check.Equal(60L, settings.TimeoutOverrides["TdrDelay"], "timeout");
        }

        public static void HalfTheOverlaySettingIsNotOff()
        {
            FakeRegistry registry = new FakeRegistry().Machine(Places.DesktopManager, "OverlayTestMode", 5);
            Check.False(SettingsProbe.Read(registry).OverlayIsOff, "off with only one value");
        }

        public static void ATimeoutStoredAsTextIsStillReported()
        {
            FakeRegistry registry = new FakeRegistry().Machine(Places.GraphicsDrivers, "TdrDelay", "60");
            Check.Equal(-1L, SettingsProbe.Read(registry).TimeoutOverrides["TdrDelay"], "marked as not a number");
        }

        public static void AnEmptyPageFileListMeansOff()
        {
            FakeRegistry off = new FakeRegistry().Set(RegRoot.LocalMachine, Places.MemoryManagement, "PagingFiles",
                new RegValue(Microsoft.Win32.RegistryValueKind.MultiString, new[] { "" }));
            FakeRegistry on = new FakeRegistry().Set(RegRoot.LocalMachine, Places.MemoryManagement, "PagingFiles",
                new RegValue(Microsoft.Win32.RegistryValueKind.MultiString, new[] { "?:\\pagefile.sys" }));
            Check.True(SettingsProbe.Read(off).PagefileDisabled, "off");
            Check.False(SettingsProbe.Read(on).PagefileDisabled, "off when Windows manages it");
        }
    }

    public static class FileProbeTests
    {
        public static void CachesAreMeasured()
        {
            using (TempFolder temp = new TempFolder())
            {
                temp.File(@"Local\AMD\DxcCache\a.bin", 3000);
                temp.File(@"Local\AMD\DxcCache\deep\b.bin", 2000);
                temp.File(@"Low\AMD\DxCache\c.bin", 500);
                temp.File(@"Local\AMD\CN\settings.db", 9000);
                List<CacheFolder> found = CacheProbe.Read(new CacheLocations(temp.Path + @"\Local", temp.Path + @"\Low"));
                long total = 0;
                foreach (CacheFolder folder in found) total += folder.Bytes;
                Check.Equal(2, found.Count, "cache folders");
                Check.Equal(5500L, total, "bytes, without AMD's own settings");
            }
        }

        public static void StoredDriversAreListedNewestFirst()
        {
            using (TempFolder temp = new TempFolder())
            {
                WriteInf(temp, "u0200001", "DriverVer=03/04/2026, 32.0.21000.1001");
                WriteInf(temp, "u0200002", "DriverVer = 05/31/2026,32.0.22000.2002");
                WriteInf(temp, "u0200003", "; no version here");
                temp.File(@"nvlt.inf_amd64_aaaa\nvlt.inf", 10);
                temp.File(@"u0200004.inf_amd64_bbbb\readme.txt", 10);
                List<StoredDriver> drivers = DriverStoreProbe.Read(temp.Path);
                Check.Equal(2, drivers.Count, "drivers");
                Check.Equal("32.0.22000.2002", drivers[0].Version, "newest first");
                Check.Equal<DateTime?>(new DateTime(2026, 3, 4), drivers[1].Date, "date");
            }
        }

        public static void AMissingDriverStoreIsEmpty()
        {
            Check.Equal(0, DriverStoreProbe.Read(@"C:\does-not-exist-" + Guid.NewGuid()).Count, "drivers");
        }

        private static void WriteInf(TempFolder temp, string name, string line)
        {
            string path = temp.File(name + @".inf_amd64_0123456789abcdef\" + name + ".inf", 0);
            File.WriteAllText(path, "[Version]\r\nSignature=\"$Windows NT$\"\r\n" + line + "\r\n");
        }
    }

    public static class ScannerTests
    {
        private const string Radeon = @"PCI\VEN_1002&DEV_747E&SUBSYS_00000000&REV_C8\6&1&0&1";
        private static readonly DateTime Now = new DateTime(2026, 12, 31, 12, 0, 0);

        internal static ScanSources Sources(TempFolder temp)
        {
            ScanSources sources = new ScanSources();
            sources.Wmi = new FakeWmi().Gpu("AMD Radeon RX 7800 XT", Radeon, "32.0.22000.2002", "oem12.inf", 0);
            sources.Registry = new FakeRegistry()
                .Machine(@"SYSTEM\CurrentControlSet\Enum\" + Radeon, "Driver", @"{4d36e968-e325-11ce-bfc1-08002be10318}\0002")
                .Machine(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0002", "ProviderName", "Advanced Micro Devices, Inc.")
                .Machine(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0002", "RadeonSoftwareVersion", "26.5.1")
                .Set(RegRoot.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0002",
                    "HardwareInformation.qwMemorySize", new RegValue(Microsoft.Win32.RegistryValueKind.QWord, 16L << 30));
            sources.Events = new FakeEvents();
            sources.Displays = new FakeDisplays();
            sources.Processes = new FakeProcesses();
            sources.Caches = new CacheLocations(temp.Path + @"\Local", temp.Path + @"\Low");
            sources.DriverStorePath = temp.Path + @"\Store";
            return sources;
        }

        public static void AFullScanFindsTheCard()
        {
            using (TempFolder temp = new TempFolder())
            {
                int last = 0;
                object gate = new object();
                ScanData data = new Scanner(Sources(temp)).Scan(Now, delegate(int done, int total)
                {
                    lock (gate) if (done > last) last = done;
                });
                GpuInfo gpu = data.PrimaryAmd;
                Check.Equal(0, data.Gaps.Count, "gaps");
                Check.Equal("26.5.1", gpu.AdrenalinVersion, "AMD Software version");
                Check.Equal(16L << 30, gpu.VramBytes, "memory");
                Check.Equal<bool?>(true, gpu.IsSigned, "signature");
                Check.Equal<DateTime?>(new DateTime(2026, 5, 31), gpu.DriverDate, "driver date stays the calendar date");
                Check.Equal(12, last, "checks reported");
            }
        }

        public static void AFailingCheckLeavesAGapAndKeepsTheRest()
        {
            using (TempFolder temp = new TempFolder())
            {
                ScanSources sources = Sources(temp);
                sources.Events = new FakeEvents { FailLog = "Application" };
                ScanData data = new Scanner(sources).Scan(Now, null);
                Check.True(data.PrimaryAmd != null, "the card is still found");
                Check.Equal(2, data.Gaps.Count, "faults and crashes could not be read");
            }
        }

        public static void AHangingCheckDoesNotHangTheScan()
        {
            using (TempFolder temp = new TempFolder())
            using (ManualResetEvent release = new ManualResetEvent(false))
            {
                ScanSources sources = Sources(temp);
                sources.Processes = new FakeProcesses { OnRead = delegate { release.WaitOne(5000); } };
                DateTime start = DateTime.UtcNow;
                ScanData data = new Scanner(sources, TimeSpan.FromMilliseconds(400)).Scan(Now, null);
                double seconds = (DateTime.UtcNow - start).TotalSeconds;
                release.Set();
                Check.True(seconds < 3, "the scan ends by itself, took " + seconds);
                Check.Equal("Running tuning tools", data.Gaps[0].Area, "the gap names the check");
                Thread.Sleep(50);
            }
        }

        public static void AFailedSignatureCheckKeepsTheCard()
        {
            using (TempFolder temp = new TempFolder())
            {
                ScanSources sources = Sources(temp);
                ((FakeWmi)sources.Wmi).FailSignature = true;
                ScanData data = new Scanner(sources).Scan(Now, null);
                Check.True(data.PrimaryAmd != null, "the card is kept");
                Check.Equal("Driver signature", data.Gaps[0].Area, "the gap");
            }
        }

        public static void DeviceIdsAreEscapedForWindowsQueries()
        {
            FakeWmi wmi = new FakeWmi();
            GpuProbe.ReadSignature(wmi, @"PCI\VEN_1002\it's");
            Check.Contains(@"DeviceID='PCI\\VEN_1002\\it\'s'", wmi.LastSignatureQuery, "query");
        }

        public static void TheBiggestAmdCardIsReported()
        {
            ScanData data = new ScanData();
            data.Gpus.Add(new GpuInfo { Name = "Virtual", PnpDeviceId = @"ROOT\DISPLAY\0000", VramBytes = 99 });
            data.Gpus.Add(new GpuInfo { Name = "Built in", PnpDeviceId = @"PCI\VEN_1002&DEV_1638\1", VramBytes = 1 });
            data.Gpus.Add(new GpuInfo { Name = "Card", PnpDeviceId = @"PCI\VEN_1002&DEV_7550\1", VramBytes = 16 });
            Check.Equal("Card", data.PrimaryAmd.Name, "primary AMD GPU");
        }
    }
}
