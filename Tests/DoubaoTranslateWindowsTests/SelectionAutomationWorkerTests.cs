using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using DoubaoTranslate;
using Xunit;

namespace DoubaoTranslateWindowsTests;

public sealed class SelectionAutomationWorkerTests
{
    [Fact]
    public void WorkerResponseCanDeserializeTextAndCoordinates()
    {
        var responseType = typeof(App).Assembly.GetType("DoubaoTranslate.SelectionAutomationWorker+WorkerCapture", throwOnError: true)!;
        var response = JsonSerializer.Deserialize("{\"Text\":\"你好\",\"Left\":10,\"Top\":20,\"Right\":30,\"Bottom\":40}", responseType);

        Assert.NotNull(response);
        Assert.Equal("你好", responseType.GetProperty("Text")!.GetValue(response));
        Assert.Equal(30, responseType.GetProperty("Right")!.GetValue(response));
    }

    [Fact]
    public async Task WorkerRejectsStaleWindowWithoutStartingApplication()
    {
        var executable = Path.ChangeExtension(typeof(App).Assembly.Location, ".exe");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.Arguments = "--selection-uia-worker 1 1 0 0 0";

        using var process = Process.Start(start)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync();
            Assert.True(await Task.Run(() => process.WaitForExit(15000)), "Worker timed out");
            var error = await process.StandardError.ReadToEndAsync();
            Assert.True(process.ExitCode == 0, $"Worker exit {process.ExitCode}: {error}");
            Assert.Equal("null", await output);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }

    [Fact]
    public async Task PrewarmedWorkerWaitsForRequestAndRejectsStaleWindow()
    {
        var executable = Path.ChangeExtension(typeof(App).Assembly.Location, ".exe");
        var start = new ProcessStartInfo(executable)
        {
            Arguments = "--selection-uia-worker-warm",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        using var process = Process.Start(start)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync();
            await process.StandardInput.WriteLineAsync("1 1 0 0 0");
            process.StandardInput.Close();
            Assert.True(await Task.Run(() => process.WaitForExit(15000)), "Worker timed out");
            var error = await process.StandardError.ReadToEndAsync();
            Assert.True(process.ExitCode == 0, $"Worker exit {process.ExitCode}: {error}");
            Assert.Equal("null", await output);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }
}
