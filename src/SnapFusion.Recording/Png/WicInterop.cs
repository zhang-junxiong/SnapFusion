using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;

namespace SnapFusion.Recording.Png;

// Handwritten calls to the public WIC ABI; Windows SDK headers are not redistributed.
[SupportedOSPlatform("windows")]
internal static unsafe class WicInterop
{
    internal static readonly Guid Bgra32 = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");
    internal static readonly Guid Indexed8 = new("6fddc324-4e03-4bfe-b185-3d77768dc904");
    internal static nint Slot(nint value, int index) => (*(nint**)value)[index];
    internal static void Check(int hr, string operation, BoundedWicStream? stream = null)
    {
        stream?.ThrowIfFailed();
        if (hr < 0) throw new COMException(operation, hr);
    }
    internal static nint CreateFactory()
    {
        Guid clsid = new("cacaf262-9370-4615-a13b-9f5539da4c0a"), iid = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
        Check(CoCreateInstance(in clsid, 0, 1, in iid, out nint value), "WIC_FACTORY");
        return value;
    }
    internal static nint CreateEncoder(nint factory, Guid container)
    {
        nint result = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint, nint*, int>)Slot(factory, 8))(factory, &container, 0, &result), "WIC_ENCODER");
        return result;
    }
    internal static void Release(ref nint value)
    {
        nint owned = value; value = 0;
        if (owned != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(owned, 2))(owned);
    }
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint result);
}

[SupportedOSPlatform("windows")]
internal sealed class WicApartment : IDisposable
{
    private readonly int threadId = Environment.CurrentManagedThreadId;
    private bool initialized;
    internal WicApartment()
    {
        int hr = CoInitializeEx(0, 0);
        // An existing STA apartment is equally valid; only our successful init must be balanced.
        if (hr == unchecked((int)0x80010106)) return;
        WicInterop.Check(hr, "WIC_COM_INITIALIZE"); initialized = true;
    }
    internal void CheckThread()
    {
        if (Environment.CurrentManagedThreadId != threadId) throw new InvalidOperationException("WIC_WRONG_THREAD");
    }
    public void Dispose()
    {
        CheckThread(); if (initialized) { initialized = false; CoUninitialize(); }
    }
    [DllImport("ole32.dll", ExactSpelling = true)] private static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll", ExactSpelling = true)] private static extern void CoUninitialize();
}

// A hard size limit applies at every native IStream write, including encoder Commit.
[SupportedOSPlatform("windows")]
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class BoundedWicStream(Stream stream, long maximumBytes, bool writable) : IStream
{
    internal CancellationToken Cancellation { get; set; }
    private Exception? failure;
    internal void ThrowIfFailed()
    {
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
    private void Guard(Action action)
    {
        try { ThrowIfFailed(); Cancellation.ThrowIfCancellationRequested(); action(); }
        catch (Exception error) { failure ??= error; throw; }
    }
    public void Read(byte[] pv, int cb, nint pcbRead) => Guard(() =>
    {
        if (cb < 0 || cb > pv.Length) throw new InvalidDataException("WIC_STREAM_READ_SIZE");
        int count = stream.Read(pv, 0, cb); if (pcbRead != 0) Marshal.WriteInt32(pcbRead, count);
    });
    public void Write(byte[] pv, int cb, nint pcbWritten) => Guard(() =>
    {
        if (!writable) throw new InvalidOperationException("WIC_STREAM_READ_ONLY");
        if (cb < 0 || cb > pv.Length || stream.Position > maximumBytes - cb) throw new InvalidDataException("WIC_OUTPUT_BUDGET");
        stream.Write(pv, 0, cb); if (pcbWritten != 0) Marshal.WriteInt32(pcbWritten, cb);
    });
    public void Seek(long move, int origin, nint newPosition) => Guard(() =>
    {
        long basis = origin switch { 0 => 0, 1 => stream.Position, 2 => stream.Length, _ => throw new InvalidDataException("WIC_STREAM_ORIGIN") };
        long target = checked(basis + move);
        if (target < 0 || target > maximumBytes) throw new InvalidDataException("WIC_STREAM_SEEK_BUDGET");
        stream.Position = target; if (newPosition != 0) Marshal.WriteInt64(newPosition, target);
    });
    public void SetSize(long value) => Guard(() =>
    {
        if (!writable || value < 0 || value > maximumBytes) throw new InvalidDataException("WIC_STREAM_SIZE_BUDGET");
        stream.SetLength(value);
    });
    public void Commit(int flags) => Guard(stream.Flush);
    public void Stat(out STATSTG stat, int flags) => stat = new STATSTG { type = 2, cbSize = stream.Length, grfMode = writable ? 2 : 0 };
    public void Clone(out IStream clone) { clone = null!; throw new COMException("WIC_CLONE_UNSUPPORTED", unchecked((int)0x80004001)); }
    public void CopyTo(IStream target, long count, nint read, nint written) => throw new COMException("WIC_COPY_UNSUPPORTED", unchecked((int)0x80004001));
    public void Revert() => throw new COMException("WIC_REVERT_UNSUPPORTED", unchecked((int)0x80004001));
    public void LockRegion(long offset, long count, int type) => throw new COMException("WIC_LOCK_UNSUPPORTED", unchecked((int)0x80004001));
    public void UnlockRegion(long offset, long count, int type) => throw new COMException("WIC_UNLOCK_UNSUPPORTED", unchecked((int)0x80004001));
}
