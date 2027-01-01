using System;
using System.Collections.Generic;
using AmdDriverDoctor.Core;

namespace AmdDriverDoctor.Analysis
{
    /// <summary>
    /// Kernel live dump codes. Only the VIDEO_* codes in Microsoft's "Kernel Live Dump Code
    /// Reference" count as graphics faults. Live dumps also cover USB, storage and more.
    /// </summary>
    public static class FaultCodes
    {
        public static FaultKind KindOf(string code, string dumpName)
        {
            switch ((code ?? "").Trim().ToLowerInvariant())
            {
                case "117": // VIDEO_TDR_TIMEOUT_DETECTED
                case "141": // VIDEO_ENGINE_TIMEOUT_DETECTED
                case "142": // VIDEO_TDR_APPLICATION_BLOCKED
                    return FaultKind.Hang;
                case "1a8": // VIDEO_DXGKRNL_BLACK_SCREEN_LIVEDUMP
                case "1b8": // VIDEO_MINIPORT_BLACK_SCREEN_LIVEDUMP
                    return FaultKind.BlackScreen;
                case "187": // VIDEO_DWMINIT_TIMEOUT_FALLBACK_BDD
                case "193": // VIDEO_DXGKRNL_LIVEDUMP
                case "1b0": // VIDEO_MINIPORT_FAILED_LIVEDUMP
                    return FaultKind.Internal;
            }
            if (dumpName != null && dumpName.StartsWith("AMD_", StringComparison.OrdinalIgnoreCase))
                return FaultKind.VendorReport;
            return FaultKind.Unknown;
        }

        public static string Describe(FaultKind kind)
        {
            switch (kind)
            {
                case FaultKind.Hang: return "GPU stopped responding";
                case FaultKind.BlackScreen: return "Black screen";
                case FaultKind.Internal: return "Internal graphics failure";
                case FaultKind.VendorReport: return "AMD driver error report";
                default: return "Unknown fault";
            }
        }
    }

    /// <summary>Blue screen codes that point at graphics.</summary>
    public static class BlueScreenCodes
    {
        private static readonly Dictionary<uint, string> Graphics = new Dictionary<uint, string>
        {
            { 0x000000EA, "THREAD_STUCK_IN_DEVICE_DRIVER" },
            { 0x0000010E, "VIDEO_MEMORY_MANAGEMENT_INTERNAL" },
            { 0x00000113, "VIDEO_DXGKRNL_FATAL_ERROR" },
            { 0x00000116, "VIDEO_TDR_FAILURE" },
            { 0x00000119, "VIDEO_SCHEDULER_INTERNAL_ERROR" }
        };

        public static bool IsGraphics(uint code)
        {
            return Graphics.ContainsKey(code);
        }

        public static string NameOf(uint code)
        {
            string name;
            return Graphics.TryGetValue(code, out name) ? name : "0x" + code.ToString("X8");
        }
    }

    public enum CrashArea
    {
        NotGraphics,
        AmdDriver,
        GpuLost,
        GraphicsLayer,
        DesktopManager
    }

