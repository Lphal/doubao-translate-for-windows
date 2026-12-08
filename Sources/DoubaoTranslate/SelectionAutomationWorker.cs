using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DoubaoTranslate.Native;
using DoubaoTranslateCore;

namespace DoubaoTranslate;

/// <summary>在短生命周期的辅助进程中读取 UI Automation 选区。</summary>
internal static class SelectionAutomationWorker
{
    private const string WorkerArgument = "--selection-uia-worker";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private sealed record WorkerCapture(string Text, int Left, int Top, int Right, int Bottom);

    internal static bool IsWorkerRequest(string[] args) => args.Length > 0 && args[0] == WorkerArgument;

    internal static int Run(string[] args)
    {
        try
        {
            if (args.Length != 6 ||
                !long.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var window) ||
                !uint.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var processId) ||
                !int.TryParse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hasAnchor) ||
                !int.TryParse(args[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ||
                !int.TryParse(args[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) ||
                window == 0 || processId == 0 || hasAnchor is < 0 or > 1)
            {
                return 2;
            }

            var app = new SelectionReader.ForegroundApp(new IntPtr(window), processId, string.Empty);
            NativePoint? anchor = hasAnchor == 1 ? new NativePoint(x, y) : null;
            var capture = Task.Run(() => SelectionReader.CaptureUsingAutomation(app, anchor)).GetAwaiter().GetResult();
            var response = capture is { } selection
                ? new WorkerCapture(selection.Text, selection.Anchor.Left, selection.Anchor.Top, selection.Anchor.Right, selection.Anchor.Bottom)
                : null;
            using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
            output.Write(JsonSerializer.Serialize(response));
            return 0;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return 1;
        }
    }

    internal readonly record struct Result(SelectionCapture? Capture, bool Failed);

    internal static async Task<Result> CaptureAsync(
        SelectionReader.ForegroundApp app,
        NativePoint? anchor,
        CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            var executable = Environment.ProcessPath;
            if (string.IsNullOrEmpty(executable))
            {
                AppLog.Info("UI Automation 辅助进程启动失败：无法确定程序路径。");
                return new Result(null, true);
            }
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            }
            start.ArgumentList.Add(WorkerArgument);
            start.ArgumentList.Add(app.Window.ToInt64().ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add(app.ProcessId.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add(anchor.HasValue ? "1" : "0");
            start.ArgumentList.Add((anchor?.X ?? 0).ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add((anchor?.Y ?? 0).ToString(CultureInfo.InvariantCulture));

            using var process = new Process { StartInfo = start };
            var started = false;
            try
            {
                if (!process.Start())
                {
                    AppLog.Info("UI Automation 辅助进程启动失败。");
                    return new Result(null, true);
                }
                started = true;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(Timeout);
                var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                var output = await outputTask;
                cancellationToken.ThrowIfCancellationRequested();
                if (process.ExitCode != 0)
                {
                    AppLog.Info($"UI Automation 辅助进程异常退出，进程 {app.ProcessName}，退出码 0x{process.ExitCode:X8}。");
                    return new Result(null, true);
                }
                var capture = JsonSerializer.Deserialize<WorkerCapture>(output);
                if (capture is { } result &&
                    (string.IsNullOrWhiteSpace(result.Text) || TextMetrics.Count(result.Text) > 10_000))
                {
                    return new Result(null, true);
                }
                return new Result(capture is null ? null : new SelectionCapture(
                    capture.Text, new NativeRect(capture.Left, capture.Top, capture.Right, capture.Bottom)), false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                AppLog.Info($"UI Automation 辅助进程超时，进程 {app.ProcessName}，超时 {Timeout.TotalSeconds:F0} 秒。");
                return new Result(null, true);
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException or JsonException)
            {
                AppLog.Error("UI Automation 辅助进程失败", error);
                return new Result(null, true);
            }
            finally
            {
                try
                {
                    if (started && !process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1));
                    }
                }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception or TimeoutException)
                {
                    AppLog.Error("结束 UI Automation 辅助进程失败", error);
                }
            }
        }
        finally
        {
            Gate.Release();
        }
    }
}
