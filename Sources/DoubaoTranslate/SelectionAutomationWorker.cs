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
    private const string WarmWorkerArgument = "--selection-uia-worker-warm";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly object WarmupLock = new();
    private static Task<Process?>? warmWorker;
    private static bool warmupEnabled;

    private sealed record WorkerCapture(string Text, int Left, int Top, int Right, int Bottom, long AutomationMilliseconds = 0);

    internal static bool IsWorkerRequest(string[] args) =>
        args.Length > 0 && (args[0] == WorkerArgument || args[0] == WarmWorkerArgument);

    internal static int Run(string[] args)
    {
        try
        {
            if (args.Length == 1 && args[0] == WarmWorkerArgument)
            {
                var request = Console.ReadLine();
                if (request is null)
                {
                    return 0;
                }
                return Run((WorkerArgument + " " + request).Split(' '));
            }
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
            var started = Stopwatch.GetTimestamp();
            var capture = Task.Run(() => SelectionReader.CaptureUsingAutomation(app, anchor)).GetAwaiter().GetResult();
            var response = capture is { } selection
                ? new WorkerCapture(selection.Text, selection.Anchor.Left, selection.Anchor.Top, selection.Anchor.Right, selection.Anchor.Bottom,
                    (long)FrameworkCompat.GetElapsedTime(started).TotalMilliseconds)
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

    internal static void StartWarmup()
    {
        lock (WarmupLock)
        {
            warmupEnabled = true;
            warmWorker ??= Task.Run(StartWorker);
        }
    }

    internal static void StopWarmup()
    {
        Task<Process?>? worker;
        lock (WarmupLock)
        {
            warmupEnabled = false;
            worker = warmWorker;
            warmWorker = null;
        }
        if (worker is not null)
        {
            _ = worker.ContinueWith(task =>
            {
                if (task.Status == TaskStatus.RanToCompletion && task.Result is { } process)
                {
                    try { process.StandardInput.Close(); }
                    catch (Exception error) when (error is IOException or InvalidOperationException) { }
                    process.Dispose();
                }
            }, TaskScheduler.Default);
        }
    }

    private static Process? StartWorker()
    {
        try
        {
            var executable = Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrEmpty(executable)) return null;
            var start = new ProcessStartInfo(executable)
            {
                Arguments = WarmWorkerArgument,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            return Process.Start(start);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException)
        {
            AppLog.Error("UI Automation 辅助进程启动失败", error);
            return null;
        }
    }

    internal static async Task<Result> CaptureAsync(
        SelectionReader.ForegroundApp app,
        NativePoint? anchor,
        CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            Task<Process?> workerTask;
            lock (WarmupLock)
            {
                workerTask = warmWorker ?? Task.Run(StartWorker);
                warmWorker = warmupEnabled ? Task.Run(StartWorker) : null;
            }
            var processInstance = await workerTask;
            if (processInstance is null)
            {
                return new Result(null, true);
            }
            var request = string.Join(" ", new[]
            {
                app.Window.ToInt64().ToString(CultureInfo.InvariantCulture),
                app.ProcessId.ToString(CultureInfo.InvariantCulture),
                anchor.HasValue ? "1" : "0",
                (anchor?.X ?? 0).ToString(CultureInfo.InvariantCulture),
                (anchor?.Y ?? 0).ToString(CultureInfo.InvariantCulture)
            });

            using var process = processInstance;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(Timeout);
                var outputTask = process.StandardOutput.ReadToEndAsync();
                cancellationToken.ThrowIfCancellationRequested();
                await process.StandardInput.WriteLineAsync(request);
                process.StandardInput.Close();
                await Task.Run(() => { while (!process.WaitForExit(100)) timeout.Token.ThrowIfCancellationRequested(); }, timeout.Token);
                var output = await outputTask;
                cancellationToken.ThrowIfCancellationRequested();
                if (process.ExitCode != 0)
                {
                    AppLog.Info($"UI Automation 辅助进程异常退出，进程 {app.ProcessName}，退出码 0x{process.ExitCode:X8}。");
                    return new Result(null, true);
                }
                var capture = JsonSerializer.Deserialize<WorkerCapture>(output);
                if (capture is { AutomationMilliseconds: >= 500 })
                {
                    AppLog.Info($"UI Automation 实际查询耗时 {capture.AutomationMilliseconds} ms，进程 {app.ProcessName}。");
                }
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
                    if (!process.HasExited)
                    {
                        process.Kill();
                        await Task.Run(() => process.WaitForExit(1000));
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
