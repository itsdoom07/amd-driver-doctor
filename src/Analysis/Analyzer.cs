using System;
using System.Collections.Generic;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Fixes;

namespace AmdDriverDoctor.Analysis
{
    /// <summary>Turns the facts of a scan into findings, a headline and a list of fixes.</summary>
    public static class Analyzer
    {
        /// <param name="data">What the scan read.</param>
        /// <param name="symptoms">What the user says they see.</param>
        /// <param name="history">Backups of earlier fixes. May be null.</param>
        public static Diagnosis Analyze(ScanData data, Symptoms symptoms, IList<BackupRecord> history)
        {
            RuleContext context = new RuleContext();
            context.Data = data;
            context.Symptoms = symptoms;
            context.History = history;
            context.Incidents = Timeline.Group(data.Faults);
            context.Periods = Timeline.Periods(data, context.Incidents);

            if (DriverRules.Apply(context))
            {
                FaultRules.Apply(context);
                SettingRules.Apply(context);
                SystemRules.Apply(context);
            }

            Diagnosis diagnosis = new Diagnosis();
            diagnosis.Incidents = context.Incidents;
            diagnosis.Periods = context.Periods;
            diagnosis.Findings = SortBySeverity(context.Findings);
            diagnosis.Plan = context.BuildPlan();
            Conclude(diagnosis, data);
            return diagnosis;
        }

        private static List<Finding> SortBySeverity(List<Finding> findings)
        {
            // List.Sort is not stable, and the order the rules ran in matters within a level.
            List<Finding> sorted = new List<Finding>();
            for (int level = (int)Severity.Problem; level >= (int)Severity.Good; level--)
            {
                foreach (Finding finding in findings)
                {
                    if ((int)finding.Severity == level) sorted.Add(finding);
                }
            }
            return sorted;
        }

        private static void Conclude(Diagnosis diagnosis, ScanData data)
        {
            Finding top = diagnosis.Findings.Count > 0 ? diagnosis.Findings[0] : null;
            int serious = 0;
            foreach (Finding finding in diagnosis.Findings)
            {
                if (finding.Severity >= Severity.Warning) serious++;
            }

            if (top != null && (top.Id == "no-amd" || top.Id == "no-gpu"))
            {
                diagnosis.Overall = Severity.Problem;
                diagnosis.Lead = top;
                diagnosis.Headline = top.Title;
                diagnosis.Summary = top.Detail;
                return;
            }

            if (serious == 0)
            {
                bool suggestions = top != null && top.Severity == Severity.Suggestion;
                diagnosis.Overall = suggestions ? Severity.Suggestion : Severity.Good;
                diagnosis.Headline = "No driver problems found";
                diagnosis.Summary = suggestions
                    ? "Your graphics setup looks stable. A few settings could still be improved."
                    : "Your graphics setup looks stable.";
                if (data.Gaps.Count > 0) diagnosis.Summary += " Some checks couldn't run, so see the notes at the end.";
                return;
            }

            diagnosis.Overall = top.Severity;
            diagnosis.Lead = top;
            diagnosis.Headline = top.Title;
            string rest = serious > 1 ? " " + Text.Count(serious - 1, "other thing") + " also " + (serious == 2 ? "needs" : "need") + " attention." : "";
            int recommended = diagnosis.RecommendedCount;
            string fixes = recommended > 0
                ? " " + Text.Count(recommended, "fix is", "fixes are") + " recommended and ready to apply."
                : "";
            diagnosis.Summary = (top.Detail + rest + fixes).Trim();
        }
    }
}
