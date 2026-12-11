using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace KeyboardCapture;

internal sealed class RecorderForm : Form
{
    private const int RecentEventLimit = 150;
    private const int SlowKeyDeliveryMs = 100;
    private const string NoKeyDeliverySamples = "Key delivery delay\nNo samples";
    private const string SyncButtonText = "Record Sync Taps";
    private const string SettingsKey = @"HKEY_CURRENT_USER\Software\KeyboardCapture";
    private const string LogFolderSetting = "LogFolder";
    private static readonly string DefaultLogFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KeyboardCapture", "Recordings");

    private readonly SpaceIgnoringButton start = new() { Text = "Start", AutoSize = true };
    private readonly SpaceIgnoringButton stop = new() { Text = "Stop", AutoSize = true, Enabled = false };
    private readonly SpaceIgnoringButton recordSync = new() { Text = SyncButtonText, AutoSize = true, Enabled = false };
    private readonly SpaceIgnoringButton setLogFolder = new() { Text = "Set Log Folder", AutoSize = true };
    private readonly SpaceIgnoringButton startShort = new() { Text = "Start Short", AutoSize = true, Enabled = false };
    private readonly SpaceIgnoringButton endShort = new() { Text = "End Short", AutoSize = true, Enabled = false };
    private readonly SpaceIgnoringButton saveShortStart = new() { Text = "Stop Timer Keep Start", AutoSize = true, Enabled = false };
    private readonly SpaceIgnoringButton discardShort = new() { Text = "Discard Short", AutoSize = true, Enabled = false };
    private readonly Label shortIndicator = new()
    {
        ForeColor = Color.Red, TextAlign = ContentAlignment.MiddleCenter, Size = new(16, 23),
        Anchor = AnchorStyles.Left, Margin = Padding.Empty
    };
    private readonly Label shortStatus = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly TextBox testInput = new() { Dock = DockStyle.Fill, AccessibleName = "Test typing" };
    private readonly Label status = new() { AutoSize = true, Text = "Ready" };
    private readonly Label syncReminder = new() { AutoSize = true };
    private readonly Label currentWindow = new() { AutoSize = true, Text = "Window: —", MaximumSize = new(700, 0) };
    private readonly Label pressTotal = CreateCounter();
    private readonly Label releaseTotal = CreateCounter();
    private readonly Label repeatTotal = CreateCounter();
    private readonly Label keysDownTotal = CreateCounter();
    private readonly Label clipboardTotal = CreateCounter();
    private readonly Label focusTotal = CreateCounter();
    private readonly Label titleTotal = CreateCounter();
    private readonly Label eventTotal = CreateCounter();
    private readonly Label keyDeliveryDelay = CreateCounter();
    private readonly ListBox recent = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 40 };
    private readonly Native.WindowCallback windowCallback;
    private readonly HashSet<(uint VirtualKey, uint ScanCode, bool Extended)> heldKeys = new();

    private KeyboardHook? keyboardCapture;
    private nint foregroundHook, titleHook;
    private bool clipboardListening;
    private string logFolder = LoadLogFolder();
    private StreamWriter? log;
    private long countdown, zero, lastFlush;
    private (nint Handle, uint ProcessId, string Title, string? App)? lastWindow;
    private uint? clipboardSequence;
    private long? clipboardPending;
    private long presses, releases, repeats, clipboardChanges, focusChanges, titleChanges;
    private long loggedEvents;
    private int peakKeyDeliveryMs;
    private int syncSequence;
    private int? syncTapCount;
    private long? shortStarted;
    private int shortSequence;

    public RecorderForm()
    {
        Text = "Keyboard Capture";
        ClientSize = new(840, 490);
        MinimumSize = new(640, 380);
        AutoScaleMode = AutoScaleMode.Font;

        var openFolder = new SpaceIgnoringButton { Text = "Open Log Folder", AutoSize = true };
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([start, stop, recordSync, openFolder, setLogFolder]);

        var shortControls = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        shortControls.Controls.AddRange([startShort, endShort, saveShortStart, discardShort, shortIndicator, shortStatus]);

        var clearTestInput = new SpaceIgnoringButton { Text = "Clear Text Box", AutoSize = true };
        var testArea = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, AutoSize = true, Dock = DockStyle.Fill };
        testArea.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        testArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        testArea.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        testArea.Controls.Add(new Label { Text = "Test typing", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        testArea.Controls.Add(testInput, 1, 0);
        testArea.Controls.Add(clearTestInput, 2, 0);

        var totals = new TableLayoutPanel
        {
            ColumnCount = 5, RowCount = 2, AutoSize = true, Dock = DockStyle.Fill
        };
        for (int column = 0; column < totals.ColumnCount; column++)
            totals.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
        totals.Controls.Add(pressTotal, 0, 0);
        totals.Controls.Add(releaseTotal, 1, 0);
        totals.Controls.Add(repeatTotal, 2, 0);
        totals.Controls.Add(keysDownTotal, 3, 0);
        totals.Controls.Add(clipboardTotal, 0, 1);
        totals.Controls.Add(focusTotal, 1, 1);
        totals.Controls.Add(titleTotal, 2, 1);
        totals.Controls.Add(eventTotal, 3, 1);
        totals.Controls.Add(keyDeliveryDelay, 4, 0);
        totals.SetRowSpan(keyDeliveryDelay, 2);
        keyDeliveryDelay.Text = NoKeyDeliverySamples;

        var layout = new TableLayoutPanel
        {
            ColumnCount = 1, RowCount = 9, Padding = new Padding(12), Dock = DockStyle.Fill
        };
        for (int row = 0; row < 8; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(buttons, 0, 0);
        layout.Controls.Add(status, 0, 1);
        layout.Controls.Add(syncReminder, 0, 2);
        layout.Controls.Add(shortControls, 0, 3);
        layout.Controls.Add(testArea, 0, 4);
        layout.Controls.Add(currentWindow, 0, 5);
        layout.Controls.Add(totals, 0, 6);
        layout.Controls.Add(new Label { Text = $"Most recent {RecentEventLimit} events", AutoSize = true }, 0, 7);
        layout.Controls.Add(recent, 0, 8);
        Controls.Add(layout);

        windowCallback = OnWindowChanged;
        start.Click += (_, _) => Guard(Arm);
        stop.Click += (_, _) => Guard(() => Finish("Stopped"));
        recordSync.Click += (_, _) => Guard(ToggleSync);
        startShort.Click += (_, _) => BeginShort();
        endShort.Click += (_, _) => Guard(EndShort);
        saveShortStart.Click += (_, _) => Guard(SaveShortStart);
        discardShort.Click += (_, _) => ClearShort("Short discarded");
        setLogFolder.Click += (_, _) => ChooseLogFolder();
        clearTestInput.Click += (_, _) =>
        {
            testInput.Clear();
            testInput.Focus();
        };
        openFolder.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(logFolder);
                Process.Start(new ProcessStartInfo(logFolder) { UseShellExecute = true });
            }
            catch (Exception ex) { ShowError(ex); }
        };
        timer.Tick += (_, _) => Guard(Tick);
        UpdateTotals();
    }

    private static string LoadLogFolder()
    {
        try
        {
            if (Registry.GetValue(SettingsKey, LogFolderSetting, null) is string folder &&
                Path.IsPathFullyQualified(folder))
                return folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { }
        return DefaultLogFolder;
    }

    private void ChooseLogFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose where to save keyboard capture logs.",
            UseDescriptionForTitle = true,
            SelectedPath = logFolder
        };
        try
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            Registry.SetValue(SettingsKey, LogFolderSetting, dialog.SelectedPath, RegistryValueKind.String);
            logFolder = dialog.SelectedPath;
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Arm()
    {
        keyboardCapture = new KeyboardHook(Handle);

        countdown = Stopwatch.GetTimestamp();
        testInput.Focus();
        status.Text = "Starting in 1 second…";
        start.Enabled = false;
        stop.Enabled = true;
        setLogFolder.Enabled = false;
        timer.Start();
    }

    private void Tick()
    {
        if (keyboardCapture?.HasFailed == true)
        {
            Finish("Stopped");
            return;
        }
        long now = Stopwatch.GetTimestamp();
        if (log is null)
        {
            if (Stopwatch.GetElapsedTime(countdown, now) < TimeSpan.FromSeconds(1)) return;
            for (int key = 8; key < 255; key++)
            {
                if ((Native.GetAsyncKeyState(key) & 0x8000) == 0) continue;
                status.Text = "Release all keys to begin";
                return;
            }
            BeginSession();
            return;
        }

        DrainKeys();
        if (clipboardPending is not null) CaptureClipboard();
        if (Stopwatch.GetElapsedTime(lastFlush, now) >= TimeSpan.FromMilliseconds(250))
        {
            log.Flush();
            lastFlush = now;
        }
        status.Text = $"Recording  {Stopwatch.GetElapsedTime(zero, now):hh\\:mm\\:ss}";
        UpdateShortTimer(now);
        UpdateTotals();
    }

    private void BeginSession()
    {
        foregroundHook = Native.SetWinEventHook(Native.Foreground, Native.Foreground, 0, windowCallback, 0, 0, 0);
        if (foregroundHook == 0) throw new Win32Exception();
        titleHook = Native.SetWinEventHook(Native.NameChange, Native.NameChange, 0, windowCallback, 0, 0, 0);
        if (titleHook == 0) throw new Win32Exception();
        clipboardListening = Native.AddClipboardFormatListener(Handle);
        if (!clipboardListening) throw new Win32Exception();

        Directory.CreateDirectory(logFolder);
        DateTimeOffset fileUtc = DateTimeOffset.UtcNow;
        string path = Path.Combine(logFolder, $"keyboard-capture-{fileUtc:yyyyMMdd-HHmmss-fff}Z-{Guid.NewGuid():N}.jsonl");
        var writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));

        recent.Items.Clear();
        heldKeys.Clear();
        presses = releases = repeats = clipboardChanges = focusChanges = titleChanges = 0;
        loggedEvents = 0;
        peakKeyDeliveryMs = 0;
        keyDeliveryDelay.Text = NoKeyDeliverySamples;
        syncSequence = 0;
        shortSequence = 0;
        lastWindow = null;
        clipboardSequence = null;
        zero = lastFlush = keyboardCapture!.StartCapture();
        DateTimeOffset utc = DateTimeOffset.UtcNow;
        log = writer;
        Record(zero, "session_start", "Recording started", new { version = 2, utc });
        CaptureWindow(Native.GetForegroundWindow(), zero, initial: true);
        clipboardPending = zero;
        CaptureClipboard();
        log.Flush();
        status.Text = "Recording  00:00:00";
        syncReminder.Text = "Record the start sync taps sequence.";
        recordSync.Enabled = true;
        ClearShort("");
        UpdateTotals();
    }

    private void BeginShort()
    {
        long now = Stopwatch.GetTimestamp();
        shortStarted = now;
        UpdateShortButtons();
        UpdateShortTimer(now);
    }

    private void EndShort()
    {
        long ended = keyboardCapture!.GetBoundary();
        DrainKeys(ended);
        int sequence = ++shortSequence;
        long? startElapsedUs = shortStarted is { } started ? ElapsedMicroseconds(started) : null;
        string label = startElapsedUs is null ? $"Short {sequence} look-back saved" : $"Short {sequence} saved";
        Record(ended, "short_end", label, new { sequence, startElapsedUs });
        ClearShort(label);
    }

    private void SaveShortStart()
    {
        if (shortStarted is not { } started) return;
        int sequence = ++shortSequence;
        string label = $"Short {sequence} start saved";
        Record(started, "short_start", label, new { sequence });
        ClearShort(label);
    }

    private void ClearShort(string label)
    {
        shortStarted = null;
        shortIndicator.Text = "";
        shortStatus.Text = label;
        UpdateShortButtons();
    }

    private void UpdateShortButtons()
    {
        bool recording = log is not null;
        bool active = shortStarted is not null;
        startShort.Enabled = recording && !active;
        endShort.Enabled = recording;
        saveShortStart.Enabled = discardShort.Enabled = recording && active;
    }

    private void UpdateShortTimer(long now)
    {
        if (shortStarted is not { } started) return;
        TimeSpan elapsed = Stopwatch.GetElapsedTime(started, now);
        shortStatus.Text = $"Short in progress  {(long)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";
        shortIndicator.Text = elapsed.Ticks / (TimeSpan.TicksPerSecond / 2) % 2 == 0 ? "\u25CF" : "";
    }

    private void ToggleSync()
    {
        long boundary = keyboardCapture!.GetBoundary();
        bool wasSyncing = syncTapCount is not null;
        DrainKeys(boundary);
        if (wasSyncing)
        {
            FinishSync(boundary, "button");
            return;
        }

        syncTapCount = 0;
        UpdateSyncButton();
        testInput.Focus();
    }

    private void FinishSync(long timestamp, string reason)
    {
        if (syncTapCount is not { } tapCount) return;
        if (tapCount > 0)
        {
            Record(timestamp, "sync_end", $"Sync sequence {syncSequence} saved ({tapCount} taps)",
                new { sequence = syncSequence, completed = true, tapCount, reason });
            syncReminder.Text = "Remember to record the ending sync sequence before stopping video.";
        }
        syncTapCount = null;
        UpdateSyncButton();
    }

    private void UpdateSyncButton()
    {
        bool active = syncTapCount is not null;
        recordSync.Text = active ? "Stop Sync Taps" : SyncButtonText;
        recordSync.BackColor = active ? SystemColors.Highlight : SystemColors.Control;
        recordSync.ForeColor = active ? SystemColors.HighlightText : SystemColors.ControlText;
        recordSync.UseVisualStyleBackColor = !active;
    }

    private void DrainKeys(long? boundary = null)
    {
        if (keyboardCapture is not { } hook) return;
        long through = boundary ?? hook.GetBoundary();
        int? latestDelayMs = null;
        int delayedEvents = 0;
        int maxDelayMs = 0;
        long slowestReceived = 0;
        while (hook.TryReadThrough(through, out var entry))
        {
            if (entry.OutsideRecorder && syncTapCount is not null) FinishSync(entry.Time, "focus_lost");

            var key = entry.Key;
            bool extended = (key.Flags & 1) != 0;
            bool injected = (key.Flags & 0x10) != 0;
            if (!injected)
            {
                // Both Windows timestamps are 32-bit uptime values that can wrap.
                int delayMs = Math.Max(0, unchecked((int)(entry.ReceivedTick - key.Time)));
                latestDelayMs = delayMs;
                peakKeyDeliveryMs = Math.Max(peakKeyDeliveryMs, delayMs);
                if (delayMs >= SlowKeyDeliveryMs)
                {
                    delayedEvents++;
                    if (delayMs > maxDelayMs)
                    {
                        maxDelayMs = delayMs;
                        slowestReceived = entry.Time;
                    }
                }
            }
            var id = (key.VirtualKey, key.ScanCode, extended);
            string kind;
            string action;
            bool? matched = null;
            if ((key.Flags & 0x80) != 0)
            {
                matched = heldKeys.Remove(id);
                releases++;
                (kind, action) = ("key_up", "up");
            }
            else if (heldKeys.Add(id))
            {
                presses++;
                (kind, action) = ("key_down", "down");
            }
            else
            {
                repeats++;
                (kind, action) = ("key_repeat", "repeat");
            }
            string name = ((Keys)key.VirtualKey).ToString();
            if (kind == "key_down" && key.VirtualKey == (uint)Keys.Space && syncTapCount is { } tapCount)
            {
                if (tapCount == 0)
                {
                    syncSequence++;
                    Record(entry.Time, "sync_start", $"Sync sequence {syncSequence} started", new { sequence = syncSequence });
                }
                syncTapCount = tapCount + 1;
            }

            Record(entry.Time, kind, $"{name} {action}", new
            {
                key = name, vk = key.VirtualKey, scanCode = key.ScanCode, extended, injected, matched
            });
        }

        if (latestDelayMs is { } latest)
            keyDeliveryDelay.Text = $"Key delivery delay\nLatest {latest} ms\nPeak {peakKeyDeliveryMs} ms";
        if (delayedEvents > 0)
            Record(slowestReceived, "keyboard_delivery_delay", $"Key delivery delayed ({maxDelayMs} ms peak)",
                new { delayedEvents, maxDelayMs, thresholdMs = SlowKeyDeliveryMs });
    }

    private void OnWindowChanged(nint hook, uint kind, nint window, int objectId, int childId, uint thread, uint time)
    {
        if (log is null || window == 0 || objectId != 0 || childId != 0) return;
        if (kind == Native.NameChange &&
            (lastWindow?.Handle != window || window != Native.GetForegroundWindow())) return;

        long timestamp = Stopwatch.GetTimestamp();
        Guard(() =>
        {
            DrainKeys();
            CaptureWindow(window, timestamp);
            UpdateTotals();
        });
    }

    private void CaptureWindow(nint window, long timestamp, bool initial = false)
    {
        var titleBuffer = new StringBuilder(Math.Max(256, Native.GetWindowTextLength(window) + 1));
        Native.GetWindowText(window, titleBuffer, titleBuffer.Capacity);
        Native.GetWindowThreadProcessId(window, out uint processId);
        string title = titleBuffer.ToString();
        bool sameWindow = lastWindow?.Handle == window && lastWindow?.ProcessId == processId;
        if (sameWindow && lastWindow?.Title == title) return;

        string? app = null;
        if (lastWindow is { } last && last.ProcessId == processId)
        {
            app = last.App;
        }
        else if (processId != 0)
        {
            try
            {
                using var process = Process.GetProcessById((int)processId);
                app = process.ProcessName;
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        }

        lastWindow = (window, processId, title, app);
        string name = Preview(title.Length != 0 ? title : app ?? "—");
        currentWindow.Text = $"Window: {name}";

        string type;
        string label;
        if (initial)
        {
            (type, label) = ("window_initial", "Initial window");
        }
        else if (sameWindow)
        {
            titleChanges++;
            (type, label) = ("window_title_change", "Title changed");
        }
        else
        {
            focusChanges++;
            (type, label) = ("window_focus_change", "Focus switched");
        }

        Record(timestamp, type, $"{label}: {name}",
            new { handle = window.ToInt64(), processId, app, title });
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == Native.ClipboardUpdate && log is not null)
        {
            long timestamp = Stopwatch.GetTimestamp();
            Guard(() =>
            {
                DrainKeys();
                clipboardPending ??= timestamp;
                CaptureClipboard();
                UpdateTotals();
            });
        }
        base.WndProc(ref message);
    }

    private void CaptureClipboard()
    {
        uint sequence = Native.GetClipboardSequenceNumber();
        if (clipboardSequence == sequence)
        {
            clipboardPending = null;
            return;
        }

        string? text;
        try
        {
            var content = Clipboard.GetDataObject();
            text = content?.GetData(DataFormats.UnicodeText) as string
                ?? content?.GetData(DataFormats.Text) as string;
        }
        catch (ExternalException)
        {
            return;
        }
        if (sequence != Native.GetClipboardSequenceNumber()) return;

        bool initial = clipboardSequence is null;
        long timestamp = clipboardPending ?? Stopwatch.GetTimestamp();
        clipboardPending = null;
        clipboardSequence = sequence;
        if (!initial) clipboardChanges++;
        string label = initial ? "Initial clipboard" : "Clipboard changed";
        Record(timestamp, initial ? "clipboard_initial" : "clipboard_change",
            text is null ? $"{label} · no text" : $"{label} · {text.Length} characters",
            new { sequence, text });
    }

    private long ElapsedMicroseconds(long timestamp) => Stopwatch.GetElapsedTime(zero, timestamp).Ticks / 10;

    private void Record(long timestamp, string type, string preview, object data)
    {
        long elapsedUs = ElapsedMicroseconds(timestamp);
        log!.WriteLine(JsonSerializer.Serialize(new { elapsedUs, type, data }));
        loggedEvents++;
        if (recent.Items.Count == RecentEventLimit) recent.Items.RemoveAt(0);
        string seconds = (elapsedUs / 1_000_000d).ToString("0.000", CultureInfo.InvariantCulture);
        recent.Items.Add($"{seconds}s   {preview}");
        recent.TopIndex = recent.Items.Count - 1;
    }

    private static string Preview(string title)
    {
        string line = title.Replace('\r', ' ').Replace('\n', ' ');
        return line.Length > 100 ? line[..100] + "…" : line;
    }

    private static Label CreateCounter() => new()
    {
        AutoSize = true,
        Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.FixedSingle,
        TextAlign = ContentAlignment.MiddleCenter,
        Padding = new Padding(4)
    };

    private void UpdateTotals()
    {
        pressTotal.Text = $"Presses\n{presses}";
        releaseTotal.Text = $"Releases\n{releases}";
        repeatTotal.Text = $"Repeats\n{repeats}";
        keysDownTotal.Text = $"Keys down\n{heldKeys.Count}";
        clipboardTotal.Text = $"Clipboard changes\n{clipboardChanges}";
        focusTotal.Text = $"Focus switches\n{focusChanges}";
        titleTotal.Text = $"Title changes\n{titleChanges}";
        eventTotal.Text = $"Total logged events\n{loggedEvents}";
    }

    private void Finish(string label)
    {
        timer.Stop();
        try
        {
            keyboardCapture?.Stop();
            if (log is not null)
            {
                DrainKeys(long.MaxValue);
                if (clipboardPending is not null) CaptureClipboard();
                long stopped = Stopwatch.GetTimestamp();
                DateTimeOffset utc = DateTimeOffset.UtcNow;
                FinishSync(stopped, "recording_stopped");
                SaveShortStart();
                Record(stopped, "session_end", "Recording stopped",
                    new { utc, keysDown = heldKeys.Count, clipboardPending = clipboardPending is not null });
                UpdateTotals();
            }
            keyboardCapture?.ThrowIfFailed();
            status.Text = label;
        }
        finally { ReleaseResources(); }
    }

    private void ReleaseResources()
    {
        timer.Stop();
        keyboardCapture?.Dispose();
        keyboardCapture = null;
        if (foregroundHook != 0) Native.UnhookWinEvent(foregroundHook);
        if (titleHook != 0) Native.UnhookWinEvent(titleHook);
        if (clipboardListening) Native.RemoveClipboardFormatListener(Handle);
        foregroundHook = titleHook = 0;
        clipboardListening = false;
        clipboardPending = null;
        syncReminder.Text = "";
        syncTapCount = null;
        UpdateSyncButton();
        recordSync.Enabled = false;
        start.Enabled = true;
        stop.Enabled = false;
        setLogFolder.Enabled = true;
        var writer = log;
        log = null;
        ClearShort(shortStarted is null ? shortStatus.Text : "");
        writer?.Dispose();
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            try { ReleaseResources(); }
            catch (IOException) { }
            status.Text = "Recording stopped due to an error";
            ShowError(ex);
        }
    }

    private void ShowError(Exception error) =>
        MessageBox.Show(this, error.Message, "Keyboard Capture", MessageBoxButtons.OK, MessageBoxIcon.Error);

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (syncTapCount is not null)
        {
            Guard(() =>
            {
                long boundary = keyboardCapture!.GetBoundary();
                DrainKeys(boundary);
                FinishSync(boundary, "focus_lost");
            });
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (!e.Cancel) Guard(() => Finish("Stopped"));
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        timer.Dispose();
        base.OnFormClosed(e);
    }

    private sealed class SpaceIgnoringButton : Button
    {
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space)
                e.SuppressKeyPress = true;
            else
                base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space)
                e.Handled = true;
            else
                base.OnKeyUp(e);
        }
    }
}
