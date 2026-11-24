using System.Runtime.InteropServices;
using NextWin.Core.Tweaks;

namespace NextWin.Services;

/// <summary>Tells running programs (Explorer) that settings changed. Only sends a broadcast; never restarts anything.</summary>
public static class ShellNotify
{
    private static readonly IntPtr HwndBroadcast = new(0xffff);
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam,
        uint flags, uint timeout, out UIntPtr result);

    public static void AfterTweak(TweakEffect effect)
    {
        if (effect == TweakEffect.None) return;
        SendMessageTimeout(HwndBroadcast, WmSettingChange, UIntPtr.Zero, "ShellState", SmtoAbortIfHung, 1000, out _);
    }
}
