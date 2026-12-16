using System.Runtime.InteropServices;

namespace NextWin.Core.Backup;

/// <summary>Keeps Windows from going to sleep in the middle of a long copy; the screen may still turn off.</summary>
public static class KeepAwake
{
    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private static long _last = long.MinValue / 2;

    /// <summary>Restarts the sleep countdown. Cheap to call often: it acts at most every 20 seconds.</summary>
    public static void Touch()
    {
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _last) < 20_000) return;
        Interlocked.Exchange(ref _last, now);
        SetThreadExecutionState(1); // ES_SYSTEM_REQUIRED, once
    }
}
