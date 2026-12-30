using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;
using SnapFusion.App.Services;

namespace SnapFusion.App.Automation;

internal sealed record LocalImage(string Name,string Sha256,BitmapSource Pixels);
internal sealed record LocalArtifact(string Name,string Sha256,long Bytes);

/// <summary>Flat, explicitly approved input/output folder. No parameters are full paths.</summary>
internal sealed class AutomationFiles(AutomationPermissions policy,AutomationGrant grant)
{
    internal static string FileName(string name,params string[] extensions)
    {
        if(string.IsNullOrWhiteSpace(name) || name.Length>150 || name.StartsWith('.') ||
            name.Any(c=>!char.IsLetterOrDigit(c) && c is not ('-' or '_' or '.' or ' ' or '(' or ')')) ||
            name.Trim()!=name || !extensions.Contains(Path.GetExtension(name),StringComparer.OrdinalIgnoreCase))
            throw new AutomationFault("INVALID_FILE_NAME");
        string prefix=name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if(prefix is "NUL" or "AUX" or "CON" or "PRN" || (prefix.Length==4 && char.IsAsciiDigit(prefix[3]) && (prefix.StartsWith("COM",StringComparison.Ordinal) ||
            prefix.StartsWith("LPT",StringComparison.Ordinal))))throw new AutomationFault("INVALID_FILE_NAME");
        return name;
    }

    private string Resolve(string name)
    {
        policy.EnsureActive(grant);
        AutomationPermissions.ValidateLocal(grant.Directory);
        var full=Path.Combine(grant.Directory,name);
        if(!string.Equals(Path.GetDirectoryName(Path.GetFullPath(full)),grant.Directory,StringComparison.OrdinalIgnoreCase))
            throw new AutomationFault("INVALID_FILE_NAME");
        return full;
    }

    internal Task<LocalImage> ReadAsync(string name,CancellationToken token) => Task.Run(async () =>
    {
        string path=Resolve(FileName(name,".jpg",".jpeg",".png",".bmp"));
        AutomationPermissions.ValidateLocal(path);
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true);
        var actual=new StringBuilder(32768);
        uint count=GetFinalPathNameByHandle(file.SafeFileHandle,actual,(uint)actual.Capacity,0);
        if(count==0 || count>=actual.Capacity || !string.Equals(actual.ToString(),@"\\?\"+path,StringComparison.OrdinalIgnoreCase) ||
            !GetFileInformationByHandle(file.SafeFileHandle,out var info) || info.Links!=1)
            throw new AutomationFault("LINK_NOT_ALLOWED");
        if(file.Length is < 8 or > 134217728)throw new AutomationFault("INVALID_IMAGE");
        var header=new byte[8];
        await file.ReadExactlyAsync(header,token);
        if (!MatchesType(name,header))throw new AutomationFault("INVALID_IMAGE");
        file.Position=0;
        var hash=Convert.ToHexString(await SHA256.HashDataAsync(file,token));
        file.Position=0;
        BitmapSource bitmap;
        try {bitmap=ImageTransfer.Decode(file,ImageTransfer.MaximumImagePixels,token);}
        catch(Exception e) when(e is not (OperationCanceledException or OutOfMemoryException)) {throw new AutomationFault("INVALID_IMAGE");}
        policy.EnsureActive(grant);
        return new LocalImage(name,hash,bitmap);
    },token);

    private static bool MatchesType(string name,byte[] header) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" => header is [137,80,78,71,13,10,26,10],
        ".bmp" => header is [66,77,..],
        ".jpg" or ".jpeg" => header is [255,216,255,..],
        _ => false
    };

    internal Task<LocalArtifact> SaveImageAsync(string name,BitmapSource bitmap,CancellationToken token) =>
        PublishAsync(FileName(name,".png"),".png",async tmp=>
        {
            var png=await Task.Run(()=>ImageTransfer.EncodePng(bitmap),token);
            try
            {
                using var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
                await output.WriteAsync(png,token);
                output.Flush(true);
            }
            finally {CryptographicOperations.ZeroMemory(png);}
        },token);

    internal Task<LocalArtifact> ExportAsync(string name,EvidenceBundle bundle,CancellationToken token) =>
        PublishAsync(FileName(name,".zip"),".zip",tmp=>bundle.SaveAsync(tmp,token),token);

    private async Task<LocalArtifact> PublishAsync(string name,string ext,Func<string,Task> stage,CancellationToken token)
    {
        string path=Resolve(name);
        if (File.Exists(path)||Directory.Exists(path))throw new AutomationFault("FILE_EXISTS");
        string tmp=Resolve(".sf-"+Guid.NewGuid().ToString("N")+ext);
        try
        {
            token.ThrowIfCancellationRequested();
            await stage(tmp);
            long size;string hash;
            using (var staged=new FileStream(tmp,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true))
            {
                size=staged.Length;
                hash=Convert.ToHexString(await SHA256.HashDataAsync(staged,token));
            }
            policy.EnsureActive(grant);
            AutomationPermissions.ValidateLocal(tmp);
            token.ThrowIfCancellationRequested();
            File.Move(tmp,path);
            return new LocalArtifact(name,hash,size);
        }
        finally { if(File.Exists(tmp))File.Delete(tmp); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoNative
    {
        public uint Flags;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;
        public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file,StringBuilder name,uint capacity,uint flags);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileInfoNative info);
}
