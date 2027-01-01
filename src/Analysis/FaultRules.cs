using System;
using System.Collections.Generic;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Fixes;

namespace AmdDriverDoctor.Analysis
{
    /// <summary>GPU hangs, black screens, crashes, and whether they follow a driver version.</summary>
    public static class FaultRules
    {
        private const int RecentDays = 14;

        public static void Apply(RuleContext context)
        {
            Hangs(context);
            BlackScreens(context);
            InternalFailures(context);
            CompareDrivers(context);
            DriverCrashes(context);
            OtherCrashes(context);
            BlueScreens(context);
            SinceLastFix(context);

            if (context.Incidents.Count == 0 && context.Data.Crashes.Count == 0 && !WasSkipped(context.Data, "Graphics faults"))
            {
                context.Add("no-faults", Severity.Good, "No graphics faults recorded",
                    "Windows logged no GPU hangs, black screens or graphics crashes " + Range(context.Data) + ".");
            }
        }

        private static void Hangs(RuleContext context)
        {
            List<Incident> hangs = OfKind(context, FaultKind.Hang);
            if (hangs.Count == 0) return;

            int recent = Timeline.CountBetween(hangs, context.Data.Taken.AddDays(-RecentDays), context.Data.Taken.AddMinutes(1));
            bool serious = hangs.Count >= 3 || recent >= 2;
            Finding finding = context.Add("gpu-hangs", serious ? Severity.Problem : Severity.Warning,
                "Your GPU stopped responding " + Text.Times(hangs.Count),
                "Windows had to reset it each time. In a game this looks like a freeze, a black flash or a crash to the desktop.");
            finding.Note("Most recent: " + Latest(hangs, 3));
            AddTrend(finding, context.Data, hangs.Count, recent);

            context.Offer(FixIds.ClearCache, true, "Damaged shader caches are an easy cause of GPU hangs to rule out.");
            if (context.Data.Settings.SchedulingIsOn)
                context.Offer(FixIds.SchedulingOff, false, "GPU scheduling is on. Turning it off shows whether it causes the hangs.");
            if (!context.Data.Settings.OverlayIsOff)
                context.Offer(FixIds.OverlayOff, false, "Some people with AMD cards report fewer resets with it off.");
            context.Offer(FixIds.RepairWindows, false, "Damaged Windows graphics files can also cause hangs.");

            if (context.Data.TuningTools.Count > 0)
            {
                context.Add("tuning-tools", Severity.Warning, Text.List(context.Data.TuningTools) + " is running",
                    "These tools can change clocks and voltage, which is a common cause of GPU hangs. " +
                    "Set the card back to stock and close them for a few days to compare.");
            }
        }

        private static void BlackScreens(RuleContext context)
        {
            List<Incident> screens = OfKind(context, FaultKind.BlackScreen);
            if (screens.Count == 0) return;
            context.Add("black-screens", screens.Count >= 3 ? Severity.Problem : Severity.Warning,
                "The screen went black " + Text.Times(screens.Count),
                "Windows noticed that the graphics driver had stopped showing a picture.")
                .Note("Most recent: " + Latest(screens, 3));
            if (!context.Data.Settings.OverlayIsOff)
                context.Offer(FixIds.OverlayOff, true, "Windows recorded black screens, and overlay problems can cause them.");
        }

        private static void InternalFailures(RuleContext context)
        {
            List<Incident> failures = OfKind(context, FaultKind.Internal);
            if (failures.Count == 0) return;
            context.Add("internal-failures", failures.Count >= 5 ? Severity.Warning : Severity.Info,
                "Windows logged " + Text.Count(failures.Count, "internal graphics failure"),
                "These come from Windows' graphics system or the driver. You may not have noticed them, but they often appear alongside hangs.")
                .Note("Most recent: " + Latest(failures, 3));
        }

