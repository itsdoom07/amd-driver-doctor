using System;
using System.Collections.Generic;
using AmdDriverDoctor.Analysis;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Fixes;
using AmdDriverDoctor.Reporting;

namespace AmdDriverDoctor.Tests
{
    /// <summary>Invented scans. None of this comes from a real PC.</summary>
    public static class Sample
    {
        public static readonly DateTime Now = new DateTime(2026, 6, 30, 20, 0, 0);

        /// <summary>A healthy PC that no rule should complain about.</summary>
        public static ScanData Healthy()
        {
            ScanData data = new ScanData { Taken = Now, LogStart = Now.AddDays(-200) };
            data.Gpus.Add(new GpuInfo
            {
                Name = "AMD Radeon RX 7800 XT",
                PnpDeviceId = @"PCI\VEN_1002&DEV_747E&SUBSYS_00000000&REV_C8\6&1a2b3c4d&0&00000019",
                DriverVersion = "32.0.23017.1001",
                AdrenalinVersion = "26.5.1",
                Provider = "Advanced Micro Devices, Inc.",
                InfName = "oem12.inf",
                DriverDate = Now.Date.AddDays(-30),
                VramBytes = 16L << 30,
                IsSigned = true
            });
            data.Settings.WindowsName = "Windows 11";
            data.Settings.WindowsEdition = "Professional";
            data.Settings.WindowsBuild = "26100";
            data.Settings.HwSchMode = 2;
            data.Settings.AdrenalinDriverVersion = "32.0.23017.1001";
            data.Displays.Add(new DisplayInfo { DeviceName = @"\\.\DISPLAY1", Width = 2560, Height = 1440, Hz = 165, MaxHz = 165, IsPrimary = true });
            return data;
        }

        public static GpuFault Fault(double daysAgo, string code)
        {
            return new GpuFault
            {
                Time = Now.AddDays(-daysAgo), Code = code, Kind = FaultCodes.KindOf(code, null),
                ReportId = Guid.NewGuid().ToString(), TimeIsExact = true
            };
        }

        public static DriverChange Driver(double daysAgo, string version)
        {
            return new DriverChange { Time = Now.AddDays(-daysAgo), Version = version, InfName = "oem12.inf", Provider = "Advanced Micro Devices, Inc." };
        }

        public static DriverChange BasicDriver(double daysAgo)
        {
            return new DriverChange { Time = Now.AddDays(-daysAgo), Version = "10.0.26100.1", InfName = "display.inf", Provider = "Microsoft", IsBasicDriver = true };
        }

        public static AppCrash Crash(double daysAgo, string app, string module, string version, string code, string offset)
        {
            return new AppCrash { Time = Now.AddDays(-daysAgo), App = app, Module = module, ModuleVersion = version, ExceptionCode = code, Offset = offset };
        }

        /// <summary>A PC with a bit of everything, used for the screenshot.</summary>
        public static ScanData Troubled()
        {
            ScanData data = Healthy();
            double[] hangs = { 41, 27, 17.3, 12.2, 9.4, 8.1, 5.6, 5.2, 2.3, 0.4 };
            foreach (double day in hangs) data.Faults.Add(Fault(day, "141"));
            data.Faults.Add(Fault(9.4, "117"));
            data.Faults.Add(Fault(8.1, "1b8"));
            data.Faults.Add(Fault(14.5, "1b8"));
            data.Faults.Add(Fault(3.7, "1b8"));
            data.DriverChanges.Add(Driver(48, "32.0.22029.9039"));
            data.DriverChanges.Add(Driver(19, "32.0.23017.1001"));
            for (int i = 0; i < 4; i++)
                data.Crashes.Add(Sample.Crash(6 - i, "Starfall.exe", "amdxc64.dll", "32.0.23017.1001", "c0000005", "0000000000" + i + "4f10"));
            data.Caches.Add(new CacheFolder { Label = "AMD DirectX 12 cache", Path = "x", Bytes = 3100L << 20 });
            data.Caches.Add(new CacheFolder { Label = "Windows DirectX cache", Path = "y", Bytes = 140L << 20 });
            data.Settings.AutoGameMode = 0;
            data.Settings.TimeoutOverrides["TdrDelay"] = 60;
            data.Displays.Add(new DisplayInfo { DeviceName = @"\\.\DISPLAY2", Width = 1920, Height = 1080, Hz = 60, MaxHz = 144 });
            return data;
        }
    }

