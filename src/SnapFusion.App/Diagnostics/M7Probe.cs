using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Diagnostics;

public static class M7Probe
{
    public static async Task<int> RunAsync(string directory)
    {
        Directory.CreateDirectory(directory);var checks=new Dictionary<string,bool>();string? failure=null;string stage="input";
        var window=new ComparisonWindow{Left=60,Top=60,Topmost=true};
        void Check(string name,bool value){checks[name]=value;if(!value)throw new InvalidOperationException(name);}
        try
        {
            byte[] a=new byte[320*180*4],b=new byte[304*180*4];
            for(int y=0;y<180;y++)for(int x=0;x<320;x++){int i=(y*320+x)*4;a[i]=(byte)(x%120+60);a[i+1]=(byte)(y+30);a[i+2]=(byte)(x%200+20);a[i+3]=255;}
            for(int y=0;y<180;y++)a.AsSpan((y*320+16)*4,304*4).CopyTo(b.AsSpan(y*304*4));
            for(int y=60;y<90;y++)for(int x=80;x<120;x++){int i=(y*304+x)*4;b[i+2]=(byte)(255-b[i+2]);}
            BitmapSource Bitmap(byte[] pixels,int width){var bitmap=BitmapSource.Create(width,180,96,96,PixelFormats.Bgra32,null,pixels,width*4);bitmap.Freeze();return bitmap;}
            string original=Path.Combine(directory,"input-a.png");ImageTransfer.Save(Bitmap(a,320),original);ImageTransfer.Save(Bitmap(b,304),Path.Combine(directory,"input-b.png"));
            window.Show();await window.SetImageAsync(true,ImageTransfer.LoadFile(original),original);await window.SetImageAsync(false,ImageTransfer.LoadFile(Path.Combine(directory,"input-b.png")));await window.PendingOperation;
            Check("side-by-side-real-result",window.CurrentMetrics?.FullWidth==640);await Snapshot("01-side-by-side.png");
            var mode=Named<ComboBox>(window,"查看");var align=Named<ComboBox>(window,"对齐");
            stage="modes";
            mode.SelectedIndex=1;await window.PendingOperation;Check("overlay-real-result",window.CurrentMetrics?.FullWidth==320);await Snapshot("02-overlay.png");
            mode.SelectedIndex=2;Named<Slider>(window,"A 占比").Value=50;await window.PendingOperation;Check("swipe-real-result",window.CurrentMetrics is not null);await Snapshot("03-swipe.png");
            align.SelectedIndex=1;await window.PendingOperation;Check("centered-offset",window.CurrentMetrics?.OffsetX==8);
            align.SelectedIndex=2;Named<TextBox>(window,"B 的 X").Text="16";Named<TextBox>(window,"Y").Text="0";await Click("应用偏移");await window.PendingOperation;
            mode.SelectedIndex=3;await window.PendingOperation;Check("manual-registration-known-change-count",window.CurrentMetrics?.ChangedPixels==4080);Check("manual-canvas-no-resampling",window.CurrentMetrics?.CanvasWidth==320&&window.CurrentMetrics.CanvasHeight==180);await Snapshot("04-manual-difference.png");
            stage="export";string output=Path.Combine(directory,"difference.png");await window.ExportDifferenceAsync(output);var decoded=ImageTransfer.LoadFile(output);
            Check("png-full-resolution",decoded.PixelWidth==320&&decoded.PixelHeight==180);byte[] actual=new byte[320*180*4];decoded.CopyPixels(actual,320*4,0);
            int red=0;for(int i=0;i<actual.Length;i+=4)if(actual[i]==48&&actual[i+1]==48&&actual[i+2]==230&&actual[i+3]==255)red++;
            Check("png-known-highlight-count",red==4080);
            var reread=ImageTransfer.LoadFile(original);byte[] unchanged=new byte[a.Length];reread.CopyPixels(unchanged,320*4,0);Check("source-file-unchanged",a.SequenceEqual(unchanged));
            stage="source-protection";string retryOutput=Path.Combine(directory,"protected-difference.png");
            byte[]? previousExport=File.Exists(retryOutput)?File.ReadAllBytes(retryOutput):null;
            using(var writer=File.Open(original,FileMode.Open,FileAccess.ReadWrite,FileShare.Read))
            {
                bool rejected=false;try{await window.ExportDifferenceAsync(retryOutput);}catch(IOException){rejected=true;}
                Check("busy-source-cannot-export-without-protection",rejected&&(previousExport is null?!File.Exists(retryOutput):previousExport.SequenceEqual(File.ReadAllBytes(retryOutput))));
            }
            await window.ExportDifferenceAsync(retryOutput);
            using(var exclusive=File.Open(original,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                Check("source-guard-releases-and-export-recovers",ImageTransfer.LoadFile(retryOutput).PixelWidth==320);
            Named<Slider>(window,"差异阈值").Value=255;await window.PendingOperation;Check("missing-region-remains-visible-at-max-threshold",window.CurrentMetrics?.ChangedPixels==2880);
            stage="core-capture";window.SuspendForCoreCapture();await window.PendingOperation;Check("comparison-hidden-for-core-capture",!window.IsVisible);
            stage="workbench-entry";
            string data=Path.Combine(directory,"isolated-app");new AppSettingsStore(Path.Combine(data,"config.json")).Save(new AppSettings{
                HistoryEnabled=false,SensitiveMode=true,CaptureHotkeyEnabled=false,PinVisibilityHotkeyEnabled=false,PinTopmostHotkeyEnabled=false,PinRecoverHotkeyEnabled=false});
            var workbench=new WorkbenchWindow(false,data){Left=60,Top=60};
            ComparisonWindow? opened=null;BugAttachmentWindow? attachment=null;
            try
            {
                workbench.Show();await workbench.PersistenceReady;workbench.SetImage(Bitmap(a,320));
                workbench.NavigateTo(WorkbenchPage.Tools);
                workbench.UpdateLayout();
                Descendants(workbench).OfType<Button>().Single(x=>Equals(x.Content,"图片对比…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await workbench.PendingCommand;
                opened=Application.Current.Windows.OfType<ComparisonWindow>().Single(x=>!ReferenceEquals(x,window));await opened.PendingCommand;
                Check("workbench-opens-comparison",opened.IsVisible);opened.Close();await opened.CleanupTask;
                Descendants(workbench).OfType<Button>().Single(x=>Equals(x.Content,"问题附件…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await workbench.PendingCommand;
                attachment=Application.Current.Windows.OfType<BugAttachmentWindow>().Single();attachment.Topmost=true;
                Check("attachment-environment-default-off",attachment.CurrentPlan.Environment is null);
                Descendants(attachment).OfType<TextBox>().Single().Text="自有测试图案：确认变更矩形与缺失边缘。";
                await BugAttachmentExport.SaveAsync(attachment.CurrentPlan,Path.Combine(directory,"issue-default.zip"));
                Descendants(attachment).OfType<CheckBox>().Single().IsChecked=true;
                Check("attachment-environment-explicit-opt-in",attachment.CurrentPlan.Environment is not null);
                await BugAttachmentExport.SaveAsync(attachment.CurrentPlan,Path.Combine(directory,"issue-with-environment.zip"));
                await SnapshotWindow(attachment,"05-attachment-review.png");
                using(var zip=System.IO.Compression.ZipFile.OpenRead(Path.Combine(directory,"issue-default.zip")))Check("default-attachment-has-only-three-reviewed-files",zip.Entries.Count==3&&zip.GetEntry("environment.json") is null);
                using(var zip=System.IO.Compression.ZipFile.OpenRead(Path.Combine(directory,"issue-with-environment.zip")))Check("opt-in-attachment-has-environment",zip.Entries.Count==4&&zip.GetEntry("environment.json") is not null);
                Descendants(attachment).OfType<CheckBox>().Single().IsChecked=false;
                await attachment.SaveToAsync(()=>null);
                Check("attachment-picker-cancel-retains-reviewed-content",attachment.CurrentPlan.Environment is null&&attachment.CurrentPlan.Notes=="自有测试图案：确认变更矩形与缺失边缘。"&&Descendants(attachment).OfType<TextBlock>().Any(block=>block.Text.Contains("已取消导出",StringComparison.Ordinal)));
                string archivePath=Path.Combine(directory,"attachment-output-"+Guid.NewGuid().ToString("N")+".zip");byte[] sentinel=[1,2,3];File.WriteAllBytes(archivePath,sentinel);
                using(var locked=new FileStream(archivePath,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    await attachment.SaveToAsync(()=>archivePath);
                    Check("attachment-locked-target-preserved",File.ReadAllBytes(archivePath).SequenceEqual(sentinel)&&Descendants(attachment).OfType<TextBlock>().Any(block=>block.Text.Contains("可重试",StringComparison.Ordinal))&&Directory.GetFiles(directory,"*.tmp").Length==0);
                    await SnapshotWindow(attachment,"07-attachment-locked.png");
                }
                await attachment.SaveToAsync(()=>archivePath);
                using(var zip=System.IO.Compression.ZipFile.OpenRead(archivePath))Check("attachment-export-retry-defaults-to-reviewed-files",zip.Entries.Count==3&&zip.GetEntry("environment.json") is null&&zip.GetEntry("notes.txt") is not null);
                bool? premature=null;int writes=0;
                await attachment.SaveToAsync(()=>
                {
                    attachment.Close();var frame=new System.Windows.Threading.DispatcherFrame();
                    attachment.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,new Action(()=>frame.Continue=false));System.Windows.Threading.Dispatcher.PushFrame(frame);
                    premature=attachment.CleanupTask.IsCompleted;return archivePath;
                },(_,_,_)=>{writes++;return Task.CompletedTask;});
                await attachment.CleanupTask;Check("attachment-nested-picker-waits-for-operation",premature==false&&writes==0);
                await workbench.CloseSessionAsync();
                Check("attachment-does-not-create-history",!Directory.Exists(Path.Combine(data,"history")));
            }
            finally{if(opened?.IsVisible==true){opened.Close();await opened.CleanupTask;}if(attachment?.IsVisible==true){attachment.Close();await attachment.CleanupTask;}await workbench.CloseSessionAsync();}
            stage="export-cancellation";
            var exportWindow=new ComparisonWindow{Left=60,Top=60,Topmost=true};
            try
            {
                exportWindow.Show();await exportWindow.SetImageAsync(true,Bitmap(a,320));await exportWindow.SetImageAsync(false,Bitmap(b,304));await exportWindow.PendingOperation;
                var preview=Named<Image>(exportWindow,"实际图片对比预览");var retained=preview.Source;var feedback=Named<TextBlock>(exportWindow,"对比状态");
                string exportData=Path.Combine(directory,"export-cancellation",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(exportData);
                string path=Path.Combine(exportData,"existing.png");byte[] originalPng=ImageTransfer.EncodePng(Bitmap(a,320));File.WriteAllBytes(path,originalPng);
                await exportWindow.SaveDifferenceToAsync(()=>null);
                Check("difference-export-picker-cancel",feedback.Text.Contains("已取消导出",StringComparison.Ordinal)&&ReferenceEquals(retained,preview.Source));
                using(var locked=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    await exportWindow.SaveDifferenceToAsync(()=>path);
                    Check("difference-export-locked-target-preserved",File.ReadAllBytes(path).SequenceEqual(originalPng)&&ReferenceEquals(retained,preview.Source)&&feedback.Text.Contains("可重试",StringComparison.Ordinal)&&Directory.GetFiles(exportData,"*.tmp").Length==0);
                    await SnapshotWindow(exportWindow,"06-export-locked.png");
                }
                await exportWindow.SaveDifferenceToAsync(()=>path);
                Check("difference-export-retry-succeeds",feedback.Text=="差异 PNG 已保存，原图没有改写。"&&ImageTransfer.LoadFile(path).PixelWidth==320);
                byte[] saved=File.ReadAllBytes(path);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                CancellationToken observed=default;
                Task pending=exportWindow.SaveDifferenceToAsync(()=>path,async(image,file,token)=>{observed=token;entered.SetResult();await release.Task;await ImageTransfer.SaveAsync(image,file,token);});
                try
                {
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));exportWindow.Close();await System.Windows.Threading.Dispatcher.Yield();
                    bool waiting=!exportWindow.CleanupTask.IsCompleted&&observed.IsCancellationRequested;
                    release.SetResult();await pending;await exportWindow.CleanupTask;
                    Check("difference-export-close-cancels-and-drains",waiting&&File.ReadAllBytes(path).SequenceEqual(saved)&&Directory.GetFiles(exportData,"*.tmp").Length==0);
                }
                finally{release.TrySetResult();await pending;}
            }
            finally{exportWindow.Close();await exportWindow.CleanupTask;}
            var nestedWindow=new ComparisonWindow{ShowActivated=false};
            try
            {
                nestedWindow.Show();await nestedWindow.SetImageAsync(true,Bitmap(a,320));await nestedWindow.SetImageAsync(false,Bitmap(b,304));await nestedWindow.PendingOperation;
                bool? premature=null;int writes=0;
                await nestedWindow.SaveDifferenceToAsync(()=>
                {
                    nestedWindow.Close();var frame=new System.Windows.Threading.DispatcherFrame();
                    nestedWindow.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,new Action(()=>frame.Continue=false));System.Windows.Threading.Dispatcher.PushFrame(frame);
                    premature=nestedWindow.CleanupTask.IsCompleted;return Path.Combine(directory,"unused-nested.png");
                },(_,_,_)=>{writes++;return Task.CompletedTask;});
                await nestedWindow.CleanupTask;
                Check("comparison-nested-picker-does-not-complete-cleanup-early",premature==false&&writes==0);
            }
            finally{nestedWindow.Close();await nestedWindow.CleanupTask;}
        }
        catch(Exception ex)when(ex is not OutOfMemoryException){failure=ex.GetType().Name+":"+ex.HResult.ToString("X8");}
        finally{window.Close();await window.CleanupTask;}
        File.WriteAllText(Path.Combine(directory,"report.json"),JsonSerializer.Serialize(new{checks,stage,failure},new JsonSerializerOptions{WriteIndented=true}));
        return failure is null?0:1;
        async Task Click(string name){var button=Descendants(window).OfType<Button>().Single(x=>Equals(x.Content,name));button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await window.PendingCommand;}
        async Task Snapshot(string name)
            => await SnapshotWindow(window,name);
        async Task SnapshotWindow(Window owner,string name)
        {
            await Task.Delay(150);var content=(FrameworkElement)owner.Content;var p=content.PointToScreen(new Point(0,0));var dpi=VisualTreeHelper.GetDpi(content);
            var frame=await new GdiCaptureProvider().CaptureAsync(new CaptureRequest(new PixelRect((int)p.X,(int)p.Y,(int)(content.ActualWidth*dpi.DpiScaleX),(int)(content.ActualHeight*dpi.DpiScaleY))));ImageTransfer.Save(ImageTransfer.ToBitmap(frame),Path.Combine(directory,name));
        }
    }
    private static T Named<T>(DependencyObject root,string name)where T:DependencyObject=>Descendants(root).OfType<T>().Single(x=>AutomationProperties.GetName(x)==name);
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root){for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var next=VisualTreeHelper.GetChild(root,i);yield return next;foreach(var child in Descendants(next))yield return child;}}
}
