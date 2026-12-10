using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Diagnostics;

/// <summary>One opt-in, physically triggered trial; no input injection, no recording or publishing.</summary>
internal static class DesktopTimingProbe
{
    private const uint Modifiers = 6, TriggerKey = 0x7A; // Ctrl+Shift+F11, diagnostic profile only.
    private static readonly Color LeftColor = Color.FromRgb(60, 145, 210), RightColor = Color.FromRgb(235, 170, 65);
    private static readonly FieldInfo PendingCrop = Field(typeof(QuickEditWindow), "pendingCrop");
    private static readonly FieldInfo CurrentTool = Field(typeof(QuickEditWindow), "tool");
    private static FieldInfo Field(Type t, string name) => t.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;

    public static async Task<int> RunAsync(string output, bool warmSeries = false)
    {
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any()) throw new IOException("非空目录");
        Directory.CreateDirectory(output);
        var sw = Stopwatch.StartNew();
        var record = new Dictionary<string, object?>();
        var changed = new List<long>();
        var visibleSamples = new List<double>();
        bool closingSample = false;
        var hoverSamples = new List<double>();
        bool? previousSide = null, awaitingSide = null; long sideEntered = 0;
        var completed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        WorkbenchWindow? host = null;
        Process? scene = null;
        nint[] sceneWindows = [];
        QuickEditWindow? quick = null;
        CaptureOverlayWindow? overlay = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        PixelRect display = default, first = default;
        ImageCrop? previous = null;
        long trigger = 0, shown = 0, released = 0, ready = 0, down = 0, up = 0;
        bool crossed = false, subscribed = false, finishing = false, initialLeft = false;
        string stage = "preflight", status;
        static long Now() => Stopwatch.GetTimestamp();
        static double? Ms(long a, long b) => a > 0 && b >= a ? Stopwatch.GetElapsedTime(a, b).TotalMilliseconds : null;
        static nint H(Window w) => new WindowInteropHelper(w).Handle;
        bool IsTopAt(Window w, int x, int y) => TopAt(x,y) == H(w);
        int border() => display.X + display.Width / 2;
        void Abort(string why) => completed.TrySetResult(why);
        void Message(ref MSG msg, ref bool handled)
        {
            if (handled || finishing || closingSample) return;
            long data = msg.lParam.ToInt64();
            if (msg.message == 0x0312 && (((uint)data & 15) == Modifiers) && ((data >> 16) & 0xffff) == TriggerKey && trigger == 0)
            { trigger = Now(); stage = "等待选区像素"; }
            else if (msg.message == 0x0202 && overlay is not null && msg.hwnd == H(overlay) && released == 0)
            { released = Now(); stage = "等待快编呈现"; }
            else if (msg.message == 0x0201 && quick is not null && msg.hwnd == H(quick) && ready != 0 && down == 0)
            { down = Now(); stage = "连续向右拖动至另一半"; }
            else if (msg.message == 0x0202 && quick is not null && msg.hwnd == H(quick) && down != 0 && up == 0)
            {
                up = Now();
                quick.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    var end = quick.Session.OutputBounds;
                    crossed |= initialLeft && end.X + end.Width / 2 > border();
                    bool translated = first.Width == end.Width && first.Height == end.Height && first.Origin != end.Origin;
                    Abort(translated && crossed && changed.Count >= 6 ? "完成" : "拖动无效：请在左半屏框选，拖空白处越过中央分界线再松手，持续约一秒");
                }));
            }
        }
        void Render(object? sender, EventArgs e)
        {
            if (finishing || closingSample || trigger == 0 || host is null) return;
            try
            {
                if (shown == 0)
                {
                    overlay ??= Application.Current.Windows.OfType<CaptureOverlayWindow>().FirstOrDefault(w => w.IsReadyForInitialPresentation);
                    if (overlay is null || !overlay.IsVisible || overlay.FirstBoundSurfaceRenderQpc == 0) return;
                    int x = display.X + display.Width * 7 / 8, y = display.Y + display.Height * 3 / 4;
                    // Left-hand cursor leaves the right fixture masked. Sample one owned pixel only.
                    if (!IsTopAt(overlay, x, y) || !Near(GetPointRgb(x,y), RightColor, (255 - 135) / 255.0)) return;
                    shown = Now();
                    if (warmSeries)
                    {
                        visibleSamples.Add(Stopwatch.GetElapsedTime(trigger, shown).TotalMilliseconds);
                        closingSample = true;
                        var measured = overlay;
                        // Retire this selection on its dispatcher. The next physical press must start
                        // another capture on the same workbench; never reuse a previous visible frame.
                        measured.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                        {
                            if (measured.IsVisible) measured.Close();
                            if (visibleSamples.Count == 31) { Abort("完成"); return; }
                            overlay = null; shown = trigger = 0; closingSample = false;
                            stage = $"等待 Ctrl+Shift+F11（已完成 {visibleSamples.Count}/31）";
                        }));
                        return;
                    }
                    // Once frozen, change the backing windows. A blue pixel under the quick editor
                    // can then only come from the captured bitmap, not a transparent successor.
                    File.WriteAllText(Path.Combine(output,"retire"),"1");
                    stage = "在左半屏中部框选";
                    return;
                }
                if (released == 0)
                {
                    // Optional separate preselection check. Do not confuse tracking the window
                    // under the pointer with moving the crop in the subsequent editor.
                    if (overlay?.IsVisible == true && overlay.SelectedBounds is null && !overlay.IsMouseCaptured && GetCursorPos(out var pointer) &&
                        Math.Abs(pointer.X - border()) > 4)
                    {
                        bool side = pointer.X >= border();
                        long now = Now();
                        if (previousSide.HasValue && side != previousSide) { awaitingSide = side; sideEntered = now; }
                        previousSide = side;
                        var h = overlay.LastRenderedHighlight;
                        if (awaitingSide == side && h is { } rect && rect.Contains(new PixelPoint(pointer.X,pointer.Y)) &&
                            rect.Width <= display.Width / 2 + 16 && (rect.X + rect.Width / 2 >= border()) == side)
                        { hoverSamples.Add(Stopwatch.GetElapsedTime(sideEntered,now).TotalMilliseconds); awaitingSide = null; }
                    }
                    return;
                }
                if (ready == 0)
                {
                    quick ??= Application.Current.Windows.OfType<QuickEditWindow>().FirstOrDefault(w => w.IsVisible);
                    if (quick is null || !quick.IsVisible || quick.IsPreviewPending || !quick.PreviewReady.IsCompletedSuccessfully ||
                        CurrentTool.GetValue(quick) is not InlineTool.Select) return;
                    var r = quick.Session.OutputBounds;
                    int x=r.X+r.Width/2, y=r.Y+r.Height/2;
                    if (x >= border() || x <= display.X || y < display.Y + display.Height / 3)
                    { Abort("框选位置不对：请在左半屏中下部的纯蓝区域框选"); return; }
                    if (!File.Exists(Path.Combine(output,"retired")) || !IsTopAt(quick, x,y) || !Near(GetPointRgb(x,y), LeftColor, 1)) return;
                    first = r; initialLeft = true; ready = Now(); stage = "从选框内拖动至右半屏";
                }
                if (down == 0 || up != 0 || quick is null || !quick.IsMouseCaptured) return;
                if (PendingCrop.GetValue(quick) is not ImageCrop crop || previous == crop || (previous is null && crop == quick.Session.Crop)) return;
                previous = crop;
                changed.Add(Now());
                crossed |= initialLeft && quick.Session.Selection.X + crop.X + crop.Width / 2 > border();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { Abort("观察失败: " + ex.Message); }
        }
        void Timer(object? sender, EventArgs e)
        {
            if (scene is {HasExited: true}) Abort("测试场景已关闭");
            else if (sw.Elapsed > TimeSpan.FromSeconds(warmSeries ? 360 : 100)) Abort("超时：" + stage);
            else if (trigger != 0 && (shown == 0 || ready == 0) && host?.LastCaptureFailure is not null)
                Abort("取景失败：请只在单屏测试桌面运行，关闭遮挡窗口");
            else if (shown != 0 && released == 0 && overlay?.IsVisible == false) Abort("已取消选区");
            else if (ready != 0 && quick?.IsVisible == false) Abort("已取消快编");
        }
        try
        {
            if (!GetCursorPos(out _)) throw new InvalidOperationException("需要可交互桌面，GetCursorPos 被拒绝");
            var displays = new DisplayGeometryService().GetDisplays();
            if (displays.Count != 1) throw new InvalidOperationException("此可复现基准要求单显示器；请在单屏测试电脑或单屏 Windows 虚拟机上运行");
            display = displays[0].Bounds;
            if (display.Width < 800 || display.Height < 600) throw new InvalidOperationException("测试桌面至少 800×600");
            string profile = Path.Combine(output,"profile");
            new AppSettingsStore(Path.Combine(profile,"config.json")).Save(new() {
                CaptureHotkeyEnabled=true, CaptureModifiers=Modifiers, CaptureKey=TriggerKey,
                PinVisibilityHotkeyEnabled=false, PinTopmostHotkeyEnabled=false, PinRecoverHotkeyEnabled=false,
                HistoryEnabled=false, RestorePins=false, SourceAppEnabled=false, Theme="Light"
            });
            var provider = new FixtureCapture(display, () => sceneWindows);
            host = new WorkbenchWindow(false,profile,provider) { ShowActivated = false };
            // No persistent settings/user hotkeys are touched; fail on actual registration conflicts.
            if ((Field(typeof(WorkbenchWindow),"hotkeys").GetValue(host) as HotkeyService)?.Current != new Hotkey(Modifiers,TriggerKey))
                throw new InvalidOperationException("临时热键 Ctrl+Shift+F11 已被占用");
            host.Show(); await host.PersistenceReady; host.Hide();
            // A separate, owned process is necessary: production detection intentionally skips the app's own HWNDs.
            string exe = Environment.ProcessPath ?? throw new InvalidOperationException("无法启动测试场景");
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            if (string.Equals(Path.GetFileNameWithoutExtension(exe),"dotnet",StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(DesktopTimingProbe).Assembly.Location);
            start.ArgumentList.Add(warmSeries ? "--desktop-warm-scene" : "--desktop-timing-scene"); start.ArgumentList.Add(output);
            scene = Process.Start(start) ?? throw new InvalidOperationException("测试场景未启动");
            string manifest = Path.Combine(output,"scene.json");
            var launch = Stopwatch.StartNew();
            while (!File.Exists(manifest))
            {
                if (scene.HasExited || launch.Elapsed > TimeSpan.FromSeconds(15)) throw new InvalidOperationException("测试场景启动失败");
                await Task.Delay(30);
            }
            sceneWindows = (JsonSerializer.Deserialize<long[]>(await File.ReadAllTextAsync(manifest)) ?? []).Select(h => (nint)h).ToArray();
            if (sceneWindows.Length != 2 || sceneWindows.Any(h => GetWindowThreadProcessId(h, out var pid) == 0 || pid != scene.Id))
                throw new InvalidOperationException("不接受不属于测试子进程的窗口");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            ComponentDispatcher.ThreadFilterMessage += Message; CompositionTarget.Rendering += Render;
            subscribed = true; timer.Tick += Timer; timer.Start();
            stage = "等待 Ctrl+Shift+F11";
            status = await completed.Task;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { status=ex.Message; }
        finally
        {
            finishing=true; timer.Stop(); timer.Tick-=Timer;
            if (subscribed) { ComponentDispatcher.ThreadFilterMessage-=Message; CompositionTarget.Rendering-=Render; }
            quick?.CancelSession();
            if (overlay?.IsVisible == true) overlay.Close();
            if (host is not null) await host.CloseSessionAsync();
            if (scene is not null)
            {
                File.WriteAllText(Path.Combine(output,"stop"),"1");
                try { await scene.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { }
                scene.Dispose();
            }
        }
        var intervals=changed.Zip(changed.Skip(1),(a,b)=>Stopwatch.GetElapsedTime(a,b).TotalMilliseconds).ToArray();
        record["status"]=status; record["stage"]=stage; record["version"]=typeof(DesktopTimingProbe).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        record["display"]=display; record["hotkeyDispatchToVisibleSelectionMs"]=Ms(trigger,shown);
        record["selectionMouseUpDispatchToVisibleAndHitTestableMoveMs"]=Ms(released,ready);
        record["changedDragPreviewSamples"]=changed.Count; record["dragPreviewIntervalMs"]=intervals;
        record["longestChangedDragPreviewIntervalMs"]=intervals.Length==0?null:intervals.Max();
        record["dragDownToFirstChangedSampleMs"]=changed.Count==0?null:Ms(down,changed[0]);
        record["lastChangedSampleToMouseUpMs"]=changed.Count==0?null:Ms(changed[^1],up);
        record["quickEditDragCrossedWindowBoundary"]=crossed;
        record["preselectionObservedCrossingToMatchingHighlightMs"]=hoverSamples;
        record["preselectionObservedCrossingDefinition"]="Optional: from first sampled pointer on the opposite side to the rendering callback observing the matching half-window outline, before button-down; zero means the same sample, empty means not exercised. Not scan-out latency.";
        record["scope"]="One opt-in trial on a generated single-display desktop scene, fresh process. Real OS hotkey and mouse messages, normal GDI capture. Visible means first owned screen pixel verified on a WPF rendering callback and native hit-testing, not panel scan-out; hotkey excludes hardware/Windows queue time. Drag intervals are between changed range geometry observed during WPF rendering, not physical frames; uneven hand movement is included. No screen images are saved.";
        if (warmSeries)
        {
            var warmed = visibleSamples.Skip(1).ToArray();
            record["hotkeyDispatchToVisibleSelectionMs"] = null;
            record["coldFirstCaptureMs"] = visibleSamples.Count == 0 ? null : visibleSamples[0];
            record["warmHotkeyToVisibleMs"] = warmed;
            record["completedWarmTrials"] = warmed.Length;
            record["warmP50Ms"] = warmed.Length == 30 ? Percentile(warmed, .50) : null;
            record["warmP95Ms"] = warmed.Length == 30 ? Percentile(warmed, .95) : null;
            record["scope"] = "同一常驻工作台，单屏合成桌面，1 次首截与 30 次热截。实际 Windows 热键消息至首个验证通过的覆盖层像素（输入派发前和面板扫描不计）。";
        }
        await File.WriteAllTextAsync(Path.Combine(output,"report.json"), JsonSerializer.Serialize(record,new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}));
        return status=="完成"?0:1;
    }

    internal static double Percentile(double[] samples, double fraction) => samples.Order().ElementAt((int)Math.Ceiling(samples.Length * fraction) - 1);

    public static async Task<int> SceneAsync(string output, bool warmSeries = false)
    {
        if (!Directory.Exists(output) || File.Exists(Path.Combine(output,"scene.json"))) return 2;
        var bounds = new DisplayGeometryService().GetDisplays().Single().Bounds;
        var left = Scene(LeftColor, warmSeries
            ? "鼠标放在蓝色区域。按 Ctrl+Shift+F11，选区出现后会自行关闭。每次等蓝色恢复后再按下一次，共 31 次。Esc 结束。"
            : "① 鼠标放在蓝色区域，按 Ctrl+Shift+F11。"+Environment.NewLine+
            "② 可先在蓝黄间移动鼠标两次；然后在文字下方的纯蓝区域框选约 160×100 像素。"+Environment.NewLine+
            "③ 松手看到工具栏后，拖选框内部，匀速移到右半屏，再松手。");
        var right = Scene(RightColor, warmSeries ? "常驻截图测试：请保持鼠标在左侧蓝色区域。" : "拖动约一秒，让选框中心越过两种颜色的分界线，再松手。"+Environment.NewLine+
            "本轮结束会自动关闭；结果保存在 report.json。");
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(30)};
        var life = Stopwatch.StartNew();
        bool retired = false;
        left.PreviewKeyDown += (_, e) => {if (e.Key==System.Windows.Input.Key.Escape)stop.TrySetResult();};
        right.PreviewKeyDown += (_, e) => {if (e.Key==System.Windows.Input.Key.Escape)stop.TrySetResult();};
        left.Closed += (_,_)=>stop.TrySetResult(); right.Closed += (_,_)=>stop.TrySetResult();
        timer.Tick += async (_,_) =>
        {
            if (File.Exists(Path.Combine(output,"stop")) || life.Elapsed > TimeSpan.FromSeconds(warmSeries ? 380 : 120)) stop.TrySetResult();
            else if (!retired && File.Exists(Path.Combine(output,"retire")))
            {
                retired = true;
                try
                {
                    left.Background = right.Background = Brushes.Magenta;
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Marshal.ThrowExceptionForHR(DwmFlush());
                    File.WriteAllText(Path.Combine(output,"retired"),"1");
                }
                catch(Exception ex) when(ex is not OutOfMemoryException){ stop.TrySetResult(); }
            }
        };
        try
        {
            left.Show(); right.Show();
            Place(left,bounds.X,bounds.Y,bounds.Width/2,bounds.Height);
            Place(right,bounds.X+bounds.Width/2,bounds.Y,bounds.Width-bounds.Width/2,bounds.Height);
            left.Activate(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Marshal.ThrowExceptionForHR(DwmFlush());
            var handles = new[]{new WindowInteropHelper(left).Handle.ToInt64(),new WindowInteropHelper(right).Handle.ToInt64()};
            string file=Path.Combine(output,"scene.json");
            await File.WriteAllTextAsync(file+".tmp",JsonSerializer.Serialize(handles)); File.Move(file+".tmp",file);
            timer.Start(); await stop.Task;
        }
        finally {timer.Stop(); left.Close(); right.Close();}
        return 0;
    }

    private static Window Scene(Color color,string instructions) => new() {
        Title="SnapFusion 桌面测试场景", WindowStyle=WindowStyle.None, ResizeMode=ResizeMode.NoResize, ShowInTaskbar=false, Topmost=true,
        Background=new SolidColorBrush(color),
        Content=new TextBlock{Text=instructions,Foreground=Brushes.Black,FontSize=16,Margin=new Thickness(24),TextWrapping=TextWrapping.Wrap,
            VerticalAlignment=VerticalAlignment.Top,Focusable=false, IsHitTestVisible=false}
    };
    private static void Place(Window window,int x,int y,int w,int h)
    {
        if (!SetWindowPos(new WindowInteropHelper(window).Handle,new nint(-1),x,y,w,h,0x0010))
            throw new InvalidOperationException("无法排列测试窗口");
    }
    private static bool Near(uint rgb,Color expected,double factor)
    {
        if (rgb==uint.MaxValue) return false;
        return Math.Abs((rgb & 255)-expected.R*factor)<=7 && Math.Abs(((rgb>>8)&255)-expected.G*factor)<=7 && Math.Abs(((rgb>>16)&255)-expected.B*factor)<=7;
    }
    private static uint GetPointRgb(int x,int y)
    {
        nint dc=GetDC(0);
        if(dc==0)return uint.MaxValue;
        try{return GetPixel(dc,x,y);}finally{ReleaseDC(0,dc);}
    }
    private sealed class FixtureCapture(PixelRect bounds,Func<nint[]> owners) : ICaptureProvider
    {
        private readonly GdiCaptureProvider real=new();
        public Task<CaptureFrame> CaptureAsync(CaptureRequest request,CancellationToken cancellationToken=default)
        {
            var allowed=owners().ToHashSet();
            if(request.Bounds!=bounds || allowed.Count!=2 || allowed.Contains(0))throw new InvalidOperationException("测试显示布局已改变");
            // Refuse screen capture if any foreign, visible (noncloaked) window overlaps the scene above the fixtures.
            var seen=new HashSet<nint>();
            for(nint w=GetTopWindow(0); w!=0 && seen.Count<2; w=GetWindow(w,2))
            {
                if(allowed.Contains(w)){seen.Add(w);continue;}
                if(!IsWindowVisible(w) || !GetWindowRect(w,out var r) || r.Right<=bounds.X || r.Left>=bounds.Right ||
                    r.Bottom<=bounds.Y || r.Top>=bounds.Bottom || r.Right<=r.Left || r.Bottom<=r.Top)continue;
                if(DwmGetWindowAttribute(w,14,out int cloaked,4)==0 && cloaked!=0)continue;
                throw new InvalidOperationException("测试窗口被遮挡");
            }
            if(seen.Count!=2)throw new InvalidOperationException("找不到测试桌面");
            return real.CaptureAsync(request,cancellationToken);
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct Rect{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)] private readonly record struct Pt(int X,int Y);
    private static nint TopAt(int x,int y)=>GetAncestor(WindowFromPoint(new(x,y)),2);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint w,out uint processId);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Pt p);
    [DllImport("user32.dll")] private static extern nint GetDC(nint h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint h,nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc,int x,int y);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Pt p);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint h,uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")] private static extern nint GetTopWindow(nint h);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint h,uint cmd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint h,out Rect r);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint h,int attr,out int value,int size);
}