    public static class TimelineTests
    {
        public static void ReportsCloseTogetherAreOneIncident()
        {
            List<Incident> incidents = Timeline.Group(new[]
            {
                Sample.Fault(3, "1b8"), Sample.Fault(3 - 2.0 / 1440, "141"), Sample.Fault(3 - 4.0 / 1440, "193"), Sample.Fault(1, "193")
            });
            Check.Equal(2, incidents.Count, "incidents");
            Check.Equal(FaultKind.Hang, incidents[0].Kind, "the most serious kind wins");
            Check.Equal(3, incidents[0].Faults.Count, "reports in the first");
        }

        public static void AnAmdReportAloneIsNotAnIncident()
        {
            GpuFault report = Sample.Fault(2, "a2000002");
            report.Kind = FaultCodes.KindOf("a2000002", "AMD_REPORT_UM-20260628-1232.dmp");
            Check.Equal(FaultKind.VendorReport, report.Kind, "kind");
            Check.Equal(0, Timeline.Group(new[] { report }).Count, "incidents");
        }

        public static void PeriodsCoverTheWindowWithoutGaps()
        {
            ScanData data = Sample.Healthy();
            data.DriverChanges.Add(Sample.Driver(100, "1.0.0.0"));
            data.DriverChanges.Add(Sample.Driver(30, "2.0.0.0"));
            data.DriverChanges.Add(Sample.Driver(10, "1.0.0.0"));
            List<Incident> incidents = Timeline.Group(new[] { Sample.Fault(40, "141"), Sample.Fault(20, "141"), Sample.Fault(5, "141") });
            List<DriverPeriod> periods = Timeline.Periods(data, incidents);
            Check.Equal(3, periods.Count, "periods");
            Check.Equal("1.0.0.0", periods[0].Version, "a change before the window names the first period");
            Check.Equal(data.WindowStart, periods[0].Start, "starts with the window");
            Check.Equal(1, periods[1].Incidents, "incidents in the middle");

            List<VersionTotal> totals = Timeline.ByVersion(periods);
            Check.Equal(2, totals.Count, "versions");
            Check.Equal(2, totals[0].Incidents, "both periods of the first version");
        }

        public static void NoDriverHistoryIsOnePeriod()
        {
            List<DriverPeriod> periods = Timeline.Periods(Sample.Healthy(), new List<Incident>());
            Check.Equal(1, periods.Count, "periods");
            Check.True(periods[0].Version == null, "the version is unknown");
        }
    }

    public static class RuleTests
    {
        private static Diagnosis Run(ScanData data)
        {
            return Analyzer.Analyze(data, Symptoms.None, null);
        }

        private static void Has(Diagnosis diagnosis, string id, Severity severity)
        {
            Finding finding = diagnosis.Find(id);
            Check.True(finding != null, "a finding called " + id);
            Check.Equal(severity, finding.Severity, id);
        }

        private static void HasNot(Diagnosis diagnosis, string id)
        {
            Check.True(diagnosis.Find(id) == null, "no finding called " + id);
        }

        public static void AHealthyPcGetsAClearAllGood()
        {
            Diagnosis diagnosis = Run(Sample.Healthy());
            Check.Equal(Severity.Good, diagnosis.Overall, diagnosis.Headline);
            Check.Equal("No driver problems found", diagnosis.Headline, "headline");
            Check.Equal(0, diagnosis.Plan.Count, "fixes offered to a healthy PC");
            Has(diagnosis, "driver-healthy", Severity.Good);
            Has(diagnosis, "no-faults", Severity.Good);
        }

