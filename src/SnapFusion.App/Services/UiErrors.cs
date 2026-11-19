using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace SnapFusion.App.Services;

internal static class UiErrors
{
    public static string Describe(Exception error) => error switch
    {
        CapturePreparationException => error.Message,
        ScrollCaptureException => error.Message,
        InvalidOperationException when error.Message.StartsWith("贴图", StringComparison.Ordinal) => error.Message,
        InvalidOperationException when error.Message.StartsWith("长截图", StringComparison.Ordinal) => error.Message,
        InvalidOperationException when error.Message.StartsWith("另一项离线任务", StringComparison.Ordinal) => error.Message,
        InvalidOperationException when error.Message.StartsWith("当前标注或属性", StringComparison.Ordinal) => error.Message,
        ArgumentOutOfRangeException when error.Message.StartsWith("截图超出内存限制", StringComparison.Ordinal) => "截图超出内存限制，请缩小区域或改为截取单个显示器。",
        ArgumentOutOfRangeException when error.Message.StartsWith("截图区域已超出", StringComparison.Ordinal) => "显示器布局已改变，请重新选择截图区域。",
        AggregateException => "部分贴图暂未恢复，其余贴图已处理。请从托盘重试，或关闭剩余贴图。",
        COMException => "剪贴板暂被其他应用占用，请稍后重试。",
        UnauthorizedAccessException => "无法访问文件，请检查权限、只读属性和文件是否被占用，也可选择其他位置。",
        FileNotFoundException => "文件已移动或删除，请重新选择。",
        InvalidDataException => "图片或配置无法读取，可能格式不支持或尺寸超出限制。",
        IOException => "文件读写失败，请检查磁盘空间、路径和文件是否被占用。",
        Win32Exception => "当前桌面操作未成功，请检查显示器或桌面会话后重试。",
        NotSupportedException => "暂不支持此格式或操作，请选择其他格式。",
        _ => "当前操作未完成，请重试。"
    };
}
