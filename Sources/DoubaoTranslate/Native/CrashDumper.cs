using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DoubaoTranslate.Native;

/// <summary>
/// 原生崩溃兜底。托管异常有 AppDomain 处理器，但访问违例、D3D 设备丢失、显卡驱动崩溃
/// 这类原生异常不经过 .NET，进程会直接消失、error.log 什么都不留（用户看到的就是“闪退”）。
///
/// 这里挂一个进程级未处理异常过滤器，在系统终止进程前记录异常码 / 出错模块，
/// 并写一份小型转储到 %LOCALAPPDATA%\DoubaoTranslate\dumps。
/// 写入放在独立线程并限时 10 秒：崩溃时任何一步都可能卡死，不能因此让进程挂住不放。
/// </summary>
internal static class CrashDumper
{
    private const uint MiniDumpNormal = 0x00000000;

    private const uint MiniDumpWithThreadInfo = 0x00001000;

    private const uint MiniDumpWithUnloadedModules = 0x00000020;

    /// <summary>EXCEPTION_CONTINUE_SEARCH：记录完之后仍交给系统默认处理，不掩盖崩溃。</summary>
    private const int ExceptionContinueSearch = 0;

    private static readonly TimeSpan DumpTimeout = TimeSpan.FromSeconds(10);

    private static readonly string DumpDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DoubaoTranslate",
        "dumps");

    private static NativeMethods.UnhandledExceptionFilter? filter;

    private static int handlingCrash;

    [StructLayout(LayoutKind.Sequential)]
    private struct EXCEPTION_POINTERS
    {
        public IntPtr ExceptionRecord;
        public IntPtr ContextRecord;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EXCEPTION_RECORD
    {
        public uint ExceptionCode;
        public uint ExceptionFlags;
        public IntPtr ExceptionRecord;
        public IntPtr ExceptionAddress;
        public uint NumberParameters;
    }

    public static void Install()
    {
        if (filter is not null)
        {
            return;
        }
        filter = OnUnhandledException;
        NativeMethods.SetUnhandledExceptionFilter(Marshal.GetFunctionPointerForDelegate(filter));
    }

    private static int OnUnhandledException(IntPtr exceptionPointers)
    {
        if (Interlocked.Exchange(ref handlingCrash, 1) != 0)
        {
            return ExceptionContinueSearch;
        }
        try
        {
            var crashingThreadId = NativeMethods.GetCurrentThreadId();
            var worker = new Thread(() => WriteCrashArtifacts(exceptionPointers, crashingThreadId))
            {
                IsBackground = true,
                Name = "DoubaoTranslate.CrashDump",
            };
            worker.Start();
            worker.Join(DumpTimeout);
        }
        catch
        {
            // 崩溃现场什么都不能保证，兜底吞掉。
        }
        return ExceptionContinueSearch;
    }

    private static void WriteCrashArtifacts(IntPtr exceptionPointers, uint crashingThreadId)
    {
        try
        {
            Directory.CreateDirectory(DumpDirectory);
            var path = Path.Combine(
                DumpDirectory,
                $"crash-{DateTime.Now:yyyyMMdd-HHmmss}-{System.Diagnostics.Process.GetCurrentProcess().Id}.dmp");
            var information = new NativeMethods.MINIDUMP_EXCEPTION_INFORMATION
            {
                ThreadId = crashingThreadId,
                ExceptionPointers = exceptionPointers,
                ClientPointers = false,
            };
            var type = MiniDumpNormal | MiniDumpWithThreadInfo | MiniDumpWithUnloadedModules;
            bool written;
            int errorCode;
            using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                written = NativeMethods.MiniDumpWriteDump(
                    NativeMethods.GetCurrentProcess(),
                    (uint)System.Diagnostics.Process.GetCurrentProcess().Id,
                    file.SafeFileHandle,
                    type,
                    ref information,
                    IntPtr.Zero,
                    IntPtr.Zero);
                errorCode = written ? 0 : Marshal.GetLastWin32Error();
            }
            if (written)
            {
                AppLog.Info($"原生未处理异常：{Describe(exceptionPointers)}，线程 {crashingThreadId}。已写入崩溃转储：{path}");
                foreach (var oldDump in new DirectoryInfo(DumpDirectory).GetFiles("crash-*.dmp")
                    .Where(item => !string.Equals(item.FullName, path, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(item => item.LastWriteTimeUtc)
                    .Skip(4))
                {
                    oldDump.Delete();
                }
            }
            else
            {
                AppLog.Info($"写入崩溃转储失败（错误码 0x{errorCode:X8}）：{path}");
                File.Delete(path);
            }
        }
        catch (Exception error)
        {
            try
            {
                AppLog.Error("写崩溃转储时出错", error);
            }
            catch
            {
            }
        }
    }

    /// <summary>异常码 + 出错地址 + 出错模块，很多情况下光这一行就能定位。</summary>
    private static string Describe(IntPtr exceptionPointers)
    {
        if (exceptionPointers == IntPtr.Zero)
        {
            return "没有异常上下文";
        }

        var pointers = Marshal.PtrToStructure<EXCEPTION_POINTERS>(exceptionPointers);
        if (pointers.ExceptionRecord == IntPtr.Zero)
        {
            return "没有异常记录";
        }

        var record = Marshal.PtrToStructure<EXCEPTION_RECORD>(pointers.ExceptionRecord);
        var name = new StringBuilder(1024);
        var length = NativeMethods.GetMappedFileNameW(
            NativeMethods.GetCurrentProcess(),
            record.ExceptionAddress,
            name,
            1024);
        var module = length > 0 ? name.ToString() : "未知模块（可能是 JIT 代码或已卸载模块）";
        return $"code=0x{record.ExceptionCode:X8} address=0x{record.ExceptionAddress.ToInt64():X} module={module}";
    }
}