        public static void NoAmdCardSaysSoAndStops()
        {
            ScanData data = Sample.Healthy();
            data.Gpus[0].PnpDeviceId = @"PCI\VEN_10DE&DEV_2684\1";
            data.Gpus[0].Name = "NVIDIA GeForce RTX 4090";
            data.Faults.Add(Sample.Fault(1, "141"));
            Diagnosis diagnosis = Run(data);
            Check.Equal("No AMD graphics card found", diagnosis.Headline, "headline");
            Check.Contains("NVIDIA GeForce RTX 4090", diagnosis.Summary, "names the card");
            Check.Equal(1, diagnosis.Findings.Count, "findings");
            Check.Equal(0, diagnosis.Plan.Count, "fixes");

            data.Gpus.Clear();
            Has(Run(data), "no-gpu", Severity.Problem);
        }

        public static void TheBasicDriverAndDeviceErrorsAreProblems()
        {
            ScanData basic = Sample.Healthy();
            basic.Gpus[0].Provider = "Microsoft";
            basic.Gpus[0].InfName = "display.inf";
            basic.Gpus[0].DriverVersion = "10.0.26100.1";
            Diagnosis diagnosis = Run(basic);
            Has(diagnosis, "basic-driver", Severity.Problem);
            HasNot(diagnosis, "driver-healthy");
            HasNot(diagnosis, "version-mismatch");

            ScanData broken = Sample.Healthy();
            broken.Gpus[0].ErrorCode = 43;
            Has(Run(broken), "device-error", Severity.Problem);
        }

        public static void MismatchedUnsignedAndOldDriversAreReported()
        {
            ScanData data = Sample.Healthy();
            data.Settings.AdrenalinDriverVersion = "32.0.1.1";
            data.Gpus[0].IsSigned = false;
            data.Gpus[0].DriverDate = Sample.Now.AddDays(-800);
            Diagnosis diagnosis = Run(data);
            Has(diagnosis, "version-mismatch", Severity.Warning);
            Has(diagnosis, "unsigned", Severity.Warning);
            Has(diagnosis, "old-driver", Severity.Suggestion);
            HasNot(diagnosis, "driver-healthy");

            ScanData unknown = Sample.Healthy();
            unknown.Gpus[0].IsSigned = null;
            unknown.Gpus[0].DriverDate = null;
            unknown.Settings.AdrenalinDriverVersion = null;
            Has(Run(unknown), "driver-healthy", Severity.Good);
        }

        public static void HangsAreReportedWithTheirTrend()
        {
            ScanData data = Sample.Healthy();
            foreach (double day in new[] { 30.0, 6, 4, 2 }) data.Faults.Add(Sample.Fault(day, "141"));
            Diagnosis diagnosis = Run(data);
            Has(diagnosis, "gpu-hangs", Severity.Problem);
            Check.Equal("Your GPU stopped responding 4 times", diagnosis.Headline, "headline");
            Check.Contains("3 of 4 were in the last 14 days", string.Join("\n", diagnosis.Find("gpu-hangs").Evidence.ToArray()), "trend");
            Check.True(diagnosis.FindFix(FixIds.ClearCache).Recommended, "clearing caches is recommended");
            Check.False(diagnosis.FindFix(FixIds.SchedulingOff).Recommended, "turning scheduling off is ticked");
            Check.True(diagnosis.FindFix(FixIds.SchedulingOn) == null, "the opposite fix is not offered");
        }

        public static void OneOldHangIsOnlyAWarning()
        {
            ScanData data = Sample.Healthy();
            data.Faults.Add(Sample.Fault(40, "141"));
            Diagnosis diagnosis = Run(data);
            Has(diagnosis, "gpu-hangs", Severity.Warning);
            Check.Contains("once", diagnosis.Headline, "headline");
        }

