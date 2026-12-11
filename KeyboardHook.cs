using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace KeyboardCapture;

internal sealed class KeyboardHook : IDisposable
{
    internal readonly record struct KeyEvent(long Time, uint ReceivedTick, Native.KeyboardData Key, bool OutsideRecorder);

    private readonly nint recorderWindow;
    private readonly Native.KeyboardCallback callback;
    private readonly ConcurrentQueue<KeyEvent> pending = new();
    private readonly object captureGate = new();
    private readonly EventWaitHandle stopSignal = new(false, EventResetMode.ManualReset);
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread thread;
    private bool capturing;
    private Exception? failure;

    internal bool HasFailed => Volatile.Read(ref failure) is not null;

    internal KeyboardHook(nint recorderWindow)
    {
        this.recorderWindow = recorderWindow;
        callback = OnKeyboard;
        thread = new Thread(Run) { IsBackground = true, Name = "Keyboard hook" };
        try
        {
            thread.Start();
            started.Task.GetAwaiter().GetResult();
        }
        catch
        {
            if (thread.IsAlive) thread.Join();
            stopSignal.Dispose();
            throw;
        }
    }

    internal long StartCapture()
    {
        lock (captureGate)
        {
            long timestamp = Stopwatch.GetTimestamp();
            capturing = true;
            return timestamp;
        }
    }

    internal long GetBoundary()
    {
        // Let any callback already timestamping an event publish it before marking the boundary.
        lock (captureGate) return Stopwatch.GetTimestamp();
    }

    internal bool TryReadThrough(long boundary, out KeyEvent entry)
    {
        if (pending.TryPeek(out entry) && entry.Time <= boundary)
            return pending.TryDequeue(out entry);
        return false;
    }

    internal void ThrowIfFailed()
    {
        if (Volatile.Read(ref failure) is { } error)
            throw new InvalidOperationException($"The keyboard hook stopped unexpectedly. {error.Message}", error);
    }

    internal void Stop()
    {
        stopSignal.Set();
        thread.Join();
    }

    public void Dispose()
    {
        Stop();
        stopSignal.Dispose();
    }

    private void Run()
    {
        nint hook = 0;
        try
        {
            hook = Native.SetWindowsHookEx(Native.LowLevelKeyboard, callback, Native.GetModuleHandle(null), 0);
            if (hook == 0) throw new Win32Exception();
            started.SetResult();

            nint stopHandle = stopSignal.SafeWaitHandle.DangerousGetHandle();
            while (true)
            {
                uint result = Native.MsgWaitForMultipleObjectsEx(1, in stopHandle, uint.MaxValue,
                    Native.AllInput, Native.InputAvailable);
                if (result == 0) return;
                if (result != 1) throw new Win32Exception();

                // PeekMessage dispatches sent hook callbacks even when there is no posted message.
                if (Native.PeekMessage(out var message, 0, 0, 0, Native.RemoveMessage))
                    Native.DispatchMessage(in message);
            }
        }
        catch (Exception ex)
        {
            Volatile.Write(ref failure, ex);
            started.TrySetException(ex);
        }
        finally
        {
            if (hook != 0) Native.UnhookWindowsHookEx(hook);
        }
    }

    private nint OnKeyboard(int code, nint message, nint data)
    {
        if (code == 0 && message.ToInt32() is 0x100 or 0x101 or 0x104 or 0x105)
        {
            lock (captureGate)
            {
                if (capturing)
                {
                    long timestamp = Stopwatch.GetTimestamp();
                    uint receivedTick = Native.GetTickCount();
                    var key = Marshal.PtrToStructure<Native.KeyboardData>(data);
                    bool outsideRecorder = Native.GetForegroundWindow() != recorderWindow;
                    pending.Enqueue(new(timestamp, receivedTick, key, outsideRecorder));
                }
            }
        }
        // CallNextHookEx ignores its hook handle argument.
        return Native.CallNextHookEx(0, code, message, data);
    }
}
