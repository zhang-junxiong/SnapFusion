using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SnapFusion.App.Services;
using SnapFusion.Compare;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App;

internal sealed partial class ComparisonWindow : Window
{
    private sealed record Input(int Width,int Height,byte[] Pixels,string? SourcePath=null);
    private readonly WorkerClient worker=new();
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? rendering;
    private CancellationTokenSource? exporting;
    private Input? a,b;
    private readonly ComboBox mode=new(){ItemsSource=new[]{"并排 A / B","透明叠加","滑块 A | B","差异高亮"},SelectedIndex=0,MinWidth=140};
    private readonly ComboBox alignment=new(){ItemsSource=new[]{"原始位置","居中对齐","手工配准"},SelectedIndex=0,MinWidth=120};
    private readonly Slider threshold=Slider(0,255,0,"差异阈值"),opacity=Slider(0,100,50,"B 叠加百分比"),split=Slider(0,100,50,"A 区域百分比");
    private readonly TextBox offsetX=new(){Text="0",Width=65},offsetY=new(){Text="0",Width=65};
    private readonly CheckBox drag=new(){Content="拖动预览移动 B",VerticalAlignment=VerticalAlignment.Center};
    private readonly TextBlock sources=new(){Text="请选择 A 与 B。",TextWrapping=TextWrapping.Wrap,Margin=new(0,8,0,8)};
    private readonly TextBlock status=new(){Text="等待两张图片。",TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,6)};
    private readonly TextBlock stats=new(){TextWrapping=TextWrapping.Wrap};
    private readonly Image preview=new(){Stretch=Stretch.Uniform,SnapsToDevicePixels=true};
    private readonly Border divider=new(){Width=2,Background=Brushes.DodgerBlue,IsHitTestVisible=false,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Visibility=Visibility.Collapsed};
    private readonly TextBlock hint=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,4,0,8)};
    private readonly ProgressBar progress=new(){Height=4,IsIndeterminate=true,Visibility=Visibility.Collapsed};
    private readonly List<Button> commands=[];
    private readonly Button save,cancel,apply;
    private ComparisonMetrics? metrics;
    private ComparisonOptions? renderedOptions;
    private int generation;
    private bool closed,busyCommand,updating;
    private Point? dragStart;
    private int dragX,dragY;
    private double dragScale;
    internal Task PendingOperation {get;private set;}=Task.CompletedTask;
    internal Task PendingCommand {get;private set;}=Task.CompletedTask;
    internal Task CleanupTask {get;private set;}=Task.CompletedTask;
    internal ComparisonMetrics? CurrentMetrics=>metrics;
    internal WindowWorkArea WorkAreaSizing { get; }

    public ComparisonWindow(BitmapSource? initial=null, ScreenshotAiWorkspace? ai=null)
    {
        hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedForegroundBrush");
        preview.ToolTip = "棋盘表示透明或缺失区域。预览会缩小，导出差异图保留原分辨率。";
        offsetX.ToolTip = offsetY.ToolTip = "单位为原图像素；编辑后点击“应用偏移”。";
        Title="SnapFusion · 图片对比";Width=1080;Height=780;MinWidth=760;MinHeight=600;UseLayoutRounding=true;
        var root=new Grid{Margin=new(20)};Content=root;
        foreach(var length in new[]{GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star),GridLength.Auto})root.RowDefinitions.Add(new(){Height=length});
        var controls=new StackPanel();
        var controlScroll=new ScrollViewer{Content=controls,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};root.Children.Add(controlScroll);
        var header=new StackPanel();controls.Children.Add(header);
        header.Children.Add(UiLayout.PageTitle("图片对比"));
        var inputs=new WrapPanel{Margin=new(0,10,0,0)};header.Children.Add(inputs);
        UiTheme.SetButtonIcon(Button(inputs,"打开 A…",()=>OpenAsync(true)), "open");
        UiTheme.SetButtonIcon(Button(inputs,"打开 B…",()=>OpenAsync(false)), "open");
        Button(inputs,"交换 A / B",async()=>{await CancelRenderAsync();(a,b)=(b,a);ResetPairReview();offsetX.Text=offsetY.Text="0";UpdateSources();});
        Button(inputs,"重新计算",()=>Task.CompletedTask);
        AddAiCompare(inputs,ai);
        save=Button(inputs,"保存差异 PNG…",SaveAsync,refresh:false);cancel=Button(inputs,"取消计算",()=>Task.CompletedTask,false);
        copyPair = Button(inputs, "复制前后对比图", CopyPairAsync, refresh:false);
        exportPair = Button(inputs, "导出对比缺陷包…", () => ReviewPairAsync(ReviewPackage), refresh:false);
        header.Children.Add(sources);
        var options=new StackPanel();controls.Children.Add(options);
        var first=new WrapPanel();options.Children.Add(first);Field(first,"查看",mode);Field(first,"对齐",alignment);Field(first,"B 的 X",offsetX);Field(first,"Y",offsetY);
        apply=Button(first,"应用偏移",()=>Task.CompletedTask);first.Children.Add(drag);
        var sliders=new WrapPanel();options.Children.Add(sliders);
        Field(sliders,"差异阈值",threshold);Field(sliders,"B 透明度",opacity);Field(sliders,"A 占比",split);
        options.Children.Add(hint);
        AddExclusionTools(options);
        Grid.SetRow(progress,1);root.Children.Add(progress);
        var visual=new Grid();visual.Children.Add(preview);visual.Children.Add(divider);visual.Children.Add(regionOverlay);visual.SizeChanged+=(_,_)=>UpdateDivider();
        var border=new Border{Background=Brushes.WhiteSmoke,BorderBrush=Brushes.LightGray,BorderThickness=new(1),Child=visual,Margin=new(0,8,0,8)};
        border.SetResourceReference(Border.BackgroundProperty,"SurfaceAltBrush"); border.SetResourceReference(Border.BorderBrushProperty,"BorderBrush"); border.CornerRadius=new(8);
        var previewArea=new Grid();previewArea.ColumnDefinitions.Add(new(){Width=new GridLength(0)});previewArea.ColumnDefinitions.Add(new());
        var optionsScroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Visibility=Visibility.Collapsed,Margin=new(0,8,16,8)};
        previewArea.Children.Add(optionsScroll);Grid.SetColumn(border,1);previewArea.Children.Add(border);
        Grid.SetRow(previewArea,2);root.Children.Add(previewArea);
        var footer=new StackPanel();footer.Children.Add(status);footer.Children.Add(stats);
        var footerScroll=new ScrollViewer{Content=footer,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};Grid.SetRow(footerScroll,3);root.Children.Add(footerScroll);
        root.SizeChanged+=(_,e)=>
        {
            bool wide=e.NewSize.Width>=800 && e.NewSize.Height>=400;
            if(wide && options.Parent==controls){controls.Children.Remove(options);optionsScroll.Content=options;}
            else if(!wide && optionsScroll.Content is not null){optionsScroll.Content=null;controls.Children.Add(options);}
            optionsScroll.Visibility=wide?Visibility.Visible:Visibility.Collapsed;
            if(wide){mode.Width=200;alignment.Width=200;}
            else{mode.ClearValue(WidthProperty);alignment.ClearValue(WidthProperty);}
            previewArea.ColumnDefinitions[0].Width=new GridLength(wide?250:0);
            controlScroll.MaxHeight=e.NewSize.Height*(wide ? .32 : .45);footerScroll.MaxHeight=e.NewSize.Height*.18;
        };
        WorkAreaSizing=new WindowWorkArea(this,_=>status.Text="显示器工作区暂不可用，请手动调整窗口；对比图片已保留。");
        AutomationProperties.SetName(preview,"实际图片对比预览");AutomationProperties.SetName(status,"对比状态");
        AutomationProperties.SetName(divider,"对比图片分界线");
        foreach(var slider in new[]{threshold,opacity,split})slider.ValueChanged+=(_,_)=>{slider.ToolTip=$"{slider.Value:F0}";UpdateDivider();Schedule();};
        mode.SelectionChanged+=(_,_)=>Schedule();alignment.SelectionChanged+=(_,_)=>Schedule();
        preview.SizeChanged+=(_,_)=>UpdateDivider();
        preview.MouseLeftButtonDown+=BeginDrag;preview.MouseMove+=MoveDrag;preview.MouseLeftButtonUp+=(_,e)=>{EndExclusion(e.GetPosition(preview));dragStart=null;preview.ReleaseMouseCapture();};
        preview.LostMouseCapture+=(_,_)=>{dragStart=null;CancelExclusionDrag();};
        Closed+=(_,_)=>{closed=true;lifetime.Cancel();rendering?.Cancel();worker.Dispose();CleanupTask=CleanupAsync();};
        if(initial is not null)Loaded+=(_,_)=>Run(()=>SetImageAsync(true,initial));
        UpdateControls();
    }
    private static Slider Slider(double min,double max,double value,string name)
    {var result=new Slider{Minimum=min,Maximum=max,Value=value,Width=110,TickFrequency=1,IsSnapToTickEnabled=true,SmallChange=1,LargeChange=10,VerticalAlignment=VerticalAlignment.Center};AutomationProperties.SetName(result,name);return result;}
    private static void Field(Panel panel,string name,Control control)
    {
        if(control is Slider slider)
        {
            var field=new StackPanel{Margin=new(0,0,16,8)}; field.Children.Add(UiLayout.Caption(name));
            var row=new StackPanel{Orientation=Orientation.Horizontal,Height=34}; row.Children.Add(slider);
            var value=UiLayout.Text($"{slider.Value:F0}"); value.MinWidth=28; value.VerticalAlignment=VerticalAlignment.Center; value.Margin=new(6,0,0,0);
            row.Children.Add(value); field.Children.Add(row); panel.Children.Add(field); slider.ValueChanged+=(_,_)=>value.Text=$"{slider.Value:F0}";
        }
        else UiLayout.Field(panel,name,control);
        AutomationProperties.SetName(control,name);
    }
    private Button Button(Panel panel,string name,Func<Task> action,bool command=true,bool refresh=true)
    {var button=new Button{Content=name,MinHeight=36,Padding=new(12,6,12,6),Margin=new(0,0,8,6)};panel.Children.Add(button);if(command)commands.Add(button);button.Click+=(_,_)=>{if(command)Run(action,refresh);else {rendering?.Cancel();exporting?.Cancel();}};return button;}
    private Task Run(Func<Task> action,bool refresh=true)
    {if(closed||busyCommand)return Task.CompletedTask;return RegisteredUiOperation.Start(task=>PendingCommand=task,()=>RunCommandAsync(action,refresh));}
    private async Task RunCommandAsync(Func<Task> action,bool refresh)
    {
        busyCommand=true;UpdateControls();
        try{await action();}
        catch(OperationCanceledException){if(!closed)status.Text="操作已取消，原图保留。";}
        catch(Exception ex) when(ex is not OutOfMemoryException){if(!closed)status.Text="操作未完成。请检查文件、存储权限或图片尺寸；两图与对齐画布上限为 8,388,608 像素。";}
        finally{busyCommand=false;if(!closed){UpdateControls();if(refresh)Schedule();}}
    }
    private async Task OpenAsync(bool first)
    {
        var dialog=new OpenFileDialog{Filter="图片|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.gif",Multiselect=false};
        if(dialog.ShowDialog(this)!=true)return;
        await CancelRenderAsync();status.Text="正在读取图片…";
        var bitmap=await Task.Run(()=>ImageTransfer.LoadFile(dialog.FileName,ImageRegistration.MaximumInputPixels),lifetime.Token);
        await SetImageAsync(first,bitmap,Path.GetFullPath(dialog.FileName));
    }
    internal async Task SetImageAsync(bool first,BitmapSource image,string? sourcePath=null)
    {
        ImageRegistration.ValidateInput(image.PixelWidth,image.PixelHeight,checked(image.PixelWidth*image.PixelHeight*4));
        await CancelRenderAsync();
        BitmapSource source=image.IsFrozen?image:image.Clone();if(!source.IsFrozen)source.Freeze();
        Input loaded=await Task.Run(()=>{var pixels=new byte[source.PixelWidth*source.PixelHeight*4];new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0).CopyPixels(pixels,source.PixelWidth*4,0);return new Input(source.PixelWidth,source.PixelHeight,pixels,sourcePath);},lifetime.Token);
        if(closed){CryptographicOperations.ZeroMemory(loaded.Pixels);return;}
        var previous=first?a:b;if(first)a=loaded;else b=loaded;if(previous is not null)CryptographicOperations.ZeroMemory(previous.Pixels);
        ResetPairReview();
        preview.Source=null;metrics=null;renderedOptions=null;UpdateSources();if(!busyCommand)Schedule();
    }
    private void UpdateSources()=>sources.Text=$"A：{(a is null?"未选择":$"{a.Width} × {a.Height}")}　 B：{(b is null?"未选择":$"{b.Width} × {b.Height}")}";
    private ComparisonOptions Options()
    {
        if(!int.TryParse(offsetX.Text,out int x)||!int.TryParse(offsetY.Text,out int y)||x is <-16384 or >16384||y is <-16384 or >16384)
            throw new ArgumentException("COMPARE_OFFSET");
        return new((ComparisonMode)mode.SelectedIndex,(ComparisonAlignment)alignment.SelectedIndex,(int)threshold.Value,opacity.Value/100,split.Value/100,x,y,
            IgnoredRegions: ignoredRegions.Count == 0 ? null : ignoredRegions.ToArray());
    }
    private void Schedule()
    {
        if(closed||busyCommand)return;
        CancelExclusionDrag();
        UpdateControls();
        rendering?.Cancel();int current=++generation;renderedOptions=null;
        if(a is null||b is null){rendering=null;updating=false;progress.Visibility=Visibility.Collapsed;status.Text="请选择 A 与 B。";UpdateControls();return;}
        ComparisonOptions options;
        try{options=Options();ImageRegistration.Resolve(a.Width,a.Height,b.Width,b.Height,options);}
        catch(ArgumentException){rendering=null;updating=false;progress.Visibility=Visibility.Collapsed;status.Text="偏移必须为 -16,384 至 16,384 的整数，且对齐画布不能超出像素上限。";UpdateControls();return;}
        var cancelSource=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);rendering=cancelSource;
        Task previous=PendingOperation;PendingOperation=RenderAsync(previous,a,b,options,current,cancelSource);
    }
    private async Task RenderAsync(Task previous,Input first,Input second,ComparisonOptions options,int current,CancellationTokenSource cancelSource)
    {
        updating=true;progress.Visibility=Visibility.Visible;status.Text="正在更新对比，原图保持不变…";UpdateControls();
        try
        {
            await previous;await Task.Delay(120,cancelSource.Token);
            var result=await CompareAsync(first,second,options,cancelSource.Token);
            if(closed||current!=generation)return;
            preview.Source=result.Image;metrics=result.Metrics;renderedOptions=options;UpdateDivider();
            string changes = metrics.ComparedPixels == 0 ? "全部像素均位于忽略区域内" :
                $"差异 {metrics.ChangedPixels:N0} / {metrics.ComparedPixels:N0} 像素（{100d*metrics.ChangedPixels/metrics.ComparedPixels:F2}%）";
            stats.Text=$"{changes} · 最大通道差 {metrics.MaximumDelta} · B 偏移 ({metrics.OffsetX}, {metrics.OffsetY}) · 画布 {metrics.CanvasWidth} × {metrics.CanvasHeight}";
            status.Text="对比已更新。";
        }
        catch(OperationCanceledException){if(!closed&&current==generation)status.Text="计算已取消，显示的是上次结果。";}
        catch(Exception ex) when(ex is not OutOfMemoryException){if(!closed&&current==generation)status.Text=ex is InvalidOperationException?ex.Message:"对比未完成。可重试或缩小图片/偏移；截图和贴图仍可使用。";}
        finally{cancelSource.Dispose();if(current==generation){rendering=null;updating=false;if(!closed){progress.Visibility=Visibility.Collapsed;UpdateControls();}}}
    }
    private async Task<(BitmapSource Image,ComparisonMetrics Metrics)> CompareAsync(Input first,Input second,ComparisonOptions options,CancellationToken token)
    {
        byte[] payload=await Task.Run(()=>{var buffer=new byte[first.Pixels.Length+second.Pixels.Length];first.Pixels.CopyTo(buffer,0);second.Pixels.CopyTo(buffer,first.Pixels.Length);return buffer;},token);
        try
        {
            var result=await worker.RunAsync(new(WorkerOperation.Compare,first.Width,first.Height,SecondWidth:second.Width,SecondHeight:second.Height,Comparison:options),payload,token);
            try
            {
                var m=result.Message.Comparison;
                if(!result.Message.Success||m is null||m.ComparedPixels<0||m.ComparedPixels==0&&options.IgnoredRegions is not {Length:>0}||m.ComparedPixels>2L*ImageRegistration.MaximumInputPixels||m.ChangedPixels<0||m.ChangedPixels>m.ComparedPixels||m.MaximumDelta is <0 or >255)
                    throw new InvalidDataException("COMPARE_RESPONSE");
                var bitmap=BitmapSource.Create(result.Message.Width,result.Message.Height,96,96,PixelFormats.Bgra32,null,result.Pixels,result.Message.Width*4);bitmap.Freeze();return(bitmap,m);
            }
            finally{CryptographicOperations.ZeroMemory(result.Pixels);}
        }
        finally{CryptographicOperations.ZeroMemory(payload);}
    }
    private Task SaveAsync()=>SaveDifferenceAsync(() =>
    {
        var dialog=new SaveFileDialog{Filter="差异标记 PNG|*.png",DefaultExt=".png",AddExtension=true,FileName="SnapFusion-difference.png",OverwritePrompt=true};
        return dialog.ShowDialog(this)==true?dialog.FileName:null;
    });
    internal Task SaveDifferenceToAsync(Func<string?> chooseFile,Func<BitmapSource,string,CancellationToken,Task>? saveImage=null)
    {
        ArgumentNullException.ThrowIfNull(chooseFile);
        return Run(()=>SaveDifferenceAsync(chooseFile,saveImage),refresh:false);
    }
    private async Task SaveDifferenceAsync(Func<string?> chooseFile,Func<BitmapSource,string,CancellationToken,Task>? saveImage=null)
    {
        if(a is null||b is null||renderedOptions is null)return;
        using var cancelSource=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        exporting=cancelSource;UpdateControls();
        try
        {
            string? destination=chooseFile();cancelSource.Token.ThrowIfCancellationRequested();
            if(destination is null){status.Text="已取消导出，对比结果和原图保留。";return;}
            await ExportDifferenceAsync(destination,cancelSource.Token,saveImage);
            if(!closed)status.Text="差异 PNG 已保存，原图没有改写。";
        }
        catch(OperationCanceledException){if(!closed)status.Text="已取消导出，对比结果和原图保留。";}
        catch(Exception error) when(error is not OutOfMemoryException)
        {if(!closed)status.Text="差异图未保存。请选择不同于 A / B 原文件的位置，并检查文件占用、只读属性与写入权限；原图和对比结果保留，可重试。";}
        finally{exporting=null;if(!closed)UpdateControls();}
    }
    internal async Task ExportDifferenceAsync(string destination,CancellationToken cancellationToken=default,Func<BitmapSource,string,CancellationToken,Task>? saveImage=null)
    {
        if(a is null||b is null||renderedOptions is null)throw new InvalidOperationException("请先完成当前参数的对比。");
        using var cancelSource=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,cancellationToken);
        CancellationToken token=cancelSource.Token;token.ThrowIfCancellationRequested();
        destination=Path.GetFullPath(destination);
        if(!string.Equals(Path.GetExtension(destination),".png",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("差异图请使用 .png 扩展名。");
        if(string.Equals(destination,a.SourcePath,StringComparison.OrdinalIgnoreCase)||string.Equals(destination,b.SourcePath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请为差异图选择不同于 A / B 原文件的位置。");
        // Protect the actual source files, including directory aliases, until the atomic output replacement ends.
        using var sourceA=ProtectSource(a.SourcePath);
        using var sourceB=ProtectSource(b.SourcePath);
        ComparisonOptions options=renderedOptions with{Mode=ComparisonMode.Difference,PreviewEdge=0};
        await CancelRenderAsync();status.Text="正在导出原分辨率差异图…";
        token.ThrowIfCancellationRequested();
        var result=await CompareAsync(a,b,options,token);
        await (saveImage??ImageTransfer.SaveAsync)(result.Image,destination,token);
    }
    private static Microsoft.Win32.SafeHandles.SafeFileHandle? ProtectSource(string? path)
    {
        if(path is null)return null;
        try{return File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.Read);}
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
    }
    private async Task CancelRenderAsync(){rendering?.Cancel();await PendingOperation;}
    internal void SuspendForCoreCapture(){SuspendComparisonAi();SuspendPairReview();Hide();rendering?.Cancel();}
    private async Task CleanupAsync(){await Dispatcher.Yield();await PendingCommand;await PendingOperation;if(a is not null)CryptographicOperations.ZeroMemory(a.Pixels);if(b is not null)CryptographicOperations.ZeroMemory(b.Pixels);a=b=null;preview.Source=null;lifetime.Dispose();}
    private void UpdateControls()
    {
        hint.Text=mode.SelectedIndex switch{0=>"左侧 A，右侧 B。",1=>"调整透明度查看两图重叠部分。",2=>"拖动预览或滑块切换 A / B 分界。",_=>"红色标记差异，灰色表示未超过阈值。"};
        UpdateDivider();
        bool enabled=!closed&&!busyCommand;
        foreach(var button in commands)button.IsEnabled=enabled;
        if(aiCompare is not null) aiCompare.IsEnabled=enabled&&a is not null&&b is not null;
        save.IsEnabled=enabled&&!updating&&renderedOptions is not null;
        copyPair.IsEnabled=exportPair.IsEnabled=save.IsEnabled;
        markExclusion.IsEnabled=save.IsEnabled && ignoredRegions.Count<ImageRegistration.MaximumIgnoredRegions;
        clearExclusions.IsEnabled=enabled && ignoredRegions.Count>0;
        cancel.Content=exporting is null?"取消计算":"取消导出";
        cancel.IsEnabled=!closed&&(exporting is not null||enabled&&updating);
        mode.IsEnabled=alignment.IsEnabled=threshold.IsEnabled=enabled;
        opacity.IsEnabled=enabled&&mode.SelectedIndex==1;split.IsEnabled=enabled&&mode.SelectedIndex==2;
        offsetX.IsEnabled=offsetY.IsEnabled=apply.IsEnabled=drag.IsEnabled=enabled&&alignment.SelectedIndex==2;
    }
    private void BeginDrag(object sender,MouseButtonEventArgs e)
    {
        if(busyCommand||preview.Source is not BitmapSource bitmap||metrics is null)return;
        if(markExclusion.IsChecked==true)
        {
            if(BeginExclusion(e.GetPosition(preview)) && !preview.CaptureMouse()) CancelExclusionDrag();
            e.Handled=true;return;
        }
        if(mode.SelectedIndex==2&&drag.IsChecked!=true){SetSplit(e.GetPosition(preview));preview.CaptureMouse();e.Handled=true;return;}
        if(alignment.SelectedIndex!=2||drag.IsChecked!=true||!int.TryParse(offsetX.Text,out dragX)||!int.TryParse(offsetY.Text,out dragY))return;
        double scale=Math.Min(preview.ActualWidth/bitmap.PixelWidth,preview.ActualHeight/bitmap.PixelHeight);
        dragScale=scale*bitmap.PixelWidth/metrics.FullWidth;if(dragScale<=0)return;
        dragStart=e.GetPosition(preview);preview.CaptureMouse();e.Handled=true;
    }
    private void MoveDrag(object sender,MouseEventArgs e)
    {
        if(!preview.IsMouseCaptured||e.LeftButton!=MouseButtonState.Pressed)return;
        if(exclusionStart is not null){UpdateExclusion(e.GetPosition(preview));return;}
        if(dragStart is Point start){Point p=e.GetPosition(preview);offsetX.Text=Math.Clamp(dragX+(int)Math.Round((p.X-start.X)/dragScale),-16384,16384).ToString();offsetY.Text=Math.Clamp(dragY+(int)Math.Round((p.Y-start.Y)/dragScale),-16384,16384).ToString();Schedule();}
        else if(mode.SelectedIndex==2)SetSplit(e.GetPosition(preview));
    }
    private void SetSplit(Point point)
    {if(preview.Source is not BitmapSource bitmap)return;double scale=Math.Min(preview.ActualWidth/bitmap.PixelWidth,preview.ActualHeight/bitmap.PixelHeight),width=bitmap.PixelWidth*scale;if(width>0)split.Value=Math.Clamp((point.X-(preview.ActualWidth-width)/2)/width*100,0,100);}
    private void UpdateDivider()
    {
        DrawExclusions();
        if(mode.SelectedIndex is not(0 or 2)||preview.Source is not BitmapSource bitmap){divider.Visibility=Visibility.Collapsed;return;}
        double scale=Math.Min(preview.ActualWidth/bitmap.PixelWidth,preview.ActualHeight/bitmap.PixelHeight),width=bitmap.PixelWidth*scale,height=bitmap.PixelHeight*scale;
        // Image may itself be centered inside the shared Grid by WPF's stretch
        // layout. The divider's margin is in that Grid's coordinates.
        Point origin=preview.TranslatePoint(new Point(),(UIElement)VisualTreeHelper.GetParent(preview));
        divider.Height=Math.Max(0,height);divider.Margin=new(Math.Max(0,origin.X+(preview.ActualWidth-width)/2+width*(mode.SelectedIndex==0?.5:split.Value/100)-1),Math.Max(0,origin.Y+(preview.ActualHeight-height)/2),0,0);divider.Visibility=Visibility.Visible;
    }
}
