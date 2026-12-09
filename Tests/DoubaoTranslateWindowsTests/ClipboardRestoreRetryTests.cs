using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using DoubaoTranslate;
using Xunit;

namespace DoubaoTranslateWindowsTests;

public sealed class ClipboardRestoreRetryTests
{
    private const int Busy = unchecked((int)0x800401D0);

    [Fact]
    public void ClipboardDataObjectCanBeCheckedForOwnership()
    {
        Assert.IsAssignableFrom<System.Runtime.InteropServices.ComTypes.IDataObject>(new System.Windows.Forms.DataObject());
    }

    [Fact]
    public async Task RetriesBusyClipboardThenRestores()
    {
        var calls = 0;
        var result = await ClipboardRestoreRetry.RunAsync(10, () => 10, () =>
        {
            if (++calls < 3) throw new ExternalException("busy", Busy);
        }, _ => Task.CompletedTask);
        Assert.Equal(ClipboardRestoreStatus.Restored, result.Status);
        Assert.Equal(3, result.Attempts);
    }

    [Fact]
    public async Task DoesNotOverwriteClipboardChangedDuringRetry()
    {
        uint sequence = 10;
        var calls = 0;
        var result = await ClipboardRestoreRetry.RunAsync(10, () => sequence, () =>
        {
            calls++;
            throw new ExternalException("busy", Busy);
        }, _ => { sequence = 11; return Task.CompletedTask; });
        Assert.Equal(ClipboardRestoreStatus.Changed, result.Status);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task BusyClipboardStopsAfterLimitedAttempts()
    {
        var result = await ClipboardRestoreRetry.RunAsync(10, () => 10,
            () => throw new ExternalException("busy", Busy), _ => Task.CompletedTask);
        Assert.Equal(ClipboardRestoreStatus.Failed, result.Status);
        Assert.Equal(5, result.Attempts);
        Assert.Equal(Busy, result.Error!.HResult);
    }

    [Fact]
    public async Task OtherErrorsDoNotRetry()
    {
        var result = await ClipboardRestoreRetry.RunAsync(10, () => 10,
            () => throw new InvalidOperationException(), _ => Task.CompletedTask);
        Assert.Equal(ClipboardRestoreStatus.Failed, result.Status);
        Assert.Equal(1, result.Attempts);
    }
}
