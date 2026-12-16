using NextWin.Core.Apps;

namespace NextWin.Core.Phone;

/// <summary>
/// One inbound rule for the time of a phone session: this program, this port, the local network only. A rule left behind by
/// a crash is replaced at the next start. Needs administrator rights.
/// </summary>
public static class PhoneFirewall
{
    public const string RuleName = "nextwin phone backup";

    public static async Task<bool> OpenAsync(IProcessRunner runner, int port, string? program)
    {
        await CloseAsync(runner);
        var only = string.IsNullOrEmpty(program) ? "" : $" program=\"{program}\"";
        return await RunAsync(runner, $"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow protocol=TCP localport={port} remoteip=localsubnet{only}");
    }

    public static Task CloseAsync(IProcessRunner runner) => RunAsync(runner, $"advfirewall firewall delete rule name=\"{RuleName}\"");

    private static async Task<bool> RunAsync(IProcessRunner runner, string args)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            return await runner.RunAsync("netsh.exe", args, _ => { }, limit.Token) == 0;
        }
        catch (Exception e) when (e is OperationCanceledException or System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }
}
