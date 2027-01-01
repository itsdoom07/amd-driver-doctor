using System;
using System.Collections.Generic;

namespace AmdDriverDoctor.Core
{
    /// <summary>A graphics adapter as Windows sees it.</summary>
    public sealed class GpuInfo
    {
        public string Name;
        public string PnpDeviceId;
        public string DriverVersion;
        public string AdrenalinVersion;
        public string Provider;
        public string InfName;
        public DateTime? DriverDate;
        public int ErrorCode;
        public long VramBytes;
        public bool? IsSigned;

        /// <summary>PCI vendor 1002 is AMD/ATI graphics.</summary>
        public bool IsAmd
        {
            get
            {
                return PnpDeviceId != null &&
                       PnpDeviceId.IndexOf("VEN_1002", StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }

        /// <summary>True when Windows fell back to its own display driver.</summary>
        public bool UsesBasicDriver
        {
            get
            {
                if (Provider != null && Provider.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                return string.Equals(InfName, "display.inf", StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>What kind of trouble a kernel live dump describes.</summary>
    public enum FaultKind
    {
        /// <summary>Not a graphics code Microsoft documents. Never counted.</summary>
        Unknown = 0,
        /// <summary>AMD's own report, written beside a Windows one.</summary>
        VendorReport = 1,
        /// <summary>The Windows graphics kernel or the driver logged an internal failure.</summary>
        Internal = 2,
        /// <summary>The picture was lost.</summary>
        BlackScreen = 3,
        /// <summary>The GPU stopped answering and Windows reset it.</summary>
        Hang = 4
    }

    /// <summary>One kernel live dump report, counted once however often Windows logged it.</summary>
    public sealed class GpuFault
    {
        public DateTime Time;
        public string Code;
        public string ReportId;
        public FaultKind Kind;
        /// <summary>False when only the log time was known, which can be later than the fault.</summary>
        public bool TimeIsExact;
    }

    public sealed class AppCrash
    {
        public DateTime Time;
        public string App;
        public string Module;
        public string ModuleVersion;
        public string ExceptionCode;
        public string Offset;
    }

    public sealed class DriverChange
    {
        public DateTime Time;
        public string Version;
        public string Provider;
        public string InfName;
        /// <summary>Windows' own display driver took over, as happens during a clean uninstall.</summary>
        public bool IsBasicDriver;
    }

    public sealed class UpdateDelivery
    {
        public DateTime Time;
        public string Title;
        public string Version;
    }

    public sealed class BlueScreen
    {
        public DateTime Time;
        public uint Code;
    }

    public sealed class DisplayInfo
    {
        public string DeviceName;
        public string AdapterName;
        public int Width;
        public int Height;
        public int Hz;
        public int MaxHz;
        public bool IsPrimary;
    }

    public sealed class CacheFolder
    {
        public string Label;
        public string Path;
        public long Bytes;
    }

    public sealed class StoredDriver
    {
        public string PackageName;
        public string Version;
        public DateTime? Date;
    }

    /// <summary>Settings that affect graphics stability. Null means the value is not set.</summary>
    public sealed class GraphicsSettings
    {
        public int? OverlayTestMode;
        public int? DisableOverlays;
        public int? HwSchMode;
        public int? AutoGameMode;
        public int? ExcludeUpdateDrivers;
        /// <summary>TDR override values that exist, by name.</summary>
        public Dictionary<string, long> TimeoutOverrides = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        public bool RestartPending;
        public bool PagefileDisabled;
        public string WindowsEdition;
        public string WindowsName;
        public string WindowsBuild;
        public string AdrenalinDriverVersion;

        public bool OverlayIsOff
        {
            get { return OverlayTestMode == 5 && DisableOverlays == 1; }
        }

        public bool SchedulingIsOn
        {
            get { return HwSchMode == 2; }
        }

        public bool GameModeIsOff
        {
            get { return AutoGameMode == 0; }
        }

        /// <summary>Windows Home ignores some update policies.</summary>
        public bool IsHomeEdition
        {
            get { return WindowsEdition != null && WindowsEdition.StartsWith("Core", StringComparison.OrdinalIgnoreCase); }
        }
    }

    /// <summary>Something the scan could not check, and why.</summary>
    public sealed class ScanGap
    {
        public string Area;
        public string Reason;
    }

    /// <summary>Everything one scan read from Windows. Contains facts only, no conclusions.</summary>
    public sealed class ScanData
    {
        public DateTime Taken;
        public int WindowDays = 60;
        /// <summary>The oldest moment the event log still covers, or null when unknown.</summary>
        public DateTime? LogStart;

        public List<GpuInfo> Gpus = new List<GpuInfo>();
        public List<GpuFault> Faults = new List<GpuFault>();
        /// <summary>Reports that Windows still lists but that happened before the scan window.</summary>
        public int OlderFaults;
        public List<AppCrash> Crashes = new List<AppCrash>();
        public List<DriverChange> DriverChanges = new List<DriverChange>();
        public List<UpdateDelivery> UpdateDeliveries = new List<UpdateDelivery>();
        public List<BlueScreen> BlueScreens = new List<BlueScreen>();
        public List<DateTime> HardwareErrors = new List<DateTime>();
        public List<DateTime> PowerLosses = new List<DateTime>();
        public List<DateTime> MemoryShortages = new List<DateTime>();
        public List<DisplayInfo> Displays = new List<DisplayInfo>();
        public List<CacheFolder> Caches = new List<CacheFolder>();
        public List<StoredDriver> StoredDrivers = new List<StoredDriver>();
        public List<string> TuningTools = new List<string>();
        public GraphicsSettings Settings = new GraphicsSettings();
        public List<ScanGap> Gaps = new List<ScanGap>();

        public DateTime WindowStart
        {
            get { return Taken.AddDays(-WindowDays); }
        }

        /// <summary>The AMD adapter the app reports on. With several, that is the one with the most memory.</summary>
        public GpuInfo PrimaryAmd
        {
            get
            {
                GpuInfo best = null;
                foreach (GpuInfo gpu in Gpus)
                {
                    if (!gpu.IsAmd) continue;
                    if (best == null || gpu.VramBytes > best.VramBytes) best = gpu;
                }
                return best;
            }
        }

        public long CacheBytes
        {
            get
            {
                long total = 0;
                foreach (CacheFolder folder in Caches) total += folder.Bytes;
                return total;
            }
        }
    }
}
