using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Diagnostics;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class InterfaceLanguageTests
{
    [Theory]
    [InlineData("en-US","Workspace","Workflows")]
    [InlineData("zh-CN","工作台","截图工作流")]
    [InlineData("zh-TW","工作台","截圖工作流")]
    public Task LanguageResourcesKeepNavigationAndWorkflowModesUsable(string language,string home,string workflow)=>
        G02TestSupport.RunOnStaDispatcherAsync(async(token,_)=>
        {
            var old=UiText.Language;
            UiText.Initialize(language);
            var main=new WorkbenchWindow(false) { ShowActivated=false,Width=840,Height=600 };
            try
            {
                var settings=new AppSettings { Language=language };
                Assert.Equal(language,PortableSettings.Import(PortableSettings.Export(settings),new()).Language);
                Assert.Equal("user input",UiText.T("user input"));
                Assert.Equal(home,UiText.T("工作台"));
                Assert.Equal(workflow,UiText.T("截图工作流"));
                main.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                foreach(var size in new[]{(840,600),(1120,820)})
                {
                    main.Width=size.Item1;main.Height=size.Item2;
                    foreach(var page in new[]{WorkbenchPage.Home,WorkbenchPage.Tools,WorkbenchPage.Settings,WorkbenchPage.Pins,WorkbenchPage.Updates})
                    {
                        main.NavigateTo(page);
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        main.UpdateLayout();
                        Assert.True(main.ActivePageContent.IsVisible);
                        if(page==WorkbenchPage.Settings)
                        {
                            var tabs=Desc<TabControl>(main.ActivePageContent).Single();
                            tabs.SelectedIndex=tabs.Items.Count-1;
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                            Assert.Contains(Desc<ComboBox>(main.ActivePageContent),cb=>cb.Items.Cast<object>().Any(i=>i.ToString()=="English"));
                        }
                        if(page==WorkbenchPage.Tools)
                        {
                            var target=Desc<Button>(main).Single(b=>AutomationProperties.GetName(b)==workflow);
                            Assert.True(target.IsVisible && target.IsEnabled && target.ActualWidth>120);
                        }
                        if(language=="en-US") Save(main,$"{page}-{size.Item1}");
                    }
                }
                main.NavigateTo(WorkbenchPage.Home);
                main.SetImage(M4Probe.Fixture());
                Assert.True(main.EnableDrafts());
                main.SetImage(M4Probe.Fixture());
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if(language=="en-US")Save(main,"tabs");
                Assert.True(main.SwitchDraft(1));
                var dialog=new WorkflowWindow(M4Probe.Fixture(),token) {ShowActivated=false};
                try
                {
                    dialog.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var choices=Desc<ComboBox>(dialog).First(x=>x.Items.Count==5);
                    Assert.Equal(5,choices.Items.Cast<string>().Distinct().Count());
                    choices.SelectedIndex=4;
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    if(language=="en-US")Save(dialog,"redact");
                    Assert.Contains(Desc<Button>(dialog),x=>Equals(x.Content,UiText.T("预览不透明遮盖")));
                }
                finally{ dialog.Close(); }
            }
            finally{ main.Close();UiText.Initialize(old); }
        },TestContext.Current.CancellationToken,null);

    private static IEnumerable<T> Desc<T>(DependencyObject root) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T result)yield return result;
            foreach(var item in Desc<T>(child))yield return item;
        }
    }

    private static void Save(Window window,string name)
    {
        if(Environment.GetEnvironmentVariable("SNAPFUSION_LANGUAGE_EVIDENCE") is not {Length:>0} folder)return;
        Directory.CreateDirectory(folder);
        var content=(FrameworkElement)window.Content;
        var rendered=new RenderTargetBitmap((int)content.ActualWidth,(int)content.ActualHeight,96,96,PixelFormats.Pbgra32);
        rendered.Render(content);
        using var output=new FileStream(Path.Combine(folder,name+".png"),FileMode.CreateNew);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(rendered));png.Save(output);
    }
}
