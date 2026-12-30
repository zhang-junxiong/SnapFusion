using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace SnapFusion.App.Services;

/// <summary>An immutable, approved composition and its own analysis. Ignored pixels are never redactions.</summary>
internal sealed record EvidenceBundle(string CaseId,BitmapSource Image,EvidenceOcr Ocr,
    BitmapSource? Before=null,EvidenceComparison? Comparison=null,string? InputSha256=null,string? BeforeSha256=null)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web){ WriteIndented=true };
    internal static string Version => typeof(EvidenceBundle).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion.Split('+')[0] ?? "unknown";

    internal static string ValidateCase(string id)
    {
        if(string.IsNullOrEmpty(id) || id.Length>72 || id.Any(c=>!char.IsLetterOrDigit(c) && c is not ('_' or '-')))
            throw new ArgumentException("Case 编号可使用 1 至 72 个字母、汉字、数字、下划线或短横线。");
        return id;
    }

    internal string Draft()
    {
        var text=new StringBuilder($"# {ValidateCase(CaseId)} 缺陷草稿\n\n");
        text.AppendLine("- 复现步骤（待补充）").AppendLine("- 预期结果（待补充）").AppendLine("- 实际结果（请结合原图复核）");
        text.AppendLine($"- 当前截图 {Image.PixelWidth} × {Image.PixelHeight}，见 screenshot.png。");
        text.AppendLine(Ocr.Status switch
        {
            "EMPTY" => "- OCR 没有读到文字，请检查图片与识别范围。",
            "REVIEW" => "- OCR 存在疑似误读或定位缺失，请对照原图和 ocr.json。",
            _ => "- OCR 原文和坐标见 ocr.json。"
        });
        if (Ocr.Codes.Length>0) text.AppendLine("- 待核对编号或错误码 " + string.Join("、",Ocr.Codes.Take(24).Select(c=>c.ReplaceLineEndings(" "))));
        if (Ocr.SensitiveLines>0) text.AppendLine("- 可能包含敏感字段，请在分享前复核图片及 OCR 内容。");
        if(Comparison is { } diff)
        {
            var metrics=diff.Metrics;
            text.AppendLine(metrics.ComparedPixels==0 ? "- 无有效比较像素，无法判断。请缩小忽略范围。" :
                $"- 差异 {metrics.ChangedPixels} / {metrics.ComparedPixels} 像素，通道阈值 {diff.Options.Threshold}。");
            text.AppendLine("- 对比基准见 before.png，差异标记见 difference.png，忽略区域只影响计数，未遮盖图片。");
        }
        text.AppendLine().AppendLine("该附件不判定用例是否通过。");
        return text.ToString();
    }

    internal Task SaveAsync(string path,CancellationToken token) => Task.Run(() =>
    {
        ValidateCase(CaseId);
        if (!Image.IsFrozen || Before is {IsFrozen:false} || Comparison?.Difference is { IsFrozen:false } ||
            (Before is null)!=(Comparison is null)) throw new InvalidDataException("证据图像未准备好。");
        if (!Path.IsPathFullyQualified(path) || !string.Equals(Path.GetExtension(path),".zip",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择 ZIP 路径。");
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        token.ThrowIfCancellationRequested();
        bool created=false;
        try
        {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created=true;
                using(var archive=new ZipArchive(file,ZipArchiveMode.Create,true))
                {
                    var files=new List<object>();
                    void Add(string name,byte[] bytes)
                    {
                        try
                        {
                            token.ThrowIfCancellationRequested();
                            if (bytes.Length>128*1024*1024) throw new InvalidDataException("附件过大，请缩小图片。");
                            using var content=archive.CreateEntry(name, name.EndsWith(".png",StringComparison.Ordinal)?
                                CompressionLevel.NoCompression:CompressionLevel.Fastest).Open();
                            content.Write(bytes);
                            files.Add(new { name,bytes=bytes.Length,sha256=Convert.ToHexString(SHA256.HashData(bytes)) });
                        }
                        finally { CryptographicOperations.ZeroMemory(bytes); }
                    }
                    Add("screenshot.png",ImageTransfer.EncodePng(Image));
                    Add("ocr.json",JsonSerializer.SerializeToUtf8Bytes(Ocr,Json));
                    Add("defect.md",Encoding.UTF8.GetBytes(Draft()));
                    if (Before is not null && Comparison is { } diff)
                    {
                        Add("before.png",ImageTransfer.EncodePng(Before));
                        Add("difference.png",ImageTransfer.EncodePng(diff.Difference));
                        Add("comparison.json",JsonSerializer.SerializeToUtf8Bytes(diff.Report,Json));
                    }
                    using var entry=archive.CreateEntry("manifest.json").Open();
                    JsonSerializer.Serialize(entry,new
                    {
                        schemaVersion=1, CaseId, applicationVersion=Version, createdUtc=DateTimeOffset.UtcNow,
                        width=Image.PixelWidth,height=Image.PixelHeight, sourceSha256=InputSha256, BeforeSha256,
                        ocrStatus=Ocr.Status, comparisonStatus=Comparison?.Status,
                        disposition="REVIEW", coordinates="x,y,width,height in original pixels, top-left, right/bottom exclusive", files
                    },Json);
                }
                file.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp,path);
            created=false;
        }
        finally { if(created)File.Delete(temp); }
    },token);
}
