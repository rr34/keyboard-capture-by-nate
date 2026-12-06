# Keyboard Capture and video generator handoff

Open this project in VS Code on Windows and give the next coding session this
file and [README.md](README.md). This summarizes the final decisions from the
design discussion, including work that belongs in a separate video generator.

## Recorder decisions

- This is a local Windows desktop app for the user's own video production.
  Use C# and WinForms with Windows input and clipboard APIs. We initially
  considered Python, pynput, and PyInstaller, then chose C# for the Windows
  UI and OS integration.
- Start and Stop are manual in the first pass. Start waits one second, then
  waits for all keyboard keys to be released before starting the clock and
  taking the initial snapshots. The dashboard provides recording status,
  elapsed time, totals, an Open Log Folder button, and the 150 latest events,
  newest at the bottom. Keep the totals and recent events visible after Stop.
- Save each session to its own local JSON Lines file. Append throughout the
  recording and flush regularly. Use monotonic time for elapsed timestamps
  and keep a UTC start anchor. The live view is the main way to check activity
  as it happens.
- Record every key-down and key-up, and timestamp each auto-repeat separately.
  The earlier 250 ms hold threshold was dropped. Down/up pairs let the
  generator derive durations and recognize modifier chords such as Ctrl+V
  and Win+H even for quick taps. A held key produces one initial press, zero
  or more repeats, and one release. Five separate Space taps produce five
  initial presses and five releases.
- Show separate counts for presses, releases, auto-repeats, clipboard
  changes, foreground window switches, and title changes. Also show keys
  currently down. Presses minus releases should equal keys down when events
  are paired and the session started with all keys up. Stopping while holding
  a key is a valid boundary.
- Record the foreground app, window, and full title at Start and when they
  change, including title changes within the same window. Title capture is
  always on. The initial snapshot contributes to neither window counter.
- Record the current plain-text clipboard at Start, then timestamp each
  observed clipboard change. The initial snapshot is separate from the change
  count. Show the character count in the dashboard and write the full text to
  the file. Clipboard snapshots and paste shortcuts are independent events.
- The raw log is private and stays local. The user plans to clean up and delete
  it when it is no longer needed. Password detection and redaction were
  deferred. Any future AI-assisted workflow should receive only data that has
  already been stripped of sensitive intervals. An AI reviewing raw text
  would already have seen it.
- Mouse position and clicks are out of scope. The goal is to visualize typing
  and pasting. Exact reconstruction of edits after a mouse-driven caret move
  would require additional information.

## Deferred video-generator work

The recorder supplies keyboard, clipboard, and window events. The video
generator will receive those events and the OBS media as separate inputs.

- Visualize typing and paste actions. For a Ctrl+V chord, look up the clipboard
  text available at that timestamp, including the initial snapshot if nothing
  has been copied yet. Repeated pastes can refer to the same snapshot. Treat the
  matching text as what was available to paste. The destination app decides
  what actually gets inserted.
- To align the streams, make a series of irregular Space taps near the beginning
  after both recordings are running. Stay quiet around the marker. A rhythm
  like tap-tap, pause, tap, longer pause, tap-tap is easy to distinguish.
  Click **Record Sync Taps** before each sequence and **Stop Sync Taps** after
  it. Switching away from the recorder also closes the sequence. Read the
  Space `key_down` timestamps between the matching `sync_start` and `sync_end`
  lines. Logs without sync markers require locating the distinct Space
  key-downs in the keyboard stream.
- In the generator, extract the early microphone audio, initially about
  30 seconds, and detect candidate sharp onsets. Match the measured gaps
  between the logged key-downs to candidate audio onset times. Score the best
  match and its separation from alternatives. Show the proposed offset and
  provide a manual fallback for ambiguous matches or inaudible taps. The
  microphone track needs to retain the clicks through any noise suppression.
- This is deterministic timing-pattern matching. Whisper is a speech
  recognizer and is unnecessary for this job. FFmpeg for audio extraction
  and librosa, NumPy, or SciPy for onset detection and matching were discussed
  as possible generator tools. They are separate from the recorder build.
- With a beginning marker only, compute an offset, such as +3.200 seconds
  if a tap at 2.100 seconds in the keyboard timeline lands at 5.300 seconds
  in the video. With a second sync marker near the end of a long recording,
  measure relative clock drift and optionally fit
  `video_time = offset + keyboard_time × clock_scale`. Save the chosen
  correction with the video project. The recorder supports marking the
  ending sequence. Drift correction belongs in the generator.
- After the manual recorder has been used a few times, consider optional
  OBS-triggered start/stop through a local OBS WebSocket connection. The
  manual recorder can operate offline and needs no OBS integration.

## Windows build and test status

The project targets `net10.0-windows`. Install the .NET 10 **SDK** on the
machine that will compile, run the source, or publish it. A runtime alone
does not include the compiler and build tools. A self-contained published
folder carries the runtime for the recording PC.

The temporary Linux SDK download succeeded. The first WSL build then hit
`NU1301` because the sandbox denied network access to NuGet for the
Windows desktop targeting pack. After allowing that restore, the cross-build
completed with zero warnings and errors. If a separate Windows run showed
errors, those diagnostics still need to be checked on their own.

The first interactive test is still open. Copy the project folder to Windows,
run `dotnet --list-sdks` to confirm a 10.x SDK, then run `dotnet run` and
follow the [live test checklist](README.md#first-live-test). The WSL compile
did not exercise global hooks, clipboard access, or window tracking in a
Windows desktop session.
