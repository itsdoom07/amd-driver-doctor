using System;
using System.Collections.Generic;
using AmdDriverDoctor.Core;

namespace AmdDriverDoctor.Scanning
{
    /// <summary>Registry places the app reads and, through the fix catalog, changes.</summary>
    public static class Places
    {
        public const string GraphicsDrivers = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
        public const string DesktopManager = @"SOFTWARE\Microsoft\Windows\Dwm";
        public const string GameBar = @"Software\Microsoft\GameBar";
        public const string UpdatePolicy = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
        public const string WindowsVersion = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        public const string AmdSoftware = @"SOFTWARE\AMD\CN";
        public const string MemoryManagement = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management";

        /// <summary>GPU timeout values that Microsoft reserves for driver development.</summary>
        public static readonly string[] TimeoutValues =
        {
            "TdrLevel", "TdrDelay", "TdrDdiDelay", "TdrLimitCount", "TdrLimitTime", "TdrDebugMode"
        };
    }

    public static class SettingsProbe
    {
        private const string ServicingRestart =
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending";
        private const string UpdateRestart =
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired";

        public static GraphicsSettings Read(IRegistry registry)
        {
            GraphicsSettings settings = new GraphicsSettings();
            settings.OverlayTestMode = Number(registry, RegRoot.LocalMachine, Places.DesktopManager, "OverlayTestMode");
            settings.DisableOverlays = Number(registry, RegRoot.LocalMachine, Places.GraphicsDrivers, "DisableOverlays");
            settings.HwSchMode = Number(registry, RegRoot.LocalMachine, Places.GraphicsDrivers, "HwSchMode");
            settings.AutoGameMode = Number(registry, RegRoot.CurrentUser, Places.GameBar, "AutoGameModeEnabled");
            settings.ExcludeUpdateDrivers =
                Number(registry, RegRoot.LocalMachine, Places.UpdatePolicy, "ExcludeWUDriversInQualityUpdate");

            foreach (string name in Places.TimeoutValues)
            {
                RegValue value = registry.Read(RegRoot.LocalMachine, Places.GraphicsDrivers, name);
                if (value == null) continue;
                settings.TimeoutOverrides[name] = value.AsNumber() ?? -1;
            }

            settings.RestartPending = registry.KeyExists(RegRoot.LocalMachine, ServicingRestart) ||
                                      registry.KeyExists(RegRoot.LocalMachine, UpdateRestart);
            settings.PagefileDisabled = IsPagefileDisabled(registry);

            settings.WindowsEdition = Word(registry, Places.WindowsVersion, "EditionID");
            settings.WindowsBuild = Word(registry, Places.WindowsVersion, "CurrentBuildNumber");
            settings.WindowsName = WindowsNameFor(settings.WindowsBuild);
            settings.AdrenalinDriverVersion = Word(registry, Places.AmdSoftware, "DriverVersion");
            return settings;
        }

        /// <summary>The registry still says "Windows 10" on Windows 11, so the build number decides.</summary>
        internal static string WindowsNameFor(string build)
        {
            int number;
            if (!int.TryParse(build, out number)) return "Windows";
            return number >= 22000 ? "Windows 11" : "Windows 10";
        }

        private static bool IsPagefileDisabled(IRegistry registry)
        {
            RegValue value = registry.Read(RegRoot.LocalMachine, Places.MemoryManagement, "PagingFiles");
            if (value == null) return false;
            string[] files = value.Data as string[];
            if (files == null) return false;
            foreach (string file in files)
            {
                if (!string.IsNullOrEmpty(file) && file.Trim().Length > 0) return false;
            }
            return true;
        }

        private static int? Number(IRegistry registry, RegRoot root, string path, string name)
        {
            RegValue value = registry.Read(root, path, name);
            long? number = value == null ? null : value.AsNumber();
            if (!number.HasValue || number.Value > int.MaxValue) return null;
            return (int)number.Value;
        }

        private static string Word(IRegistry registry, string path, string name)
        {
            RegValue value = registry.Read(RegRoot.LocalMachine, path, name);
            return value == null ? null : value.Data as string;
        }
    }
}
