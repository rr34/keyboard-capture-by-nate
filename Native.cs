using System.Runtime.InteropServices;
using System.Text;

namespace KeyboardCapture;

internal static class Native
{
    internal const int LowLevelKeyboard = 13;
    internal const int ClipboardUpdate = 0x031D;
    internal const uint Foreground = 0x0003;
    internal const uint NameChange = 0x800C;
    internal const uint AllInput = 0x1CFF;
    internal const uint InputAvailable = 0x0004;
    internal const uint RemoveMessage = 0x0001;

    internal delegate nint KeyboardCallback(int code, nint message, nint data);
    internal delegate void WindowCallback(nint hook, uint kind, nint window,
        int objectId, int childId, uint thread, uint time);

    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyboardData
    {
        internal uint VirtualKey;
        internal uint ScanCode;
        internal uint Flags;
        internal uint Time;
        internal nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ThreadMessage
    {
        internal nint Window;
        internal uint Id;
        internal nuint WParam;
        internal nint LParam;
        internal uint Time;
        internal int X;
        internal int Y;
        internal uint Private;
    }

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern uint MsgWaitForMultipleObjectsEx(uint count, in nint handles, uint milliseconds,
        uint wakeMask, uint flags);

    [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
    internal static extern bool PeekMessage(out ThreadMessage message, nint window, uint min, uint max, uint flags);

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    internal static extern nint DispatchMessage(in ThreadMessage message);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    internal static extern nint SetWindowsHookEx(int id, KeyboardCallback callback, nint module, uint thread);

    [DllImport("user32.dll")]
    internal static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    internal static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    internal static extern nint GetModuleHandle(string? name);

    [DllImport("kernel32.dll")]
    internal static extern uint GetTickCount();

    [DllImport("user32.dll")]
    internal static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern nint SetWinEventHook(uint first, uint last, nint module,
        WindowCallback callback, uint process, uint thread, uint flags);

    [DllImport("user32.dll")]
    internal static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetWindowText(nint window, StringBuilder title, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetWindowTextLength(nint window);

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool AddClipboardFormatListener(nint window);

    [DllImport("user32.dll")]
    internal static extern bool RemoveClipboardFormatListener(nint window);

    [DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();
}
