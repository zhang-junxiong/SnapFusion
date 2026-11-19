using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace SnapFusion.ClipboardAcceptance;

/// <summary>
/// In-memory, format-complete lease for an explicitly limited set of native formats.
/// Unknown/OLE/owner-display formats are refused before any clipboard mutation.
/// See https://learn.microsoft.com/windows/win32/dataxchg/clipboard-formats and
/// https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-setclipboarddata.
/// </summary>
internal sealed class NativeClipboard : IDisposable
{
    private const int MaximumBytes = 128 * 1024 * 1024;
    private static readonly HashSet<uint> MemoryFormats = [1, 4, 5, 6, 7, 8, 11, 12, 13, 15, 16, 17];
    private static readonly HashSet<string> RegisteredMemoryFormats = new(StringComparer.Ordinal)
    {
        "PNG", "image/png", "HTML Format", "Rich Text Format", "Rich Text Format Without Objects",
        "Preferred DropEffect", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard",
        "ExcludeClipboardContentFromMonitorProcessing"
    };
    internal List<Entry> Entries { get; } = [];
    internal uint CapturedSequence { get; private set; }
    internal static uint Sequence => GetClipboardSequenceNumber();

    internal static uint PngFormat => RegisterClipboardFormat("PNG");

    internal static NativeClipboard Snapshot(nint owner, uint[]? onlyFormats = null, int? requiredOwnerProcess = null, uint? requiredSequence = null)
    {
        var snapshot = new NativeClipboard();
        Open(owner);
        try
        {
            if (requiredSequence is uint expectedSequence && Sequence != expectedSequence)
                throw new InvalidOperationException("CLIPBOARD_SEQUENCE_CHANGED_BEFORE_READ");
            if (requiredOwnerProcess is int expectedProcess)
            {
                nint clipboardOwner = GetClipboardOwner();
                if (clipboardOwner == 0) throw new InvalidOperationException("CLIPBOARD_OWNER_MISSING_BEFORE_READ");
                GetWindowThreadProcessId(clipboardOwner, out uint process);
                if (process != expectedProcess) throw new InvalidOperationException("CLIPBOARD_OWNER_CHANGED_BEFORE_READ");
            }
            var formats = Formats();
            if (onlyFormats is not null) formats = formats.Where(onlyFormats.Contains).ToList();
            // Complete the support preflight before rendering any delayed native data.
            foreach (uint format in formats)
                if (format != 2 && !MemoryFormats.Contains(format) && !(format >= 0xc000 && RegisteredMemoryFormats.Contains(Name(format))))
                    throw new InvalidOperationException("UNSUPPORTED_OR_PRIVATE_CLIPBOARD_FORMAT_" + format);
            long total = 0;
            foreach (uint format in formats)
            {
                nint data = GetClipboardData(format);
                if (data == 0) throw new InvalidOperationException("CLIPBOARD_FORMAT_UNAVAILABLE_" + format);
                Entry entry;
                if (format == 2)
                {
                    byte[] before = BitmapBytes(data);
                    nint clone = CopyImage(data, 0, 0, 0, 0x2000);
                    if (clone == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                    try
                    {
                        if (!before.AsSpan().SequenceEqual(BitmapBytes(clone))) throw new InvalidOperationException("BITMAP_CLONE_NOT_LOSSLESS");
                        entry = new Entry(format, before, clone);
                    }
                    catch { DeleteObject(clone); throw; }
                }
                else entry = new Entry(format, GlobalBytes(data), 0);
                snapshot.Entries.Add(entry);
                total += entry.Bytes.Length;
                if (total > MaximumBytes) throw new InvalidOperationException("CLIPBOARD_LEASE_TOO_LARGE");
            }
            snapshot.CapturedSequence = Sequence; // Captured while OpenClipboard still excludes other writers.
            return snapshot;
        }
        catch { snapshot.Dispose(); throw; }
        finally { CloseClipboard(); }
    }

    internal void Publish(nint owner, uint requiredSequence, int? requiredOwnerProcess = null)
    {
        // Prepare all allocations before EmptyClipboard, so allocation failures cannot
        // discard a user's original clipboard. Handles remain private until each Set.
        var prepared = new List<(uint Format, nint Handle)>();
        bool opened = false;
        try
        {
            foreach (var entry in Entries)
            {
                nint handle;
                if (entry.Format == 2)
                {
                    handle = CopyImage(entry.Bitmap, 0, 0, 0, 0x2000);
                    if (handle == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                    if (!entry.Bytes.AsSpan().SequenceEqual(BitmapBytes(handle)))
                    { DeleteObject(handle); throw new InvalidOperationException("BITMAP_RESTORE_NOT_LOSSLESS"); }
                }
                else
                {
                    handle = GlobalAlloc(0x2, (nuint)entry.Bytes.Length);
                    if (handle == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                    nint locked = GlobalLock(handle);
                    if (locked == 0) { GlobalFree(handle); throw new Win32Exception(Marshal.GetLastPInvokeError()); }
                    try { Marshal.Copy(entry.Bytes, 0, locked, entry.Bytes.Length); }
                    finally { GlobalUnlock(handle); }
                }
                prepared.Add((entry.Format, handle));
            }
            Open(owner); opened = true;
            if (Sequence != requiredSequence) throw new InvalidOperationException("CLIPBOARD_CHANGED_BEFORE_RESTORE");
            if (requiredOwnerProcess is int expectedProcess)
            {
                nint clipboardOwner = GetClipboardOwner();
                if (clipboardOwner == 0) throw new InvalidOperationException("CLIPBOARD_OWNER_MISSING_BEFORE_RESTORE");
                GetWindowThreadProcessId(clipboardOwner, out uint process);
                if (process != expectedProcess) throw new InvalidOperationException("CLIPBOARD_OWNER_CHANGED_BEFORE_RESTORE");
            }
            if (!EmptyClipboard()) throw new Win32Exception(Marshal.GetLastPInvokeError());
            for (int i = 0; i < prepared.Count; i++)
            {
                var item = prepared[i];
                if (SetClipboardData(item.Format, item.Handle) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                prepared[i] = (item.Format, 0); // The system now owns this handle.
            }
        }
        finally
        {
            if (opened) CloseClipboard();
            foreach (var item in prepared)
                if (item.Handle != 0) { if (item.Format == 2) DeleteObject(item.Handle); else GlobalFree(item.Handle); }
        }
    }

    internal bool SameData(NativeClipboard other) => Entries.Count == other.Entries.Count && Entries.All(entry =>
        other.Entries.Any(candidate => candidate.Format == entry.Format && candidate.Bytes.AsSpan().SequenceEqual(entry.Bytes)));

    internal static bool TryGetOwnedSequence(nint clipboardWindow, out uint sequence, int? requiredOwnerProcess = null)
    {
        sequence = 0;
        if (!TryOpen(clipboardWindow)) return false;
        try
        {
            nint owner = GetClipboardOwner();
            if (owner == 0) return false;
            GetWindowThreadProcessId(owner, out uint process);
            if (process != (requiredOwnerProcess ?? Environment.ProcessId)) return false;
            sequence = Sequence; // Owner and sequence are observed under the same clipboard lock.
            return true;
        }
        finally { CloseClipboard(); }
    }

    private static List<uint> Formats()
    {
        var result = new List<uint>(); uint format = 0;
        while (true)
        {
            Marshal.SetLastPInvokeError(0); format = EnumClipboardFormats(format);
            if (format == 0)
            {
                if (Marshal.GetLastPInvokeError() != 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                return result;
            }
            result.Add(format);
            if (result.Count > 64) throw new InvalidOperationException("TOO_MANY_CLIPBOARD_FORMATS");
        }
    }

    private static string Name(uint format)
    {
        var text = new StringBuilder(256);
        if (GetClipboardFormatName(format, text, text.Capacity) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return text.ToString();
    }

    private static byte[] GlobalBytes(nint handle)
    {
        nuint size = GlobalSize(handle);
        if (size == 0 || size > MaximumBytes) throw new InvalidOperationException("UNSUPPORTED_CLIPBOARD_MEMORY_SIZE");
        nint pointer = GlobalLock(handle);
        if (pointer == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        try { byte[] bytes = new byte[(int)size]; Marshal.Copy(pointer, bytes, 0, bytes.Length); return bytes; }
        finally { GlobalUnlock(handle); }
    }

    private static byte[] BitmapBytes(nint bitmap)
    {
        if (GetObject(bitmap, Marshal.SizeOf<Bitmap>(), out var info) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        long length = (long)info.WidthBytes * Math.Abs((long)info.Height);
        if (length < 1 || length > MaximumBytes) throw new InvalidOperationException("UNSUPPORTED_BITMAP_MEMORY_SIZE");
        byte[] data = new byte[(int)length];
        if (GetBitmapBits(bitmap, data.Length, data) != data.Length) throw new InvalidOperationException("BITMAP_BYTES_NOT_AVAILABLE");
        // Include the stable shape/format metadata; ignore bmBits, which is a pointer.
        byte[] header = new byte[20];
        BitConverter.GetBytes(info.Width).CopyTo(header, 0); BitConverter.GetBytes(info.Height).CopyTo(header, 4);
        BitConverter.GetBytes(info.WidthBytes).CopyTo(header, 8); BitConverter.GetBytes(info.Planes).CopyTo(header, 12);
        BitConverter.GetBytes(info.BitsPixel).CopyTo(header, 14);
        return [.. header, .. data];
    }

    private static void Open(nint owner)
    {
        if (!TryOpen(owner)) throw new InvalidOperationException("CLIPBOARD_BUSY_NO_MUTATION");
    }

    private static bool TryOpen(nint owner)
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            if (OpenClipboard(owner)) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    public void Dispose()
    {
        foreach (var entry in Entries)
        {
            if (entry.Bitmap != 0) { DeleteObject(entry.Bitmap); entry.Bitmap = 0; }
            CryptographicOperations.ZeroMemory(entry.Bytes);
        }
    }

    internal sealed class Entry(uint format, byte[] bytes, nint bitmap)
    {
        internal uint Format { get; } = format;
        internal byte[] Bytes { get; } = bytes;
        internal nint Bitmap { get; set; } = bitmap;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap { internal int Type, Width, Height, WidthBytes; internal ushort Planes, BitsPixel; internal nint Bits; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(nint window);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetClipboardData(uint format, nint data);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern int GetClipboardFormatName(uint format, StringBuilder name, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint RegisterClipboardFormat(string format);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint CopyImage(nint image, uint type, int width, int height, uint flags);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern bool DeleteObject(nint value);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW", SetLastError = true)] private static extern int GetObject(nint value, int size, out Bitmap bitmap);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int GetBitmapBits(nint bitmap, int count, [Out] byte[] data);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalFree(nint data);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nuint GlobalSize(nint data);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalLock(nint data);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(nint data);
}
