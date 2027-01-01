using System;
using System.Collections.Generic;
using System.Text;
using AmdDriverDoctor.Analysis;
using AmdDriverDoctor.Core;

namespace AmdDriverDoctor.Reporting
{
    /// <summary>
    /// A plain-text report to keep or post in a support thread. It leaves out the user name,
    /// computer name, folder paths and device serial parts.
    /// </summary>
    public static class ReportWriter
    {
        public static string Write(ScanData data, Diagnosis diagnosis, string appVersion)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("AMD Driver Doctor " + appVersion);
            text.AppendLine("Scanned " + Text.FullDay(data.Taken));
            text.AppendLine();
            text.AppendLine(diagnosis.Headline.ToUpperInvariant());
            text.AppendLine(diagnosis.Summary);

            Section(text, "System");
            GpuInfo gpu = data.PrimaryAmd;
            if (gpu != null)
            {
                Line(text, "Graphics card", gpu.Name + (gpu.VramBytes > 0 ? " (" + Text.Size(gpu.VramBytes) + ")" : ""));
                Line(text, "Driver", gpu.DriverVersion + (gpu.DriverDate.HasValue ? ", " + Text.FullDay(gpu.DriverDate.Value) : ""));
                Line(text, "AMD Software", gpu.AdrenalinVersion);
                Line(text, "Hardware id", HardwareId(gpu.PnpDeviceId));
            }
            Line(text, "Windows", (data.Settings.WindowsName + " " + data.Settings.WindowsEdition + " build " + data.Settings.WindowsBuild).Trim());
            foreach (DisplayInfo display in data.Displays)
                Line(text, display.IsPrimary ? "Main monitor" : "Monitor",
                    display.Width + " x " + display.Height + " at " + display.Hz + " Hz (up to " + display.MaxHz + " Hz)");
            Line(text, "GPU scheduling", data.Settings.SchedulingIsOn ? "on" : "off");
            Line(text, "Multiplane overlay", data.Settings.OverlayIsOff ? "turned off" : "Windows default");
            Line(text, "Shader caches", Text.Size(data.CacheBytes));

            Section(text, "Findings");
            foreach (Finding finding in diagnosis.Findings)
            {
                text.AppendLine("[" + LevelName(finding.Severity) + "] " + finding.Title);
                text.AppendLine("  " + finding.Detail);
                foreach (string line in finding.Evidence) text.AppendLine("  - " + line);
                text.AppendLine();
            }

            if (diagnosis.Plan.Count > 0)
            {
                Section(text, "Fixes offered");
                foreach (PlannedFix planned in diagnosis.Plan)
                    text.AppendLine((planned.Recommended ? "[recommended] " : "[optional]    ") + planned.Fix.Title);
            }

            if (diagnosis.Incidents.Count > 0)
            {
                Section(text, "Graphics faults");
                foreach (Incident incident in diagnosis.Incidents)
                {
                    List<string> codes = new List<string>();
                    foreach (GpuFault fault in incident.Faults)
                    {
                        if (!codes.Contains(fault.Code)) codes.Add(fault.Code);
                    }
                    text.AppendLine(Text.DayAndTime(incident.Start) + "  " + FaultCodes.Describe(incident.Kind) +
                                    " (" + string.Join(", ", codes.ToArray()) + ")");
                }
                if (data.OlderFaults > 0)
                    text.AppendLine(Text.Count(data.OlderFaults, "older report") + " from before " + Text.Day(data.WindowStart) + " not counted.");
            }

            if (data.DriverChanges.Count > 0)
            {
                Section(text, "Driver history");
                foreach (DriverChange change in data.DriverChanges)
                    text.AppendLine(Text.DayAndTime(change.Time) + "  " + change.Version + (change.IsBasicDriver ? " (Windows basic driver)" : ""));
            }

            if (data.StoredDrivers.Count > 0)
            {
                Section(text, "AMD drivers Windows still has");
                foreach (StoredDriver stored in data.StoredDrivers)
                    text.AppendLine(stored.Version + (stored.Date.HasValue ? ", " + Text.FullDay(stored.Date.Value) : ""));
            }

            if (data.Gaps.Count > 0)
            {
                Section(text, "Not checked");
                // Windows error text can contain a folder path, so only the area is written.
                foreach (ScanGap gap in data.Gaps) text.AppendLine(gap.Area);
            }
            return text.ToString().TrimEnd() + Environment.NewLine;
        }

        public static string LevelName(Severity severity)
        {
            switch (severity)
            {
                case Severity.Problem: return "Problem";
                case Severity.Warning: return "Warning";
                case Severity.Suggestion: return "Could be better";
                case Severity.Info: return "Note";
                default: return "Good";
            }
        }

        /// <summary>Keeps vendor, device and revision, and drops the part unique to this PC.</summary>
        internal static string HardwareId(string pnpDeviceId)
        {
            if (string.IsNullOrEmpty(pnpDeviceId)) return "";
            int last = pnpDeviceId.LastIndexOf('\\');
            return last > 0 && pnpDeviceId.IndexOf('\\') != last ? pnpDeviceId.Substring(0, last) : pnpDeviceId;
        }

        private static void Section(StringBuilder text, string title)
        {
            text.AppendLine();
            text.AppendLine(title);
            text.AppendLine(new string('-', title.Length));
        }

        private static void Line(StringBuilder text, string label, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            text.AppendLine((label + ":").PadRight(21) + value);
        }
    }
}
