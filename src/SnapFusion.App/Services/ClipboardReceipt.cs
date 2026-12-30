using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace SnapFusion.App.Services;

// Only a short-lived reference to the pixels the user already copied. Never read other clipboard data.
internal sealed class ClipboardReceipt(BitmapSource image, uint sequence, Func<uint> current) : IDisposable
{
    private BitmapSource? pixels = image;
    private readonly CancellationTokenSource lifetime = new();
    private readonly long expires = Environment.TickCount64 + 6500;
    private bool disposed;
    internal bool Changed
    {
        get
        {
            if (disposed || sequence == 0) return false;
            uint value = current();
            return value != 0 && value != sequence;
        }
    }

    internal static async Task<ClipboardReceipt?> CopyAsync(BitmapSource image, bool sensitive, CancellationToken token)
    {
        uint number = 0;
        await ImageTransfer.CopyAsync(image, (data, persistent) =>
        {
            Clipboard.SetDataObject(data,persistent);
            if (!sensitive) number = GetClipboardSequenceNumber();
        }, token);
        return number == 0 ? null : new ClipboardReceipt(image,number,GetClipboardSequenceNumber);
    }

    // A second copy by the user during PNG encoding or a clipboard-busy retry wins.
    internal async Task<bool> RetryAsync(Action<object,bool> write)
    {
        if (disposed || pixels is not { } bitmap || Environment.TickCount64 > expires || !Changed) return false;
        uint expected = current();
        if (expected == 0 || expected == sequence) return false;
        bool committed = false;
        await ImageTransfer.CopyAsync(bitmap, (data, persistent) =>
        {
            if (disposed || current() != expected || Environment.TickCount64 > expires) return;
            write(data,persistent);
            committed = true;
        }, lifetime.Token);
        return committed;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; pixels = null;
        lifetime.Cancel();
        lifetime.Dispose();
    }

    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
}
