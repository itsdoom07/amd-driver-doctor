using System;
using System.Collections.Generic;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Fixes;

namespace AmdDriverDoctor.Analysis
{
    /// <summary>Windows settings, caches and monitors.</summary>
    public static class SettingRules
    {
        private const long LargeCache = 1024L * 1024L * 1024L;
        private const int WorthwhileHz = 10;

        // Microsoft's documented defaults. A value set to its default changes nothing.
        private static readonly Dictionary<string, long> TimeoutDefaults =
            new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
        {
            { "TdrLevel", 3 }, { "TdrDelay", 2 }, { "TdrDdiDelay", 5 },
            { "TdrLimitTime", 60 }, { "TdrLimitCount", 5 }, { "TdrDebugMode", 2 }
        };

        public static void Apply(RuleContext context)
        {
            Timeouts(context);
            Overlay(context);
            Cache(context);
            Scheduling(context);
            GameMode(context);
            Monitors(context);
        }

        private static void Timeouts(RuleContext context)
        {
            List<string> changed = new List<string>();
            bool recoveryOff = false;
            foreach (KeyValuePair<string, long> setting in context.Data.Settings.TimeoutOverrides)
            {
                long normal;
                if (TimeoutDefaults.TryGetValue(setting.Key, out normal) && normal == setting.Value) continue;
                changed.Add(setting.Key + " = " + (setting.Value < 0 ? "not a number" : setting.Value.ToString()));
                if (string.Equals(setting.Key, "TdrLevel", StringComparison.OrdinalIgnoreCase) && setting.Value == 0) recoveryOff = true;
            }
            if (changed.Count == 0) return;

            Finding finding = context.Add("timeout-changed", recoveryOff ? Severity.Problem : Severity.Warning,
                recoveryOff ? "GPU recovery is turned off" : "GPU timeout settings were changed",
                recoveryOff
                    ? "When the GPU hangs, Windows can't reset it, so the whole PC freezes."
                    : "A tweak tool or guide changed how long Windows waits for a stuck GPU. That hides hangs instead of fixing them and makes freezes last longer.");
            foreach (string line in changed) finding.Note(line);
            context.Offer(FixIds.TimeoutReset, true, "Something changed Windows' GPU recovery settings.");
        }

        private static void Overlay(RuleContext context)
        {
            bool flashes = context.Sees(Symptoms.Flashes);
            bool black = context.Sees(Symptoms.BlackScreens);
            bool off = context.Data.Settings.OverlayIsOff;

            if (!off)
            {
                if (flashes) context.Offer(FixIds.OverlayOff, true, "You see screen flashes.");
                if (black) context.Offer(FixIds.OverlayOff, true, "You get black screens.");
            }
            if (!flashes && !black) return;

            List<int> rates = new List<int>();
            foreach (DisplayInfo display in context.Data.Displays)
            {
                if (!rates.Contains(display.Hz)) rates.Add(display.Hz);
            }
            Finding finding = context.Add("flash-advice", Severity.Info,
                flashes ? "What to try for screen flashes" : "What to try for black screens",
                (off ? "Multiplane overlay is already off, so look at the connection next. " : "Start with turning off multiplane overlay. ") +
                "If it continues, swap the display cable or port, and turn off FreeSync in AMD Software to compare.");
            if (rates.Count > 1)
            {
                rates.Sort();
                List<string> names = new List<string>();
                foreach (int rate in rates) names.Add(rate + " Hz");
                finding.Note("Your monitors run at different rates (" + Text.List(names) + "), which makes flicker more likely.");
            }
            finding.Link(GuideLink.DisplaySettings);
        }

