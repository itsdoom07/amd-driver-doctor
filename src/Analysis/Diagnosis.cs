using System;
using System.Collections.Generic;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Fixes;

namespace AmdDriverDoctor.Analysis
{
    public enum Severity
    {
        Good = 0,
        Info = 1,
        Suggestion = 2,
        Warning = 3,
        Problem = 4
    }

    /// <summary>What the user says they see. Flashes and stutter leave nothing in the logs.</summary>
    [Flags]
    public enum Symptoms
    {
        None = 0,
        Flashes = 1,
        BlackScreens = 2,
        Crashes = 4,
        Stutter = 8
    }

    /// <summary>A place to send the user. Only these targets can be opened.</summary>
    public sealed class GuideLink
    {
        public readonly string Label;
        public readonly string Target;

        private GuideLink(string label, string target)
        {
            Label = label;
            Target = target;
        }

        public static readonly GuideLink AmdDrivers =
            new GuideLink("Open AMD's driver page", "https://www.amd.com/en/support/download/drivers.html");
        public static readonly GuideLink AmdCleanup =
            new GuideLink("Open AMD's Cleanup Utility page", "https://www.amd.com/en/resources/support-articles/faqs/GPU-601.html");
        public static readonly GuideLink DeviceManager =
            new GuideLink("Open Device Manager", "devmgmt.msc");
        public static readonly GuideLink DisplaySettings =
            new GuideLink("Open display settings", "ms-settings:display-advanced");
    }

    public sealed class Finding
    {
        public string Id;
        public Severity Severity;
        public string Title;
        public string Detail;
        public List<string> Evidence = new List<string>();
        public List<GuideLink> Links = new List<GuideLink>();

        public Finding Note(string line)
        {
            Evidence.Add(line);
            return this;
        }

        public Finding Link(GuideLink link)
        {
            Links.Add(link);
            return this;
        }
    }

    /// <summary>A fix offered for this PC, and why.</summary>
    public sealed class PlannedFix
    {
        public Fix Fix;
        /// <summary>Ticked from the start. Everything else is the user's call.</summary>
        public bool Recommended;
        public List<string> Reasons = new List<string>();
    }

    public sealed class Diagnosis
    {
        public Severity Overall;
        public string Headline;
        public string Summary;
        /// <summary>The finding behind the headline, or null when nothing serious was found.</summary>
        public Finding Lead;
        public List<Finding> Findings = new List<Finding>();
        public List<PlannedFix> Plan = new List<PlannedFix>();
        public List<Incident> Incidents = new List<Incident>();
        public List<DriverPeriod> Periods = new List<DriverPeriod>();

        public Finding Find(string id)
        {
            foreach (Finding finding in Findings)
            {
                if (finding.Id == id) return finding;
            }
            return null;
        }

        public PlannedFix FindFix(string id)
        {
            foreach (PlannedFix planned in Plan)
            {
                if (planned.Fix.Id == id) return planned;
            }
            return null;
        }

        public int RecommendedCount
        {
            get
            {
                int count = 0;
                foreach (PlannedFix planned in Plan)
                {
                    if (planned.Recommended) count++;
                }
                return count;
            }
        }
    }

    /// <summary>What every rule can look at and add to.</summary>
    public sealed class RuleContext
    {
        public ScanData Data;
        public Symptoms Symptoms;
        public IList<BackupRecord> History;
        public List<Incident> Incidents;
        public List<DriverPeriod> Periods;
        public readonly List<Finding> Findings = new List<Finding>();

        private readonly Dictionary<string, PlannedFix> plan = new Dictionary<string, PlannedFix>(StringComparer.Ordinal);

        public bool Sees(Symptoms symptom)
        {
            return (Symptoms & symptom) != 0;
        }

        public int CountKind(FaultKind kind)
        {
            int count = 0;
            foreach (Incident incident in Incidents)
            {
                if (incident.Kind == kind) count++;
            }
            return count;
        }

        public Finding Add(string id, Severity severity, string title, string detail)
        {
            Finding finding = new Finding();
            finding.Id = id;
            finding.Severity = severity;
            finding.Title = title;
            finding.Detail = detail;
            Findings.Add(finding);
            return finding;
        }

        /// <summary>Offers a fix. Several rules can offer the same one, and it stays recommended once any does.</summary>
        public void Offer(string fixId, bool recommended, string reason)
        {
            PlannedFix planned;
            if (!plan.TryGetValue(fixId, out planned))
            {
                planned = new PlannedFix();
                planned.Fix = FixCatalog.Find(fixId);
                if (planned.Fix == null) throw new ArgumentException("Unknown fix: " + fixId);
                plan.Add(fixId, planned);
            }
            // Once a fix is recommended, only the reasons for recommending it are worth reading.
            if (recommended && !planned.Recommended) planned.Reasons.Clear();
            if (!recommended && planned.Recommended) return;
            planned.Recommended = recommended;
            if (!planned.Reasons.Contains(reason)) planned.Reasons.Add(reason);
        }

        /// <summary>Recommended fixes first, each group in catalog order.</summary>
        public List<PlannedFix> BuildPlan()
        {
            List<PlannedFix> ordered = new List<PlannedFix>();
            foreach (bool recommended in new[] { true, false })
            {
                foreach (Fix fix in FixCatalog.All)
                {
                    PlannedFix planned;
                    if (plan.TryGetValue(fix.Id, out planned) && planned.Recommended == recommended) ordered.Add(planned);
                }
            }
            return ordered;
        }
    }
}
