using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using SnapFusion.App.Automation;
using SnapFusion.App.Services;
using SnapFusion.Compare;

namespace SnapFusion.Cli;

internal sealed record ToolSpec(string Name,string Description,string[] Required,string[] Optional,bool Desktop=false)
{
    internal object Describe()
    {
        object Property(string key)=>key switch
        {
            "threshold" => new {type="integer",minimum=0,maximum=255},
            "delayMs" => new {type="integer",minimum=0,maximum=10000},
            "timeoutMs" => new {type="integer",minimum=500,maximum=120000},
            "x" or "y"=>new {type="integer"},
            "width" or "height"=>new {type="integer",minimum=1},
            "ignore" => new {type="array",maxItems=ImageRegistration.MaximumIgnoredRegions,
                items=new {type="object",properties=new{x=Property("x"),y=Property("y"),width=Property("width"),height=Property("height")},
                required=new[]{"x","y","width","height"},additionalProperties=false}},
            _=>new {type="string",minLength=1,maxLength=150}
        };
        return new {name=Name,description=Description,inputSchema=new {type="object",required=Required,
            properties=Required.Concat(Optional).Append("timeoutMs").ToDictionary(k=>k,Property),additionalProperties=false}};
    }
}

internal sealed record ToolArgs(string? Image=null,string? Before=null,string? After=null,string? Output=null,string? CaseId=null,
    ComparisonRegion[]? Ignore=null,int Threshold=0,string? Monitor=null,int X=0,int Y=0,int Width=0,int Height=0,
    string? WindowId=null,int DelayMs=0,int TimeoutMs=60000);

internal sealed record ToolResult(bool Ok,object? Result=null,string? Error=null)
{
    [JsonIgnore]
    internal int Exit => Error switch
    {
        null=>0,
        "INVALID_REQUEST" or "UNKNOWN_TOOL" or "INVALID_FILE_NAME" or "INVALID_BOUNDS" or "INVALID_CASE" or "INVALID_DELAY"=>2,
        "ACCESS_DENIED" or "REVOKED" or "PRIVACY_BLOCKED" or "APPLICATION_CHANGED" or "CALLER_UNAVAILABLE" or "INVALID_POLICY" or
            "LINK_NOT_ALLOWED" or "LOCAL_PATH_REQUIRED" or "USER_DECLINED"=>3,
        "TIMEOUT" or "CANCELLED"=>4,
        "DESKTOP_UNAVAILABLE" or "DESKTOP_BUSY" or "TARGET_UNAVAILABLE" or "TARGET_CHANGED" or "TARGET_OCCLUDED" or
            "WINDOW_ID_EXPIRED" or "DISPLAY_CHANGED" or "BLACK_FRAME"=>5,
        _=>6
    };
}