        /// <summary>Do the faults follow one driver, or do they happen whatever the driver?</summary>
        private static void CompareDrivers(RuleContext context)
        {
            List<VersionTotal> totals = Timeline.ByVersion(context.Periods);
            List<VersionTotal> affected = new List<VersionTotal>();
            int repeated = 0;
            foreach (VersionTotal total in totals)
            {
                if (total.Incidents == 0) continue;
                affected.Add(total);
                if (total.Incidents >= 2) repeated++;
            }

            if (repeated >= 2 || affected.Count >= 3)
            {
                Finding finding = context.Add("faults-across-drivers", Severity.Warning, "Changing drivers hasn't stopped the faults",
                    "They happened on " + affected.Count + " driver versions, so the version alone probably isn't the cause. " +
                    "Check what stayed the same: GPU overclock or undervolt, memory speed profile (EXPO or XMP), power cables to the card, " +
                    "temperature, and whether it's always the same game.");
                foreach (VersionTotal total in affected)
                    finding.Note(total.Version + ": " + Text.Count(total.Incidents, "incident") + " in " + DaysText(total.Days));
                return;
            }

            if (totals.Count < 2) return;
            VersionTotal current = Current(context, totals);
            if (current == null || current.Incidents < 3) return;
            double otherDays = 0;
            int otherIncidents = 0;
            foreach (DriverPeriod period in context.Periods)
            {
                if (period.Version == current.Version) continue;
                otherDays += period.Days;
                otherIncidents += period.Incidents;
            }
            if (otherDays < 7) return;
            double before = otherIncidents / otherDays * 7.0;
            if (current.PerWeek < before * 3.0) return;

            Finding increase = context.Add("faults-after-update", Severity.Warning, "Faults increased with your current driver",
                "They became much more frequent on " + current.Version + ". Try a clean install of it first. " +
                "If that doesn't help, go back to the version that worked.")
                .Note("Now: " + Text.Count(current.Incidents, "incident") + " in " + DaysText(current.Days))
                .Note("Earlier drivers: " + Text.Count(otherIncidents, "incident") + " in " + DaysText(otherDays))
                .Link(GuideLink.AmdCleanup)
                .Link(GuideLink.AmdDrivers);
            foreach (StoredDriver stored in context.Data.StoredDrivers)
            {
                if (!(VersionText.Compare(stored.Version, current.Version) < 0)) continue;
                increase.Note("Windows still has " + stored.Version + ". Roll Back Driver, on the card's Driver tab in Device Manager, may bring it back.")
                    .Link(GuideLink.DeviceManager);
                break;
            }
        }

        private static void DriverCrashes(RuleContext context)
        {
            Dictionary<string, List<AppCrash>> groups = new Dictionary<string, List<AppCrash>>(StringComparer.OrdinalIgnoreCase);
            foreach (AppCrash crash in context.Data.Crashes)
            {
                if (CrashKnowledge.AreaOf(crash) != CrashArea.AmdDriver) continue;
                string key = crash.App + "|" + crash.Module;
                List<AppCrash> group;
                if (!groups.TryGetValue(key, out group))
                {
                    group = new List<AppCrash>();
                    groups.Add(key, group);
                }
                group.Add(crash);
            }

            List<List<AppCrash>> ordered = new List<List<AppCrash>>(groups.Values);
            ordered.Sort(delegate(List<AppCrash> a, List<AppCrash> b) { return b.Count.CompareTo(a.Count); });
            foreach (List<AppCrash> group in ordered) OneDriverCrash(context, group);
        }

        private static void OneDriverCrash(RuleContext context, List<AppCrash> group)
        {
            AppCrash last = group[group.Count - 1];
            string api = CrashKnowledge.ApiOf(last.Module);
            HashSet<string> offsets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AppCrash crash in group)
            {
                offsets.Add(crash.Offset ?? "");
                versions.Add(crash.ModuleVersion ?? "");
            }
            bool sameSpot = group.Count >= 3 && offsets.Count == 1 && last.Offset.Length > 0;
            bool acrossVersions = sameSpot && versions.Count >= 2;

            string detail;
            if (acrossVersions)
                detail = "It failed at exactly the same spot in " + versions.Count + " driver versions. That points to a bug in the driver or " +
                         "the program, not a damaged install. Update the game and its mods first, then report it to AMD.";
            else if (sameSpot)
                detail = "It failed at exactly the same spot each time, which points to a bug rather than random damage. " +
                         "Update the game and its mods, then try another driver version.";
            else
                detail = "Clearing the shader caches and doing a clean driver install are the best first steps.";