        public static void AShortLogIsMentioned()
        {
            ScanData data = Sample.Healthy();
            data.LogStart = Sample.Now.AddDays(-9);
            Check.Contains("as far back as its log goes", Run(data).Find("no-faults").Detail, "the range of a clean log");
            data.Faults.Add(Sample.Fault(1, "141"));
            Check.Contains("earlier ones may be missing", string.Join("\n", Run(data).Find("gpu-hangs").Evidence.ToArray()), "the range with faults");
        }

        public static void UnreadableLogsAreNotCalledClean()
        {
            ScanData data = Sample.Healthy();
            data.Gaps.Add(new ScanGap { Area = "Graphics faults", Reason = "denied" });
            Diagnosis diagnosis = Run(data);
            HasNot(diagnosis, "no-faults");
            Check.Contains("couldn't run", diagnosis.Summary, "the gap is mentioned");
        }

        public static void BlackScreensRecommendTurningOverlayOff()
        {
            ScanData data = Sample.Healthy();
            data.Faults.Add(Sample.Fault(3, "1b8"));
            Check.True(Run(data).FindFix(FixIds.OverlayOff).Recommended, "recommended");
            data.Settings.OverlayTestMode = 5;
            data.Settings.DisableOverlays = 1;
            Check.True(Run(data).FindFix(FixIds.OverlayOff) == null, "not offered when it is already off");
        }

        public static void FaultsOnSeveralDriversPointAwayFromTheDriver()
        {
            ScanData data = Sample.Healthy();
            data.DriverChanges.Add(Sample.Driver(50, "32.0.1.1"));
            data.DriverChanges.Add(Sample.Driver(20, "32.0.2.1"));
            foreach (double day in new[] { 40.0, 35, 10, 5 }) data.Faults.Add(Sample.Fault(day, "141"));
            Diagnosis diagnosis = Run(data);
            Has(diagnosis, "faults-across-drivers", Severity.Warning);
            HasNot(diagnosis, "faults-after-update");
        }

        public static void DaysTheLogDoesntCoverDontBlameTheDriver()
        {
            ScanData data = Sample.Healthy();
            data.DriverChanges.Add(Sample.Driver(50, "32.0.1.1"));
            data.DriverChanges.Add(Sample.Driver(10, "32.0.2.1"));
            foreach (double day in new[] { 8.0, 6, 3, 1 }) data.Faults.Add(Sample.Fault(day, "141"));
            data.LogStart = Sample.Now.AddDays(-12);
            HasNot(Run(data), "faults-after-update");
        }

        public static void FaultsThatStartWithADriverPointAtIt()
        {
            ScanData data = Sample.Healthy();
            data.DriverChanges.Add(Sample.Driver(50, "32.0.1.1"));
            data.DriverChanges.Add(Sample.Driver(10, "32.0.2.1"));
            foreach (double day in new[] { 8.0, 6, 3, 1 }) data.Faults.Add(Sample.Fault(day, "141"));
            data.StoredDrivers.Add(new StoredDriver { Version = "32.0.2.1" });
            data.StoredDrivers.Add(new StoredDriver { Version = "32.0.1.1" });
            Diagnosis diagnosis = Run(data);
            Has(diagnosis, "faults-after-update", Severity.Warning);
            Check.Contains("Windows still has 32.0.1.1", string.Join("\n", diagnosis.Find("faults-after-update").Evidence.ToArray()), "the way back");
            HasNot(diagnosis, "faults-across-drivers");
        }

