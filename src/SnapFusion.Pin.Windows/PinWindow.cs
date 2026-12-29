using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Pin.Windows;

public sealed partial class PinWindow : Window
{
    private BitmapSource? original;
    private int sourceWidth, sourceHeight;
    internal long SourcePixels => (long)sourceWidth * sourceHeight;
    private long contentRevision;
    private readonly Image image = new() { Stretch = Stretch.Fill, SnapsToDevicePixels = true };
    private readonly DisplayGeometryService geometry = new();
    private readonly Action<Guid, long> reserveSurface;
    private BitmapSource? transformed;
    private HwndSource? source;
    private nint handle;
    private PixelRect bounds;
    private PixelPoint? dragStart;
    private PixelRect dragBounds;
    private bool closed;
    private bool geometryRefreshQueued;
    private bool dpiRefreshPending;
    private Window? menuHost;
    private nint menuPreviousForeground;
    private bool menuHostOwnsForeground;
    private bool openingMenu;
    private readonly DispatcherTimer wheelTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(16) };
    private double? pendingWheelZoom;
    private PixelPoint pendingWheelAnchor;
    internal bool IsWheelZoomPending => pendingWheelZoom is not null;
    internal Window? MenuHost => menuHost;
    private int rotation;
    private bool mirrored;
    public Guid Id { get; } = Guid.NewGuid();
    public nint WindowHandle => closed ? 0 : handle;
    public double Zoom { get; private set; } = 1;
    public bool IsPassThrough { get; private set; }
    public bool IsLocked { get; private set; }
    public string GroupName { get; private set; } = "";
    public PixelRect PhysicalBounds
    {
        get
        {
            if (handle != 0 && !closed && Native.GetWindowRect(handle, out var rectangle))
                return PixelRect.FromEdges(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom);
            return bounds;
        }
    }

    internal PinWindow(BitmapSource bitmap, PixelPoint? origin, Action<BitmapSource>? copy, Action<BitmapSource>? save,
        Action<Guid, long> reserveSurface, Func<BitmapSource, CancellationToken, Task<IReadOnlyList<PinTextLine>>>? selectText = null,
        Action<PinWindow>? edit = null, string? originalText = null)
    {
        this.reserveSurface = reserveSurface;
        this.selectText = selectText;
        this.originalText = originalText;
        original = transformed = bitmap;
        sourceWidth = bitmap.PixelWidth; sourceHeight = bitmap.PixelHeight;
        Title = "SnapFusion · 贴图";
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
        Background = Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false; Topmost = true;
        Focusable = false; WindowStartupLocation = WindowStartupLocation.Manual;
        image.Source = transformed;
        // Presentation-only contrast rim: never bake the frame into copies, exports or snapshots.
        var presentation = new Grid(); presentation.Children.Add(image);
        presentation.Children.Add(new Border { BorderBrush = new SolidColorBrush(Color.FromArgb(155, 20, 30, 45)),
            BorderThickness = new Thickness(1), IsHitTestVisible = false });
        presentation.Children.Add(new Border { BorderBrush = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)),
            BorderThickness = new Thickness(1), Margin = new Thickness(1), IsHitTestVisible = false });
        Content = presentation;
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var displays = geometry.GetDisplays();
        PixelPoint cursor = origin ?? geometry.GetCursorPosition();
        PixelRect work = (displays.FirstOrDefault(x => x.Bounds.Contains(cursor)) ?? displays[0]).WorkingArea;
        var placement = PinPlacement.Fit(bitmap.PixelWidth, bitmap.PixelHeight, cursor, work, PinManager.MaximumSurfacePixelsPerWindow);
        Zoom = placement.Zoom; bounds = placement.Bounds;
        // The initial HWND must not allocate an unbudgeted surface using physical pixels as DIPs.
        Width = 1; Height = 1;
        SourceInitialized += (_, _) =>
        {
            handle = new WindowInteropHelper(this).Handle;
            source = HwndSource.FromHwnd(handle) ?? throw new InvalidOperationException("无法创建贴图显示目标。");
            var target = source.CompositionTarget ?? throw new InvalidOperationException("贴图显示目标不可用。");
            // Keep the pin's layered surface lifetime deterministic; other app windows retain their rendering mode.
            target.RenderMode = RenderMode.SoftwareOnly;
            source.AddHook(Hook);
            ApplyStyles(false);
        };
        wheelTimer.Tick += ApplyWheelZoom;
        IsVisibleChanged += (_, _) => { if (!IsVisible) { CancelWheelZoom(); EndTextSelection(); } };
        IsEnabledChanged += (_, _) =>
        {
            if (IsEnabled) return;
            EndTextSelection();
            CancelWheelZoom(); dragStart = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            CloseMenuHost();
            if (ContextMenu is { } menu) menu.IsOpen = false;
        };
        ContextMenuOpening += (_, e) =>
        {
            CancelWheelZoom();
            if (openingMenu || ContextMenu is not { } menu) return;
            // A NOACTIVATE pin cannot own an activated menu. Open the real ContextMenu from a
            // transparent foreground host so physical arrows/Enter/Esc reach the menu items.
            // The host only exists while the menu is open and restores the prior app on close.
            e.Handled = true;
            ShowMenu(menu);
        };
        Closed += (_, _) =>
        {
            EndTextSelection();
            closed = true; dragStart = null; CancelWheelZoom(); wheelTimer.Tick -= ApplyWheelZoom;
            if (IsMouseCaptured) ReleaseMouseCapture();
            source?.RemoveHook(Hook); source = null; handle = 0; image.Source = null;
            originalText = null; original = null; transformed = null; Content = null;
            if (ContextMenu is { } menu) { menu.IsOpen = false; menu.Items.Clear(); }
            CloseMenuHost();
            ContextMenu = null;
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (ContextMenu is { IsOpen: true } openMenu) { openMenu.IsOpen = false; e.Handled = true; return; }
            if (TextSelectionActive || IsPassThrough || IsLocked) return;
            TryUpdateGeometry(() =>
            {
                CancelWheelZoom(); dragStart = geometry.GetCursorPosition(); dragBounds = PhysicalBounds;
                CaptureMouse();
            });
            e.Handled = true;
        };
        MouseMove += (_, e) =>
        {
            if (dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            TryUpdateGeometry(() =>
            {
                PixelPoint current = geometry.GetCursorPosition();
                SetBounds(new PixelRect(dragBounds.X + current.X - start.X, dragBounds.Y + current.Y - start.Y, dragBounds.Width, dragBounds.Height));
            });
            e.Handled = true;
        };
        MouseLeftButtonUp += (_, e) =>
        {
            if (TextSelectionActive) return;
            dragStart = null; if (IsMouseCaptured) ReleaseMouseCapture();
            TryUpdateGeometry(EnsureReachable); e.Handled = true;
        };
        LostMouseCapture += (_, _) => dragStart = null;
        MouseWheel += (_, e) =>
        {
            TryUpdateGeometry(() => HandleWheel(e.Delta, geometry.GetCursorPosition(), (Keyboard.Modifiers & ModifierKeys.Control) != 0));
            e.Handled = true;
        };
        ContextMenu = BuildMenu(copy, save, edit);
    }

    internal void HandleWheel(int delta, PixelPoint anchor, bool control)
    {
        Dispatcher.VerifyAccess();
        if (closed || !IsEnabled || !IsVisible || IsPassThrough || delta == 0) return;
        if (control) { SetOpacity(Opacity + delta / 120d * .05); return; }
        if (IsLocked) return;
        pendingWheelZoom = ClampZoom((pendingWheelZoom ?? Zoom) * Math.Pow(1.1, delta / 120d));
        pendingWheelAnchor = anchor;
        if (!wheelTimer.IsEnabled) wheelTimer.Start();
    }

    private void ApplyWheelZoom(object? sender, EventArgs args)
    {
        double? target = pendingWheelZoom; var anchor = pendingWheelAnchor;
        CancelWheelZoom();
        if (target is not { } zoom || closed || !IsVisible || IsLocked || IsPassThrough || zoom == Zoom) return;
        TryUpdateGeometry(() => SetZoom(zoom, anchor));
    }

    private void CancelWheelZoom()
    {
        wheelTimer.Stop(); pendingWheelZoom = null;
    }

    internal void ShowPin()
    {
        Dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(closed, this);
        reserveSurface(Id, checked((long)bounds.Width * bounds.Height));
        new WindowInteropHelper(this).EnsureHandle();
        SetBounds(bounds); Show(); SetBounds(bounds);
    }

    public BitmapSource GetImage()
    {
        ObjectDisposedException.ThrowIf(closed, this);
        return transformed!;
    }
    public PinSnapshot GetSnapshot() => new(Id, PhysicalBounds, Zoom, Opacity, Topmost, IsPassThrough, IsVisible,
        rotation, mirrored, sourceWidth, sourceHeight) { GroupName = GroupName, Locked = IsLocked, ContentRevision = contentRevision };

    public void SetGroup(string name)
    {
        Dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(closed, this);
        CancelWheelZoom();
        GroupName = PinNames.Normalize(name);
    }
    public void SetLocked(bool value)
    {
        Dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(closed, this);
        IsLocked = value;
        if (value) { CancelWheelZoom(); dragStart = null; if (IsMouseCaptured) ReleaseMouseCapture(); }
    }
    public void SetVisible(bool value)
    {
        Dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(closed, this);
        if (value) ShowPin(); else Hide();
    }
    public void MoveTo(PixelPoint origin)
    {
        EnsureUnlocked(); CancelWheelZoom();
        var current = PhysicalBounds;
        SetBounds(new(origin.X, origin.Y, current.Width, current.Height)); EnsureReachable();
    }
    internal PixelRect PlanLayoutBounds(PinLayoutSlot slot)
    {
        slot.Validate(); var bitmap = GetImage();
        double width = Math.Round(bitmap.PixelWidth * slot.Zoom), height = Math.Round(bitmap.PixelHeight * slot.Zoom);
        if (width > 32767 || height > 32767) throw new InvalidOperationException("布局尺寸超过单边32767像素，请降低预设缩放比例。");
        return new(slot.X, slot.Y, Math.Max(1, (int)width), Math.Max(1, (int)height));
    }
    internal void ApplyLayoutGeometry(PinLayoutSlot slot)
    {
        Dispatcher.VerifyAccess(); CancelWheelZoom();
        SetBounds(PlanLayoutBounds(slot)); Zoom = slot.Zoom; EnsureReachable();
    }
    private void EnsureUnlocked()
    {
        Dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(closed, this);
        if (IsLocked) throw new InvalidOperationException("贴图位置和尺寸已锁定，请先从右键菜单或贴图管理中解锁。");
    }

    public void SetZoom(double value, PixelPoint? anchor = null)
    {
        EnsureUnlocked();
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        CancelWheelZoom();
        BitmapSource currentImage = GetImage();
        value = ClampZoom(value);
        PixelRect old = PhysicalBounds;
        PixelPoint fixedPoint = anchor ?? new PixelPoint(old.X + old.Width / 2, old.Y + old.Height / 2);
        double relativeX = old.Width == 0 ? .5 : (double)(fixedPoint.X - old.X) / old.Width;
        double relativeY = old.Height == 0 ? .5 : (double)(fixedPoint.Y - old.Y) / old.Height;
        int width = Math.Max(1, (int)Math.Round(currentImage.PixelWidth * value));
        int height = Math.Max(1, (int)Math.Round(currentImage.PixelHeight * value));
        SetBounds(new PixelRect(fixedPoint.X - (int)Math.Round(relativeX * width), fixedPoint.Y - (int)Math.Round(relativeY * height), width, height));
        Zoom = value;
        EnsureReachable();
    }
    private double ClampZoom(double value)
    {
        BitmapSource bitmap = GetImage(); int longestSide = Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
        double maximum = Math.Min(16, 32767d / longestSide);
        // Long captures can legitimately start below 5%; stop at one physical pixel on the long axis.
        double minimum = Math.Min(.05, 1d / longestSide);
        return Math.Clamp(value, minimum, maximum);
    }

    public void SetOpacity(double value)
    {
        Dispatcher.VerifyAccess();
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        Opacity = Math.Clamp(value, .1, 1);
    }
    public void SetPassThrough(bool value)
    {
        Dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(closed, this);
        if (value) { EndTextSelection(); CancelWheelZoom(); }
        ApplyStyles(value); IsPassThrough = value;
        if (value && IsMouseCaptured) ReleaseMouseCapture();
    }
    public void Rotate90() { EnsureUnlocked(); CancelWheelZoom(); rotation = (rotation + 90) % 360; TransformImage(); }
    public void Mirror()
    {
        EnsureUnlocked();
        CancelWheelZoom();
        // State is original-image mirror followed by rotation. A horizontal flip of
        // the displayed image reverses that rotation: H * R(a) = R(-a) * H.
        rotation = (360 - rotation) % 360;
        mirrored = !mirrored;
        TransformImage();
    }
    public void OriginalSize() => SetZoom(1);

    private void TransformImage()
    {
        Dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(closed, this);
        EndTextSelection();
        var transform = new TransformGroup();
        if (mirrored) transform.Children.Add(new ScaleTransform(-1, 1));
        if (rotation != 0) transform.Children.Add(new RotateTransform(rotation));
        if (transform.Children.Count == 0) transformed = original;
        else { var bitmap = new TransformedBitmap(original!, transform); bitmap.Freeze(); transformed = bitmap; }
        image.Source = transformed; SetZoom(Zoom);
    }

    internal void ReplaceImage(BitmapSource replacement)
    {
        Dispatcher.VerifyAccess(); ObjectDisposedException.ThrowIf(closed, this);
        var current = GetImage();
        bool changedSize = current.PixelWidth != replacement.PixelWidth || current.PixelHeight != replacement.PixelHeight;
        if (changedSize) EnsureUnlocked();
        CancelWheelZoom();
        if (changedSize)
        {
            var old = PhysicalBounds;
            int w = Math.Max(1, checked((int)Math.Round(replacement.PixelWidth * Zoom)));
            int h = Math.Max(1, checked((int)Math.Round(replacement.PixelHeight * Zoom)));
            if (w > 32767 || h > 32767) throw new InvalidOperationException("请先降低贴图缩放比例。");
            try { SetBounds(new(old.X, old.Y, w, h)); }
            catch (Win32Exception)
            {
                reserveSurface(Id, (long)old.Width * old.Height);
                bounds = old;
                throw;
            }
        }
        EndTextSelection();
        originalText = null;
        // Edited pixels are in their displayed orientation, including any prior mirror/rotation.
        rotation = 0; mirrored = false;
        original = transformed = replacement;
        sourceWidth = replacement.PixelWidth; sourceHeight = replacement.PixelHeight;
        image.Source = replacement;
        contentRevision++;
    }

    private void SetBounds(PixelRect desired)
    {
        reserveSurface(Id, checked((long)desired.Width * desired.Height));
        bounds = desired;
        if (handle == 0 || closed) return;
        // Resize both physical axes once. WPF synchronizes Width/Height from WM_SIZE;
        // setting each dependency property first creates extra intermediate surfaces.
        if (!Native.SetWindowPos(handle, 0, desired.X, desired.Y, desired.Width, desired.Height, 0x14))
            throw new Win32Exception(Marshal.GetLastPInvokeError()); // NOZORDER | NOACTIVATE
    }
    private void ApplyStyles(bool passThrough)
    {
        if (handle == 0) return;
        long styles = Native.GetWindowLongPtr(handle, -20).ToInt64() | 0x80; // TOOLWINDOW
        styles = TextSelectionActive ? styles & ~0x08000000L : styles | 0x08000000L; // NOACTIVATE outside explicit text selection
        styles = passThrough ? styles | 0x20 : styles & ~0x20L;
        Marshal.SetLastPInvokeError(0);
        nint previous = Native.SetWindowLongPtr(handle, -20, new nint(styles));
        if (previous == 0 && Marshal.GetLastPInvokeError() != 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        Native.SetWindowPos(handle, 0, 0, 0, 0, 0, 0x37); // refresh style without activation/move/resize
    }
    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0024 && lParam != 0) // WM_GETMINMAXINFO: physical-pixel image windows may be 1 x 1.
        {
            var limits = Marshal.PtrToStructure<Native.MinMaxInfo>(lParam);
            limits.MinimumTrackSize = new Native.Point { X = 1, Y = 1 };
            // WPF also consumes the native maximum; the desktop-sized default
            // would silently stretch long images while Zoom still reports 100%.
            // SetBounds reserves the surface budget before any size change.
            limits.MaximumTrackSize = new Native.Point { X = 32767, Y = 32767 };
            Marshal.StructureToPtr(limits, lParam, false);
        }
        if (message == 0x0021 && !TextSelectionActive) { handled = true; return 3; } // WM_MOUSEACTIVATE / MA_NOACTIVATE
        if (message == 0x0084 && IsPassThrough) { handled = true; return -1; }
        if (message == 0x02E0 || message == 0x007E) QueueGeometryRefresh(message == 0x02E0);
        return 0;
    }

    private void QueueGeometryRefresh(bool dpiChanged)
    {
        if (closed || Dispatcher.HasShutdownStarted) return;
        CancelWheelZoom();
        dpiRefreshPending |= dpiChanged;
        if (geometryRefreshQueued) return;
        geometryRefreshQueued = true;
        TryUpdateGeometry(() => Dispatcher.BeginInvoke(new Action(() =>
        {
            geometryRefreshQueued = false;
            bool restorePhysicalSize = dpiRefreshPending; dpiRefreshPending = false;
            if (closed) return;
            TryUpdateGeometry(() =>
            {
                // WPF handles WM_DPICHANGED first. Pin zoom remains measured in physical pixels.
                if (restorePhysicalSize) SetBounds(bounds);
                EnsureReachable();
            });
        })));
    }

    private void EnsureReachable()
    {
        var displays = geometry.GetDisplays();
        PixelRect current = PhysicalBounds;
        if (displays.Any(display =>
        {
            PixelRect visible = display.WorkingArea.Intersect(current);
            return visible.Width >= Math.Min(32, current.Width) && visible.Height >= Math.Min(32, current.Height);
        })) return;
        PixelRect work = (displays.FirstOrDefault(display => display.IsPrimary) ?? displays[0]).WorkingArea;
        // Translate only: shrinking each axis independently distorts an oversized original image.
        SetBounds(new PixelRect(work.X, work.Y, current.Width, current.Height));
    }

    private void TryUpdateGeometry(Action action)
    {
        try { if (!closed) action(); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException)
        {
            ToolTip = "贴图调整未完成：可能达到显示面积上限，或显示器状态正在变化。图片仍保留。";
        }
    }

    private void ShowMenu(ContextMenu menu)
    {
        if (closed || menu.IsOpen) return;
        PixelPoint cursor = geometry.GetCursorPosition();
        menuPreviousForeground = Native.GetForegroundWindow();
        menuHostOwnsForeground = false;
        var host = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            ShowActivated = true, Topmost = true, AllowsTransparency = true, Background = Brushes.Transparent,
            Width = 1, Height = 1, Left = cursor.X, Top = cursor.Y, Title = "SnapFusion · 贴图菜单"
        };
        menuHost = host;
        try
        {
            nint foreground = Native.GetForegroundWindow();
            uint foregroundThread = Native.GetWindowThreadProcessId(foreground, out _);
            uint currentThread = Native.GetCurrentThreadId();
            bool attached = foregroundThread != 0 && foregroundThread != currentThread &&
                Native.AttachThreadInput(currentThread, foregroundThread, true);
            try
            {
                host.Show();
                host.Activate();
                host.Focus();
                Keyboard.Focus(host);
                nint hostHandle = new WindowInteropHelper(host).Handle;
                Native.SetForegroundWindow(hostHandle);
                Native.SetFocus(hostHandle);
            }
            finally
            {
                if (attached) Native.AttachThreadInput(currentThread, foregroundThread, false);
            }
            host.Deactivated += (_, _) => { if (menu.IsOpen) menu.IsOpen = false; };
            menuHostOwnsForeground = Native.GetForegroundWindow() == new WindowInteropHelper(host).Handle;
            openingMenu = true;
            try { menu.PlacementTarget = host; menu.Placement = PlacementMode.MousePoint; menu.IsOpen = true; }
            finally { openingMenu = false; }
            if (!menu.IsOpen) { CloseMenuHost(); return; }
            int selected = -1;
            var keyboardItems = menu.Items.OfType<MenuItem>().Where(item => item.IsEnabled).ToArray();
            void Highlight(int index)
            {
                for (int itemIndex = 0; itemIndex < keyboardItems.Length; itemIndex++)
                {
                    keyboardItems[itemIndex].Background = itemIndex == index ? SystemColors.HighlightBrush : SystemColors.MenuBrush;
                    keyboardItems[itemIndex].Foreground = itemIndex == index ? SystemColors.HighlightTextBrush : SystemColors.MenuTextBrush;
                }
            }
            host.PreviewKeyDown += (_, e) =>
            {
                if (!menu.IsOpen) return;
                if (e.Key == Key.Escape) { menu.IsOpen = false; e.Handled = true; return; }
                if (keyboardItems.Length == 0) return;
                if (e.Key is Key.Down or Key.Up)
                {
                    selected = e.Key == Key.Down ? (selected + 1) % keyboardItems.Length
                        : (selected <= 0 ? keyboardItems.Length - 1 : selected - 1);
                    Highlight(selected); e.Handled = true;
                }
                else if (e.Key is Key.Enter or Key.Space && selected >= 0)
                {
                    var item = keyboardItems[selected]; menu.IsOpen = false;
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); e.Handled = true;
                }
            };
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception)
        {
            menu.IsOpen = false;
            CloseMenuHost();
            ToolTip = "贴图菜单暂时无法打开，图片仍保留。";
        }
    }

    private void CloseMenuHost()
    {
        var host = menuHost;
        if (host is null) return;
        menuHost = null;
        nint hostHandle = new WindowInteropHelper(host).Handle;
        nint foreground = hostHandle == 0 ? 0 : Native.GetForegroundWindow();
        try { host.Close(); }
        catch (InvalidOperationException) { }
        if (menuHostOwnsForeground && foreground == hostHandle && Native.IsWindow(menuPreviousForeground))
            Native.SetForegroundWindow(menuPreviousForeground);
        menuPreviousForeground = 0;
        menuHostOwnsForeground = false;
    }

    private ContextMenu BuildMenu(Action<BitmapSource>? copy, Action<BitmapSource>? save, Action<PinWindow>? edit)
    {
        var menu = new ContextMenu();
        void Add(string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) =>
            {
                try { if (!closed) action(); }
                catch (Exception error) when (error is not OutOfMemoryException) { ToolTip = "操作未完成，图片仍保留。请重试或选择其他位置。"; }
            };
            menu.Items.Add(item);
        }
        if (copy is not null) Add("复制图片", () => copy(GetImage()));
        if (save is not null) Add("保存图片…", () => save(GetImage()));
        if (edit is not null) Add("编辑这张贴图…", () => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (closed || !IsEnabled || !IsVisible) return;
            EndTextSelection();
            edit(this);
        })));
        if (selectText is not null)
        {
            Add("复制全部文字", () => _ = CopyAllTextAsync(Clipboard.SetText));
            var read = new MenuItem();
            menu.Opened += (_, _) => read.Header = TextSelectionActive ? "退出选字" : "选取文字（本地 OCR）";
            read.Click += (_, _) =>
            {
                if (TextSelectionActive) EndTextSelection();
                else Dispatcher.BeginInvoke(new Action(() => _ = BeginTextSelectionAsync()));
            };
            menu.Items.Add(read);
        }
        if (copy is not null || save is not null || selectText is not null || edit is not null) menu.Items.Add(new Separator());
        var locked = new MenuItem { Header = "锁定位置和尺寸", IsCheckable = true };
        locked.Click += (_, _) => { if (!closed) SetLocked(locked.IsChecked); };
        menu.Items.Add(locked);
        int keyboardIndex = -1;
        menu.Opened += (_, _) =>
        {
            locked.IsChecked = IsLocked;
            foreach (var item in menu.Items.OfType<MenuItem>())
                if (item.Header is "顺时针旋转 90°" or "水平镜像" or "原始尺寸") item.IsEnabled = !IsLocked;
            keyboardIndex = -1;
            foreach (var item in menu.Items.OfType<MenuItem>()) ResetMenuColors(item);
        };
        menu.PreviewKeyDown += (_, e) =>
        {
            var items = menu.Items.OfType<MenuItem>().Where(item => item.IsEnabled).ToArray();
            if (e.Key == Key.Escape) { menu.IsOpen = false; e.Handled = true; return; }
            if (items.Length == 0) return;
            if (e.Key is Key.Down or Key.Up)
            {
                keyboardIndex = e.Key == Key.Down ? (keyboardIndex + 1) % items.Length
                    : (keyboardIndex <= 0 ? items.Length - 1 : keyboardIndex - 1);
                for (int index = 0; index < items.Length; index++)
                {
                    items[index].Background = index == keyboardIndex ? SystemColors.HighlightBrush : SystemColors.MenuBrush;
                    items[index].Foreground = index == keyboardIndex ? SystemColors.HighlightTextBrush : SystemColors.MenuTextBrush;
                }
                e.Handled = true;
            }
            else if (e.Key is Key.Enter or Key.Space && keyboardIndex >= 0)
            {
                var item = items[keyboardIndex]; menu.IsOpen = false;
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); e.Handled = true;
            }
        };
        Add("切换置顶", () => Topmost = !Topmost);
        Add("鼠标穿透（从托盘恢复）", () => SetPassThrough(!IsPassThrough));
        menu.Items.Add(new Separator());
        foreach (double opacity in new[] { .25, .5, .75, 1 }) Add($"透明度 {opacity:P0}", () => SetOpacity(opacity));
        menu.Items.Add(new Separator());
        Add("顺时针旋转 90°", Rotate90); Add("水平镜像", Mirror); Add("原始尺寸", OriginalSize);
        menu.Items.Add(new Separator()); Add("关闭贴图", Close);
        menu.Closed += (_, _) => CloseMenuHost();
        return menu;
    }

    private static void ResetMenuColors(MenuItem item)
    {
        item.ClearValue(MenuItem.BackgroundProperty);
        item.ClearValue(MenuItem.ForegroundProperty);
    }

    private static class Native
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Point { internal int X; internal int Y; }
        [StructLayout(LayoutKind.Sequential)] internal struct MinMaxInfo
        { internal Point Reserved; internal Point MaximumSize; internal Point MaximumPosition; internal Point MinimumTrackSize; internal Point MaximumTrackSize; }
        [StructLayout(LayoutKind.Sequential)] internal struct Rect { internal int Left; internal int Top; internal int Right; internal int Bottom; }
        [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetForegroundWindow(nint window);
        [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern nint SetFocus(nint window);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint window, out uint processId);
        [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool AttachThreadInput(uint attach, uint attachTo, [MarshalAs(UnmanagedType.Bool)] bool value);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsWindow(nint window);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        internal static extern nint GetWindowLongPtr(nint window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
        internal static extern nint SetWindowLongPtr(nint window, int index, nint value);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetWindowRect(nint window, out Rect rectangle);
    }
}
