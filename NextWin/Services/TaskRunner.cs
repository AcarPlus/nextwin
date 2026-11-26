using System.Diagnostics;
using System.Globalization;
using System.Text;
using NextWin.Infrastructure;
using NextWin.Models;

namespace NextWin.Services;

public sealed class TaskRunner
{
    public static Encoding Resolve(OutputEncodingKind kind) => kind switch
    {
        OutputEncodingKind.Utf8 => new UTF8Encoding(false),
        OutputEncodingKind.Unicode => new UnicodeEncoding(false, false),
        _ => Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage)
    };

    /// <summary>Runs tasks sequentially. Must be awaited from the UI thread so status updates stay on it.</summary>
    public async Task RunAsync(
        IReadOnlyList<MaintenanceTask> tasks,
        OutputSink sink,
        string reportDir,
        Func<MaintenanceTask, Task<bool>> confirmContinue,
        Action<MaintenanceTask, int, int> onProgress,
        CancellationToken ct)
    {
        var loc = Loc.Instance;
        bool stop = false;

        for (int i = 0; i < tasks.Count; i++)
        {
            var task = tasks[i];
            if (stop || ct.IsCancellationRequested)
            {
                task.Status = RunStatus.Skipped;
                continue;
            }

            onProgress(task, i + 1, tasks.Count);
            task.Status = RunStatus.Running;
            task.ExitCode = null;
            sink.Write("");
            sink.Write($"=== {loc[task.TitleKey]} ({DateTime.Now:HH:mm:ss}) ===");
            if (task.Action != null)
            {
                StepOutcome outcome;
                try { outcome = await task.Action(sink, ct); }
                catch (OperationCanceledException) { outcome = StepOutcome.Failed; }
                catch (Exception ex) { sink.Write("! " + ex.Message); outcome = StepOutcome.Failed; }
                task.Status = ct.IsCancellationRequested ? RunStatus.Cancelled : outcome switch
                {
                    StepOutcome.Succeeded => RunStatus.Succeeded,
                    StepOutcome.Skipped => RunStatus.Skipped,
                    StepOutcome.StopRun => RunStatus.Cancelled,
                    _ => RunStatus.Failed
                };
                if (outcome == StepOutcome.StopRun) stop = true;
                else if (task.Status == RunStatus.Failed && task.AskContinueOnFailure && !await confirmContinue(task)) stop = true;
                continue;
            }

            if (task.IsReport) sink.BeginCapture();

            bool failed = false;
            int taskCode = 0;
            foreach (var step in task.Steps)
            {
                if (ct.IsCancellationRequested) break;
                if (step.Condition != null && !step.Condition())
                {
                    sink.Write($"--- {step.FileName} {loc["StepSkipped"]}");
                    continue;
                }
                var args = step.Arguments.Replace("{reportdir}", reportDir);
                if (task.Steps.Count > 1) sink.Write($"--- {step.FileName} {args} ---".Replace("  ", " "));

                int code = await RunStepAsync(step.FileName, args, Resolve(step.OutputEncoding), sink, ct);
                bool ok = code == 0 || step.OkExitCodes?.Contains(code) == true;
                if (!ok)
                {
                    failed = true;
                    if (taskCode == 0) taskCode = code;
                }
            }

            if (task.IsReport)
            {
                var text = sink.EndCapture();
                if (!ct.IsCancellationRequested) SaveReport(text, reportDir, sink);
            }

            task.ExitCode = taskCode;
            sink.Write(loc.Format("ExitCodeLine", taskCode));
            task.Status = ct.IsCancellationRequested ? RunStatus.Cancelled
                : failed ? RunStatus.Failed : RunStatus.Succeeded;

            if (task.Status == RunStatus.Failed && task.AskContinueOnFailure && !await confirmContinue(task))
                stop = true;
        }
    }

    private static void SaveReport(string text, string dir, OutputSink sink)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"nextwin-report-{DateTime.Now:yyyyMMdd-HHmm}.txt");
            File.WriteAllText(file, text, new UTF8Encoding(true));
            sink.Write(Loc.Instance.Format("ReportSaved", file));
        }
        catch (Exception ex)
        {
            sink.Write("! " + ex.Message);
        }
    }

    private static async Task<int> RunStepAsync(string file, string args, Encoding enc, OutputSink sink, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = file,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = enc,
            StandardErrorEncoding = enc
        };
        using var p = new Process { StartInfo = psi };
        try
        {
            p.Start();
        }
        catch (Exception ex)
        {
            sink.Write("! " + ex.Message);
            return -1;
        }

        try { p.StandardInput.Close(); } catch { /* process may have exited already */ }

        using var reg = ct.Register(() =>
        {
            try { if (!p.HasExited) p.Kill(true); } catch { /* already gone */ }
        });

        var pumps = Task.WhenAll(
            Task.Run(() => PumpAsync(p.StandardOutput, sink)),
            Task.Run(() => PumpAsync(p.StandardError, sink)));

        await p.WaitForExitAsync();
        // Grandchildren may keep the pipes open; do not wait forever after the main process exits.
        await Task.WhenAny(pumps, Task.Delay(5000));
        return p.ExitCode;
    }

    /// <summary>Splits the stream on \n, \r and \r\n; a bare \r ends a (possibly progress) line.</summary>
    private static async Task PumpAsync(StreamReader reader, OutputSink sink)
    {
        var buf = new char[4096];
        var line = new StringBuilder();
        bool lastCr = false, crEmpty = false;
        int crCount = 0; // CR CR LF (sfc, dism) is a single line break
        int n;
        while ((n = await reader.ReadAsync(buf, 0, buf.Length)) > 0)
        {
            for (int i = 0; i < n; i++)
            {
                char c = buf[i];
                if (c == '\r')
                {
                    if (line.Length > 0) { sink.Write(line.ToString()); line.Clear(); crEmpty = false; }
                    else crEmpty = true;
                    lastCr = true;
                    crCount++;
                }
                else if (c == '\n')
                {
                    if (lastCr)
                    {
                        if (crEmpty && crCount < 2) sink.Write("");
                        lastCr = false;
                        crEmpty = false;
                        crCount = 0;
                    }
                    else
                    {
                        sink.Write(line.ToString());
                        line.Clear();
                    }
                }
                else
                {
                    lastCr = false;
                    crEmpty = false;
                    crCount = 0;
                    line.Append(c);
                }
            }
        }
        if (line.Length > 0) sink.Write(line.ToString());
    }
}
