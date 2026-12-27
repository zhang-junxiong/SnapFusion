using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;

namespace SnapFusion.Tests.Integration;

public sealed class ThemeTextInheritanceTests
{
    [Fact]
    public void DistinctCaptureCommandsKeepTheirOwnSymbolsInsideTheIconGrid()
    {
        var icons = new[] { "区域 / 窗口截图", "长截图…", "重截上次区域", "最近与常用选区…" }
            .Select(SnapFusion.App.UiTheme.SuggestIcon).ToArray();
        Assert.Equal(["capture", "scroll", "retake", "regions"], icons);
        foreach (string name in new[] { "open", "copy", "save", "pin", "trash", "retake", "regions", "scan", "pipette",
            "compare", "attachment", "scroll", "clipboard", "image", "eye", "search", "refresh", "window", "export", "favorite", "restore" })
        {
            Geometry icon = SnapFusion.App.UiTheme.GeometryFor(name);
            Assert.True(icon.IsFrozen && !icon.Bounds.IsEmpty && new Rect(0, 0, 24, 24).Contains(icon.Bounds), name);
        }
    }

    [Fact]
    public Task VisibleButtonTextAndOrdinaryTextFollowTheActualApplicationStylesAcrossThemeChanges() => OnSta(async () =>
    {
        ResourceDictionary resources = ApplicationResources();
        var primary = new Button { Content = "复制", Style = (Style)resources["PrimaryButton"] };
        var elementContent = new TextBlock { Text = "元素内容" };
        var elementPrimary = new Button { Content = elementContent, Style = (Style)resources["PrimaryButton"] };
        var danger = new Button { Content = "删除", Style = (Style)resources["DangerButton"] };
        var regular = new Button { Content = "保存" };
        var ordinary = new TextBlock { Text = "普通说明" };
        var muted = new TextBlock { Text = "次要说明" };
        muted.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush");
        var content = new StackPanel { Margin = new Thickness(12) };
        foreach (var item in new FrameworkElement[] { primary, elementPrimary, danger, regular, ordinary, muted }) content.Children.Add(item);
        var window = new Window { Width = 320, Height = 360, ShowActivated = false, ShowInTaskbar = false,
            Resources = resources, Style = (Style)resources["AppWindow"], Content = content };
        try
        {
            window.Show(); await Idle();
            TextBlock generated = VisibleText(primary, "复制");
            foreach (string theme in new[] { "Light", "Dark", "Light" })
            {
                ApplyPalette(resources, theme); await Idle();
                Assert.Same(generated, VisibleText(primary, "复制"));
                AssertText(generated, Brush(resources, "OnPrimaryBrush"));
                AssertText(elementContent, Brush(resources, "OnPrimaryBrush"));
                AssertText(VisibleText(danger, "删除"), Brush(resources, "DangerBrush"));
                AssertText(VisibleText(regular, "保存"), Brush(resources, "ForegroundBrush"));
                AssertText(ordinary, Brush(resources, "ForegroundBrush"));
                AssertText(muted, Brush(resources, "MutedForegroundBrush"));
                var chrome = Assert.IsType<Border>(primary.Template.FindName("chrome", primary));
                AssertContrast(generated.Foreground, chrome.Background, theme + " rendered primary text");
                foreach (string background in new[] { "PrimaryBrush", "PrimaryHoverBrush", "PrimaryPressedBrush" })
                    AssertContrast(generated.Foreground, Brush(resources, background), theme + " " + background);
                AssertContrast(ordinary.Foreground, window.Background, theme + " ordinary text");
                AssertContrast(muted.Foreground, window.Background, theme + " muted text");
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task VisibleToolTipAndSystemMenuTextKeepTheirOwnForegroundAcrossThemeChanges() => OnSta(async () =>
    {
        ResourceDictionary resources = ApplicationResources();
        var target = new Button { Content = "入口" };
        var window = new Window { Width = 300, Height = 180, ShowActivated = false, ShowInTaskbar = false,
            Resources = resources, Style = (Style)resources["AppWindow"], Content = target };
        var tooltip = new ToolTip { Content = "操作提示", Style = (Style)resources[typeof(ToolTip)], PlacementTarget = target };
        tooltip.Resources.MergedDictionaries.Add(resources);
        var menu = new ContextMenu { PlacementTarget = target };
        menu.Resources.MergedDictionaries.Add(resources);
        var item = new MenuItem { Header = "切换置顶" }; menu.Items.Add(item);
        try
        {
            window.Show(); await Idle();
            foreach (string theme in new[] { "Light", "Dark", "Light" })
            {
                ApplyPalette(resources, theme);
                tooltip.IsOpen = true; await Idle();
                TextBlock hint = VisibleText(tooltip, "操作提示");
                AssertText(hint, Brush(resources, "ForegroundBrush"));
                AssertContrast(hint.Foreground, tooltip.Background, theme + " tooltip");
                tooltip.IsOpen = false;
                menu.IsOpen = true; await Idle();
                TextBlock label = VisibleText(item, "切换置顶");
                // The system menu supplies its own colors. Application text styles must not
                // replace its foreground with a color intended for a different surface.
                AssertText(label, item.Foreground);
                menu.IsOpen = false;
            }
        }
        finally { tooltip.IsOpen = false; menu.IsOpen = false; window.Close(); }
    });

    [Fact]
    public Task AssignedVectorIconsSurviveActualButtonTemplates() => OnSta(async () =>
    {
        ResourceDictionary resources = ApplicationResources();
        var panel = new StackPanel();
        foreach (string? style in new string?[] { null, "PrimaryButton", "GhostButton" })
        {
            var button = new Button { Content = "截图" };
            if (style is not null) button.Style = (Style)resources[style];
            SnapFusion.App.UiTheme.SetButtonIcon(button, "capture");
            panel.Children.Add(button);
        }
        var window = new Window { Width = 300, Height = 240, ShowActivated = false, ShowInTaskbar = false,
            Resources = resources, Style = (Style)resources["AppWindow"], Content = panel };
        try
        {
            window.Show(); await Idle();
            foreach (string theme in new[] { "Light", "Dark" })
            {
                ApplyPalette(resources, theme); await Idle();
                foreach (Button button in panel.Children)
                {
                    var icon = Assert.IsType<System.Windows.Shapes.Path>(button.Template.FindName("icon", button));
                    Assert.True(icon.IsVisible);
                    Assert.Same(SnapFusion.App.UiTheme.GetIcon(button), icon.Data);
                    Assert.False(icon.RenderedGeometry.Bounds.IsEmpty);
                    Assert.Equal(Assert.IsType<SolidColorBrush>(button.Foreground).Color, Assert.IsType<SolidColorBrush>(icon.Fill).Color);
                }
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task TabSelectionHighlightsTheHeaderWithoutRestylingPageText() => OnSta(async () =>
    {
        ResourceDictionary resources = ApplicationResources();
        var tabs = new TabControl();
        var first = new TextBlock { Text = "普通设置说明" };
        var second = new TextBlock { Text = "另一页内容" };
        tabs.Items.Add(new TabItem { Header = "截图", Content = first });
        tabs.Items.Add(new TabItem { Header = "外观", Content = second });
        var window = new Window { Width = 420, Height = 280, ShowActivated = false, ShowInTaskbar = false,
            Resources = resources, Style = (Style)resources["AppWindow"], Content = tabs };
        try
        {
            window.Show(); await Idle();
            foreach (Style style in new[] { (Style)resources[typeof(TabControl)], (Style)resources["SettingsTabs"] })
            {
                tabs.Style = style;
                foreach (string theme in new[] { "Light", "Dark" })
                {
                    ApplyPalette(resources, theme);
                    foreach (int index in new[] { 0, 1, 0 })
                    {
                        tabs.SelectedIndex = index; await Idle();
                        TextBlock text = index == 0 ? first : second;
                        AssertText(text, Brush(resources, "ForegroundBrush"));
                        Assert.Equal(FontWeights.Normal, text.FontWeight);
                    }
                }
            }
        }
        finally { window.Close(); }
    });

    private static void AssertText(TextBlock text, Brush expected)
    {
        Assert.True(text.IsVisible);
        Assert.NotNull(PresentationSource.FromVisual(text));
        Assert.Equal(Assert.IsType<SolidColorBrush>(expected).Color, Assert.IsType<SolidColorBrush>(text.Foreground).Color);
    }

    private static TextBlock VisibleText(DependencyObject root, string text) =>
        Assert.Single(Descendants<TextBlock>(root), item => item.Text == text && item.IsVisible);

    private static void AssertContrast(Brush foreground, Brush background, string context)
    {
        double first = Luminance(Assert.IsType<SolidColorBrush>(foreground).Color);
        double second = Luminance(Assert.IsType<SolidColorBrush>(background).Color);
        double ratio = (Math.Max(first, second) + .05) / (Math.Min(first, second) + .05);
        Assert.True(ratio >= 4.5, $"{context}: actual text contrast {ratio:F2}:1 is below 4.5:1.");
    }

    private static double Luminance(Color color)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255d;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
    }

    private static SolidColorBrush Brush(ResourceDictionary resources, string key) => Assert.IsType<SolidColorBrush>(resources[key]);

    private static void ApplyPalette(ResourceDictionary resources, string theme) =>
        resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri(Path.Combine(AppDirectory(), "Themes", theme + ".xaml")) };

    private static ResourceDictionary ApplicationResources()
    {
        string path = Path.Combine(AppDirectory(), "App.xaml");
        XElement application = XElement.Load(path);
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var resources = new XElement(application.Element(presentation + "Application.Resources")!.Element(presentation + "ResourceDictionary")!);
        // Internal derived-window aliases are resolved by the application's compiled BAML.
        // This host uses the unchanged public Window/AppWindow styles and all control styles.
        foreach (XElement alias in resources.Elements(presentation + "Style").Where(style =>
            ((string?)style.Attribute("TargetType"))?.StartsWith("{x:Type local:", StringComparison.Ordinal) == true).ToArray()) alias.Remove();
        foreach (XAttribute attribute in application.Attributes().Where(attribute => attribute.IsNamespaceDeclaration))
            resources.SetAttributeValue(attribute.Name, attribute.Value == "clr-namespace:SnapFusion.App"
                ? "clr-namespace:SnapFusion.App;assembly=SnapFusion" : attribute.Value);
        // Parse the real application's control resources, rather than reproducing its button template.
        // The explicit assembly/base URI only supply the context normally supplied by App.xaml.
        return (ResourceDictionary)XamlReader.Parse(resources.ToString(), new ParserContext { BaseUri = new Uri(path) });
    }

    private static string AppDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "SnapFusion.slnx"))) return Path.Combine(directory.FullName, "src", "SnapFusion.App");
        throw new DirectoryNotFoundException("SnapFusion.slnx not found.");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed) yield return typed;
            foreach (T nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static async Task Idle() { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); }

    private static Task OnSta(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); completion.TrySetResult(); }
                catch (Exception error) { completion.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
