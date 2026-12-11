using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SnapFusion.App.Services;

internal sealed record BugEnvironment(string AppVersion,string OsVersion,string Architecture);
internal sealed record BugAttachmentPlan(BitmapSource Image,string Notes,BugEnvironment? Environment);
internal static class BugAttachmentExport
{
    public const int MaximumPixels=16_777_216;
    public const int MaximumNoteCharacters=10000;
    public static BugAttachmentPlan Plan(BitmapSource image,string notes,bool includeEnvironment)
    {
        ArgumentNullException.ThrowIfNull(image);ArgumentNullException.ThrowIfNull(notes);
        if(image.PixelWidth<1||image.PixelHeight<1||(long)image.PixelWidth*image.PixelHeight>MaximumPixels)throw new ArgumentException("ATTACHMENT_IMAGE_LIMIT");
        if(notes.Length>MaximumNoteCharacters)throw new ArgumentException("ATTACHMENT_NOTES_LIMIT");
        BitmapSource frozen=image.IsFrozen?image:image.Clone();if(!frozen.IsFrozen)frozen.Freeze();
        BugEnvironment? environment=includeEnvironment?new(Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]??"unknown",Environment.OSVersion.Version.ToString(),RuntimeInformation.ProcessArchitecture.ToString()):null;
        return new(frozen,notes,environment);
    }
    public static Task SaveAsync(BugAttachmentPlan plan,string destination,CancellationToken token=default, Dispatcher? publishDispatcher = null)=>Task.Run(()=>
    {
        ArgumentNullException.ThrowIfNull(plan);token.ThrowIfCancellationRequested();
        if(!Path.IsPathFullyQualified(destination)||!string.Equals(Path.GetExtension(destination),".zip",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("ATTACHMENT_DESTINATION");
        if(plan.Image.PixelWidth<1||plan.Image.PixelHeight<1||(long)plan.Image.PixelWidth*plan.Image.PixelHeight>MaximumPixels||plan.Notes.Length>MaximumNoteCharacters)throw new ArgumentException("ATTACHMENT_LIMIT");
        byte[] png=[],notes=[];byte[]? environment=null;
        string temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            notes=new UTF8Encoding(false,true).GetBytes(plan.Notes);
            png=ImageTransfer.EncodePng(plan.Image);
            environment=plan.Environment is null?null:JsonSerializer.SerializeToUtf8Bytes(plan.Environment);
            if(png.Length>128*1024*1024)throw new InvalidDataException("ATTACHMENT_SIZE");
            token.ThrowIfCancellationRequested();
            using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                using(var archive=new ZipArchive(output,ZipArchiveMode.Create,true))
                {
                    var files=new List<object>();
                    void Add(string name,byte[] data)
                    {token.ThrowIfCancellationRequested();using var entry=archive.CreateEntry(name,CompressionLevel.Fastest).Open();entry.Write(data);files.Add(new{name,bytes=data.Length,sha256=Convert.ToHexString(SHA256.HashData(data))});}
                    Add("screenshot.png",png);Add("notes.txt",notes);if(environment is not null)Add("environment.json",environment);
                    using var manifest=archive.CreateEntry("manifest.json").Open();JsonSerializer.Serialize(manifest,new{schemaVersion=1,width=plan.Image.PixelWidth,height=plan.Image.PixelHeight,environmentIncluded=environment is not null,files});
                }
                output.Flush(true);
            }
            // Serialize the publication with Workbench document changes. A redaction
            // committed before publication cancels this archive and preserves the destination.
            void Publish()
            {
                token.ThrowIfCancellationRequested();
                File.Move(temporary,destination,true);
            }
            if (publishDispatcher is null) Publish();
            else publishDispatcher.Invoke(Publish);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(png);CryptographicOperations.ZeroMemory(notes);if(environment is not null)CryptographicOperations.ZeroMemory(environment);
            if(File.Exists(temporary))File.Delete(temporary);
        }
    },token);
}
