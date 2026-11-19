namespace SnapFusion.Recording.Mp4;

public enum Mp4RecordingError
{
    ComponentUnavailable, OutputUnavailable, EncoderUnavailable, WriteFailed, FinalizeFailed
}

/// <summary>Safe failure data: no user path, image data, or native exception message.</summary>
public sealed class Mp4RecordingException : Exception
{
    public Mp4RecordingError Code { get; }
    public int NativeHResult { get; }

    internal Mp4RecordingException(Mp4RecordingError code, int nativeHResult) : base(code switch
    {
        Mp4RecordingError.ComponentUnavailable => "系统媒体组件不可用，无法录制 MP4。",
        Mp4RecordingError.OutputUnavailable => "无法创建新的 MP4 临时文件，请检查存储位置。",
        Mp4RecordingError.EncoderUnavailable => "系统 H.264 编码器或颜色转换组件不可用。",
        Mp4RecordingError.WriteFailed => "MP4 帧写入失败，本段录制未完成。",
        _ => "MP4 文件未能完成，不能作为成功录像保存。"
    })
    {
        Code = code; NativeHResult = nativeHResult; HResult = nativeHResult;
    }
}
