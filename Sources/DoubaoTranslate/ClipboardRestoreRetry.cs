using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace DoubaoTranslate;

internal enum ClipboardRestoreStatus { Restored, Changed, Failed }

internal readonly record struct ClipboardRestoreResult(ClipboardRestoreStatus Status, int Attempts, Exception? Error = null);

/// <summary>每次尝试前核对序列号，剪贴板被占用时短暂等待并重试。</summary>
internal static class ClipboardRestoreRetry
{
    private const int ClipboardCannotOpen = unchecked((int)0x800401D0);

    internal static async Task<ClipboardRestoreResult> RunAsync(
        uint expectedSequence, Func<uint> getSequence, Action write,
        Func<int, Task> delay, int maxAttempts = 5)
    {
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var current = getSequence();
            if (current == 0 || current != expectedSequence)
                return new ClipboardRestoreResult(ClipboardRestoreStatus.Changed, attempt - 1);
            try
            {
                write();
                return new ClipboardRestoreResult(ClipboardRestoreStatus.Restored, attempt);
            }
            catch (ExternalException error) when (error.HResult == ClipboardCannotOpen)
            {
                if (attempt == maxAttempts) return new ClipboardRestoreResult(ClipboardRestoreStatus.Failed, attempt, error);
                await delay(50);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                return new ClipboardRestoreResult(ClipboardRestoreStatus.Failed, attempt, error);
            }
        }
        throw new InvalidOperationException("剪贴板恢复重试次数无效。");
    }
}
