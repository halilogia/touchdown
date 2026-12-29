using System.Runtime.InteropServices;

namespace Touchdown;

/// <summary>
/// Notices what the user does with the mouse and keyboard: Esc, Esc twice, Tab as an answer, and any other use. Input sent by the agent
/// itself does not count.
/// </summary>
internal sealed class UserInput : IDisposable
{
    private const uint InjectedKey = 0x10, InjectedMouse = 0x1;
    private const uint Tab = 0x09, WmQuit = 0x0012;
    private static readonly int[] Modifiers = [0x10, 0x11, 0x12, 0x5B, 0x5C]; // Shift, Ctrl, Alt, both Windows keys
    private const int DoublePress = 1000; // milliseconds between the two Esc presses that stop a task
    private const int Nudge = 30; // a bumped desk moves the mouse a few pixels
    private readonly Native.HookProc _keyProc, _mouseProc;
    private readonly Action _escape, _stop, _touched;
    private readonly Func<bool> _approve;
    private IntPtr _keyHook, _mouseHook;
    private uint _threadId;
    private int _disposed;
    private bool _escapeDown, _tabDown, _tabTaken;
    private long _lastEscape, _lastMove, _lastTouch;
    private Native.Point _from;

    /// <param name="approve">Called for a plain Tab. When it returns true, the key was an answer and reaches no other program.</param>
    public UserInput(Action escape, Action stop, Action touched, Func<bool> approve)
    {
        (_escape, _stop, _touched, _approve) = (escape, stop, touched, approve);
        (_keyProc, _mouseProc) = (OnKey, OnMouse);
        using var ready = new ManualResetEventSlim();
        bool hooked = false;
        new Thread(() =>
        {
            _threadId = Native.GetCurrentThreadId();
            var module = Native.GetModuleHandle(null);
            _keyHook = Native.SetWindowsHookEx(13, _keyProc, module, 0);
            _mouseHook = Native.SetWindowsHookEx(14, _mouseProc, module, 0);
            hooked = _keyHook != IntPtr.Zero && _mouseHook != IntPtr.Zero;
            if (!hooked)
            {
                UnhookAll();
                ready.Set();
                return;
            }
            ready.Set();
            try
            {
                while (Native.GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
            }
            finally
            {
                UnhookAll();
            }
        }) { IsBackground = true, Name = "User input" }.Start();
        ready.Wait();
        if (!hooked) throw new InvalidOperationException(T("Acil durdurma tuşu kurulamadı.", "The emergency stop key could not be set up."));
    }

    private void UnhookAll()
    {
        if (_keyHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_keyHook); _keyHook = IntPtr.Zero; }
        if (_mouseHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        uint tid = _threadId;
        if (tid != 0) Native.PostThreadMessage(tid, WmQuit, IntPtr.Zero, IntPtr.Zero);
    }

    private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var key = Marshal.PtrToStructure<Native.KeyboardHook>(lParam);
            bool down = wParam is 0x100 or 0x104;
            if ((key.flags & InjectedKey) != 0) { }
            else if (key.vkCode == 0x1B)
            {
                if (down && !_escapeDown)
                {
                    long now = Environment.TickCount64;
                    if (now - _lastEscape < DoublePress) { _lastEscape = 0; ThreadPool.QueueUserWorkItem(_ => _stop()); }
                    else { _lastEscape = now; ThreadPool.QueueUserWorkItem(_ => _escape()); }
                }
                _escapeDown = down;
            }
            else if (key.vkCode == Tab && TakeTab(down)) return 1;
            else if (down && IsWork(key.vkCode, Native.IsKeyDown(0x11))) Touch();
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    /// <summary>True when this Tab belongs to an approval. Holding the key down answers only once.</summary>
    private bool TakeTab(bool down)
    {
        if (down && !_tabDown) _tabTaken = !Modifiers.Any(Native.IsKeyDown) && _approve();
        _tabDown = down;
        return _tabTaken;
    }

    /// <summary>Not work: modifier keys alone, sound and media keys, and the program's own shortcut.</summary>
    internal static bool IsWork(uint key, bool ctrl) =>
        key is not (0x10 or 0x11 or 0x12 or 0x14 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5) or (>= 0xAD and <= 0xB7)) && !(key == 0x20 && ctrl);

    private IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var mouse = Marshal.PtrToStructure<Native.MouseHook>(lParam);
            if ((mouse.flags & InjectedMouse) == 0)
            {
                long now = Environment.TickCount64;
                if (wParam != 0x200) Touch();
                else if (now - _lastMove > 400) _from = mouse.pt;
                else if (Math.Abs(mouse.pt.X - _from.X) + Math.Abs(mouse.pt.Y - _from.Y) > Nudge) Touch();
                if (wParam == 0x200) _lastMove = now;
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private void Touch()
    {
        // The mouse reports hundreds of moves a second; a few are enough.
        long now = Environment.TickCount64;
        if (now - _lastTouch < 100) return;
        _lastTouch = now;
        ThreadPool.QueueUserWorkItem(_ => _touched());
    }
}
