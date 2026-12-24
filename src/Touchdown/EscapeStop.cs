using System.Runtime.InteropServices;

namespace Touchdown;

/// <summary>Calls back when the user presses Esc, and separately when Esc is pressed twice quickly. Esc sent by the agent itself does not count.</summary>
internal sealed class EscapeStop
{
    private const uint Injected = 0x10;
    private readonly Native.HookProc _proc;
    private readonly Action _once, _stop;
    private bool _down;
    private long _last;

    public EscapeStop(Action once, Action stop)
    {
        _once = once;
        _stop = stop;
        _proc = Handle;
        using var ready = new ManualResetEventSlim();
        bool hooked = false;
        new Thread(() =>
        {
            hooked = Native.SetWindowsHookEx(13, _proc, Native.GetModuleHandle(null), 0) != IntPtr.Zero;
            ready.Set();
            while (hooked && Native.GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
        }) { IsBackground = true, Name = "Esc" }.Start();
        ready.Wait();
        if (!hooked) throw new InvalidOperationException(T("Acil durdurma tuşu kurulamadı.", "The emergency stop key could not be set up."));
    }

    private IntPtr Handle(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var key = Marshal.PtrToStructure<Native.KeyboardHook>(lParam);
            if (key.vkCode == 0x1B && (key.flags & Injected) == 0)
            {
                bool down = wParam is 0x100 or 0x104;
                if (down && !_down)
                {
                    long now = Environment.TickCount64;
                    if (now - _last < 700) { _last = 0; ThreadPool.QueueUserWorkItem(_ => _stop()); }
                    else { _last = now; ThreadPool.QueueUserWorkItem(_ => _once()); }
                }
                _down = down;
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }
}
