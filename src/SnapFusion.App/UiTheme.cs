using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace SnapFusion.App;

public enum AppTheme
{
    Light,
    Dark,
    System
}

/// <summary>Central theme lifecycle, vector icon catalog and window chrome styling.</summary>
public static class UiTheme
{
    static UiTheme()
    {
        // A single rounded stroke system keeps optical weight consistent at toolbar sizes.
        var strokes = new Dictionary<string, string>
        {
            ["capture"] = "M9,4 H5 Q4,4 4,5 V9 M15,4 H19 Q20,4 20,5 V9 M20,15 V19 Q20,20 19,20 H15 M9,20 H5 Q4,20 4,19 V15",
            ["open"] = "M3,8 V6 Q3,4 5,4 H10 L12,7 H19 Q21,7 21,9 V10 M3,9 H21 L18,20 H2Z",
            ["copy"] = "M8,8 H20 V20 H8Z M5,16 H3 V3 H16 V5",
            ["save"] = "M4,3 H17 L21,7 V21 H3 V3Z M7,3 V9 H16 V3 M7,21 V14 H17 V21",
            ["settings"] = "M4,7 H20 M4,17 H20 M9,4 V10 M16,14 V20",
            ["history"] = "M4,10 A8,8 0 1 1 5,17 M3,4 V10 H9 M12,7 V12 L16,14",
            ["layers"] = "M3,8 L12,3 L21,8 L12,13Z M3,12 L12,17 L21,12 M3,16 L12,21 L21,16",
            ["grid"] = "M4,4 H10 V10 H4Z M14,4 H20 V10 H14Z M4,14 H10 V20 H4Z M14,14 H20 V20 H14Z",
            ["rectangle"] = "M4,5 H20 V19 H4Z",
            ["ellipse"] = "M21,12 A9,7 0 1 1 3,12 A9,7 0 1 1 21,12Z",
            ["arrow"] = "M4,20 L20,4 M10,4 H20 V14",
            ["line"] = "M4,20 L20,4",
            ["highlighter"] = "M5,14 L14,5 L19,10 L10,19 Z M5,14 L3,20 L10,19 M3,22 H16",
            ["number"] = "M10,3 L7,21 M17,3 L14,21 M4,9 H21 M3,15 H20",
            ["zoom"] = "M10,3 A7,7 0 1 1 10,17 A7,7 0 1 1 10,3Z M15,15 L21,21 M6,10 H14 M10,6 V14",
            ["blur"] = "M7,5 A2,2 0 1 1 7,9 A2,2 0 1 1 7,5Z M17,5 A2,2 0 1 1 17,9 A2,2 0 1 1 17,5Z M7,15 A2,2 0 1 1 7,19 A2,2 0 1 1 7,15Z M17,15 A2,2 0 1 1 17,19 A2,2 0 1 1 17,15Z",
            ["pen"] = "M4,15 L15,4 Q16,3 17,4 L20,7 Q21,8 20,9 L9,20 L3,21Z M13,6 L18,11 M4,15 L9,20",
            ["pin"] = "M9,3 H17 L16,8 L20,12 V14 H6 V12 L10,8Z M13,14 V21",
            ["video"] = "M4,5 H15 Q17,5 17,7 V17 Q17,19 15,19 H4 Q2,19 2,17 V7 Q2,5 4,5Z M17,10 L22,7 V17 L17,14",
            ["edit"] = "M12,4 H4 V20 H20 V12 M10,14 L11,10 L18,3 L21,6 L14,13Z",
            ["download"] = "M12,3 V15 M7,10 L12,15 L17,10 M4,16 V21 H20 V16",
            ["text"] = "M4,6 V4 H20 V6 M12,4 V20 M8,20 H16",
            ["crop"] = "M7,3 V17 H21 M3,7 H17 V21",
            ["close"] = "M5,5 L19,19 M19,5 L5,19",
            ["undo"] = "M9,6 L4,11 L9,16 M4,11 H14 C17.5,11 20,13 20,17 V19"
        };
        var pen = new Pen(Brushes.Black, 1.65) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        foreach (var (key, path) in strokes)
        {
            var geometry = Geometry.Parse(path).GetWidenedPathGeometry(pen);
            geometry.FillRule = FillRule.Nonzero;
            geometry.Freeze(); IconCache[key] = geometry;
        }
        // Derive redo from undo so the stroke and visual spacing stay identical.
        var redo = IconCache["undo"].Clone();
        redo.Transform = new ScaleTransform(-1, 1, 12, 12);
        redo.Freeze();
        IconCache["redo"] = redo;

        var mosaic = new GeometryGroup { FillRule = FillRule.Nonzero };
        for (int row = 0; row < 3; row++)
            for (int column = 0; column < 3; column++)
                if (row != 2 || column != 2) mosaic.Children.Add(new RectangleGeometry(new Rect(3 + column * 6.5, 3 + row * 6.5, 5, 5), .6, .6));
        mosaic.Freeze(); IconCache["mosaic"] = mosaic;
    }
    public static bool IsDark { get; private set; }
    public static AppTheme CurrentMode { get; private set; } = AppTheme.Light;
    public static event EventHandler? Changed;
    private static bool initialized;
    private static Application? observedApplication;

    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(Geometry), typeof(UiTheme), new PropertyMetadata(null));

    public static void SetIcon(DependencyObject element, Geometry? value) => element.SetValue(IconProperty, value);
    public static Geometry? GetIcon(DependencyObject element) => (Geometry?)element.GetValue(IconProperty);

    public static void SetButtonIcon(Button button, string? key)
    {
        if (key is null) { button.ClearValue(IconProperty); return; }
        button.SetValue(IconProperty, GeometryFor(key));
    }

    public static AppTheme Parse(string? value) => value switch
    {
        "Dark" => AppTheme.Dark,
        "System" => AppTheme.System,
        _ => AppTheme.Light
    };

    /// <summary>Resolves a themed brush; safe when windows are created without an Application (tests).</summary>
    public static Brush Brush(string key, Color fallback)
        => Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);

    public static string KeyLabel(uint virtualKey) => virtualKey switch
    {
        >= 0x41 and <= 0x5A => ((char)virtualKey).ToString(),
        >= 0x30 and <= 0x39 => ((char)virtualKey).ToString(),
        >= 0x70 and <= 0x87 => "F" + (virtualKey - 0x6F),
        0x2C => "PrintScreen",
        0x20 => "Space",
        _ => "键 " + virtualKey
    };

    public static Style? Style(string key) => Application.Current?.TryFindResource(key) as Style;

    public static void SetThemeBrush(FrameworkElement element, DependencyProperty property, string key, Color fallback)
    {
        if (Application.Current?.TryFindResource(key) is Brush)
            element.SetResourceReference(property, key);
        else
            element.SetValue(property, new SolidColorBrush(fallback));
    }

    public static string ToSetting(AppTheme mode) => mode switch
    {
        AppTheme.Dark => "Dark",
        AppTheme.System => "System",
        _ => "Light"
    };

    public static void Apply(AppTheme mode)
    {
        CurrentMode = mode;
        bool dark = mode == AppTheme.System ? SystemPrefersDark() : mode == AppTheme.Dark;
        IsDark = dark;
        var application = Application.Current;
        if (application is null) return;
        var dictionaries = application.Resources.MergedDictionaries;
        int index = -1;
        for (int i = 0; i < dictionaries.Count; i++)
        {
            string source = dictionaries[i].Source?.OriginalString ?? string.Empty;
            if (source.Contains("Themes/Light.xaml", StringComparison.OrdinalIgnoreCase) ||
                source.Contains("Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase)) { index = i; break; }
        }
        var next = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/SnapFusion;component/Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Absolute)
        };
        if (index >= 0) dictionaries[index] = next; else dictionaries.Insert(0, next);
        foreach (Window window in application.Windows) ApplyTitleBar(window);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static void Initialize()
    {
        if (!initialized)
        {
            initialized = true;
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
            {
                if (sender is Window window) ApplyTitleBar(window);
            }));
        }
        var application = Application.Current;
        if (application is null || ReferenceEquals(observedApplication, application)) return;
        foreach (var (key, geometry) in IconCache) application.Resources["Icon." + key] = geometry;
        StopObservingSystemTheme();
        observedApplication = application;
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        application.Exit += OnApplicationExit;
    }

    private static void OnSystemPreferenceChanged(object? sender, UserPreferenceChangedEventArgs args)
    {
        var application = observedApplication;
        if (application is null || application.Dispatcher.HasShutdownStarted) return;
        // SystemEvents may arrive on its own thread. Theme resources and windows belong to the UI dispatcher.
        application.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (ReferenceEquals(application, observedApplication) && CurrentMode == AppTheme.System &&
                SystemPrefersDark() != IsDark) Apply(AppTheme.System);
        }));
    }

    private static void OnApplicationExit(object? sender, ExitEventArgs args) => StopObservingSystemTheme();

    private static void StopObservingSystemTheme()
    {
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        if (observedApplication is not null) observedApplication.Exit -= OnApplicationExit;
        observedApplication = null;
    }

    private static bool SystemPrefersDark()
    {
        try
        {
            object? value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1);
            return value is int integer && integer == 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static void ApplyTitleBar(Window window)
    {
        // Borderless capture/quick-edit/pin surfaces have no system title bar to theme.
        // Avoid a synchronous DWM attribute call every time those short-lived windows load.
        if (window.WindowStyle == WindowStyle.None) return;
        try
        {
            nint handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            if (handle == 0) return;
            int enabled = IsDark ? 1 : 0;
            int result = DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
            if (result != 0) DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException)
        {
        }
    }

    public static Geometry GeometryFor(string key) => IconCache.TryGetValue(key, out var geometry)
        ? geometry
        : (Geometry)new GeometryGroup();

    public static string? SuggestIcon(string text)
    {
        if (text.Contains("区域", StringComparison.Ordinal) || text.Contains("截图", StringComparison.Ordinal)) return "capture";
        if (text.Contains("打开图片", StringComparison.Ordinal)) return "open";
        if (text.Contains("批量贴图", StringComparison.Ordinal) || text.Contains("文件贴图", StringComparison.Ordinal)) return "image";
        if (text.Contains("贴图管理", StringComparison.Ordinal)) return "layers";
        if (text.Contains("复制", StringComparison.Ordinal)) return "copy";
        if (text.Contains("保存", StringComparison.Ordinal)) return "save";
        if (text.Contains("贴出", StringComparison.Ordinal)) return "pin";
        if (text.Contains("剪贴板", StringComparison.Ordinal)) return "clipboard";
        if (text.Contains("显示 / 隐藏", StringComparison.Ordinal)) return "eye";
        if (text.Contains("恢复穿透", StringComparison.Ordinal)) return "cursor";
        if (text.Contains("取色", StringComparison.Ordinal)) return "palette";
        if (text.Contains("文字识别", StringComparison.Ordinal)) return "scan";
        if (text.Contains("长截图", StringComparison.Ordinal)) return "scroll";
        if (text.Contains("录制", StringComparison.Ordinal)) return "record";
        if (text.Contains("对比", StringComparison.Ordinal)) return "compare";
        if (text.Contains("附件", StringComparison.Ordinal)) return "bug";
        if (text.Contains("历史", StringComparison.Ordinal)) return "history";
        if (text.Contains("诊断", StringComparison.Ordinal)) return "download";
        if (text.Contains("退出", StringComparison.Ordinal) || text.Contains("放弃", StringComparison.Ordinal)) return "exit";
        if (text.Contains("设置", StringComparison.Ordinal)) return "settings";
        if (text.Contains("屏幕", StringComparison.Ordinal)) return "monitor";
        if (text.Contains("取消", StringComparison.Ordinal)) return "close";
        if (text.Contains("撤销", StringComparison.Ordinal)) return "undo";
        if (text.Contains("重做", StringComparison.Ordinal)) return "redo";
        if (text.Contains("重置", StringComparison.Ordinal)) return "reset";
        if (text.Contains("完成", StringComparison.Ordinal)) return "check";
        if (text.Contains("应用设置", StringComparison.Ordinal)) return "play";
        if (text.Contains("暂停", StringComparison.Ordinal)) return "pause";
        if (text.Contains("继续", StringComparison.Ordinal)) return "play";
        if (text.Contains("手动", StringComparison.Ordinal)) return "pin";
        if (text.Contains("定时", StringComparison.Ordinal) || text.Contains("延时", StringComparison.Ordinal)) return "clock";
        return null;
    }

    private static readonly Dictionary<string, Geometry> IconCache = new(StringComparer.Ordinal)
    {
        ["text"] = ParseGeometry("M5,5 H19 V8 H13 V19 H11 V8 H5 Z"),
        ["ellipse"] = ParseGeometry("M12,4 A8,8 0 1 0 12,20 A8,8 0 1 0 12,4 Z"),
        ["arrow"] = ParseGeometry("M4,20 L20,4 L12,4 L12,12 L4,20 Z"),
        ["pen"] = ParseGeometry("M3,21 L6,15 L17,4 L20,7 L9,18 Z M6,15 L9,18"),
        ["mosaic"] = ParseGeometry("F0 M3,4 H9 V10 H3 Z M11,4 H17 V10 H11 Z M19,4 H21 V10 H19 Z M3,12 H9 V18 H3 Z M11,12 H17 V18 H11 Z M19,12 H21 V18 H19 Z"),
        ["rectangle"] = ParseGeometry("F0 M3,5 H21 V19 H3 Z M5,7 H19 V17 H5 Z"),        ["capture"] = ParseGeometry("M2,2 H9 V5 H5 V9 H2 Z M15,2 H22 V9 H19 V5 H15 Z M22,15 V22 H15 V19 H19 V15 Z M9,22 H2 V15 H5 V19 H9 Z"),
        ["open"] = ParseGeometry("M3,6 H10 L12,8 H21 V19 H3 Z"),
        ["copy"] = ParseGeometry("F0 M9,9 H20 V20 H9 Z M4,4 H16 V6 H6 V16 H4 Z"),
        ["save"] = ParseGeometry("F0 M4,4 H17 L20,7 V20 H4 Z M8,4 V10 H16 V4 Z"),
        ["pin"] = ParseGeometry("M14,3 L21,10 L17,11 L13,15 L13,20 L4,11 L9,11 L13,5 Z"),
        ["settings"] = ParseGeometry("F0 M12,8 A4,4 0 1 0 12,16 A4,4 0 1 0 12,8 Z M10.5,2 H13.5 V5 H10.5 Z M10.5,19 H13.5 V22 H10.5 Z M2,10.5 H5 V13.5 H2 Z M19,10.5 H22 V13.5 H19 Z"),
        ["history"] = ParseGeometry("F0 M12,3 A9,9 0 1 0 12,21 A9,9 0 1 0 12,3 Z M12,5.5 A6.5,6.5 0 1 1 12,18.5 A6.5,6.5 0 1 1 12,5.5 Z M11,8 H12.8 V12.5 L16,14.5 L15,16 L11,13.5 Z"),
        ["palette"] = ParseGeometry("M12,3 C12,3 6,10 6,14 A6,6 0 0 0 18,14 C18,10 12,3 12,3 Z"),
        ["scan"] = ParseGeometry("M4,4 H9 V6 H6 V9 H4 Z M15,4 H20 V9 H18 V6 H15 Z M4,15 V20 H9 V18 H6 V15 Z M15,20 H20 V15 H18 V18 H15 Z M8,11 H16 V13 H8 Z"),
        ["scroll"] = ParseGeometry("M6,3 H18 V21 H6 Z M9,5 H15 V7 H9 Z M9,9 H15 V11 H9 Z M12,13 L15,16 H13 V19 H11 V16 H9 Z"),
        ["record"] = ParseGeometry("M12,4 A8,8 0 1 0 12,20 A8,8 0 1 0 12,4 Z"),
        ["compare"] = ParseGeometry("F0 M3,5 H11 V19 H3 Z M13,5 H21 V19 H13 Z M5,7 H9 V17 H5 Z M15,7 H19 V17 H15 Z"),
        ["bug"] = ParseGeometry("M12,4 A3,3 0 0 1 15,7 H9 A3,3 0 0 1 12,4 Z M7,9 H17 V18 A5,5 0 0 1 7,18 Z M4,10 H7 V12 H4 Z M17,10 H20 V12 H17 Z M4,14 H7 V16 H4 Z M17,14 H20 V16 H17 Z"),
        ["download"] = ParseGeometry("M11,3 H13 V12 H17 L12,17 L7,12 H11 Z M4,19 H20 V21 H4 Z"),
        ["exit"] = ParseGeometry("M10,4 H4 V20 H10 V18 H6 V6 H10 Z M13,8 L18,12 L13,16 V13 H9 V11 H13 Z"),
        ["clipboard"] = ParseGeometry("M8,3 H16 V6 H8 Z M6,5 H9 V7 H15 V5 H18 V21 H6 Z"),
        ["image"] = ParseGeometry("F0 M3,5 H21 V19 H3 Z M5,7 H19 V17 H5 Z M7,9 L11,14 L14,11 L17,15 H7 Z"),
        ["layers"] = ParseGeometry("M12,3 L21,8 L12,13 L3,8 Z M4.5,12 L12,16 L19.5,12 L21,13 L12,18 L3,13 Z"),
        ["eye"] = ParseGeometry("F0 M12,5 C6,5 2,12 2,12 C2,12 6,19 12,19 C18,19 22,12 22,12 C22,12 18,5 12,5 Z M12,8 A4,4 0 1 0 12,16 A4,4 0 1 0 12,8 Z"),
        ["move"] = ParseGeometry("M12,1 L16,5 H13 V11 H19 V8 L23,12 L19,16 V13 H13 V19 H16 L12,23 L8,19 H11 V13 H5 V16 L1,12 L5,8 V11 H11 V5 H8 Z"),
        ["cursor"] = ParseGeometry("M6,3 L18,14 H12 L15,21 L12.5,22 L9.5,15 L6,18 Z"),
        ["crop"] = ParseGeometry("M6,2 H8 V16 H22 V18 H8 A2,2 0 0 1 6,16 V8 H2 V6 H6 Z M10,6 H16 A2,2 0 0 1 18,8 V14 H16 V8 H10 Z M16,20 H18 V23 H16 Z"),
        ["edit"] = ParseGeometry("M4,16 L15,5 L19,9 L8,20 L3,21 Z M16,4 L18,2 L22,6 L20,8 Z"),
        ["monitor"] = ParseGeometry("F0 M3,5 H21 V17 H3 Z M5,7 H19 V15 H5 Z M10,18 H14 V20 H10 Z"),
        ["sun"] = ParseGeometry("F0 M12,7 A5,5 0 1 0 12,17 A5,5 0 1 0 12,7 Z M11,2 H13 V5 H11 Z M11,19 H13 V22 H11 Z M2,11 H5 V13 H2 Z M19,11 H22 V13 H19 Z"),
        ["moon"] = ParseGeometry("M14,3 A9,9 0 1 0 21,15 A7,7 0 0 1 14,3 Z"),
        ["close"] = ParseGeometry("M6,6 L12,12 L18,6 L19.5,7.5 L13.5,13.5 L19.5,19.5 L18,21 L12,15 L6,21 L4.5,19.5 L10.5,13.5 L4.5,7.5 Z"),
        ["info"] = ParseGeometry("F0 M12,2 A10,10 0 1 1 12,22 A10,10 0 1 1 12,2 Z M12,4 A8,8 0 1 0 12,20 A8,8 0 1 0 12,4 Z M11,10 H13 V17 H11 Z M11,7 H13 V9 H11 Z"),
        ["check"] = ParseGeometry("M4,12 L9,17 L20,6 L18,4 L9,13 L6,10 Z"),
        ["reset"] = ParseGeometry("M12,5 A7,7 0 1 1 5,12 H2 L6,8 L10,12 H7 A5,5 0 1 0 12,7 Z"),
        ["play"] = ParseGeometry("M7,4 L19,12 L7,20 Z"),
        ["pause"] = ParseGeometry("M6,4 H10 V20 H6 Z M14,4 H18 V20 H14 Z"),
        ["lock"] = ParseGeometry("F0 M8,10 V7 A4,4 0 0 1 16,7 V10 H18 V21 H6 V10 Z M10,10 H14 V7 A2,2 0 0 0 10,7 Z"),
        ["clock"] = ParseGeometry("F0 M12,3 A9,9 0 1 0 12,21 A9,9 0 1 0 12,3 Z M12,5.5 A6.5,6.5 0 1 1 12,18.5 A6.5,6.5 0 1 1 12,5.5 Z M11,8 H12.8 V12.5 L16,14.5 L15,16 L11,13.5 Z")
    };

    private static Geometry ParseGeometry(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint handle, int attribute, ref int value, int size);
}




