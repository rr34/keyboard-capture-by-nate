# Keyboard Capture

A local Windows keyboard recorder for video production. The first version starts
and stops manually. It tracks keyboard input, foreground window titles and
plain-text clipboard snapshots. The dashboard shows session totals and the 150
most recent records.

## Build and run on Windows

Copy this project folder to Windows and open it in VS Code or PowerShell.
Install the .NET 10 SDK on the computer doing the build, then run from the
project folder:

```powershell
dotnet run
```

If coming from WSL, run `wslpath -w "$PWD"` in the source folder for the
path to open in Windows File Explorer. Copy the project as a folder. This
README carries the log format and test checklist into a fresh coding session.
See [HANDOFF.md](HANDOFF.md) for the design decisions and deferred video
generator work.

## Publish a Windows executable

Run the publish command from the folder containing `KeyboardCapture.csproj`.
The build machine needs the .NET 10 SDK. The first publish may download
dependencies from NuGet. The published app includes the .NET runtime.

### Single executable

For Windows on Intel or AMD (x64), run the following.

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded -o publish\win-x64
```

For Windows on Arm64, run the following.

```powershell
dotnet publish -c Release -r win-arm64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded -o publish\win-arm64
```

Copy `KeyboardCapture.exe` from `publish\win-x64` or `publish\win-arm64` to
your desktop and double-click it.

### Folder-based publish

To publish the executable and its files as a folder, choose the command for
the target PC.

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -o publish\folder\win-x64
dotnet publish -c Release -r win-arm64 --self-contained true -o publish\folder\win-arm64
```

Launch `KeyboardCapture.exe` from the output folder. Keep the whole folder
together when moving it to another PC.

## First live test

1. Copy dummy text before starting. Press Start and hold a key through the
   one-second countdown. The app should wait for you to release it and then
   show the initial clipboard and foreground window.
2. Type in two Windows apps. Tap Space five times, then hold Backspace through
   several repeats and release it. Check that repeats count separately and the
   keys-down count returns to zero. Try Ctrl+V and confirm the modifier and V
   each have down and up events.
3. Switch between two windows and check that Focus switches increments. Change
   tabs within one browser window and check that a new title increments Title
   changes only. Copy new text and confirm the clipboard counter increments.
   Paste the same content twice and confirm the shortcuts are visible with the
   clipboard still current.
4. Click Open Log Folder and check that the file grows while recording. Stop
   and verify that the totals remain visible and further typing adds no events.

## Log format

Every session creates a JSON Lines file under
`%LOCALAPPDATA%\KeyboardCapture\Recordings`. Each line has
`elapsedUs` (monotonic microseconds since start), `type`, and `data`.
The writer flushes about four times per second and again on Stop.

- `session_start` provides the format version and UTC anchor.
- `key_down`, `key_repeat`, and `key_up` include the virtual key and scan
  code. A release reports whether the recorder saw a matching down. Use the
  down and up timestamps to derive hold duration.
- `window_initial` records the foreground window at Start. In version 2,
  `window_focus_change` records a different window coming to the foreground
  and `window_title_change` records a new title for the same foreground
  window. All three include the window handle, full title, and available
  process details. Version 1 used `window_change` for both changes.
- `clipboard_initial` and `clipboard_change` contain a clipboard sequence
  number and the full plain text, or null when no text is present. A clipboard
  read can be retried if Windows has it locked. Use timestamps to align
  records. A retried snapshot can be appended after newer events.
- `session_end` reports the number of keys still held at Stop and whether
  a clipboard read was still pending.

Clipboard snapshots describe the available text. A paste shortcut can be
matched against the snapshots later. Mouse events, OBS automation and
audio alignment are outside this version.
