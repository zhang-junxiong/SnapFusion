using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;

namespace SnapFusion.App.Automation;

internal sealed class DesktopApproval(AutomationPermissions policy,Func<bool> ready)
{
    internal sealed record Ticket(Guid Grant,nint Handle,uint Owner,PixelRect Bounds,long Deadline);
    private readonly Dictionary<string,Ticket> tickets=new(StringComparer.Ordinal);

    internal string Issue(Guid grant,nint handle,uint owner,PixelRect bounds,long now)
    {
        foreach(var old in tickets.Where(t=>t.Value.Deadline<=now || t.Value.Grant==grant).Select(t=>t.Key).ToArray())tickets.Remove(old);
        string id=Guid.NewGuid().ToString("N");
        tickets[id]=new(grant,handle,owner,bounds,now+60000);
        return id;
    }

    internal Ticket Consume(Guid grant,string? id,long now)
    {
        if(id is null || !tickets.TryGetValue(id,out var target) || target.Grant!=grant || target.Deadline<=now)
            throw new AutomationFault("WINDOW_ID_EXPIRED");
        tickets.Remove(id);
        return target;
    }

    private static bool Interactive()
    {
        if(!Environment.UserInteractive)return false;
        nint desktop=OpenInputDesktop(0,false,0x0101);
        if(desktop==0)return false;
        CloseDesktop(desktop);
        return GetForegroundWindow()!=0;
    }

    private static (nint Hwnd,uint Pid,PixelRect Bounds) Hit(PixelPoint at)
    {
        var above=new List<PixelRect>();
        var hit=new Win32WindowLocator().FindCandidates(at,false,_=>false,above).FirstOrDefault();
        if(hit is null || hit.IsChild || ScrollNative.GetWindowThreadProcessId(hit.Handle,out uint pid)==0)
            throw new AutomationFault("TARGET_UNAVAILABLE");
        var top=ScrollNative.GetAncestor(ScrollNative.WindowFromPoint(new(at.X,at.Y)),2);
        if(top!=hit.Handle || above.Any(r=>!r.Intersect(hit.Bounds).IsEmpty))throw new AutomationFault("TARGET_OCCLUDED");
        return (hit.Handle,pid,hit.Bounds);
    }

    internal static PixelRect ResolveRegion(DesktopRequest request,IReadOnlyList<DisplayInfo> displays)
    {
        if(request.Width<1 || request.Height<1 || (long)request.Width*request.Height>ImageTransfer.MaximumImagePixels)
            throw new AutomationFault("INVALID_BOUNDS");
        var screen=request.Monitor is null?null:displays.FirstOrDefault(d=>d.DeviceName==request.Monitor)
            ?? throw new AutomationFault("DISPLAY_CHANGED");
        int x=checked((screen?.Bounds.X??0)+request.X),y=checked((screen?.Bounds.Y??0)+request.Y);
        var bounds=new PixelRect(x,y,request.Width,request.Height);
        if(screen is null ? !displays.Any(d=>d.Bounds.Contains(bounds)) : !screen.Bounds.Contains(bounds))
            throw new AutomationFault("INVALID_BOUNDS");
        return bounds;
    }

