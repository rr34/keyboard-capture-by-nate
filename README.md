# Keyboard Capture

A local Windows keyboard recorder for video production. The first version starts
and stops manually. It tracks keyboard input, foreground window titles and
plain-text clipboard snapshots. The dashboard shows session totals and the 150
most recent records.

The keyboard hook runs on a dedicated thread so dashboard updates, clipboard
reads, and log writes can proceed separately from receiving keystrokes. **Stop**
ends the hook and saves its queued keystrokes before closing the session log.

**Key delivery delay** shows the latest and peak time from a Windows keyboard
event's timestamp to the recorder receiving it. The values update as keyboard
events arrive and stay visible after Stop. The session log groups delays of
100 ms or more, so you can review them after a livestream. Injected keys are
excluded from this metric because they can carry a caller-provided timestamp.

## Mark shorts while livestreaming

Once Keyboard Capture is recording, click **Start Short** to mark the beginning.
A blinking red dot and a separate elapsed timer show that a short is in progress.
The timer continues while you work in other apps.

- **End Short** saves both boundaries if the timer is running. You can also
  click it on its own after an unplanned short to save an end marker and choose
  the beginning later in your video editor.
- **Stop Timer Keep Start** stops the timer and saves just the beginning. Stopping
  Keyboard Capture with an active short also saves its beginning.
- **Discard Short** clears the timer and saves no short marker.

Saved markers are numbered within each session and appear in the recent events
list and the session log. Use their timestamps to find and title the clips
later in your editing workflow.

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

For Windows on Intel or AMD (x64), run the following.

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded
```

For Windows on Arm64, run the following.

```powershell
dotnet publish -c Release -r win-arm64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded
```

Both commands write directly to `publish/`. Pick the executable for your PC
by the architecture in its filename, such as
`KeyboardCapture-0.2.0-73e9d69-win-x64.exe` or
`KeyboardCapture-0.2.0-73e9d69-win-arm64.exe`. A build without Git metadata
has a name like `KeyboardCapture-0.2.0-win-x64.exe`.

## Versions

Set `VersionPrefix` in `KeyboardCapture.csproj` when preparing a release.
Use `0.2.1` for a fix or small polish, or `0.3.0` for the next feature release.
Commit the changes before publishing so the Git hash identifies the source you
built. You can tag the release commit with `git tag v0.2.0` to find it later.
In Windows, right-click the executable and open **Properties > Details** to
see its product version. When Git metadata is available, that field includes
the full commit hash.

## First live test

1. Copy dummy text before starting. Press Start and hold a key through the
   one-second countdown. The app should wait for you to release it and then
   show the initial clipboard and foreground window.
2. When the start sync reminder appears, click **Record Sync Taps**. The app
   focuses **Test typing** and highlights **Stop Sync Taps**. Make your Space
   taps in an irregular rhythm, then click **Stop Sync Taps**. Try another
   sequence and switch to another app to verify that it closes automatically.
   Check that Space leaves the buttons alone even when one has focus. Use
   Clear Text Box to reset it. Type in two Windows apps, hold Backspace through
   several repeats, then release it. Check that repeats count separately and
   the keys-down count returns to zero. Try Ctrl+V and confirm the modifier and
   V each have down and up events.
3. Switch between two windows and check that Focus switches increments. Change
   tabs within one browser window and check that a new title increments Title
   changes only. Copy new text and confirm the clipboard counter increments.
   Paste the same content twice and confirm the shortcuts are visible with the
   clipboard still current.
4. Click Open Log Folder and check that the file grows while recording. Use
   **Record Sync Taps** again for the ending sequence before stopping video.
   You can mark additional sequences during the same recording.
5. Start a short, switch apps for a few seconds, and return to verify the short
   timer kept running. Click **End Short** twice to save a bounded short followed
   by a look-back. Try **Stop Timer Keep Start** and **Discard Short** on separate starts.
   Start one more short and stop Keyboard Capture. Check that the log contains
   four saved short markers and that the controls reset for the next session.
   The session totals should remain visible, and further typing should add no
   events. Total logged events should match the number of JSON Lines records.

## Log format

Every session creates a JSON Lines file with a filename beginning with
`keyboard-capture-`. The default folder is
`%LOCALAPPDATA%\KeyboardCapture\Recordings`. Use **Set Log Folder** between
recordings to choose a different location. The app remembers your choice
and uses it for **Open Log Folder** as well. Each line has
`elapsedUs` (monotonic microseconds since start), `type`, and `data`.
The writer flushes about four times per second and again on Stop.

- `session_start` provides the format version and the computer's UTC time at
  the start of the recording (`data.utc`).
- `key_down`, `key_repeat`, and `key_up` include the virtual key and scan
  code. A release reports whether the recorder saw a matching down. Use the
  down and up timestamps to derive hold duration.
- `keyboard_delivery_delay` summarizes slow keyboard events processed together.
  `data.delayedEvents` counts events at or above `data.thresholdMs`, and
  `data.maxDelayMs` is the longest delay in that group. `elapsedUs` marks when
  the recorder received that event. This measures delivery of events the
  recorder received. It cannot measure events that never arrived or determine
  the cause of a delay.
- `sync_start` marks the first Space press after using **Record Sync Taps**.
  `sync_end` is written when you click **Stop Sync Taps**, switch away from
  Keyboard Capture, or stop the recording. Both records carry a matching
  `data.sequence` number. Read the `elapsedUs` values on the Space `key_down`
  lines between the markers to match the taps against audio. The `sync_end`
  record reports the tap count and why the sequence ended. Empty sequences
  produce no markers.
- `short_end` uses `elapsedUs` as the end of the short. `data.startElapsedUs`
  is the beginning of a bounded short, or null for a look-back whose beginning
  will be chosen later. `data.sequence` identifies the short within the session.
- `short_start` stores a start-only marker. Its `elapsedUs` is the original
  **Start Short** timestamp and `data.sequence` identifies the short. The app
  writes the record when the start is saved, so its timestamp may precede
  earlier lines in the file. A pending or discarded short has no saved record.
- `window_initial` records the foreground window at Start. In version 2,
  `window_focus_change` records a different window coming to the foreground
  and `window_title_change` records a new title for the same foreground
  window. All three include the window handle, full title, and available
  process details. Version 1 used `window_change` for both changes.
- `clipboard_initial` and `clipboard_change` contain a clipboard sequence
  number and the full plain text, or null when no text is present. A clipboard
  read can be retried if Windows has it locked. Use timestamps to align
  records. A retried snapshot can be appended after newer events.
- `session_end` reports the computer's UTC time at the end of the recording
  (`data.utc`), the number of keys still held, and whether a clipboard read
  was still pending.

Clipboard snapshots describe the available text. A paste shortcut can be
matched against the snapshots later. Mouse events, OBS automation and
audio alignment are outside this version.
