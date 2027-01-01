# AMD Driver Doctor: design

Approved in conversation on 2027-01-01.

## Intent

People with AMD Radeon cards get screen flashes, black screens and game crashes, and cannot tell
whether the cause is the driver, a Windows setting, a damaged cache or the hardware. AMD Driver
Doctor reads what Windows already recorded, explains it in plain words, and applies the fixes that
can be applied safely.

It cannot repair bugs inside AMD's own driver. When the evidence points there, it says so.

## Goals

- Show the installed GPU, driver version, Adrenalin version and driver health.
- Show real graphics faults and game crashes, and whether they line up with a driver change.
- Offer fixes for screen flashes, crashes and performance. The user picks which to apply.
- Back up every setting before changing it, and undo it on request.
- Ship as one `.exe` with nothing else to install.

## Non-goals and anti-goals

- No silent driver downloads. Driver installs go through AMD's own site.
- No "FPS boost" registry tweaks without evidence behind them.
- No hiding hangs by raising the GPU timeout. Microsoft says end users and apps should not set
  those values, so the app only removes leftovers that other tools set.
- No telemetry and no network access.

## Approaches considered

| Approach | Trade-off |
|---|---|
| **C# on the .NET Framework built into Windows (picked)** | One small exe, nothing to install, proper UI. Limited to C# 5 if built with the in-box compiler. |
| PowerShell script | Easiest to read, but script policy blocks it for many people and the UI is poor. |
| C# on modern .NET | Newer language, but needs a runtime install or an exe of 70 MB or more. |

## Fixes

| Id | Change | Scope | Undo |
|---|---|---|---|
| `overlay-off` | `HKLM\SOFTWARE\Microsoft\Windows\Dwm` `OverlayTestMode`=5 and `HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers` `DisableOverlays`=1 | machine | yes |
| `timeout-reset` | Delete `TdrLevel`, `TdrDelay`, `TdrDdiDelay`, `TdrLimitCount`, `TdrLimitTime`, `TdrDebugMode` overrides | machine | yes |
| `scheduling-on` / `scheduling-off` | `HwSchMode`=2 / 1 | machine | yes |
| `keep-driver` | `HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate` `ExcludeWUDriversInQualityUpdate`=1 | machine | yes |
| `repair-windows` | `DISM /RestoreHealth`, then `sfc /scannow` | machine | no (repair) |
| `game-mode-on` | `HKCU\Software\Microsoft\GameBar` `AutoGameModeEnabled`=1 | user | yes |
| `clear-cache` | Empty the AMD and DirectX shader cache folders | user | no (they rebuild) |

Both overlay values are undocumented by Microsoft. The names were confirmed present in
`dwmcore.dll` and `dxgkrnl.sys` on Windows 11. The app tells the user this.

## Safety rules

1. The app runs without administrator rights. Only machine-scope fixes start an elevated copy, and
   that copy accepts fix ids from the built-in catalog, never raw registry paths.
2. The backup is on disk before the first value changes. A failed change rolls the batch back.
3. Undo only writes values the catalog manages, so an edited backup file cannot be used to write
   anywhere else.
4. Undo leaves a value alone if something else changed it after the fix. If a later run of fixes
   changed the same value, that run has to be undone first.
5. Cache clearing only touches a fixed list of folders and never follows links out of them.
6. Every probe can fail on its own. The scan then says what it could not check.

## Evidence rules

- Windows logs the same fault repeatedly, so reports are counted once by report id, and reports
  within a few minutes of each other count as one incident.
- Only codes Microsoft documents as `VIDEO_*` count as graphics faults. AMD's own reports add detail
  to one, but never count alone.
- If the event log does not reach back the full 60 days, the app says how far it does reach.
- Screen flashes leave no log entry, so the app asks what the user is seeing.
