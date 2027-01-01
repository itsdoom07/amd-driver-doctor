using System;
using System.Collections.Generic;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Fixes;

namespace AmdDriverDoctor.Analysis
{
    /// <summary>Is there an AMD GPU, and is its driver installed properly?</summary>
    public static class DriverRules
    {
        private const int OldDriverDays = 365;

        /// <summary>Returns false when there is no AMD GPU to say anything about.</summary>
        public static bool Apply(RuleContext context)
        {
            GpuInfo gpu = context.Data.PrimaryAmd;
            if (gpu == null)
            {
                NoAmdGpu(context);
                return false;
            }

            bool healthy = CheckDevice(context, gpu);
            healthy &= CheckMatch(context, gpu);
            healthy &= CheckSignature(context, gpu);
            CheckAge(context, gpu);
            CheckDowngrade(context);
            CheckWindowsUpdate(context);

            if (healthy)
            {
                Finding good = context.Add("driver-healthy", Severity.Good, "The AMD driver is installed correctly",
                    "Windows reports no problem with the card or its driver files.");
                good.Note("Driver " + gpu.DriverVersion);
                if (gpu.IsSigned == true) good.Note("The driver's signature is valid.");
            }
            return true;
        }

        private static void NoAmdGpu(RuleContext context)
        {
            List<string> others = new List<string>();
            foreach (GpuInfo gpu in context.Data.Gpus)
            {
                if (!string.IsNullOrEmpty(gpu.Name)) others.Add(gpu.Name);
            }
            if (others.Count > 0)
            {
                context.Add("no-amd", Severity.Problem, "No AMD graphics card found",
                    "This app only works with AMD Radeon graphics. Windows lists " + Text.List(others) + ".");
                return;
            }
            context.Add("no-gpu", Severity.Problem, "Windows didn't list any graphics card",
                "Check Device Manager. If the card is missing there too, Windows can't see it.")
                .Link(GuideLink.DeviceManager);
        }

        private static bool CheckDevice(RuleContext context, GpuInfo gpu)
        {
            if (gpu.ErrorCode != 0)
            {
                Finding finding = context.Add("device-error", Severity.Problem, "Windows reports a problem with your " + gpu.Name,
                    DeviceProblems.Describe(gpu.ErrorCode) + (gpu.ErrorCode == 22
                        ? " Turn it back on in Device Manager."
                        : " A clean driver install is the usual fix. If that doesn't help, the card itself may be at fault."));
                finding.Note("Device Manager code " + gpu.ErrorCode);
                finding.Link(GuideLink.DeviceManager);
                if (gpu.ErrorCode != 22) finding.Link(GuideLink.AmdCleanup).Link(GuideLink.AmdDrivers);
                return false;
            }
            if (gpu.UsesBasicDriver)
            {
                context.Add("basic-driver", Severity.Problem, "The AMD driver isn't installed",
                    "Windows is using its own basic display driver, so games will run badly or not at all. Install the driver from AMD.")
                    .Link(GuideLink.AmdDrivers);
                return false;
            }
            return true;
        }

        private static bool CheckMatch(RuleContext context, GpuInfo gpu)
        {
            string software = context.Data.Settings.AdrenalinDriverVersion;
            if (gpu.UsesBasicDriver || string.IsNullOrEmpty(software) || string.IsNullOrEmpty(gpu.DriverVersion)) return true;
            int? order = VersionText.Compare(software, gpu.DriverVersion);
            if (!order.HasValue || order.Value == 0) return true;

            context.Add("version-mismatch", Severity.Warning, "AMD Software and the driver don't match",
                "AMD Software was installed for a different driver. This often happens when Windows Update replaces the driver, " +
                "and it can stop AMD Software from opening or saving settings. Reinstall the full package from AMD.")
                .Note("AMD Software expects " + software)
                .Note("Windows is using " + gpu.DriverVersion)
                .Link(GuideLink.AmdCleanup)
                .Link(GuideLink.AmdDrivers);
            return false;
        }

        private static bool CheckSignature(RuleContext context, GpuInfo gpu)
        {
            if (gpu.IsSigned != false) return true;
            context.Add("unsigned", Severity.Warning, "The graphics driver isn't signed",
                "AMD signs its official drivers, so this one was modified or damaged. Reinstall the driver from AMD.")
                .Link(GuideLink.AmdCleanup)
                .Link(GuideLink.AmdDrivers);
            return false;
        }

        private static void CheckAge(RuleContext context, GpuInfo gpu)
        {
            if (gpu.UsesBasicDriver || !gpu.DriverDate.HasValue) return;
            int days = (int)(context.Data.Taken.Date - gpu.DriverDate.Value).TotalDays;
            if (days < OldDriverDays) return;
            context.Add("old-driver", Severity.Suggestion, "Your driver is more than a year old",
                "Newer drivers fix crashes in recent games. Older cards get fewer updates, so check what AMD offers for yours.")
                .Note("Driver dated " + Text.FullDay(gpu.DriverDate.Value))
                .Link(GuideLink.AmdDrivers);
        }

        private static void CheckDowngrade(RuleContext context)
        {
            DriverChange previous = null;
            DriverChange from = null;
            DriverChange to = null;
            foreach (DriverChange change in context.Data.DriverChanges)
            {
                if (change.IsBasicDriver)
                {
                    // Windows' own driver in between means the old one was removed first.
                    previous = null;
                    from = null;
                    to = null;
                    continue;
                }
                if (previous != null && VersionText.Compare(change.Version, previous.Version) < 0)
                {
                    from = previous;
                    to = change;
                }
                previous = change;
            }
            if (to == null || to.Time < context.Data.WindowStart) return;

            bool trouble = Timeline.CountBetween(context.Incidents, to.Time, context.Data.Taken.AddMinutes(1)) > 0;
            context.Add("downgrade", trouble ? Severity.Warning : Severity.Info,
                "An older driver was installed over a newer one",
                "Files from both versions can get mixed up. AMD recommends its Cleanup Utility when going back to an older driver. " +
                "Windows shows no clean removal since then, so a clean install is worth trying.")
                .Note(Text.Day(to.Time) + ": " + from.Version + " was replaced by " + to.Version)
                .Link(GuideLink.AmdCleanup)
                .Link(GuideLink.AmdDrivers);
        }

        private static void CheckWindowsUpdate(RuleContext context)
        {
            List<UpdateDelivery> deliveries = context.Data.UpdateDeliveries;
            if (deliveries.Count == 0 || context.Data.Settings.ExcludeUpdateDrivers == 1) return;

            bool becameActive = false;
            foreach (UpdateDelivery delivery in deliveries)
            {
                foreach (DriverChange change in context.Data.DriverChanges)
                {
                    if (delivery.Version.Length > 0 && change.Version == delivery.Version) becameActive = true;
                }
            }

            UpdateDelivery latest = deliveries[deliveries.Count - 1];
            Finding finding = context.Add("windows-update-driver", becameActive ? Severity.Warning : Severity.Suggestion,
                "Windows Update installs AMD drivers on this PC",
                becameActive
                    ? "It replaced your display driver. That can undo a driver you picked and break AMD Software."
                    : "It delivered a display driver, although Windows kept a different one. It may replace yours next time.");
            finding.Note(Text.Day(latest.Time) + ": " + latest.Title);
            if (context.Data.Settings.IsHomeEdition)
                finding.Note("Microsoft lists the setting that blocks this for Pro, Enterprise and Education. It may not work on Windows Home.");
            context.Offer(FixIds.KeepDriver, becameActive, "Windows Update delivered an AMD display driver on " + Text.Day(latest.Time) + ".");
        }
    }
}