        public static void ADowngradeWithoutCleaningIsNoticed()
        {
            ScanData data = Sample.Healthy();
            data.DriverChanges.Add(Sample.Driver(20, "32.0.2.1"));
            data.DriverChanges.Add(Sample.Driver(10, "32.0.1.1"));
            Has(Run(data), "downgrade", Severity.Info);
            data.Faults.Add(Sample.Fault(5, "141"));
            Has(Run(data), "downgrade", Severity.Warning);

            ScanData cleaned = Sample.Healthy();
            cleaned.DriverChanges.Add(Sample.Driver(20, "32.0.2.1"));
            cleaned.DriverChanges.Add(Sample.BasicDriver(10.1));
            cleaned.DriverChanges.Add(Sample.Driver(10, "32.0.1.1"));
            HasNot(Run(cleaned), "downgrade");

            ScanData upgrade = Sample.Healthy();
            upgrade.DriverChanges.Add(Sample.Driver(20, "32.0.1.1"));
            upgrade.DriverChanges.Add(Sample.Driver(10, "32.0.2.1"));
            HasNot(Run(upgrade), "downgrade");
        }

        public static void WindowsUpdateDriversAreNoticed()
        {
            ScanData data = Sample.Healthy();
            data.UpdateDeliveries.Add(new UpdateDelivery { Time = Sample.Now.AddDays(-4), Version = "32.0.9.9", Title = "Advanced Micro Devices, Inc. - Display - 32.0.9.9" });
            Diagnosis delivered = Run(data);
            Has(delivered, "windows-update-driver", Severity.Suggestion);
            Check.False(delivered.FindFix(FixIds.KeepDriver).Recommended, "recommended when it never became active");

            data.DriverChanges.Add(Sample.Driver(4, "32.0.9.9"));
            Check.True(Run(data).FindFix(FixIds.KeepDriver).Recommended, "recommended once it replaced the driver");

            data.Settings.ExcludeUpdateDrivers = 1;
            HasNot(Run(data), "windows-update-driver");
        }

        public static void CrashesAtTheSameSpotAreCalledABug()
        {
            ScanData data = Sample.Healthy();
            data.Crashes.Add(Sample.Crash(9, "javaw.exe", "atio6axx.dll", "32.0.1.1", "c0000005", "00aa"));
            data.Crashes.Add(Sample.Crash(3, "javaw.exe", "atio6axx.dll", "32.0.2.1", "c0000005", "00aa"));
            data.Crashes.Add(Sample.Crash(2, "javaw.exe", "atio6axx.dll", "32.0.2.1", "c0000005", "00aa"));
            Diagnosis diagnosis = Run(data);
            Finding finding = diagnosis.Findings[0];
            Check.Equal(Severity.Problem, finding.Severity, "severity");
            Check.Equal("A Java program (javaw.exe, which Minecraft uses) crashed 3 times in AMD's OpenGL driver", finding.Title, "title");
            Check.Contains("same spot in 2 driver versions", finding.Detail, "detail");
            HasNot(diagnosis, "no-faults");
        }

        public static void DesktopCrashesExplainTheFlash()
        {
            ScanData data = Sample.Healthy();
            data.Crashes.Add(Sample.Crash(2, "dwm.exe", "dwmcore.dll", "10.0.1.1", "c0000005", "1"));
            Diagnosis diagnosis = Run(data);
            Has(diagnosis, "desktop-crash", Severity.Warning);
            Check.True(diagnosis.FindFix(FixIds.OverlayOff).Recommended, "overlay fix");

            data.Crashes[0].ExceptionCode = "c00001ad";
            Diagnosis memory = Run(data);
            Check.Contains("out of memory", memory.Find("desktop-crash").Detail, "the memory case");
            Check.True(memory.FindFix(FixIds.OverlayOff) == null, "overlay fix for a memory problem");
        }

        public static void BlueScreensAreSplitByCause()
        {
            ScanData data = Sample.Healthy();
            data.BlueScreens.Add(new BlueScreen { Time = Sample.Now.AddDays(-1), Code = 0x116 });
            data.BlueScreens.Add(new BlueScreen { Time = Sample.Now.AddDays(-2), Code = 0x1A });
            Diagnosis diagnosis = Run(data);
            Has(diagnosis, "graphics-blue-screens", Severity.Problem);
            Has(diagnosis, "other-blue-screens", Severity.Info);
        }

