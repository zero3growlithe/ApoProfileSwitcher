# Equalizer APO Profile Switcher

A tray application that switches Equalizer APO configurations by replacing the contents of
`config.txt` with one of your own preset files, and switches automatically when the Windows default
playback device changes — including the case where the internal speakers and the headphone jack share
ONE endpoint.

![icon](Assets/app.png)

## What it does

- **Profile list on a hotkey.** A configurable global hotkey opens a small dark window with every
  `.txt` file from your preset folder. Press `1`-`9`, `0` or `A`-`Z` to switch; press the same key
  again and the window hides back to the tray. `Esc` hides it too. Rows can also be clicked.
- **Automatic switching per device.** Every device Windows reports can be mapped to a profile. When
  the default output changes, the mapped profile is written to `config.txt`.
- **Shared speakers/headphones endpoint.** Laptops normally expose only one playback device and
  rename it when a jack is inserted. Mark that device as *Speakers and headphone jack on one device*
  and give it two profiles — the app decides from the jack signals which one applies.
- **Override, with or without remembering.** Picking a profile by hand always wins immediately. With
  *Remember a manually chosen profile for the current device* on, it is also stored as that device's
  profile and survives device switches and restarts. Turned off, the mapping takes over again the
  next time the device changes.
- **Compact profile rows** — one line per profile (hotkey badge, name, what the profile is bound
  to, ACTIVE marker), so around seventeen entries fit on screen at once.
- **One or two columns** — the `1 col` / `2 col` button in the profile list header switches the grid
  and remembers the choice in `settings.json`; there is also a checkbox in Settings. Two columns
  double the visible entries at 780 px wide.
- **Tray icon** (its own WinForms message loop, so it does not depend on the WPF window state)
  with the profile list, settings, the Equalizer APO editor and configurator, autostart, reload and
  exit.
- **Equalizer APO's own windows** are one click away: *Open Equalizer APO editor* starts
  `Editor.exe`, *Open configurator* starts `Configurator.exe`, both resolved from the configured
  config path. They inherit the app's elevated rights, which the editor needs.
- **Log file.** Everything that can fail is written to `%APPDATA%\ApoProfileSwitcher\log.txt`;
  **Settings → Open log** opens it. An unexpected crash shows the reason and the log path instead of
  disappearing silently.
- **Backups.** The previous `config.txt` is copied to a backups folder before every write (last 20
  are kept).

## Requirements

