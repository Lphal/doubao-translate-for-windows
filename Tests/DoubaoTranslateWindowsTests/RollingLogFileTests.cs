using System;
using System.IO;
using DoubaoTranslate;
using Xunit;

namespace DoubaoTranslateWindowsTests;

public sealed class RollingLogFileTests
{
    [Fact]
    public void LargeEntriesAreTruncatedAndArchivesStayBounded()
    {
        var directory = Path.Combine(Path.GetTempPath(), "doubao-log-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(directory, "app.log");
            var log = new RollingLogFile(path);
            for (var i = 0; i < 20; i++) log.Write("INFO", new string('中', 200_000));
            var files = Directory.GetFiles(directory);
            Assert.Equal(4, files.Length);
            Assert.All(files, file => Assert.InRange(new FileInfo(file).Length, 1, RollingLogFile.MaxBytes));
            Assert.Contains("日志内容已截断", File.ReadAllText(path));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