        public static void OnlyRealTimeoutChangesAreReported()
        {
            ScanData defaults = Sample.Healthy();
            defaults.Settings.TimeoutOverrides["TdrLevel"] = 3;
            defaults.Settings.TimeoutOverrides["TdrDelay"] = 2;
            HasNot(Run(defaults), "timeout-changed");

            ScanData longer = Sample.Healthy();
            longer.Settings.TimeoutOverrides["TdrDelay"] = 60;
            Has(Run(longer), "timeout-changed", Severity.Warning);
            Check.True(Run(longer).FindFix(FixIds.TimeoutReset).Recommended, "recommended");

            ScanData off = Sample.Healthy();
            off.Settings.TimeoutOverrides["TdrLevel"] = 0;
            Has(Run(off), "timeout-changed", Severity.Problem);
        }

        public static void SymptomsChangeTheAdvice()
        {
            ScanData data = Sample.Healthy();
            data.Caches.Add(new CacheFolder { Label = "c", Bytes = 1000 });
            data.Displays.Add(new DisplayInfo { DeviceName = "2", Width = 1920, Height = 1080, Hz = 75, MaxHz = 75 });
            Check.Equal(0, Run(data).Plan.Count, "fixes without symptoms");

            Diagnosis flashes = Analyzer.Analyze(data, Symptoms.Flashes, null);
            Check.True(flashes.FindFix(FixIds.OverlayOff).Recommended, "overlay for flashes");
            Check.Contains("75 Hz and 165 Hz", string.Join("\n", flashes.Find("flash-advice").Evidence.ToArray()), "mixed refresh rates");

            Diagnosis crashes = Analyzer.Analyze(data, Symptoms.Crashes, null);
            Check.True(crashes.FindFix(FixIds.ClearCache).Recommended, "cache for crashes");
            Check.True(crashes.FindFix(FixIds.OverlayOff) == null, "overlay for crashes");
        }

        public static void OptimisationsAreOfferedButNotTicked()
        {
            ScanData data = Sample.Healthy();
            data.Settings.HwSchMode = 1;
            data.Settings.AutoGameMode = 0;
            data.Displays[0].Hz = 60;
            Diagnosis diagnosis = Run(data);
            Check.Equal(Severity.Suggestion, diagnosis.Overall, "overall");
            Check.False(diagnosis.FindFix(FixIds.SchedulingOn).Recommended, "scheduling ticked");
            Check.False(diagnosis.FindFix(FixIds.GameModeOn).Recommended, "game mode ticked");
            Check.Equal("Your main monitor runs at 60 Hz but supports 165 Hz", diagnosis.Findings[1].Title, "monitor advice");
            Check.True(Analyzer.Analyze(data, Symptoms.Stutter, null).FindFix(FixIds.GameModeOn).Recommended, "ticked for stutter");
        }

        public static void OnlyTheReasonsThatCountAreShown()
        {
            ScanData data = Sample.Healthy();
            data.Faults.Add(Sample.Fault(3, "141"));
            PlannedFix optional = Run(data).FindFix(FixIds.OverlayOff);
            Check.False(optional.Recommended, "recommended for a hang alone");
            Check.Equal(1, optional.Reasons.Count, "one weak reason");
            Diagnosis flashes = Analyzer.Analyze(data, Symptoms.Flashes, null);
            Check.Equal("You see screen flashes.", string.Join("|", flashes.FindFix(FixIds.OverlayOff).Reasons.ToArray()), "only the strong reason");
            Check.Equal(flashes.Findings[0], flashes.Lead, "the headline comes from the first finding");
            Check.True(Run(Sample.Healthy()).Lead == null, "no lead on a healthy PC");
        }

        public static void NearlyEqualRefreshRatesAreFine()
        {
            ScanData data = Sample.Healthy();
            data.Displays[0].Hz = 164;
            HasNot(Run(data), @"refresh-rate:\\.\DISPLAY1");
        }

