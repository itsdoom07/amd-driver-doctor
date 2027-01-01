using System;
using System.Collections.Generic;
using AmdDriverDoctor.Core;
using AmdDriverDoctor.Scanning;

namespace AmdDriverDoctor.Fixes
{
    public enum FixScope
    {
        /// <summary>Changes only the signed-in user's own settings and files.</summary>
        User,
        /// <summary>Changes the whole PC and needs administrator rights.</summary>
        Machine
    }

    public static class FixIds
    {
        public const string OverlayOff = "overlay-off";
        public const string TimeoutReset = "timeout-reset";
        public const string SchedulingOn = "scheduling-on";
        public const string SchedulingOff = "scheduling-off";
        public const string KeepDriver = "keep-driver";
        public const string RepairWindows = "repair-windows";
        public const string GameModeOn = "game-mode-on";
        public const string ClearCache = "clear-cache";
    }

    /// <summary>One registry value a fix sets, or removes when Desired is null.</summary>
    public sealed class RegistryChange
    {
        public readonly RegRoot Root;
        public readonly string Path;
        public readonly string Name;
        public readonly RegValue Desired;

        public RegistryChange(RegRoot root, string path, string name, RegValue desired)
        {
            Root = root;
            Path = path;
            Name = name;
            Desired = desired;
        }

