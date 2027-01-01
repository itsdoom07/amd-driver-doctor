using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using AmdDriverDoctor.Analysis;
using AmdDriverDoctor.Core;

namespace AmdDriverDoctor.Scanning
{
    /// <summary>Reads faults, crashes and driver changes from the Windows event logs.</summary>
    public static class EventProbe
    {
        private const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";
        private const string PnpLog = "Microsoft-Windows-Kernel-PnP/Configuration";

        // WATCHDOG-20260102-0304.dmp, WATCHDOG1234-20260102-0304.dmp, AMD_REPORT_UM-20260102-0304.dmp
        private static readonly Regex DumpStamp =
            new Regex(@"-(\d{8})-(\d{4})(?:-\d+)?\.dmp", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex DottedVersion =
            new Regex(@"\d+\.\d+\.\d+\.\d+", RegexOptions.CultureInvariant);

        private static readonly Regex StopCode =
            new Regex(@"0x([0-9a-f]{1,8})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// Reads kernel live dump reports. Windows logs one report many times and can log it again
        /// months later, so each report is counted once and dated by its dump file.
        /// </summary>
        public static void ReadFaults(IEventSource events, ScanData data)
        {
            EventQuery query = new EventQuery();
            query.Log = "Application";
            query.Provider = "Windows Error Reporting";
            query.Ids = new[] { 1001 };
            query.DataEquals = "LiveKernelEvent";

            Dictionary<string, GpuFault> unique = new Dictionary<string, GpuFault>(StringComparer.OrdinalIgnoreCase);
            foreach (EventRow row in events.Read(query))
            {
                string code = row.At(5).Trim().ToLowerInvariant();
                if (code.Length == 0) continue;
                string files = row.At(15);
                string dump = FirstDumpName(files);

                FaultKind kind = FaultCodes.KindOf(code, dump);
                if (kind == FaultKind.Unknown) continue;

                DateTime? stamp = StampOf(files);
                // A dump can't be newer than the log entry about it. Allow a little clock drift.
                bool exact = stamp.HasValue && stamp.Value <= row.Time.AddHours(2);

                string id = row.At(19).Trim();
                if (id.Length == 0) id = code + "|" + (dump ?? row.Time.ToString("s", CultureInfo.InvariantCulture));

                GpuFault fault = new GpuFault();
                fault.Code = code;
                fault.Kind = kind;
                fault.ReportId = id;
                fault.Time = exact ? stamp.Value : row.Time;
                fault.TimeIsExact = exact;

                GpuFault known;
                if (!unique.TryGetValue(id, out known) || fault.Time < known.Time) unique[id] = fault;
            }

            foreach (GpuFault fault in unique.Values)
            {
                if (fault.Time >= data.WindowStart) data.Faults.Add(fault);
                else data.OlderFaults++;
            }
            data.Faults.Sort(delegate(GpuFault a, GpuFault b) { return a.Time.CompareTo(b.Time); });
        }

        public static void ReadCrashes(IEventSource events, ScanData data)
        {
            EventQuery query = new EventQuery();
            query.Log = "Application";
            query.Provider = "Application Error";
            query.Ids = new[] { 1000 };
            query.Days = data.WindowDays;

            foreach (EventRow row in events.Read(query))
            {
                AppCrash crash = new AppCrash();
                crash.Time = row.Time;
                crash.App = row.At(0).Trim();
                crash.Module = row.At(3).Trim();
                crash.ModuleVersion = row.At(4).Trim();
                crash.ExceptionCode = row.At(6).Trim();
                crash.Offset = row.At(7).Trim();
                if (crash.App.Length == 0) continue;
                if (CrashKnowledge.AreaOf(crash) == CrashArea.NotGraphics) continue;
                data.Crashes.Add(crash);
            }
            data.Crashes.Sort(delegate(AppCrash a, AppCrash b) { return a.Time.CompareTo(b.Time); });
        }

        /// <summary>Reads which display driver was active when, merging repeats of the same version.</summary>
        public static void ReadDriverChanges(IEventSource events, ScanData data)
        {
            EventQuery query = new EventQuery();
            query.Log = PnpLog;
            query.Ids = new[] { 400 };
            query.WithNames = true;

            List<DriverChange> all = new List<DriverChange>();
            foreach (EventRow row in events.Read(query))
            {
                string device = row.Get("DeviceInstanceId");
                if (device.IndexOf("VEN_1002", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (!string.Equals(row.Get("ClassGuid"), DisplayClass, StringComparison.OrdinalIgnoreCase)) continue;
                string status = row.Get("Status");
                if (status.Length > 0 && status != "0x0" && status != "0") continue;

                DriverChange change = new DriverChange();
                change.Time = row.Time;
                change.Version = row.Get("DriverVersion").Trim();
                change.Provider = row.Get("DriverProvider").Trim();
                change.InfName = row.Get("DriverName").Trim();
                change.IsBasicDriver = string.Equals(change.InfName, "display.inf", StringComparison.OrdinalIgnoreCase);
                if (change.Version.Length > 0) all.Add(change);
            }

            all.Sort(delegate(DriverChange a, DriverChange b) { return a.Time.CompareTo(b.Time); });
            string last = null;
            foreach (DriverChange change in all)
            {
                if (change.Version == last) continue;
                last = change.Version;
                data.DriverChanges.Add(change);
            }
        }

        public static void ReadUpdateDeliveries(IEventSource events, ScanData data)
        {
            EventQuery query = new EventQuery();
            query.Log = "System";
            query.Provider = "Microsoft-Windows-WindowsUpdateClient";
            query.Ids = new[] { 19 };
            query.Days = data.WindowDays;
            query.WithNames = true;

            foreach (EventRow row in events.Read(query))
            {
                string title = row.Get("updateTitle");
                if (!IsAmdDisplayUpdate(title)) continue;
                Match version = DottedVersion.Match(title);
                UpdateDelivery delivery = new UpdateDelivery();
                delivery.Time = row.Time;
                delivery.Title = title.Trim();
                delivery.Version = version.Success ? version.Value : "";
                data.UpdateDeliveries.Add(delivery);
            }
            data.UpdateDeliveries.Sort(delegate(UpdateDelivery a, UpdateDelivery b) { return a.Time.CompareTo(b.Time); });
        }

        public static void ReadSystemTrouble(IEventSource events, ScanData data)
        {
            EventQuery blueScreens = new EventQuery();
            blueScreens.Log = "System";
            blueScreens.Provider = "Microsoft-Windows-WER-SystemErrorReporting";
            blueScreens.Ids = new[] { 1001 };
            blueScreens.Days = data.WindowDays;
            foreach (EventRow row in events.Read(blueScreens))
            {
                Match code = StopCode.Match(row.At(0));
                if (!code.Success) continue;
                BlueScreen screen = new BlueScreen();
                screen.Time = row.Time;
                screen.Code = uint.Parse(code.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                data.BlueScreens.Add(screen);
            }

            // Errors only. The same provider also logs harmless start-up notes.
            AddTimes(events, data, "Microsoft-Windows-WHEA-Logger", new[] { 1, 17, 18, 19, 20, 46, 47 }, data.HardwareErrors);
            AddTimes(events, data, "Microsoft-Windows-Kernel-Power", new[] { 41 }, data.PowerLosses);
            AddTimes(events, data, "Microsoft-Windows-Resource-Exhaustion-Detector", new[] { 2004 }, data.MemoryShortages);
        }

        public static void ReadCoverage(IEventSource events, ScanData data)
        {
            data.LogStart = events.OldestEntry("Application");
        }

        internal static bool IsAmdDisplayUpdate(string title)
        {
            if (string.IsNullOrEmpty(title)) return false;
            bool amd = title.IndexOf("Advanced Micro Devices", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       title.StartsWith("AMD", StringComparison.OrdinalIgnoreCase) ||
                       title.StartsWith("ATI ", StringComparison.OrdinalIgnoreCase);
            bool display = title.IndexOf("Display", StringComparison.OrdinalIgnoreCase) >= 0 ||
                           title.IndexOf("Radeon", StringComparison.OrdinalIgnoreCase) >= 0;
            return amd && display;
        }

        internal static DateTime? StampOf(string files)
        {
            if (string.IsNullOrEmpty(files)) return null;
            Match match = DumpStamp.Match(files);
            if (!match.Success) return null;
            DateTime time;
            return DateTime.TryParseExact(
                match.Groups[1].Value + match.Groups[2].Value, "yyyyMMddHHmm",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out time)
                ? time
                : (DateTime?)null;
        }

        internal static string FirstDumpName(string files)
        {
            if (string.IsNullOrEmpty(files)) return null;
            foreach (string line in files.Split('\r', '\n'))
            {
                string trimmed = line.Trim();
                if (!trimmed.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase)) continue;
                int slash = trimmed.LastIndexOf('\\');
                return slash < 0 ? trimmed : trimmed.Substring(slash + 1);
            }
            return null;
        }

        private static void AddTimes(IEventSource events, ScanData data, string provider, int[] ids, List<DateTime> target)
        {
            EventQuery query = new EventQuery();
            query.Log = "System";
            query.Provider = provider;
            query.Ids = ids;
            query.Days = data.WindowDays;
            foreach (EventRow row in events.Read(query)) target.Add(row.Time);
            target.Sort();
        }
    }
}
