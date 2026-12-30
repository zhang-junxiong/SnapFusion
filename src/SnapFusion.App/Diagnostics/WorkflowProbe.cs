using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;
using static SnapFusion.App.Diagnostics.SecondaryWindowProbe;

namespace SnapFusion.App.Diagnostics;

/// <summary>Isolated workbench, generated document, application styles, no user data or clipboard.</summary>
internal static class WorkflowProbe
{
    internal static async Task<int> RunAsync(string directory)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("EVIDENCE_EXISTS");
        Directory.CreateDirectory(directory);
        var checks=new Dictionary<string,bool>();
        string? failure=null;
        using var time=new CancellationTokenSource(TimeSpan.FromSeconds(80));
        string initial=UiText.Language;
        try
        {
            foreach(string locale in new[]{"zh-CN","en-US","zh-TW"})
            {
                UiText.Initialize(locale);
                string data=Path.Combine(directory,locale,"data");
                var theme=locale=="en-US"?"Dark":"Light";
                new AppSettingsStore(Path.Combine(data,"config.json")).Save(new()
                {
                    CaptureHotkeyEnabled=false,PinVisibilityHotkeyEnabled=false,PinRecoverHotkeyEnabled=false,
                    PinTopmostHotkeyEnabled=false,HistoryEnabled=false,RestorePins=false,Theme=theme,Language=locale
                });
                var workbench=new WorkbenchWindow(false,data){Width=920,Height=620,ShowActivated=false};
                var source=M4Probe.Fixture();
                try
                {
                    workbench.Show();await workbench.PersistenceReady;await Idle();
                    workbench.SetImage(source);
                    var first=workbench.Editor!;
                    first.Document.RotateClockwise();
                    var start=Children<Button>(workbench).Single(b=>Equals(b.Content,UiText.T("暂存草稿")));
                    start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Idle();
                    workbench.SetImage(Pattern());await Idle();
                    checks[locale+"-two-tabs"]=workbench.DraftCount==2 && !workbench.Editor!.Document.CanUndo;
                    checks[locale+"-independent-undo"]=workbench.SwitchDraft(1) && ReferenceEquals(workbench.Editor,first) && first.Document.CanUndo;
                    await Idle();
                    Snapshot(workbench,Path.Combine(directory,locale+"-tabs.png"));
                    first.Document.Undo();
                    workbench.CloseDraft(1,()=>true);
                    workbench.CloseDraft(2,()=>true);
                    var window=new WorkflowWindow(source,time.Token){Owner=workbench,ShowActivated=false};
                    try
                    {
                        window.Show();await Idle();
                        var picker=Children<ComboBox>(window).Single(x=>x.Items.Count==5);
                        checks[locale+"-theme"]=window.Background is SolidColorBrush background && ((background.Color.R<128)==(theme=="Dark"));
                        foreach(int width in new[]{920,650})
                        {
                            window.Width=width;window.Height=width==920?610:410;
                            for(int i=0;i<5;i++)
                            {
                                picker.SelectedIndex=i;await Idle();
                                var actions=Children<Button>(window).Where(x=>x.IsVisible && x.Parent is WrapPanel).ToArray();
                                checks[$"{locale}-{width}-preset-{i}"]=Visible(picker,window) &&
                                    actions.Length>=(i==0?2:3) && actions.All(b=>Visible(b,window)) &&
                                    Children<Image>(window).Any(image=>ReferenceEquals(image.Source,source) && Visible(image,window));
                                if(i is 2 or 4)Snapshot(window,Path.Combine(directory,$"{locale}-{width}-workflow-{i}.png"));
                            }
                        }
                        if(locale=="zh-CN")
                        {
                            window.Width=920;window.Height=610;
                            picker.SelectedIndex=2;
                            var field=Children<TextBox>(window).Single(t=>t.MaxLength==72);
                            field.Text="C0027831";await Idle();
                            var prepare=Children<Button>(window).Single(b=>Equals(b.Content,"生成预览"));
                            prepare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            while(!prepare.IsEnabled)await Task.Delay(40,time.Token);
                            await Idle();
                            checks["real-offline-ocr-preview"]=Children<TextBox>(window).Any(t=>t.IsReadOnly &&
                                t.Text.Contains("C0027831",StringComparison.Ordinal) && t.Text.Contains("2026",StringComparison.Ordinal));
                            var save=Children<Button>(window).Single(b=>Equals(b.Content,"保存证据包…"));
                            checks["export-enabled-after-preview"]=save.IsEnabled && Visible(save,window);
                            Snapshot(window,Path.Combine(directory,"evidence-preview.png"));
                            field.Text="changed";checks["edit-invalidates-preview"]=!save.IsEnabled;
                        }
                    }
                    finally { window.Close(); }
                }
                finally
                {
                    while(workbench.ActiveDraft!=0 && workbench.CloseDraft(workbench.ActiveDraft,()=>true)){}
                    await workbench.CloseSessionAsync();
                }
            }
        }
        catch(Exception e) when(e is not OutOfMemoryException){failure=e.GetType().Name+": "+e.Message;}
        finally {UiText.Initialize(initial);}
        bool passed=failure is null && checks.Count==42 && checks.Values.All(v=>v);
        await File.WriteAllTextAsync(Path.Combine(directory,"report.json"),JsonSerializer.Serialize(new {passed,failure,checks,
            scope="App styles, two sizes and three UI languages. Synthetic images, in-memory tabs and real local OCR. No file chooser, clipboard or remote calls."},new JsonSerializerOptions{WriteIndented=true}));
        return passed?0:1;
    }
}
