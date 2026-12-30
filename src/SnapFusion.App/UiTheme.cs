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
            // Lucide outline paths, converted once to frozen WPF geometries. See docs/DEPENDENCIES.md.
            ["open"] = "M6 14l1.5-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.54 6a2 2 0 0 1-1.95 1.5H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H18a2 2 0 0 1 2 2v2",
            ["copy"] = "M10 8H20a2 2 0 0 1 2 2V20a2 2 0 0 1 -2 2H10a2 2 0 0 1 -2 -2V10a2 2 0 0 1 2 -2Z M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2",
            ["save"] = "M15.2 3a2 2 0 0 1 1.4.6l3.8 3.8a2 2 0 0 1 .6 1.4V19a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z M17 21v-7a1 1 0 0 0-1-1H8a1 1 0 0 0-1 1v7 M7 3v4a1 1 0 0 0 1 1h7",
            ["pin"] = "M12 17v5 M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z",
            ["trash"] = "M10 11v6 M14 11v6 M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6 M3 6h18 M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2",
            ["retake"] = "M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8 M3 3v5h5",
            ["regions"] = "M17 3a2 2 0 0 1 2 2v15a1 1 0 0 1-1.496.868l-4.512-2.578a2 2 0 0 0-1.984 0l-4.512 2.578A1 1 0 0 1 5 20V5a2 2 0 0 1 2-2z",
            ["scan"] = "M3 7V5a2 2 0 0 1 2-2h2 M17 3h2a2 2 0 0 1 2 2v2 M21 17v2a2 2 0 0 1-2 2h-2 M7 21H5a2 2 0 0 1-2-2v-2 M7 8h8 M7 12h10 M7 16h6",
            ["pipette"] = "M12 9l-8.414 8.414A2 2 0 0 0 3 18.828v1.344a2 2 0 0 1-.586 1.414A2 2 0 0 1 3.828 21h1.344a2 2 0 0 0 1.414-.586L15 12 M18 9l.4.4a1 1 0 1 1-3 3l-3.8-3.8a1 1 0 1 1 3-3l.4.4 3.4-3.4a1 1 0 1 1 3 3z M2 22l.414-.414",
            ["compare"] = "M5 3H19a2 2 0 0 1 2 2V19a2 2 0 0 1 -2 2H5a2 2 0 0 1 -2 -2V5a2 2 0 0 1 2 -2Z M12 3v18",
            ["workflow"] = "M3,3 H10 V10 H3Z M14,14 H21 V21 H14Z M6.5,10 V15 Q6.5,17.5 9,17.5 H14 M10,6.5 H15 Q17.5,6.5 17.5,9 V14",
            ["attachment"] = "M16 6l-8.414 8.586a2 2 0 0 0 2.829 2.829l8.414-8.586a4 4 0 1 0-5.657-5.657l-8.379 8.551a6 6 0 1 0 8.485 8.485l8.379-8.551",
            ["scroll"] = "M15 12h-5 M15 8h-5 M19 17V5a2 2 0 0 0-2-2H4 M8 21h12a2 2 0 0 0 2-2v-1a1 1 0 0 0-1-1H11a1 1 0 0 0-1 1v1a2 2 0 1 1-4 0V5a2 2 0 1 0-4 0v2a1 1 0 0 0 1 1h3",
            ["clipboard"] = "M9 2H15a1 1 0 0 1 1 1V5a1 1 0 0 1 -1 1H9a1 1 0 0 1 -1 -1V3a1 1 0 0 1 1 -1Z M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2",
            ["image"] = "M5 3H19a2 2 0 0 1 2 2V19a2 2 0 0 1 -2 2H5a2 2 0 0 1 -2 -2V5a2 2 0 0 1 2 -2Z M7 9a2 2 0 1 0 4 0a2 2 0 1 0 -4 0Z M21 15l-3.086-3.086a2 2 0 0 0-2.828 0L6 21",
            ["eye"] = "M2.062 12.348a1 1 0 0 1 0-.696 10.75 10.75 0 0 1 19.876 0 1 1 0 0 1 0 .696 10.75 10.75 0 0 1-19.876 0 M9 12a3 3 0 1 0 6 0a3 3 0 1 0 -6 0Z",
            ["search"] = "M21 21l-4.34-4.34 M3 11a8 8 0 1 0 16 0a8 8 0 1 0 -16 0Z",
            ["refresh"] = "M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8 M21 3v5h-5 M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16 M8 16H3v5",
            ["window"] = "M5 3H19a2 2 0 0 1 2 2V19a2 2 0 0 1 -2 2H5a2 2 0 0 1 -2 -2V5a2 2 0 0 1 2 -2Z M3 9h18",
            ["export"] = "M6 22a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.704.706l3.588 3.588A2.4 2.4 0 0 1 20 8v12a2 2 0 0 1-2 2z M14 2v5a1 1 0 0 0 1 1h5 M12 18v-6 M9 15l3 3 3-3",
            ["favorite"] = "M11.525 2.295a.53.53 0 0 1 .95 0l2.31 4.679a2.12 2.12 0 0 0 1.595 1.16l5.166.756a.53.53 0 0 1 .294.904l-3.736 3.638a2.12 2.12 0 0 0-.611 1.878l.882 5.14a.53.53 0 0 1-.771.56l-4.618-2.428a2.12 2.12 0 0 0-1.973 0L6.396 21.01a.53.53 0 0 1-.77-.56l.881-5.139a2.12 2.12 0 0 0-.611-1.879L2.16 9.795a.53.53 0 0 1 .294-.906l5.165-.755a2.12 2.12 0 0 0 1.597-1.16z",
            ["restore"] = "M9 9.003a1 1 0 0 1 1.517-.859l4.997 2.997a1 1 0 0 1 0 1.718l-4.997 2.997A1 1 0 0 1 9 14.996z M2 12a10 10 0 1 0 20 0a10 10 0 1 0 -20 0Z",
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

    internal static ResourceDictionary CreatePalette(AppTheme mode) =>
        CreatePalette(mode == AppTheme.System ? SystemPrefersDark() : mode == AppTheme.Dark);

    private static ResourceDictionary CreatePalette(bool dark) => new()
    {
        Source = new Uri($"pack://application:,,,/SnapFusion;component/Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Absolute)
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
        var next = CreatePalette(dark);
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
        if (text.Contains("长截图", StringComparison.Ordinal)) return "scroll";
        if (text.Contains("重截", StringComparison.Ordinal)) return "retake";
        if (text.Contains("常用选区", StringComparison.Ordinal)) return "regions";
        if (text.Contains("录制恢复", StringComparison.Ordinal)) return "restore";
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
        if (text.Contains("取色", StringComparison.Ordinal)) return "pipette";
        if (text.Contains("文字识别", StringComparison.Ordinal)) return "scan";
        if (text.Contains("录制", StringComparison.Ordinal)) return "record";
        if (text.Contains("对比", StringComparison.Ordinal)) return "compare";
        if (text.Contains("附件", StringComparison.Ordinal)) return "attachment";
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
        ["palette"] = ParseGeometry("M12,3 C12,3 6,10 6,14 A6,6 0 0 0 18,14 C18,10 12,3 12,3 Z"),
        ["record"] = ParseGeometry("M12,4 A8,8 0 1 0 12,20 A8,8 0 1 0 12,4 Z"),
        ["bug"] = ParseGeometry("M12,4 A3,3 0 0 1 15,7 H9 A3,3 0 0 1 12,4 Z M7,9 H17 V18 A5,5 0 0 1 7,18 Z M4,10 H7 V12 H4 Z M17,10 H20 V12 H17 Z M4,14 H7 V16 H4 Z M17,14 H20 V16 H17 Z"),
        ["exit"] = ParseGeometry("M10,4 H4 V20 H10 V18 H6 V6 H10 Z M13,8 L18,12 L13,16 V13 H9 V11 H13 Z"),
        ["move"] = ParseGeometry("M12,1 L16,5 H13 V11 H19 V8 L23,12 L19,16 V13 H13 V19 H16 L12,23 L8,19 H11 V13 H5 V16 L1,12 L5,8 V11 H11 V5 H8 Z"),
        ["cursor"] = ParseGeometry("M6,3 L18,14 H12 L15,21 L12.5,22 L9.5,15 L6,18 Z"),
        ["monitor"] = ParseGeometry("F0 M3,5 H21 V17 H3 Z M5,7 H19 V15 H5 Z M10,18 H14 V20 H10 Z"),
        ["sun"] = ParseGeometry("F0 M12,7 A5,5 0 1 0 12,17 A5,5 0 1 0 12,7 Z M11,2 H13 V5 H11 Z M11,19 H13 V22 H11 Z M2,11 H5 V13 H2 Z M19,11 H22 V13 H19 Z"),
        ["moon"] = ParseGeometry("M14,3 A9,9 0 1 0 21,15 A7,7 0 0 1 14,3 Z"),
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




