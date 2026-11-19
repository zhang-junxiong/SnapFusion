using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed partial class BugAttachmentTests
{
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ArchiveContainsOnlyReviewedEntriesAndOptionalFixedEnvironment(bool includeEnvironment)
    {
        using var directory=new TestDirectory();string output=Path.Combine(directory.Path,"issue.zip");string notes="复现步骤\n1. 点击按钮\n预期：保存成功。";
        var plan=BugAttachmentExport.Plan(Image(),notes,includeEnvironment);
        Assert.Equal(includeEnvironment,plan.Environment is not null);
        await BugAttachmentExport.SaveAsync(plan,output,TestContext.Current.CancellationToken);
        using var archive=ZipFile.OpenRead(output);
        string[] expected=includeEnvironment?["environment.json","manifest.json","notes.txt","screenshot.png"]:["manifest.json","notes.txt","screenshot.png"];
        Assert.Equal(expected,archive.Entries.Select(x=>x.FullName).Order().ToArray());
        using(var reader=new StreamReader(archive.GetEntry("notes.txt")!.Open(),Encoding.UTF8))Assert.Equal(notes,await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
        using(var manifest=JsonDocument.Parse(archive.GetEntry("manifest.json")!.Open()))
        {
            Assert.Equal(includeEnvironment,manifest.RootElement.GetProperty("environmentIncluded").GetBoolean());
            foreach(var entry in manifest.RootElement.GetProperty("files").EnumerateArray())
            {
                using var data=archive.GetEntry(entry.GetProperty("name").GetString()!)!.Open();using var copy=new MemoryStream();await data.CopyToAsync(copy,TestContext.Current.CancellationToken);
                Assert.Equal(copy.Length,entry.GetProperty("bytes").GetInt64());Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(copy.ToArray())),entry.GetProperty("sha256").GetString());
            }
        }
        if(includeEnvironment){using var environment=JsonDocument.Parse(archive.GetEntry("environment.json")!.Open());Assert.Equal(new[]{"AppVersion","Architecture","OsVersion"},environment.RootElement.EnumerateObject().Select(x=>x.Name).Order().ToArray());}
        using var png=new MemoryStream();using(var source=archive.GetEntry("screenshot.png")!.Open())await source.CopyToAsync(png,TestContext.Current.CancellationToken);png.Position=0;
        var bitmap=new PngBitmapDecoder(png,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];Assert.Equal(2,bitmap.PixelWidth);Assert.Equal(2,bitmap.PixelHeight);
        byte[] actual=new byte[16];new FormatConvertedBitmap(bitmap,PixelFormats.Bgra32,null,0).CopyPixels(actual,8,0);Assert.Equal(Pixels,actual);
    }
    [Fact]
    public async Task CancellationAndLockedDestinationPreserveExistingFileAndLeaveNoTemporaryArchive()
    {
        using var directory=new TestDirectory();string output=Path.Combine(directory.Path,"issue.zip");byte[] sentinel=[1,2,3];File.WriteAllBytes(output,sentinel);var plan=BugAttachmentExport.Plan(Image(),"note",false);
        using var cancel=new CancellationTokenSource();cancel.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>BugAttachmentExport.SaveAsync(plan,output,cancel.Token));
        using(var locked=new FileStream(output,FileMode.Open,FileAccess.Read,FileShare.Read))
        {Exception? error=await Record.ExceptionAsync(()=>BugAttachmentExport.SaveAsync(plan,output,TestContext.Current.CancellationToken));Assert.True(error is IOException or UnauthorizedAccessException);}
        Assert.Equal(sentinel,File.ReadAllBytes(output));Assert.Empty(Directory.GetFiles(directory.Path,"*.tmp"));
    }
    [Fact]
    public void NotesLimitAndSnapshotAreExplicit()
    {
        var image=Image();Assert.Throws<ArgumentException>(()=>BugAttachmentExport.Plan(image,new string('x',10001),false));
        var plan=BugAttachmentExport.Plan(image,"current note",false);Assert.True(plan.Image.IsFrozen);Assert.Null(plan.Environment);Assert.Equal("current note",plan.Notes);
    }
    [Fact]
    public async Task RealAttachmentWindowDefaultsToNoEnvironmentAndClosesWithoutCreatingFiles()
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{var dispatcher=Dispatcher.CurrentDispatcher;SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async()=>{BugAttachmentWindow? window=null;try{
                window=new(Image());window.Show();Assert.Null(window.CurrentPlan.Environment);
                var check=Descendants(window).OfType<CheckBox>().Single();Assert.False(check.IsChecked);check.IsChecked=true;Assert.NotNull(window.CurrentPlan.Environment);check.IsChecked=false;Assert.Null(window.CurrentPlan.Environment);
                window.Close();await window.CleanupTask;done.TrySetResult();
            }catch(Exception ex){done.TrySetException(ex);}finally{window?.Close();dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);}}));Dispatcher.Run();}){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();await done.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);
    }
    private static readonly byte[] Pixels=[10,20,30,255,40,50,60,255,70,80,90,255,100,110,120,255];
    private static BitmapSource Image(){var image=BitmapSource.Create(2,2,96,96,PixelFormats.Bgra32,null,Pixels,8);image.Freeze();return image;}
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root){for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var next=VisualTreeHelper.GetChild(root,i);yield return next;foreach(var child in Descendants(next))yield return child;}}
    private sealed class TestDirectory:IDisposable{public string Path{get;}=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"SnapFusion-attachment-"+Guid.NewGuid().ToString("N"));public TestDirectory(){Directory.CreateDirectory(Path);}public void Dispose(){Directory.Delete(Path,true);}}
}
