using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.Compare;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App.Services;

internal sealed record EvidenceLine(string Text,ComparisonRegion? Bounds,string[] Warnings,string[] Sensitive);
internal sealed record EvidenceOcr(string Status,string[] Codes,EvidenceLine[] Lines)
{
    internal int SensitiveLines => Lines.Count(l=>l.Sensitive.Length>0);
}

internal sealed record EvidenceComparison(BitmapSource Difference,ComparisonOptions Options,ComparisonMetrics Metrics)
{
    public string Status => Metrics.ComparedPixels == 0 ? "NO_COMPARABLE_PIXELS" :
        Metrics.ChangedPixels > 0 ? "DIFFERENT" : "EQUAL";
    public object Report => new { Status, Metrics, Options.Threshold, Options.IgnoredRegions,
        alignment="top-left", unit="source-pixel", excludesAreNotRedactions=true };
}

internal static class EvidenceAnalysis
{
    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|
        RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(250));
    private static readonly Regex Codes=Pattern(@"\b(?:0[x×][0-9a-f]{3,16}|(?:err(?:or)?|E|C|HRESULT)[\s:_-]*[0-9]{3,16}|\d{5,16})\b");
    private static readonly Regex SuspectHex=Pattern(@"\b0[×✕]\s*[0-9a-f]{3,16}\b");
    private static readonly (string Label,Regex Rule)[] PrivateFields =
    [
        ("email",Pattern(@"[\w.+-]+\s*@\s*[\w.-]+\.[a-z]{2,}")),
        ("path",Pattern(@"(?:[a-z]\s*[:：]\s*[\\/]|\\\\[^\\\s]+\\|/(?:users|home)/)\S")),
        ("serial",Pattern(@"(?:\bS\s*/?\s*N\b|serial(?:\s*(?:no\.?|number))?|序列号|设备编号|服务标签|IMEI)\s*[:：#=-]?\s*[\w.-]{4,}")),
        ("secret",Pattern(@"(?:密码|密钥|password|passwd|token|api[ _-]?key|authorization|bearer)\s*[:：= ]\s*\S+")),
        ("phone",Pattern(@"\b(?:\+?86[ -]?)?1[3-9]\d[ -]?\d{4}[ -]?\d{4}\b")),
        ("identifier",Pattern(@"\b\d{17}[\dx]\b|\b\d{15,19}\b"))
    ];

    internal static EvidenceOcr Describe(IEnumerable<RecognitionItem> recognized)
    {
        var lines=new List<EvidenceLine>();
        var codes=new List<string>();
        foreach (var item in recognized)
        {
            if (string.IsNullOrWhiteSpace(item.Text))continue;
            var r=item.Bounds;
            ComparisonRegion? box=r is { Width:>0,Height:>0 } b ? new(b.X,b.Y,b.Width,b.Height):null;
            var issues=new List<string>();
            if (box is null) issues.Add("LOCATION_UNKNOWN");
            if (SuspectHex.IsMatch(item.Text)) issues.Add("CHECK_HEX_GLYPH");
            var fields=PrivateFields.Where(p=>p.Rule.IsMatch(item.Text)).Select(p=>p.Label).ToArray();
            lines.Add(new(item.Text,box,issues.ToArray(),fields));
            if (fields.Length==0) codes.AddRange(Codes.Matches(item.Text).Select(m=>m.Value));
        }
        return new(lines.Count==0?"EMPTY":lines.Any(l=>l.Warnings.Length>0)?"REVIEW":"TEXT",
            codes.Distinct(StringComparer.Ordinal).ToArray(),lines.ToArray());
    }

    internal static async Task<EvidenceOcr> ReadAsync(BitmapSource image,CancellationToken token)
    {
        var lines=await LocalRecognitionService.RecognizeTextAsync(image,token).ConfigureAwait(false);
        return Describe(lines);
    }

    internal static ComparisonRegion Expanded(ComparisonRegion r,int width,int height)
    {
        if (r.X<0 || r.Y<0 || r.Width<=0 || r.Height<=0 || (long)r.X+r.Width>width || (long)r.Y+r.Height>height)
            throw new ArgumentException("区域必须位于图片内。");
        int x=Math.Max(0,r.X-4),y=Math.Max(0,r.Y-4);
        return new(x,y,Math.Min(width,r.X+r.Width+4)-x,Math.Min(height,r.Y+r.Height+4)-y);
    }

    // Burn an opaque patch into a new pixel buffer. Do not carry layers, EXIF, thumbnails or the OCR text forward.
    internal static BitmapSource Mask(BitmapSource image,IEnumerable<ComparisonRegion> boxes,CancellationToken token)
    {
        int w=image.PixelWidth,h=image.PixelHeight;
        var buffer=new byte[checked(w*h*4)];
        try
        {
            token.ThrowIfCancellationRequested();
            new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0).CopyPixels(buffer,w*4,0);
            foreach(var region in boxes.Distinct())
            {
                var r=Expanded(region,w,h);
                for(int y=r.Y;y<r.Y+r.Height;y++)
                {
                    token.ThrowIfCancellationRequested();
                    int end=(y*w+r.X+r.Width)*4;
                    for(int i=(y*w+r.X)*4;i<end;i+=4)
                    {
                        buffer[i]=buffer[i+1]=buffer[i+2]=32;
                        buffer[i+3]=255;
                    }
                }
            }
            var masked=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,buffer,w*4);
            masked.Freeze();
            return masked;
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    internal static Task<EvidenceComparison> CompareAsync(BitmapSource before,BitmapSource after,
        ComparisonRegion[] ignored,int threshold,CancellationToken token) => Task.Run(async () =>
    {
        var options = new ComparisonOptions(ComparisonMode.Difference,Threshold:threshold,PreviewEdge:0,
            IgnoredRegions:ignored.Length==0 ? null : ignored.ToArray());
        int w=before.PixelWidth,h=before.PixelHeight,bw=after.PixelWidth,bh=after.PixelHeight;
        var layout=ImageRegistration.Resolve(w,h,bw,bh,options);
        foreach(var box in ignored) _=Expanded(box,layout.Width,layout.Height);
        using var worker=new WorkerClient();
        var bytes=new byte[checked((w*h+bw*bh)*4)];
        try
        {
            new FormatConvertedBitmap(before,PixelFormats.Bgra32,null,0).CopyPixels(bytes,w*4,0);
            new FormatConvertedBitmap(after,PixelFormats.Bgra32,null,0).CopyPixels(bytes,bw*4,w*h*4);
            var data=await worker.RunAsync(new(WorkerOperation.Compare,w,h,SecondWidth:bw,SecondHeight:bh,Comparison:options),bytes,token);
            try
            {
                var m=data.Message.Comparison;
                if (!data.Message.Success || m is null || m.ChangedPixels<0 || m.ComparedPixels<m.ChangedPixels ||
                    m.ComparedPixels>(long)layout.Width*layout.Height || data.Message.Width!=layout.Width ||
                    data.Message.Height!=layout.Height || data.Pixels.Length!=layout.Width*layout.Height*4 ||
                    (m.ComparedPixels==0 && ignored.Length==0)) throw new InvalidDataException("无法校验图片差异。");
                var image=BitmapSource.Create(layout.Width,layout.Height,96,96,PixelFormats.Bgra32,null,data.Pixels,layout.Width*4);
                image.Freeze();
                return new EvidenceComparison(image,options,m);
            }
            finally { CryptographicOperations.ZeroMemory(data.Pixels); }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    },token);
}