internal sealed class LocalTools(AutomationPermissions policy,Func<string> caller)
{
    internal static readonly ToolSpec[] Catalog =
    [
        new("ocr_image","Read local approved image text, pixel coordinates and uncorrected candidate codes.",["image"],[]),
        new("compare_images","Compare two local images and create a difference PNG. Ignored pixels remain visible.",["before","after","output"],["threshold","ignore"]),
        new("export_evidence","Create a private case ZIP with the original image, OCR, review draft and optional comparison. No redaction or upload.",["caseId","image"],["output","before","ignore","threshold"]),
        new("list_monitors","List display identifiers and physical bounds in the approved desktop session.",[],[],true),
        new("select_window","Ask the user to point at a window. Returns a one-use windowId, valid for 60 seconds.",[],[],true),
        new("capture_window","Ask the user to preview and approve saving a visible selected window as PNG.",["windowId","output"],["delayMs"],true),
        new("capture_region","Ask the user to preview and approve saving a region as PNG. Physical x,y are relative to monitor if given, otherwise desktop.",["x","y","width","height","output"],["monitor","delayMs"],true)
    ];
    internal static readonly JsonSerializerOptions Json=new()
    {
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,
        MaxDepth=20,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow
    };
    internal static ToolArgs Parse(ToolSpec tool,JsonElement args)
    {
        if(args.ValueKind!=JsonValueKind.Object)throw new AutomationFault("INVALID_REQUEST");
        var allowed=tool.Optional.Concat(tool.Required).Append("timeoutMs").ToHashSet(StringComparer.Ordinal);
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var p in args.EnumerateObject())
        {
            if(!allowed.Contains(p.Name)||!seen.Add(p.Name)||p.Value.ValueKind==JsonValueKind.Null ||
                (p.Value.ValueKind==JsonValueKind.String && p.Value.GetString()!.Length is 0 or >150))
                throw new AutomationFault("INVALID_REQUEST");
            if(p.Name=="ignore")
            {
                if(p.Value.ValueKind!=JsonValueKind.Array || p.Value.GetArrayLength()>ImageRegistration.MaximumIgnoredRegions)
                    throw new AutomationFault("INVALID_REQUEST");
                foreach(var item in p.Value.EnumerateArray())
                    if(item.ValueKind!=JsonValueKind.Object || item.EnumerateObject().Count()!=4 ||
                        !new[]{"x","y","width","height"}.All(name=>item.TryGetProperty(name,out var v) && v.ValueKind==JsonValueKind.Number))
                        throw new AutomationFault("INVALID_REQUEST");
            }
        }
        if(tool.Required.Any(k=>!seen.Contains(k)))throw new AutomationFault("INVALID_REQUEST");
        var a=args.Deserialize<ToolArgs>(Json)??throw new AutomationFault("INVALID_REQUEST");
        if(a.TimeoutMs is <500 or >120000 || a.DelayMs is <0 or >10000 || a.Threshold is <0 or >255 ||
            a.Before is null && (a.Ignore is not null || seen.Contains("threshold")))throw new AutomationFault("INVALID_REQUEST");
        return a;
    }

    internal async Task<ToolResult> InvokeAsync(string name,JsonElement arguments,bool mcp,CancellationToken cancellation)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var token=limit.Token;
        try
        {
            var tool=Catalog.FirstOrDefault(t=>t.Name==name)??throw new AutomationFault("UNKNOWN_TOOL");
            var a=Parse(tool,arguments);
            limit.CancelAfter(a.TimeoutMs);
            token.ThrowIfCancellationRequested();
            var grant=await policy.AuthorizeAsync(caller(),mcp,token);
            if(tool.Desktop)
            {
                if(!grant.Capture)throw new AutomationFault("ACCESS_DENIED");
                var result=await CaptureChannel.RequestAsync(new(name,grant.Id,mcp,a.Output,a.WindowId,a.Monitor,
                    a.X,a.Y,a.Width,a.Height,a.DelayMs),token);
                return new(true,result);
            }
            var files=new AutomationFiles(policy,grant);
            if(a.CaseId is not null)
            {
                try{ EvidenceBundle.ValidateCase(a.CaseId); }
                catch(ArgumentException){throw new AutomationFault("INVALID_CASE");}
            }
            if(a.Output is not null)AutomationFiles.FileName(a.Output,name=="compare_images"?".png":".zip");
            var main=await files.ReadAsync(a.Image??a.After!,token);
            var image=new{main.Name,main.Sha256,width=main.Pixels.PixelWidth,height=main.Pixels.PixelHeight};
            EvidenceOcr? ocr=null;
            if(name!="compare_images")
            {
                ocr=await EvidenceAnalysis.ReadAsync(main.Pixels,token);
                policy.EnsureActive(grant);token.ThrowIfCancellationRequested();
                if(name=="ocr_image")return new(true,new{image,ocr});
            }
            LocalImage? first=null;
            EvidenceComparison? comparison=null;
            if(a.Before is not null)
            {
                first=await files.ReadAsync(a.Before,token);
                comparison=await EvidenceAnalysis.CompareAsync(first.Pixels,main.Pixels,a.Ignore??[],a.Threshold,token);
                if(name=="compare_images")
                {
                    var diff=await files.SaveImageAsync(a.Output!,comparison.Difference,token);
                    return new(true,new{before=new{first.Name,first.Sha256},after=image,comparison=comparison.Report,difference=diff});
                }
            }
            var bundle=new EvidenceBundle(a.CaseId!,main.Pixels,ocr!,first?.Pixels,comparison,main.Sha256,first?.Sha256);
            var archive=await files.ExportAsync(a.Output??$"Case-{a.CaseId}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.zip",bundle,token);
            return new(true,new{a.CaseId,image,archive,ocrStatus=ocr!.Status,ocr.SensitiveLines,comparison=comparison?.Report,disposition="REVIEW"});
        }
        catch(AutomationFault fault){return new(false,Error:fault.Code);}
        catch(OperationCanceledException){return new(false,Error:cancellation.IsCancellationRequested?"CANCELLED":"TIMEOUT");}
        catch(TimeoutException){return new(false,Error:"TIMEOUT");}
        catch(Exception error) when(error is not OutOfMemoryException)
        {
            return new(false,Error:error switch
            {
                JsonException or ArgumentException or OverflowException=>"INVALID_REQUEST",
                FileNotFoundException or DirectoryNotFoundException=>"NOT_FOUND",
                InvalidDataException=>"INVALID_DATA",
                IOException or UnauthorizedAccessException=>"IO_ERROR",
                _=>"PROCESSING_FAILED"
            });
        }
    }
}