            bool recent = (context.Data.Taken - last.Time).TotalDays <= RecentDays;
            Finding finding = context.Add("driver-crash:" + last.App + ":" + last.Module,
                group.Count >= 3 && recent ? Severity.Problem : Severity.Warning,
                CrashKnowledge.FriendlyAppName(last.App) + " crashed " + Text.Times(group.Count) + " in AMD's " +
                (api == null ? "graphics" : api) + " driver", detail);
            finding.Note("Last crash: " + Text.DayAndTime(last.Time));
            finding.Note("In " + last.Module + " " + last.ModuleVersion);
            if (acrossVersions) finding.Link(GuideLink.AmdDrivers);
            context.Offer(FixIds.ClearCache, true, "Games crashed inside the AMD driver.");
        }

        private static void OtherCrashes(RuleContext context)
        {
            int lost = 0;
            int layer = 0;
            List<AppCrash> desktop = new List<AppCrash>();
            SortedDictionary<string, bool> lostApps = new SortedDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            SortedDictionary<string, bool> layerApps = new SortedDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (AppCrash crash in context.Data.Crashes)
            {
                switch (CrashKnowledge.AreaOf(crash))
                {
                    case CrashArea.GpuLost: lost++; lostApps[crash.App] = true; break;
                    case CrashArea.GraphicsLayer: layer++; layerApps[crash.App] = true; break;
                    case CrashArea.DesktopManager: desktop.Add(crash); break;
                }
            }

            if (lost > 0)
            {
                context.Add("gpu-lost", lost >= 3 ? Severity.Problem : Severity.Warning,
                    Text.Count(lost, "app crash", "app crashes") + " because the GPU dropped out",
                    "The program lost its connection to the GPU, which is what happens when the GPU hangs or resets.")
                    .Note("Affected: " + Text.List(new List<string>(lostApps.Keys)));
            }
            if (layer >= 2)
            {
                context.Add("layer-crashes", Severity.Info, Text.Count(layer, "crash", "crashes") + " in DirectX, Vulkan or OpenGL files",
                    "These are Windows or shared graphics files, not AMD's. The game is often the cause.")
                    .Note("Affected: " + Text.List(new List<string>(layerApps.Keys)));
                context.Offer(FixIds.RepairWindows, false, "Apps crashed inside Windows graphics files.");
            }
            if (desktop.Count > 0)
            {
                AppCrash last = desktop[desktop.Count - 1];
                bool outOfMemory = last.ExceptionCode.EndsWith("c00001ad", StringComparison.OrdinalIgnoreCase);
                context.Add("desktop-crash", Severity.Warning, "Windows' screen drawing crashed " + Text.Times(desktop.Count),
                    "When this happens the whole screen flashes black for a moment and the desktop comes back." +
                    (outOfMemory ? " The last time, it had run out of memory." : ""))
                    .Note("Last time: " + Text.DayAndTime(last.Time));
                if (!outOfMemory && !context.Data.Settings.OverlayIsOff)
                    context.Offer(FixIds.OverlayOff, true, "The part of Windows that draws the desktop crashed.");
            }
        }

        private static void BlueScreens(RuleContext context)
        {
            List<BlueScreen> graphics = new List<BlueScreen>();
            List<BlueScreen> others = new List<BlueScreen>();
            foreach (BlueScreen screen in context.Data.BlueScreens)
                (BlueScreenCodes.IsGraphics(screen.Code) ? graphics : others).Add(screen);

            if (graphics.Count > 0)
            {
                Finding finding = context.Add("graphics-blue-screens", Severity.Problem,
                    Text.Count(graphics.Count, "blue screen") + " caused by graphics",
                    "The graphics driver failed so badly that Windows had to stop. Do a clean driver install first.");
                AddBlueScreens(finding, graphics);
                finding.Link(GuideLink.AmdCleanup).Link(GuideLink.AmdDrivers);
            }
            if (others.Count > 0)
            {
                Finding finding = context.Add("other-blue-screens", Severity.Info,
                    Text.Count(others.Count, "blue screen") + " not linked to graphics",
                    "The stop code doesn't point to the graphics driver. Memory, storage or another driver is more likely.");
                AddBlueScreens(finding, others);
            }
        }

