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
        // Explorer windows, the taskbar and the app colour mode each listen for their own area name.
        foreach (var area in new[] { "ShellState", "TraySettings", "ImmersiveColorSet" })
            SendMessageTimeout(HwndBroadcast, WmSettingChange, UIntPtr.Zero, area, SmtoAbortIfHung, 1000, out _);
    }
}
