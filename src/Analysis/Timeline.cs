using System;
using System.Collections.Generic;
using AmdDriverDoctor.Core;

namespace AmdDriverDoctor.Analysis
{
    /// <summary>One moment of trouble. A single hang often writes several reports.</summary>
    public sealed class Incident
    {
        public DateTime Start;
        public DateTime End;
        public FaultKind Kind;
        public List<GpuFault> Faults = new List<GpuFault>();
    }

    /// <summary>The stretch of time one driver version was in use.</summary>
    public sealed class DriverPeriod
    {
        /// <summary>Null for the time before the first recorded change.</summary>
        public string Version;
        public DateTime Start;
        public DateTime End;
        public int Incidents;

        public double Days
        {
            get { return Math.Max(0, (End - Start).TotalDays); }
        }
    }

    /// <summary>All the time and all the incidents of one driver version, across separate periods.</summary>
    public sealed class VersionTotal
    {
        public string Version;
        public double Days;
        public int Incidents;

        public double PerWeek
        {
            // Less than a day of use would give a wild rate, so count at least one day.
            get { return Incidents / Math.Max(1.0, Days) * 7.0; }
        }
    }

    public static class Timeline
    {
        /// <summary>Reports this close together describe one incident.</summary>
        public static readonly TimeSpan SameIncident = TimeSpan.FromMinutes(5);

        public static List<Incident> Group(IEnumerable<GpuFault> faults)
        {
            List<GpuFault> sorted = new List<GpuFault>(faults);
            sorted.Sort(delegate(GpuFault a, GpuFault b) { return a.Time.CompareTo(b.Time); });

            List<Incident> incidents = new List<Incident>();
            Incident current = null;
            foreach (GpuFault fault in sorted)
            {
                if (current == null || fault.Time - current.End > SameIncident)
                {
                    current = new Incident();
                    current.Start = fault.Time;
                    incidents.Add(current);
                }
                current.End = fault.Time;
                current.Faults.Add(fault);
                if (fault.Kind > current.Kind) current.Kind = fault.Kind;
            }

            // AMD also writes reports that are not failures, so one on its own proves nothing.
            incidents.RemoveAll(delegate(Incident incident) { return incident.Kind <= FaultKind.VendorReport; });
            return incidents;
        }

        public static int CountBetween(IEnumerable<Incident> incidents, DateTime from, DateTime to)
        {
            int count = 0;
            foreach (Incident incident in incidents)
            {
                if (incident.Start >= from && incident.Start < to) count++;
            }
            return count;
        }

        /// <summary>The first moment the log covers. Earlier days only look free of faults.</summary>
        public static DateTime ReliableStart(ScanData data)
        {
            return data.LogStart.HasValue && data.LogStart.Value > data.WindowStart ? data.LogStart.Value : data.WindowStart;
        }

        public static List<DriverPeriod> Periods(ScanData data, IList<Incident> incidents)
        {
            List<DriverPeriod> periods = new List<DriverPeriod>();
            DateTime cursor = ReliableStart(data);
            string version = null;
            bool basic = false;

            foreach (DriverChange change in data.DriverChanges)
            {
                if (change.Time > cursor)
                {
                    DateTime end = change.Time < data.Taken ? change.Time : data.Taken;
                    if (!basic) AddPeriod(periods, version, cursor, end, incidents);
                    cursor = end;
                }
                version = change.Version;
                basic = change.IsBasicDriver;
            }
            if (!basic) AddPeriod(periods, version, cursor, data.Taken.AddMinutes(1), incidents);
            return periods;
        }

        public static List<VersionTotal> ByVersion(IEnumerable<DriverPeriod> periods)
        {
            List<VersionTotal> totals = new List<VersionTotal>();
            foreach (DriverPeriod period in periods)
            {
                if (period.Version == null) continue;
                VersionTotal total = null;
                foreach (VersionTotal known in totals)
                {
                    if (known.Version == period.Version) total = known;
                }
                if (total == null)
                {
                    total = new VersionTotal();
                    total.Version = period.Version;
                    totals.Add(total);
                }
                total.Days += period.Days;
                total.Incidents += period.Incidents;
            }
            return totals;
        }

        private static void AddPeriod(List<DriverPeriod> periods, string version, DateTime start, DateTime end, IList<Incident> incidents)
        {
            if (end <= start) return;
            DriverPeriod period = new DriverPeriod();
            period.Version = version;
            period.Start = start;
            period.End = end;
            period.Incidents = CountBetween(incidents, start, end);
            periods.Add(period);
        }
    }
}