    internal async Task<object> RequestAsync(DesktopRequest request,AutomationGrant grant,CancellationToken token)
    {
        void Guard()
        {
            token.ThrowIfCancellationRequested();
            if(!ready() || !grant.Capture)throw new AutomationFault("DESKTOP_BUSY");
            policy.EnsureActive(grant);
            if(!Interactive())throw new AutomationFault("DESKTOP_UNAVAILABLE");
        }
        Guard();
        var geometry=new DisplayGeometryService();
        var displays=geometry.GetDisplays();
        if(request.Method=="list_monitors")return new {displays=displays.Select(d=>new{id=d.DeviceName,d.IsPrimary,d.Bounds.X,d.Bounds.Y,d.Bounds.Width,d.Bounds.Height}).ToArray()};
        if(request.Method=="select_window")
        {
            if(!Confirm(grant,"同意后请在 3 秒内把鼠标移到目标窗口。此步只选择窗口，不读取截图。","选择窗口",null,token))
                throw new AutomationFault("USER_DECLINED");
            await Task.Delay(3000,token);
            Guard();
            var (hwnd,pid,rect)=Hit(geometry.GetCursorPosition());
            string id=Issue(grant.Id,hwnd,pid,rect,Environment.TickCount64);
            return new { windowId=id,validForSeconds=60,rect.X,rect.Y,rect.Width,rect.Height };
        }
        if(request.DelayMs is <0 or >10000)throw new AutomationFault("INVALID_DELAY");
        var output=AutomationFiles.FileName(request.Output??"",".png");
        PixelRect area;
        Ticket? target=null;
        if(request.Method=="capture_region")area=ResolveRegion(request,displays);
        else if(request.Method=="capture_window")
        {
            target=Consume(grant.Id,request.WindowId,Environment.TickCount64);
            area=target.Bounds;
        }
        else throw new AutomationFault("INVALID_REQUEST");
        if(!geometry.GetVirtualBounds().Contains(area) || area.IsEmpty || (long)area.Width*area.Height>ImageTransfer.MaximumImagePixels)
            throw new AutomationFault("INVALID_BOUNDS");
        if(!Confirm(grant,$"请求读取可见屏幕 ({area.X}, {area.Y})，尺寸 {area.Width} × {area.Height}，延时 {request.DelayMs} ms。\n可见的遮挡物可能入图。预览后还需再次确认，才会保存 {output}。",
            "允许预览",null,token))throw new AutomationFault("USER_DECLINED");
        await Task.Delay(150+request.DelayMs,token);
        void CheckTarget()
        {
            Guard();
            var current=geometry.GetDisplays();
            if(!displays.SequenceEqual(current))throw new AutomationFault("DISPLAY_CHANGED");
            if(target is null)return;
            if(target.Deadline<Environment.TickCount64)throw new AutomationFault("WINDOW_ID_EXPIRED");
            var actual=Hit(new(area.X+area.Width/2,area.Y+area.Height/2));
            if(actual.Hwnd!=target.Handle || actual.Pid!=target.Owner || actual.Bounds!=target.Bounds)
                throw new AutomationFault("TARGET_CHANGED");
        }
        CheckTarget();
        var frame=await new GdiCaptureProvider().CaptureAsync(new(area),token);
        CheckTarget();
        if(frame.Warnings.Any(w=>w.Code==CaptureWarningCode.AllBlackFrame))throw new AutomationFault("BLACK_FRAME");
        var pixels=ImageTransfer.ToBitmap(frame);
        if(!Confirm(grant,$"只会将这张预览图保存为 {output}。请检查是否包含不应分享的内容。","确认保存",pixels,token))
            throw new AutomationFault("USER_DECLINED");
        Guard();
        var file=await new AutomationFiles(policy,grant).SaveImageAsync(output,pixels,token);
        return new {image=file,area.X,area.Y,area.Width,area.Height,source="visible-desktop",reviewed=true};
    }

    private static bool Confirm(AutomationGrant grant,string request,string action,BitmapSource? image,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var w=new Window{Title="SnapFusion · 外部截图请求",Width=image is null?525:848,Height=image is null?355:620,
            MinWidth=390,MinHeight=260,Topmost=true,WindowStartupLocation=WindowStartupLocation.CenterScreen};
        var body=new DockPanel{Margin=new(20)};w.Content=body;
        var buttons=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,10,0,0)};
        DockPanel.SetDock(buttons,Dock.Bottom);body.Children.Add(buttons);
        var no=new Button{Content="拒绝",IsCancel=true,Margin=new(0,0,8,0)};
        var yes=new Button{Content=action,IsEnabled=false};
        buttons.Children.Add(no);buttons.Children.Add(yes);
        var details=new StackPanel();
        details.Children.Add(UiLayout.PageTitle(Path.GetFileName(grant.Application)));
        details.Children.Add(UiLayout.Caption(grant.Application+"\n授权目录 "+grant.Directory));
        var msg=UiLayout.Text(request);msg.Margin=new(0,12,0,12);details.Children.Add(msg);
        var info=new ScrollViewer{Content=details,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=205};
        DockPanel.SetDock(info,Dock.Top);body.Children.Add(info);
        if(image is not null)body.Children.Add(new Image{Source=image,Stretch=Stretch.Uniform});
        w.ContentRendered+=async (_,_)=>{no.Focus();await Task.Delay(500);if(w.IsVisible)yes.IsEnabled=true;};
        yes.Click+=(_,_)=>w.DialogResult=true;
        using var registration=token.Register(()=>w.Dispatcher.InvokeAsync(()=>{if(w.IsVisible)w.Close();}));
        return w.ShowDialog()==true && !token.IsCancellationRequested;
    }

    [DllImport("user32.dll")] private static extern nint OpenInputDesktop(uint flags,bool inherit,uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
}