        public bool Targets(RegRoot root, string path, string name)
        {
            return root == Root &&
                   string.Equals(path, Path, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(name, Name, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>A fix the app can apply, with the words used to explain it.</summary>
    public sealed class Fix
    {
        public string Id;
        public string Title;
        public string What;
        public string Note;
        public FixScope Scope;
        public bool NeedsRestart;
        public bool CanUndo;
        /// <summary>Empty for fixes that are not registry changes.</summary>
        public IList<RegistryChange> Changes = new RegistryChange[0];
    }

    /// <summary>
    /// The complete list of what the app may change. The administrator helper and undo both check
    /// against it, so neither can be pointed at any other registry value.
    /// </summary>
    public static class FixCatalog
    {
        private static readonly IList<Fix> Fixes = Build();

        public static IList<Fix> All
        {
            get { return Fixes; }
        }

        public static Fix Find(string id)
        {
            foreach (Fix fix in Fixes)
            {
                if (string.Equals(fix.Id, id, StringComparison.Ordinal)) return fix;
            }
            return null;
        }

        /// <summary>True when one of the fixes changes this registry value.</summary>
        public static bool Manages(RegRoot root, string path, string name)
        {
            foreach (Fix fix in Fixes)
            {
                foreach (RegistryChange change in fix.Changes)
                {
                    if (change.Targets(root, path, name)) return true;
                }
            }
            return false;
        }

        /// <summary>Two fixes conflict when they want different values in the same place.</summary>
        public static bool Conflict(Fix left, Fix right)
        {
            foreach (RegistryChange a in left.Changes)
            {
                foreach (RegistryChange b in right.Changes)
                {
                    if (!a.Targets(b.Root, b.Path, b.Name)) continue;
                    bool same = a.Desired == null ? b.Desired == null : a.Desired.SameAs(b.Desired);
                    if (!same) return true;
                }
            }
            return false;
        }

        private static IList<Fix> Build()
        {
            List<Fix> fixes = new List<Fix>();

            fixes.Add(new Fix
            {
                Id = FixIds.ClearCache,
                Title = "Clear shader caches",
                What = "Deletes the compiled shaders that games and Windows saved. Damaged ones can cause crashes and stutter.",
                Note = "Games may stutter or load slowly the first time while they rebuild. This can't be undone, and doesn't need to be.",
                Scope = FixScope.User,
                NeedsRestart = false,
                CanUndo = false
            });

            fixes.Add(new Fix
            {
                Id = FixIds.OverlayOff,
                Title = "Turn off multiplane overlay",
                What = "Stops Windows from handing windows to the GPU as separate layers, a common cause of flashing and flicker.",
                Note = "Windowed games may feel slightly slower to respond. Microsoft doesn't document this setting, so a Windows update could change how it works.",
                Scope = FixScope.Machine,
                NeedsRestart = true,
                CanUndo = true,
                Changes = new[]
                {
                    new RegistryChange(RegRoot.LocalMachine, Places.DesktopManager, "OverlayTestMode", RegValue.Dword(5)),
                    new RegistryChange(RegRoot.LocalMachine, Places.GraphicsDrivers, "DisableOverlays", RegValue.Dword(1))
                }
            });

            List<RegistryChange> timeouts = new List<RegistryChange>();
            foreach (string name in Places.TimeoutValues)
                timeouts.Add(new RegistryChange(RegRoot.LocalMachine, Places.GraphicsDrivers, name, null));
            fixes.Add(new Fix
            {
                Id = FixIds.TimeoutReset,
                Title = "Restore the normal GPU timeout",
                What = "Removes changes another tool made to how Windows recovers a frozen GPU.",
                Note = "Microsoft says these settings are only for developing drivers.",
                Scope = FixScope.Machine,
                NeedsRestart = true,
                CanUndo = true,
                Changes = timeouts
            });

            fixes.Add(new Fix
            {
                Id = FixIds.SchedulingOff,
                Title = "Turn off GPU scheduling",
                What = "Gives GPU memory management back to Windows. It's a quick way to test whether scheduling causes the hangs.",
                Note = "Some frame generation features need GPU scheduling.",
                Scope = FixScope.Machine,
                NeedsRestart = true,
                CanUndo = true,
                Changes = new[]
                {
                    new RegistryChange(RegRoot.LocalMachine, Places.GraphicsDrivers, "HwSchMode", RegValue.Dword(1))
                }
            });

            fixes.Add(new Fix
            {
                Id = FixIds.SchedulingOn,
                Title = "Turn on GPU scheduling",
                What = "Lets the GPU manage its own memory, which can lower delay. Some frame generation features need it.",
                Note = "The gain is small and depends on the game. Turn it back off if anything gets less stable.",
                Scope = FixScope.Machine,
                NeedsRestart = true,
                CanUndo = true,
                Changes = new[]
                {
                    new RegistryChange(RegRoot.LocalMachine, Places.GraphicsDrivers, "HwSchMode", RegValue.Dword(2))
                }
            });

            fixes.Add(new Fix
            {
                Id = FixIds.KeepDriver,
                Title = "Stop Windows Update from replacing drivers",
                What = "Keeps the AMD driver you chose, instead of letting Windows Update install its own.",
                Note = "This covers all drivers from Windows Update, not only graphics, so you'd update those yourself.",
                Scope = FixScope.Machine,
                NeedsRestart = false,
                CanUndo = true,
                Changes = new[]
                {
                    new RegistryChange(RegRoot.LocalMachine, Places.UpdatePolicy, "ExcludeWUDriversInQualityUpdate", RegValue.Dword(1))
                }
            });

            fixes.Add(new Fix
            {
                Id = FixIds.GameModeOn,
                Title = "Turn on Game Mode",
                What = "Lets Windows give games priority and hold back updates while you play.",
                Note = "The gain depends on the game and how busy the PC is.",
                Scope = FixScope.User,
                NeedsRestart = false,
                CanUndo = true,
                Changes = new[]
                {
                    new RegistryChange(RegRoot.CurrentUser, Places.GameBar, "AutoGameModeEnabled", RegValue.Dword(1))
                }
            });

            fixes.Add(new Fix
            {
                Id = FixIds.RepairWindows,
                Title = "Repair Windows system files",
                What = "Runs Microsoft's own repair tools (DISM and SFC) to replace damaged Windows files.",
                Note = "This can take 10 to 30 minutes and uses Windows Update to fetch files. It can't be undone.",
                Scope = FixScope.Machine,
                NeedsRestart = false,
                CanUndo = false
            });

            return fixes.AsReadOnly();
        }
    }
}