- Windows 10 or 11 (x64).
- [Equalizer APO](https://sourceforge.net/projects/equalizerapo/) installed, with the config file
  normally at `C:\Program Files\EqualizerAPO\config\config.txt`.
- Administrator rights: the app writes into the Equalizer APO install folder, so the executable is
  built with a `requireAdministrator` manifest. Windows asks once at launch.
- Either the self-contained build (no .NET needed) or the framework-dependent build plus the
  .NET 8 Desktop Runtime.

## First run

1. Start the executable, accept the UAC prompt. **Only one copy can run** — starting it again just
   brings the running one to the front.
2. A setup window asks for two paths: the Equalizer APO config file (**Detect** finds it in the usual
   Program Files locations) and your presets folder (**Create default folder** creates
   `%APPDATA%\ApoProfileSwitcher\Presets` and seeds three example presets in it). *Later* keeps the
   defaults; nothing is blocked.
3. The profile list opens. Press the hotkey (default `Ctrl+Alt+O`) — or double click the tray icon —
   any time later.
4. Open **Settings** to refine paths, device mappings, the hotkey and autostart.

The setup window appears once: `settings.json` remembers that it has been answered
(`IsConfigured`).

Put `portable.flag` next to the executable to keep `settings.json`, presets and backups in the
program folder instead of `%APPDATA%`.

## Profiles and hotkeys

Any `.txt` in the preset folder is a profile; the file name (without extension) is the profile name.
Files are ordered naturally (`02` before `10`), and the first 36 get hotkeys `1`-`9`, `0`, then
`A`-`Z`. Everything after that is reachable through the mouse or the tray menu.

A preset is a plain Equalizer APO config file, so it can use any command Equalizer APO understands:

```
Preamp: -6 dB
Filter 1: ON PK Fc 45 Hz Gain 6 dB Q 0.7
Filter 2: ON PK Fc 110 Hz Gain 4 dB Q 0.9
```

The whole file is copied, so `Device:` / `Include:` lines inside a preset work exactly as they do
when Equalizer APO loads the file itself.

## Device mappings

Select a device in **Settings → Devices** and choose one of:

- **No profile for this device** — nothing happens automatically for it.
- **Always use one profile** — the device's fixed profile.
- **Speakers and headphone jack on one device (detect the jack)** — one endpoint, two profiles.
- **This device IS the headphone endpoint** — Windows shows the headphones as their own device; the
  chosen profile applies whenever that device is the default output.

Resolution order for the current device: **saved override → device mapping → fallback profile.**
Nothing is written when none of them matches.

## Headphone jack detection on a shared endpoint

Windows has no single API for "is a plug in the jack". The app reads the endpoint properties that
drivers actually change and lets you tune which signals count:

1. **Device name keywords** (default: `headphone`, `headset`, `słuchawki`) — Realtek and most laptop
   drivers rename the endpoint to *Headphones* while a plug is inserted, and back to *Speakers* when
   it is pulled out.
2. **Endpoint form factor** — `PKEY_AudioEndpoint_FormFactor` reports `Headphones` (3) or
   `Headset` (5) on many drivers.
3. **Jack sub type** — `PKEY_AudioEndpoint_JackSubType` is a GUID some drivers only publish while a
   jack is connected. It is off by default because plenty of drivers publish it permanently.

**Settings → Headphone jack detection** shows a live diagnostics block with the exact values the app
sees for the current device (name, raw form factor, jack sub type, verdict and the internal context
key). If your laptop reports none of the signals, the app cannot tell the two states apart — the
diagnostics panel is the fastest way to find out, and the keyword list usually fixes it.

Because the two states are remembered separately, a saved override applies to speakers or to
headphones on their own.

## Run on Windows login

**Run on Windows login** (settings window, or the same entry in the tray menu) registers a scheduled
task (`schtasks /SC ONLOGON /RL HIGHEST`), which starts the app elevated at logon with no UAC
prompt. If task creation fails, the app falls back to the `HKCU\...\Run` key — that variant does
show a UAC prompt at logon, and the settings window says which one is active.

The logon entry starts the app with no switches: whether the profile list opens or the app goes
straight to the tray is decided by **Start hidden in the tray** in the settings. An older entry may
still carry `--tray`, which is honoured as "stay in the tray"; `--show` forces the list open.

## Data locations

| What | Where |
| --- | --- |
| Settings | `%APPDATA%\ApoProfileSwitcher\settings.json` (or next to the exe in portable mode) |
| Presets | `%APPDATA%\ApoProfileSwitcher\Presets` by default, editable in the settings |
| Config backups | `%APPDATA%\ApoProfileSwitcher\Backups` |
| Log | `%APPDATA%\ApoProfileSwitcher\log.txt` |

`settings.json` keeps the device mappings, overrides, hotkey and flags; deleting it resets the app
to defaults.

## Memory

A WPF process is not small, and most of what you see in Task Manager is the framework itself. The app
avoids what it can:

- **The profile window is created on the first show**, not at startup. The global hotkey lives on its
  own message-only window, so a tray-only session never pays for a window tree, its templates,
  effects and 36 row elements.
- **Hidden windows give their rows back** — the row elements are dropped when the list hides and are
  rebuilt when it is shown again.
- **Pages are handed back to Windows.** A few seconds after both windows are hidden (and right after
  startup when it starts in the tray) the app collects, compacts and calls `EmptyWorkingSet`. WPF
  never returns pages on its own, so without this the process keeps whatever it peaked at.
- **The background GC thread is off** and the GC runs in conserve mode (`ConcurrentGarbageCollection`
  off, `System.GC.ConserveMemory=5`).
- **Settings → diagnostics shows the live numbers** (working set + managed heap), and the tray menu
  has **Free memory now** for an immediate, forced trim.

Typical result: 45-70 MB working set while sitting in the tray (down from ~125 MB), rising while a
window is open and dropping again a few seconds after it is hidden.

## Troubleshooting

- **No tray icon on Windows 11** — Windows 11 puts new tray icons in the hidden overflow area
  first: click the `^` chevron next to the clock and drag the icon onto the taskbar. The app also
  writes `tray icon visible: True/False` and any failure to `log.txt`; if the tray cannot start at
  all, the window is shown instead so the app never becomes unreachable.
- **Settings window does not open** — the reason (with a stack trace) is in `log.txt`, and the app
  now shows it in a dialog instead of dying.
- **"Could not write the Equalizer APO config"** — the path is wrong, or the app lost its elevated
  rights. Check the config path in the settings; the app must run as administrator.
- **Hotkey does nothing** — another application owns the combination; Windows refuses the
  registration and the app shows a balloon at startup. Pick another combination in the settings.
- **The profile did not change** — press *Reload presets* after adding files, and check that the
  preset folder is the one the app reads (shown in the settings window).
- **Equalizer APO did not apply the new config** — Equalizer APO reloads `config.txt` on change; if
  it does not, its configurator is probably filtering devices, or the APO is disabled for that
  endpoint in the Equalizer APO Configurator.

## Building

The repository builds on GitHub Actions (`.github/workflows/build.yml`, `windows-latest`, .NET 8)
and publishes two artifacts per push:

- `ApoProfileSwitcher-win-x64` — self-contained single file.
- `ApoProfileSwitcher-win-x64-framework` — small, needs the .NET 8 Desktop Runtime.