    /// <summary>Works out whether an app crash involved the graphics stack.</summary>
    public static class CrashKnowledge
    {
        private static readonly Dictionary<string, string> AmdModules =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "atio6axx.dll", "OpenGL" },
            { "atioglxx.dll", "OpenGL" },
            { "atidxx64.dll", "DirectX 11" },
            { "atidxx32.dll", "DirectX 11" },
            { "amdxx64.dll", "DirectX 11" },
            { "amdxx32.dll", "DirectX 11" },
            { "amdxn64.dll", "DirectX 11" },
            { "amdxn32.dll", "DirectX 11" },
            { "amdxc64.dll", "DirectX 12" },
            { "amdxc32.dll", "DirectX 12" },
            { "amdvlk64.dll", "Vulkan" },
            { "amdvlk32.dll", "Vulkan" },
            { "atiumd64.dll", "DirectX 9" },
            { "atiumdag.dll", "DirectX 9" }
        };

        private static readonly HashSet<string> GraphicsLayers =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "d3d9.dll", "d3d10warp.dll", "d3d11.dll", "d3d12.dll", "D3D12Core.dll", "dxgi.dll", "vulkan-1.dll", "opengl32.dll"
        };

        // DXGI_ERROR_DEVICE_REMOVED, _HUNG, _RESET and _DRIVER_INTERNAL_ERROR.
        private static readonly HashSet<string> GpuLostCodes =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "887a0005", "887a0006", "887a0007", "887a0020"
        };

        public static CrashArea AreaOf(AppCrash crash)
        {
            string module = crash.Module ?? "";
            string code = (crash.ExceptionCode ?? "").Trim();
            if (code.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) code = code.Substring(2);

            if (AmdModules.ContainsKey(module)) return CrashArea.AmdDriver;
            if (module.StartsWith("amdihk", StringComparison.OrdinalIgnoreCase)) return CrashArea.AmdDriver;
            if (GpuLostCodes.Contains(code)) return CrashArea.GpuLost;
            if (string.Equals(crash.App, "dwm.exe", StringComparison.OrdinalIgnoreCase)) return CrashArea.DesktopManager;
            if (GraphicsLayers.Contains(module)) return CrashArea.GraphicsLayer;
            return CrashArea.NotGraphics;
        }

        /// <summary>The graphics API behind an AMD module, or null when it is not known.</summary>
        public static string ApiOf(string module)
        {
            string api;
            return module != null && AmdModules.TryGetValue(module, out api) ? api : null;
        }

        public static string FriendlyAppName(string app)
        {
            if (string.Equals(app, "javaw.exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(app, "java.exe", StringComparison.OrdinalIgnoreCase))
                return "A Java program (" + app + ", which Minecraft uses)";
            return string.IsNullOrEmpty(app) ? "An app" : app;
        }
    }

    /// <summary>Device Manager problem codes, in plain words.</summary>
    public static class DeviceProblems
    {
        public static string Describe(int code)
        {
            switch (code)
            {
                case 1: return "Windows says this GPU isn't set up correctly.";
                case 3: return "The driver may be damaged, or Windows is low on memory.";
                case 10: return "The GPU could not start.";
                case 12: return "The GPU can't get the system resources it needs.";
                case 14: return "The GPU needs a restart before it works properly.";
                case 18: return "The driver needs to be reinstalled.";
                case 19: return "The GPU's driver settings in the registry are damaged.";
                case 22: return "The GPU is turned off in Device Manager.";
                case 28: return "No driver is installed for this GPU.";
                case 31: return "Windows can't load the driver for this GPU.";
                case 32: return "The driver's service is turned off.";
                case 37: return "The driver failed to start.";
                case 39: return "The driver file is damaged or missing.";
                case 43: return "Windows stopped the GPU because it reported a problem.";
                case 45: return "The GPU is not connected.";
                case 47: return "The GPU is waiting to be removed. Restart the PC.";
                case 48: return "Windows blocked this driver because of known problems.";
                case 52: return "Windows can't verify the driver's signature.";
                default: return "Device Manager reports problem code " + code + ".";
            }
        }
    }

    /// <summary>Tools that change GPU clocks, voltage or overlays, which can cause hangs.</summary>
    public static class TuningTools
    {
        private static readonly Dictionary<string, string> Known =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "MSIAfterburner", "MSI Afterburner" },
            { "RTSS", "RivaTuner Statistics Server" },
            { "GPUTweakIII", "ASUS GPU Tweak III" },
            { "GPUTweakII", "ASUS GPU Tweak II" },
            { "TRIXX", "Sapphire TriXX" },
            { "MorePowerTool", "MorePowerTool" },
            { "PrecisionX_x64", "EVGA Precision X1" }
        };

        public static List<string> FindIn(IEnumerable<string> processNames)
        {
            SortedDictionary<string, bool> found = new SortedDictionary<string, bool>(StringComparer.Ordinal);
            foreach (string process in processNames)
            {
                string title;
                if (process != null && Known.TryGetValue(process, out title)) found[title] = true;
            }
            return new List<string>(found.Keys);
        }
    }
}