        public static void SystemTroubleIsReported()
        {
            ScanData data = Sample.Healthy();
            data.Settings.RestartPending = true;
            data.Settings.PagefileDisabled = true;
            data.HardwareErrors.Add(Sample.Now.AddDays(-1));
            data.PowerLosses.Add(Sample.Now.AddDays(-1));
            data.MemoryShortages.Add(Sample.Now.AddDays(-1));
            Diagnosis diagnosis = Run(data);
            foreach (string id in new[] { "restart-pending", "no-pagefile", "hardware-errors", "power-loss", "memory-shortage" })
                Check.True(diagnosis.Find(id) != null, id);
            Check.Equal("hardware-errors", diagnosis.Findings[0].Id, "the most serious comes first");
        }

        public static void ResultsAfterAFixAreCompared()
        {
            ScanData data = Sample.Healthy();
            foreach (double day in new[] { 30.0, 25, 20 }) data.Faults.Add(Sample.Fault(day, "141"));
            BackupRecord record = BackupRecord.New(FixScope.Machine, Sample.Now.AddDays(-10).ToUniversalTime());
            Diagnosis better = Analyzer.Analyze(data, Symptoms.None, new[] { record });
            Has(better, "since-last-fix", Severity.Good);

            data.Faults.Add(Sample.Fault(2, "141"));
            Has(Analyzer.Analyze(data, Symptoms.None, new[] { record }), "since-last-fix", Severity.Info);

            record.Undone = true;
            HasNot(Analyzer.Analyze(data, Symptoms.None, new[] { record }), "since-last-fix");
        }

        public static void EveryOfferedFixHasAReasonAndNoneConflict()
        {
            Diagnosis diagnosis = Analyzer.Analyze(Sample.Troubled(),
                Symptoms.Flashes | Symptoms.BlackScreens | Symptoms.Crashes | Symptoms.Stutter, null);
            Check.True(diagnosis.Plan.Count >= 5, "several fixes");
            bool optionalSeen = false;
            foreach (PlannedFix planned in diagnosis.Plan)
            {
                Check.True(planned.Reasons.Count > 0, "a reason for " + planned.Fix.Id);
                Check.False(planned.Recommended && optionalSeen, "a recommended fix after an optional one");
                optionalSeen |= !planned.Recommended;
                foreach (PlannedFix other in diagnosis.Plan)
                    Check.False(FixCatalog.Conflict(planned.Fix, other.Fix), planned.Fix.Id + " against " + other.Fix.Id);
            }
        }
    }

    public static class ReportTests
    {
        public static void TheReportHasNoPersonalDetails()
        {
            ScanData data = Sample.Troubled();
            data.Caches[0].Path = @"C:\Users\" + Environment.UserName + @"\AppData\Local\AMD\DxcCache";
            data.Gaps.Add(new ScanGap { Area = "Monitors", Reason = @"Access to C:\Users\" + Environment.UserName + " is denied" });
            string report = ReportWriter.Write(data, Analyzer.Analyze(data, Symptoms.None, null), "1.0.0");
            Check.Lacks(@"C:\Users", report, "a user folder");
            Check.Lacks("1a2b3c4d", report, "the unique part of the device id");
            Check.Lacks(Environment.MachineName, report, "the computer name");
            Check.Contains(@"PCI\VEN_1002&DEV_747E", report, "the model id");
            Check.Contains("32.0.23017.1001", report, "the driver version");
            Check.Contains("Monitors", report, "what was not checked");
        }

        public static void AReportWithoutAnAmdCardStillWorks()
        {
            ScanData data = new ScanData { Taken = Sample.Now };
            string report = ReportWriter.Write(data, Analyzer.Analyze(data, Symptoms.None, null), "1.0.0");
            Check.Contains("WINDOWS DIDN'T LIST ANY GRAPHICS CARD", report, "headline");
        }
    }
}
