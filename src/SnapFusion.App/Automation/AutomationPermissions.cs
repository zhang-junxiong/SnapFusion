using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Automation;

internal sealed class AutomationFault(string code) : Exception(code)
{
    public string Code { get; } = code;
}

internal sealed record AutomationGrant(Guid Id,string Application,string Sha256,string Directory,bool Mcp,bool Capture)
{
    public override string ToString()=> $"{Path.GetFileName(Application)}  ·  {(Mcp?"CLI + MCP":"CLI")}  ·  {(Capture?"文件与请求截图":"仅文件")}\n{Directory}";
}

/// <summary>Grants are local profile data and are never part of portable settings or diagnostics.</summary>
internal sealed class AutomationPermissions(string profile)
{
    internal static readonly string DefaultProfile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SnapFusion");
    private readonly string path=Path.Combine(profile,"automation-grants.json");
    private readonly string config=Path.Combine(profile,"config.json");
    private static readonly JsonSerializerOptions Options = new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase,MaxDepth=12};
    private static byte[] Read(string file,int limit)
    {
        using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(input.Length<=0 || input.Length>limit)throw new AutomationFault("INVALID_POLICY");
        var bytes=new byte[(int)input.Length];
        input.ReadExactly(bytes);
        return bytes;
    }

    internal AutomationGrant[] Load()
    {
        if(!File.Exists(path))return [];
        var grants=JsonSerializer.Deserialize<AutomationGrant[]>(Read(path,65536),Options);
        if(grants is null || grants.Length>16 || grants.Any(g=>g is null || g.Id==Guid.Empty || g.Sha256 is not { Length:64 } ||
            !Path.IsPathFullyQualified(g.Application) || !Path.IsPathFullyQualified(g.Directory)))
            throw new AutomationFault("INVALID_POLICY");
        return grants;
    }

    internal void Store(AutomationGrant[] grants)
    {
        if(grants.Length>16)throw new AutomationFault("TOO_MANY_APPLICATIONS");
        if(grants.Length==0){ File.Delete(path);return; }
        Directory.CreateDirectory(profile);
        var data=JsonSerializer.SerializeToUtf8Bytes(grants,Options);
        if (data.Length>65536)throw new AutomationFault("INVALID_POLICY");
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        using (var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            try {stream.Write(data);stream.Flush(true);}
            catch {stream.Dispose();File.Delete(tmp);throw;}
        }
        try {File.Move(tmp,path,true);}
        finally {File.Delete(tmp);}
    }

    internal void CheckEnabled()
    {
        try
        {
            using var json=JsonDocument.Parse(Read(config,1024*1024));
            var props=json.RootElement;
            if(!props.TryGetProperty("sensitiveMode",out var field) || field.ValueKind!=JsonValueKind.False ||
                !props.TryGetProperty("schemaVersion",out var schema) || !schema.TryGetInt32(out var version) || version!=AppSettings.CurrentSchemaVersion ||
                props.EnumerateObject().Select(p=>p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=props.EnumerateObject().Count())
                throw new AutomationFault("PRIVACY_BLOCKED");
            var settings=props.Deserialize<AppSettings>(Options);
            if(settings is null || settings.SensitiveMode)throw new AutomationFault("PRIVACY_BLOCKED");
            settings.Validate();
        }
        catch (Exception e) when(e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        { throw new AutomationFault("PRIVACY_BLOCKED"); }
    }

    internal void EnsureActive(AutomationGrant grant)
    {
        if(!Load().Contains(grant))throw new AutomationFault("REVOKED");
        CheckEnabled();
    }

    internal async Task<AutomationGrant> AuthorizeAsync(string caller,bool mcp,CancellationToken token)
    {
        var hit=Load().SingleOrDefault(g=>string.Equals(g.Application,caller,StringComparison.OrdinalIgnoreCase));
        if(hit is null || (mcp && !hit.Mcp))throw new AutomationFault("ACCESS_DENIED");
        CheckEnabled();
        var hash=await DigestAsync(caller,token);
        if (!string.Equals(hit.Sha256,hash,StringComparison.Ordinal))throw new AutomationFault("APPLICATION_CHANGED");
        EnsureActive(hit);
        return hit;
    }

    internal static async Task<string> DigestAsync(string file,CancellationToken token)
    {
        ValidateLocal(file);
        using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,65536,true);
        return Convert.ToHexString(await SHA256.HashDataAsync(input,token));
    }

    // Reject UNC, device paths and reparse points throughout the selected path.
    internal static void ValidateLocal(string full)
    {
        if (!Path.IsPathFullyQualified(full) || full.Length<4 || !char.IsAsciiLetter(full[0]) ||
            full[1]!=':' || full[2]!='\\' || full.AsSpan(2).Contains(':') ||
            !string.Equals(Path.GetFullPath(full),full,StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(full[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new AutomationFault("LOCAL_PATH_REQUIRED");
        for(string? p=full;p is not null;p=Path.GetDirectoryName(p))
            if ((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new AutomationFault("LINK_NOT_ALLOWED");
    }

    // Resolve the process that actually launched this host. Neither the user-provided
    // MCP clientInfo nor command arguments can claim a trusted caller name.
    internal static string CallerOf(Process host)
    {
        if (NtQueryInformationProcess(host.Handle,0,out var info,Marshal.SizeOf<Basic>(),out _)!=0)
            throw new AutomationFault("CALLER_UNAVAILABLE");
        using var parent=Process.GetProcessById(checked((int)info.Parent));
        if(parent.HasExited || parent.StartTime>host.StartTime || parent.SessionId!=host.SessionId)
            throw new AutomationFault("CALLER_UNAVAILABLE");
        return parent.MainModule?.FileName ?? throw new AutomationFault("CALLER_UNAVAILABLE");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Basic { public nint ExitStatus,Peb,Affinity,Priority,Pid,Parent; }
    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(nint process,int type,out Basic value,int size,out int written);
}
