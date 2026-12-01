using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace KeyboardCapture;

internal sealed class RecorderForm : Form
{
    private const int RecentEventLimit = 150;
    private static readonly string LogFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KeyboardCapture", "Recordings");

    private readonly Button start = new() { Text = "Start", AutoSize = true };
    private readonly Button stop = new() { Text = "Stop", AutoSize = true, Enabled = false };
    private readonly Label status = new() { AutoSize = true, Text = "Ready" };
    private readonly Label currentWindow = new() { AutoSize = true, Text = "Window: —", MaximumSize = new(700, 0) };
    private readonly Label pressTotal = CreateCounter();
    private readonly Label releaseTotal = CreateCounter();
    private readonly Label repeatTotal = CreateCounter();
    private readonly Label keysDownTotal = CreateCounter();
    private readonly Label clipboardTotal = CreateCounter();
    private readonly Label focusTotal = CreateCounter();
    private readonly Label titleTotal = CreateCounter();
    private readonly ListBox recent = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 40 };
    private readonly Native.KeyboardCallback keyboardCallback;
    private readonly Native.WindowCallback windowCallback;
    private readonly Queue<(long Time, Native.KeyboardData Key)> pendingKeys = new();
    private readonly HashSet<(uint VirtualKey, uint ScanCode, bool Extended)> heldKeys = new();

    private nint keyboardHook, foregroundHook, titleHook;
    private bool clipboardListening;
    private StreamWriter? log;
    private long countdown, zero, lastFlush;
    private (nint Handle, uint ProcessId, string Title, string? App)? lastWindow;
    private uint? clipboardSequence;
    private long? clipboardPending;
    private long presses, releases, repeats, clipboardChanges, focusChanges, titleChanges;

    public RecorderForm()
    {
        Text = "Keyboard Capture";
        ClientSize = new(740, 390);
        MinimumSize = new(640, 380);
        AutoScaleMode = AutoScaleMode.Font;

        var openFolder = new Button { Text = "Open Log Folder", AutoSize = true };
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([start, stop, openFolder]);

        var totals = new TableLayoutPanel
        {
            ColumnCount = 4, RowCount = 2, AutoSize = true, Dock = DockStyle.Fill
        };
        for (int column = 0; column < totals.ColumnCount; column++)
            totals.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        totals.Controls.Add(pressTotal, 0, 0);
        totals.Controls.Add(releaseTotal, 1, 0);
        totals.Controls.Add(repeatTotal, 2, 0);
        totals.Controls.Add(keysDownTotal, 3, 0);
        totals.Controls.Add(clipboardTotal, 0, 1);
        totals.Controls.Add(focusTotal, 1, 1);
        totals.Controls.Add(titleTotal, 2, 1);

        var layout = new TableLayoutPanel
        {
            ColumnCount = 1, RowCount = 6, Padding = new Padding(12), Dock = DockStyle.Fill
        };
        for (int row = 0; row < 5; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(buttons, 0, 0);
        layout.Controls.Add(status, 0, 1);
        layout.Controls.Add(currentWindow, 0, 2);
        layout.Controls.Add(totals, 0, 3);
        layout.Controls.Add(new Label { Text = $"Most recent {RecentEventLimit} events", AutoSize = true }, 0, 4);
        layout.Controls.Add(recent, 0, 5);
        Controls.Add(layout);

        keyboardCallback = OnKeyboard;
        windowCallback = OnWindowChanged;
        start.Click += (_, _) => Guard(Arm);
        stop.Click += (_, _) => Guard(() => Finish("Stopped"));
        openFolder.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(LogFolder);
                Process.Start(new ProcessStartInfo(LogFolder) { UseShellExecute = true });
            }
            catch (Exception ex) { ShowError(ex); }
        };
        timer.Tick += (_, _) => Guard(Tick);
        UpdateTotals();
    }

    private void Arm()
    {
        keyboardHook = Native.SetWindowsHookEx(Native.LowLevelKeyboard, keyboardCallback,
            Native.GetModuleHandle(null), 0);
        if (keyboardHook == 0) throw new Win32Exception();

        countdown = Stopwatch.GetTimestamp();
        status.Text = "Starting in 1 second…";
        start.Enabled = false;
        stop.Enabled = true;
        timer.Start();
    }

    private void Tick()
    {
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

        Directory.CreateDirectory(LogFolder);
        DateTimeOffset utc = DateTimeOffset.UtcNow;
        string path = Path.Combine(LogFolder, $"{utc:yyyyMMdd-HHmmss-fff}Z-{Guid.NewGuid():N}.jsonl");
        var writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));

        recent.Items.Clear();
        pendingKeys.Clear();
        heldKeys.Clear();
        presses = releases = repeats = clipboardChanges = focusChanges = titleChanges = 0;
        lastWindow = null;
        clipboardSequence = null;
        zero = lastFlush = Stopwatch.GetTimestamp();
        log = writer;
        Record(zero, "session_start", "Recording started", new { version = 2, utc });
        CaptureWindow(Native.GetForegroundWindow(), zero, initial: true);
        clipboardPending = zero;
        CaptureClipboard();
        log.Flush();
        status.Text = "Recording  00:00:00";
        UpdateTotals();
    }

    private nint OnKeyboard(int code, nint message, nint data)
    {
        if (code == 0 && log is not null && message.ToInt32() is 0x100 or 0x101 or 0x104 or 0x105)
            pendingKeys.Enqueue((Stopwatch.GetTimestamp(), Marshal.PtrToStructure<Native.KeyboardData>(data)));
        return Native.CallNextHookEx(keyboardHook, code, message, data);
    }

    private void DrainKeys()
    {
        while (pendingKeys.TryDequeue(out var entry))
        {
            var key = entry.Key;
            bool extended = (key.Flags & 1) != 0;
            bool injected = (key.Flags & 0x10) != 0;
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
            Record(entry.Time, kind, $"{name} {action}", new
            {
                key = name, vk = key.VirtualKey, scanCode = key.ScanCode, extended, injected, matched
            });
        }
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

    private void Record(long timestamp, string type, string preview, object data)
    {
        long elapsedUs = Stopwatch.GetElapsedTime(zero, timestamp).Ticks / 10;
        log!.WriteLine(JsonSerializer.Serialize(new { elapsedUs, type, data }));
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
    }

    private void Finish(string label)
    {
        try
        {
            if (log is not null)
            {
                DrainKeys();
                if (clipboardPending is not null) CaptureClipboard();
                Record(Stopwatch.GetTimestamp(), "session_end", "Recording stopped",
                    new { keysDown = heldKeys.Count, clipboardPending = clipboardPending is not null });
                UpdateTotals();
            }
            status.Text = label;
        }
        finally { ReleaseResources(); }
    }

    private void ReleaseResources()
    {
        timer.Stop();
        if (keyboardHook != 0) Native.UnhookWindowsHookEx(keyboardHook);
        if (foregroundHook != 0) Native.UnhookWinEvent(foregroundHook);
        if (titleHook != 0) Native.UnhookWinEvent(titleHook);
        if (clipboardListening) Native.RemoveClipboardFormatListener(Handle);
        keyboardHook = foregroundHook = titleHook = 0;
        clipboardListening = false;
        clipboardPending = null;
        pendingKeys.Clear();
        start.Enabled = true;
        stop.Enabled = false;
        var writer = log;
        log = null;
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
}