        private static void AddBlueScreens(Finding finding, List<BlueScreen> screens)
        {
            for (int i = screens.Count - 1; i >= 0 && i >= screens.Count - 3; i--)
                finding.Note(Text.DayAndTime(screens[i].Time) + ": " + BlueScreenCodes.NameOf(screens[i].Code));
        }

        private static void SinceLastFix(RuleContext context)
        {
            if (context.History == null) return;
            BackupRecord last = null;
            foreach (BackupRecord record in context.History)
            {
                if (record.Undone) continue;
                if (last == null || record.CreatedLocal() > last.CreatedLocal()) last = record;
            }
            if (last == null) return;
            DateTime applied = last.CreatedLocal();
            if (applied < context.Data.WindowStart) return;
            double days = (context.Data.Taken - applied).TotalDays;
            if (days < 1) return;

            int after = Timeline.CountBetween(context.Incidents, applied, context.Data.Taken.AddMinutes(1));
            int before = context.Incidents.Count - after;
            double daysBefore = Math.Max(1, (applied - Timeline.ReliableStart(context.Data)).TotalDays);
            Finding finding = context.Add("since-last-fix", after == 0 ? Severity.Good : Severity.Info,
                after == 0
                    ? "No graphics faults since your last fixes"
                    : Text.Count(after, "graphics fault") + " since your last fixes",
                "You changed settings with this app on " + Text.Day(applied) + ".");
            finding.Note("Since then: " + Text.Count(after, "incident") + " in " + DaysText(days));
            finding.Note("Before that: " + Text.Count(before, "incident") + " in " + DaysText(daysBefore));
            if (days < 7) finding.Note("Give it a week or more before drawing conclusions.");
        }

        private static void AddTrend(Finding finding, ScanData data, int total, int recent)
        {
            int earlier = total - recent;
            double earlierDays = data.WindowDays - RecentDays;
            double earlierRate = earlier / earlierDays;
            double recentRate = recent / (double)RecentDays;
            if (recent >= 3 && recentRate >= earlierRate * 2)
                finding.Note("Getting more frequent: " + recent + " of " + total + " were in the last " + RecentDays + " days.");
            else if (recent == 0)
                finding.Note("None in the last " + RecentDays + " days.");
            if (data.LogStart.HasValue && data.LogStart.Value > data.WindowStart.AddDays(1))
                finding.Note("Windows' log only goes back to " + Text.Day(data.LogStart.Value) + ", so earlier ones may be missing.");
        }

        private static VersionTotal Current(RuleContext context, List<VersionTotal> totals)
        {
            if (context.Periods.Count == 0) return null;
            string version = context.Periods[context.Periods.Count - 1].Version;
            foreach (VersionTotal total in totals)
            {
                if (total.Version == version) return total;
            }
            return null;
        }

        private static List<Incident> OfKind(RuleContext context, FaultKind kind)
        {
            return context.Incidents.FindAll(delegate(Incident incident) { return incident.Kind == kind; });
        }

        private static string Latest(List<Incident> incidents, int count)
        {
            List<string> times = new List<string>();
            for (int i = incidents.Count - 1; i >= 0 && times.Count < count; i--) times.Add(Text.DayAndTime(incidents[i].Start));
            return string.Join("; ", times.ToArray());
        }

        private static string DaysText(double days)
        {
            return Text.Count(Math.Max(1, (int)Math.Round(days)), "day");
        }

        internal static string Range(ScanData data)
        {
            return data.LogStart.HasValue && data.LogStart.Value > data.WindowStart.AddDays(1)
                ? "since " + Text.Day(data.LogStart.Value) + ", which is as far back as its log goes"
                : "in the last " + data.WindowDays + " days";
        }

        private static bool WasSkipped(ScanData data, string area)
        {
            foreach (ScanGap gap in data.Gaps)
            {
                if (gap.Area == area) return true;
            }
            return false;
        }
    }
}
