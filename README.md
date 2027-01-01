# AMD Driver Doctor

A free Windows app that checks your AMD graphics driver, finds the likely cause of screen flashes,
black screens and game crashes, and fixes what can be fixed safely.

![The app showing a PC whose GPU stopped responding 10 times, with a chart of faults per day and a list of fixes to choose from](docs/screenshot.png)

*The screenshot shows made-up sample data.*

## Download

Get `AMDDriverDoctor.exe` from the [latest release](../../releases/latest) and open it. There is
nothing to install.

- Made for 64-bit Windows 11. It should also run on Windows 10 version 1903 or later, but that hasn't
  been tested.
- Windows may say it "protected your PC", because the app isn't code-signed. Choose **More info**,
  then **Run anyway**. Every release is built from this source code by GitHub, and comes with a
  SHA-256 checksum so you can check your download.

## What it checks

- Which AMD card, driver and AMD Software version you have, and whether the driver is installed
  correctly and signed.
- Every time Windows had to reset your GPU in the last 60 days, and whether that started with a
  driver change.
- Games and apps that crashed inside AMD's driver.
- Whether Windows Update is replacing your driver.
- Blue screens, hardware errors, sudden power-offs and memory shortages, which can look like driver
  problems.
- Graphics settings that other tools changed, shader cache size and monitor refresh rates.

Windows doesn't record screen flashes or stutter, so the app asks what you're seeing.

## What it can fix

You choose which fixes to apply. The app explains why it suggests each one, and what the downside is.

| Fix | Helps with | Can be undone |
|---|---|---|
| Clear shader caches | Crashes, hangs, stutter | Not needed, they rebuild |
| Turn off multiplane overlay | Flashing, flicker, black screens | Yes |
| Restore the normal GPU timeout | Long freezes caused by tweak tools | Yes |
| Turn GPU scheduling on or off | Hangs, or frame generation that needs it | Yes |
| Stop Windows Update from replacing drivers | Drivers that change by themselves | Yes |
| Turn on Game Mode | Games competing with other programs | Yes |
| Repair Windows system files | Damaged Windows graphics files | No |

For a clean driver install, the app links to AMD's own download page and Cleanup Utility.

## What it can't fix

- **Bugs inside AMD's driver.** If a game keeps crashing at the same spot in the driver, the app
  tells you so. Only AMD or the game's developer can fix that.
- **Hardware problems**, such as an unstable overclock, a loose power cable or overheating. The app
  points to them when the evidence fits.

There are no "FPS boost" tweaks in here. Most of them do nothing, and some cause the crashes this
app looks for.

## Is it safe?

- Scanning changes nothing.
- Your settings are backed up before the first change. **Undo fixes** puts them back.
- If a change fails halfway, the app puts everything back by itself.
- It asks for administrator rights only when a fix needs them.
- The app itself never goes online and collects nothing. Only the Windows repair tools may fetch files
  from Microsoft.
- Saved reports leave out your name and folders.

Two fixes rely on settings Microsoft doesn't officially document for this use, or limits to some
editions. The app says so next to them:

- The values that turn off multiplane overlay are undocumented, so a Windows update could change how
  they work.
- Microsoft lists the setting that keeps Windows Update from replacing drivers for Pro, Enterprise
  and Education. It may do nothing on Windows Home.

## Build it yourself

You don't need to install anything. The scripts use the C# compiler that comes with Windows.

```powershell
powershell -ExecutionPolicy Bypass -File .\test.ps1
```

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

The app ends up in `build\AMDDriverDoctor.exe`. To save a report without opening the window, run
`AMDDriverDoctor.exe --report report.txt`.

The [design notes](docs/design.md) list every setting the app can change.

## Found a problem?

Open an issue and attach a report (**Save report** in the app). Read it before you post it.

## License

[MIT](LICENSE). This project isn't made or endorsed by AMD. AMD and Radeon are trademarks of Advanced
Micro Devices, Inc.