        private static void Cache(RuleContext context)
        {
            long bytes = context.Data.CacheBytes;
            if (bytes <= 0) return;
            if (context.Sees(Symptoms.Crashes)) context.Offer(FixIds.ClearCache, true, "You get game crashes.");
            if (context.Sees(Symptoms.Stutter)) context.Offer(FixIds.ClearCache, true, "You see stutter.");
            if (bytes < LargeCache) return;

            List<CacheFolder> largest = new List<CacheFolder>(context.Data.Caches);
            largest.Sort(delegate(CacheFolder a, CacheFolder b) { return b.Bytes.CompareTo(a.Bytes); });
            context.Add("large-cache", Severity.Suggestion, "Shader caches use " + Text.Size(bytes),
                "Much of this is usually from old drivers and games you no longer play. It's safe to clear and rebuilds as you play.")
                .Note(largest[0].Label + ": " + Text.Size(largest[0].Bytes));
            context.Offer(FixIds.ClearCache, true, "The caches take up " + Text.Size(bytes) + ".");
        }

        private static void Scheduling(RuleContext context)
        {
            if (context.Data.Settings.SchedulingIsOn) return;
            bool hangs = context.CountKind(FaultKind.Hang) > 0;
            context.Offer(FixIds.SchedulingOn, false, hangs
                ? "It's off now. Best left that way until the GPU hangs stop."
                : "It's off now.");
        }

        private static void GameMode(RuleContext context)
        {
            if (!context.Data.Settings.GameModeIsOff) return;
            context.Add("game-mode-off", Severity.Suggestion, "Game Mode is off",
                "Windows normally has it on. It gives games priority and holds back updates while you play.");
            context.Offer(FixIds.GameModeOn, context.Sees(Symptoms.Stutter), "Game Mode is off on this PC.");
        }

        private static void Monitors(RuleContext context)
        {
            foreach (DisplayInfo display in context.Data.Displays)
            {
                if (display.Hz <= 1 || display.MaxHz - display.Hz < WorthwhileHz) continue;
                string which = display.IsPrimary ? "Your main monitor" : "A second monitor";
                context.Add("refresh-rate:" + display.DeviceName, Severity.Suggestion,
                    which + " runs at " + display.Hz + " Hz but supports " + display.MaxHz + " Hz",
                    "Choose the higher refresh rate in display settings for smoother motion. Leave it if you picked the lower one on purpose.")
                    .Note(display.Width + " x " + display.Height)
                    .Link(GuideLink.DisplaySettings);
            }
        }
    }

    /// <summary>Problems outside the graphics driver that look like driver problems.</summary>
    public static class SystemRules
    {
        public static void Apply(RuleContext context)
        {
            ScanData data = context.Data;

            if (data.Settings.RestartPending)
            {
                context.Add("restart-pending", Severity.Warning, "Windows is waiting for a restart",
                    "An update isn't finished yet. Restart the PC first, then scan again.");
            }
            if (data.HardwareErrors.Count > 0)
            {
                context.Add("hardware-errors", Severity.Problem, "Windows logged " + Text.Count(data.HardwareErrors.Count, "hardware error"),
                    "These come from the processor, memory or a PCIe device, not from software. Undo any overclock, turn off EXPO or XMP to compare, " +
                    "and reseat the graphics card.")
                    .Note("Most recent: " + Text.DayAndTime(data.HardwareErrors[data.HardwareErrors.Count - 1]));
            }
            if (data.PowerLosses.Count > 0)
            {
                context.Add("power-loss", data.PowerLosses.Count >= 2 ? Severity.Warning : Severity.Info,
                    "The PC went off without shutting down " + Text.Times(data.PowerLosses.Count),
                    "This follows a power cut, holding the power button, a full freeze, or a power supply that can't keep up with the GPU.")
                    .Note("Most recent: " + Text.DayAndTime(data.PowerLosses[data.PowerLosses.Count - 1]));
            }
            if (data.MemoryShortages.Count > 0)
            {
                context.Add("memory-shortage", Severity.Warning, "Windows ran out of memory " + Text.Times(data.MemoryShortages.Count),
                    "Games crash when this happens, and it can look like a driver fault. Close other programs, or let Windows manage the page file size.")
                    .Note("Most recent: " + Text.DayAndTime(data.MemoryShortages[data.MemoryShortages.Count - 1]));
            }
            if (data.Settings.PagefileDisabled)
            {
                context.Add("no-pagefile", Severity.Warning, "The Windows page file is turned off",
                    "Some games crash without it, even with plenty of memory. Let Windows manage its size.");
            }
        }
    }
}
