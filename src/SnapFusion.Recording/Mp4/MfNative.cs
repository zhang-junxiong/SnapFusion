using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SnapFusion.Recording.Mp4;

/// <summary>Minimal, original declarations of public Windows ABI. No SDK implementation is redistributed.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe class MfNative
{
    // mfobjects.h: inherited methods must occupy all 33 slots before IMFSample methods.
    internal enum Attributes
    {
        QueryInterface, AddRef, Release, GetItem, GetItemType, CompareItem, Compare,
        GetUINT32, GetUINT64, GetDouble, GetGUID, GetStringLength, GetString,
        GetAllocatedString, GetBlobSize, GetBlob, GetAllocatedBlob, GetUnknown,
        SetItem, DeleteItem, DeleteAllItems, SetUINT32, SetUINT64, SetDouble,
        SetGUID, SetString, SetBlob, SetUnknown, LockStore, UnlockStore, GetCount,
        GetItemByIndex, CopyAllItems
    }
    internal enum Sample { GetSampleFlags = 33, SetSampleFlags, GetSampleTime, SetSampleTime, GetSampleDuration, SetSampleDuration, GetBufferCount, GetBufferByIndex, ConvertToContiguousBuffer, AddBuffer, RemoveBufferByIndex, RemoveAllBuffers, GetTotalLength, CopyToBuffer }
    internal enum Buffer { QueryInterface, AddRef, Release, Lock, Unlock, GetCurrentLength, SetCurrentLength, GetMaxLength }
    internal enum Sink { QueryInterface, AddRef, Release, AddStream, SetInputMediaType, BeginWriting, WriteSample, SendStreamTick, PlaceMarker, NotifyEndOfSegment, Flush, Finalize, GetServiceForStream, GetStatistics }
    internal enum ByteStream { QueryInterface, AddRef, Release, GetCapabilities, GetLength, SetLength, GetCurrentPosition, SetCurrentPosition, IsEndOfStream, Read, BeginRead, EndRead, Write, BeginWrite, EndWrite, Seek, Flush, Close }

    internal static readonly Guid Major = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), Video = new("73646976-0000-0010-8000-00aa00389b71");
    internal static readonly Guid H264 = new("34363248-0000-0010-8000-00aa00389b71"), Rgb32 = new("00000016-0000-0010-8000-00aa00389b71");
    internal static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d"), FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"), Aspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    internal static readonly Guid Interlace = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"), BitRate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e"), Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    internal static readonly Guid Stride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"), Independent = new("c9173739-5e56-461c-b713-46fb995cb95f");
    internal static readonly Guid Hardware = new("a634a91c-822b-41b9-a494-4de4643612b0"), DisableThrottling = new("08b845d8-2b74-4afe-9d53-be16d2d5ae4f");
    internal static readonly Guid ContainerType = new("150ff23f-4abc-478b-ac4f-e1916fba1cca"), Mpeg4 = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a");

    internal sealed class Com(nint pointer) : IDisposable
    {
        internal nint Pointer { get; private set; } = pointer;
        public void Dispose()
        {
            nint value = Pointer; Pointer = 0;
            if (value != 0) _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(value, 2))(value);
        }
    }
    internal static void Check(int hr, Mp4RecordingError code) { if (hr < 0) throw new Mp4RecordingException(code, hr); }
    internal static void* Slot(nint value, int index) => (void*)(*(nint**)value)[index];
    internal static Com NewType()
    {
        int hr = MFCreateMediaType(out nint value); var result = new Com(value);
        if (hr < 0 || value == 0) { result.Dispose(); throw new Mp4RecordingException(Mp4RecordingError.EncoderUnavailable, hr < 0 ? hr : unchecked((int)0x80004003)); }
        return result;
    }
    internal static Com NewAttributes()
    {
        int hr = MFCreateAttributes(out nint value, 8); var result = new Com(value);
        if (hr < 0 || value == 0) { result.Dispose(); throw new Mp4RecordingException(Mp4RecordingError.EncoderUnavailable, hr < 0 ? hr : unchecked((int)0x80004003)); }
        return result;
    }
    internal static void SetGuid(Com value, Guid key, Guid data) => Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(value.Pointer, (int)Attributes.SetGUID))(value.Pointer, &key, &data), Mp4RecordingError.EncoderUnavailable);
    internal static void Set32(Com value, Guid key, uint data) => Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Slot(value.Pointer, (int)Attributes.SetUINT32))(value.Pointer, &key, data), Mp4RecordingError.EncoderUnavailable);
    internal static void Set64(Com value, Guid key, ulong data) => Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int>)Slot(value.Pointer, (int)Attributes.SetUINT64))(value.Pointer, &key, data), Mp4RecordingError.EncoderUnavailable);
    internal static int Call(Com value, int slot) => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(value.Pointer, slot))(value.Pointer);
    internal static ulong Ratio(uint high, uint low) => ((ulong)high << 32) | low;

    [DllImport("ole32.dll")] internal static extern int CoInitializeEx(nint reserved, uint model);
    [DllImport("ole32.dll")] internal static extern void CoUninitialize();
    [DllImport("mfplat.dll")] internal static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] internal static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out nint type);
    [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out nint attributes, uint initialSize);
    [DllImport("mfplat.dll")] internal static extern int MFCreateMemoryBuffer(uint length, out nint buffer);
    [DllImport("mfplat.dll")] internal static extern int MFCreateSample(out nint sample);
    [DllImport("mfplat.dll", CharSet = CharSet.Unicode)] internal static extern int MFCreateFile(uint access, uint openMode, uint flags, string path, out nint stream);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] internal static extern int MFCreateSinkWriterFromURL(string? path, nint stream, nint attributes, out nint writer);
}
