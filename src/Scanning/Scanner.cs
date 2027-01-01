using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AmdDriverDoctor.Analysis;
using AmdDriverDoctor.Core;

namespace AmdDriverDoctor.Scanning
{
    /// <summary>Where the scanner reads from. Tests swap in fakes.</summary>
    public sealed class ScanSources
    {
        public IWmi Wmi;
        public IRegistry Registry;
        public IEventSource Events;
        public IDisplaySource Displays;
        public IProcessSource Processes;
        public CacheLocations Caches;
        public string DriverStorePath;

        public static ScanSources ForThisPc()
        {
            ScanSources sources = new ScanSources();
            sources.Wmi = new WindowsWmi();
            sources.Registry = new WindowsRegistry();
            sources.Events = new WindowsEventSource();
            sources.Displays = new WindowsDisplays();
            sources.Processes = new WindowsProcesses();
            sources.Caches = CacheLocations.ForCurrentUser();
            sources.DriverStorePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System), @"DriverStore\FileRepository");
            return sources;
        }
    }

    /// <summary>
    /// Runs every probe side by side. Each probe fills a private ScanData that is merged at the end,
    /// so probes share nothing, and one that fails or hangs only leaves a gap.
    /// </summary>
    public sealed class Scanner
    {
        private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

        private readonly ScanSources sources;
        private readonly TimeSpan timeout;

        private sealed class Probe
        {
            public string Area;
            public Action<ScanData> Read;
            public Action<ScanData, ScanData> Merge;
            public ScanData Part;
            public Task Work;
        }

        public Scanner(ScanSources sources) : this(sources, DefaultTimeout)
        {
        }

        public Scanner(ScanSources sources, TimeSpan timeout)
        {
            if (sources == null) throw new ArgumentNullException("sources");
            this.sources = sources;
            this.timeout = timeout;
        }

        /// <param name="now">The moment the scan counts as "now".</param>
        /// <param name="onProgress">Called with the finished and total number of checks. May be null.</param>
        public ScanData Scan(DateTime now, Action<int, int> onProgress)
        {
            List<Probe> probes = BuildProbes();
            int finished = 0;
            object gate = new object();

            foreach (Probe probe in probes)
            {
                Probe current = probe;
                current.Part = NewData(now);
                current.Work = Task.Factory.StartNew(delegate
                {
                    try
                    {
                        current.Read(current.Part);
                    }
                    finally
                    {
                        int done;
                        lock (gate) done = ++finished;
                        if (onProgress != null) onProgress(done, probes.Count);
                    }
                }, TaskCreationOptions.LongRunning);
            }

            ScanData result = NewData(now);
            DateTime deadline = DateTime.UtcNow + timeout;
            foreach (Probe probe in probes)
            {
                string failure = WaitFor(probe, deadline);
                if (failure == null) probe.Merge(probe.Part, result);
                else result.Gaps.Add(new ScanGap { Area = probe.Area, Reason = failure });
            }
            return result;
        }

        private static ScanData NewData(DateTime now)
        {
            ScanData data = new ScanData();
            data.Taken = now;
            return data;
        }

        private static string WaitFor(Probe probe, DateTime deadline)
        {
            TimeSpan left = deadline - DateTime.UtcNow;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            try
            {
                if (probe.Work.Wait(left)) return null;
                // Stop a late failure from surfacing as an unobserved exception.
                probe.Work.ContinueWith(delegate(Task late) { GC.KeepAlive(late.Exception); },
                    TaskContinuationOptions.OnlyOnFaulted);
                return "Windows took too long to answer.";
            }
            catch (AggregateException error)
            {
                return error.GetBaseException().Message.Trim();
            }
        }

        private List<Probe> BuildProbes()
        {
            List<Probe> probes = new List<Probe>();
            Add(probes, "Graphics card and driver",
                delegate(ScanData d)
                {
                    d.Gpus = GpuProbe.Read(sources.Wmi, sources.Registry);
                    GpuInfo amd = d.PrimaryAmd;
                    if (amd == null) return;
                    try
                    {
                        amd.IsSigned = GpuProbe.ReadSignature(sources.Wmi, amd.PnpDeviceId);
                    }
                    catch (Exception error)
                    {
                        // The signature is extra detail. Keep the GPU even when this part fails.
                        d.Gaps.Add(new ScanGap { Area = "Driver signature", Reason = error.Message.Trim() });
                    }
                },
                delegate(ScanData from, ScanData to) { to.Gpus = from.Gpus; to.Gaps.AddRange(from.Gaps); });
            Add(probes, "Graphics faults",
                delegate(ScanData d) { EventProbe.ReadFaults(sources.Events, d); },
                delegate(ScanData from, ScanData to) { to.Faults = from.Faults; to.OlderFaults = from.OlderFaults; });
            Add(probes, "App crashes",
                delegate(ScanData d) { EventProbe.ReadCrashes(sources.Events, d); },
                delegate(ScanData from, ScanData to) { to.Crashes = from.Crashes; });
            Add(probes, "Driver history",
                delegate(ScanData d) { EventProbe.ReadDriverChanges(sources.Events, d); },
                delegate(ScanData from, ScanData to) { to.DriverChanges = from.DriverChanges; });
            Add(probes, "Windows Update history",
                delegate(ScanData d) { EventProbe.ReadUpdateDeliveries(sources.Events, d); },
                delegate(ScanData from, ScanData to) { to.UpdateDeliveries = from.UpdateDeliveries; });
            Add(probes, "Blue screens and hardware errors",
                delegate(ScanData d) { EventProbe.ReadSystemTrouble(sources.Events, d); },
                delegate(ScanData from, ScanData to)
                {
                    to.BlueScreens = from.BlueScreens;
                    to.HardwareErrors = from.HardwareErrors;
                    to.PowerLosses = from.PowerLosses;
                    to.MemoryShortages = from.MemoryShortages;
                });
            Add(probes, "Event log range",
                delegate(ScanData d) { EventProbe.ReadCoverage(sources.Events, d); },
                delegate(ScanData from, ScanData to) { to.LogStart = from.LogStart; });
            Add(probes, "Graphics settings",
                delegate(ScanData d) { d.Settings = SettingsProbe.Read(sources.Registry); },
                delegate(ScanData from, ScanData to) { to.Settings = from.Settings; });
            Add(probes, "Monitors",
                delegate(ScanData d) { d.Displays = new List<DisplayInfo>(sources.Displays.GetDisplays()); },
                delegate(ScanData from, ScanData to) { to.Displays = from.Displays; });
            Add(probes, "Shader caches",
                delegate(ScanData d) { d.Caches = CacheProbe.Read(sources.Caches); },
                delegate(ScanData from, ScanData to) { to.Caches = from.Caches; });
            Add(probes, "Stored drivers",
                delegate(ScanData d) { d.StoredDrivers = DriverStoreProbe.Read(sources.DriverStorePath); },
                delegate(ScanData from, ScanData to) { to.StoredDrivers = from.StoredDrivers; });
            Add(probes, "Running tuning tools",
                delegate(ScanData d) { d.TuningTools = TuningTools.FindIn(sources.Processes.RunningNames()); },
                delegate(ScanData from, ScanData to) { to.TuningTools = from.TuningTools; });
            return probes;
        }

        private static void Add(List<Probe> probes, string area, Action<ScanData> read, Action<ScanData, ScanData> merge)
        {
            probes.Add(new Probe { Area = area, Read = read, Merge = merge });
        }
    }
}
