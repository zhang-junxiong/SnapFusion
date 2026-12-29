using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using SnapFusion.App.Services;

namespace SnapFusion.App;

internal sealed partial class ScreenshotAiReviewWindow : Window
{
    private readonly ScreenshotAiWorkspace workspace;
    private readonly ScreenshotAiTask kind;
    private readonly long epoch;
    private ScreenshotAiPicture? current;
    private ScreenshotAiPicture? before;
    private readonly TextBox sourceText = new() { AcceptsReturn=true, MaxHeight=134, TextWrapping=TextWrapping.Wrap, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
    private readonly TextBox result = new() { IsReadOnly=true, AcceptsReturn=true, AcceptsTab=true, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Auto, MinHeight=82, Padding=new(8) };
    private readonly TextBlock feedback = UiLayout.Caption("");
    private readonly Button send = new() { Content="确认发送到 OpenAI" }, cancel = new() { Content="取消请求" }, copy = new();
    private readonly Grid visuals = new();
    private readonly Button switchPane = new() { Content="核对输入", Visibility=Visibility.Collapsed, Padding=new(8,3,8,3) };
    private readonly ScrollViewer sourcePanel = new() { VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
    private readonly Grid body = new() { Margin=new(0,10,0,0) };
    private bool hasAnswer, showingAnswer;
    private Button? pickBefore, dropBefore, evidence;
    private CancellationTokenSource? localOcr;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? pending;
    private bool closed, loading;
    internal Task Pending { get; private set; }=Task.CompletedTask;

    internal ScreenshotAiReviewWindow(ScreenshotAiWorkspace workspace,ScreenshotAiTask kind,ScreenshotAiPicture? current,
        ScreenshotAiPicture? before=null,string? text=null,string? comparisonNotice=null)
    {
        this.workspace=workspace; this.kind=kind; this.current=current; this.before=before; epoch=workspace.Epoch;
        Title="SnapFusion · "+TitleFor(kind); Width=820;Height=680;MinWidth=460;MinHeight=350;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel { Margin=new(20), LastChildFill=true }; Content=root;
        var header=new StackPanel(); DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var heading = new DockPanel();
        DockPanel.SetDock(switchPane, Dock.Right); heading.Children.Add(switchPane);
        var title = UiLayout.PageTitle(TitleFor(kind));
        heading.Children.Add(title); header.Children.Add(heading);
        header.Children.Add(UiLayout.Text(kind switch {
            ScreenshotAiTask.Compare=>"核对 A（之前）和 B（之后）。确认后仅发送下面的两张图片，不发送文件名或路径。",
            ScreenshotAiTask.Translate=>"确认后只发送下方文字，不发送截图。可先校正识别错误。",
            ScreenshotAiTask.Table=>"确认后只发送下方显示的截图，结果可直接粘贴到 Excel。",
            _=>"确认后发送下方选区图片和所列文字。可以修改或清空文字，未显示的桌面内容不会发送。"
        }));
        var foot=new StackPanel();DockPanel.SetDock(foot,Dock.Bottom);root.Children.Add(foot);
        foot.Children.Add(inputSummary);
        feedback.Margin=new(0,6,0,4);foot.Children.Add(feedback);
        var actions=new WrapPanel();foot.Children.Add(actions);
        foreach(var b in new[]{send,cancel,copy}) { b.Padding=new(12,5,12,5);b.Margin=new(0,2,8,0);actions.Children.Add(b); }
        copy.Content=kind==ScreenshotAiTask.Table?"复制到 Excel（TSV）":"复制结果";
        send.Click+=(_,_)=>Pending=SendAsync();
        cancel.Click+=(_,_)=>pending?.Cancel();
        copy.Click+=(_,_)=>CopyResult();
        AddResultActions(actions);
        root.Children.Add(body);
        body.RowDefinitions.Add(new(){Height=new GridLength(3,GridUnitType.Star)});body.RowDefinitions.Add(new(){Height=GridLength.Auto});
        body.RowDefinitions.Add(new(){Height=new GridLength(2,GridUnitType.Star)});
        var input=new StackPanel(); sourcePanel.Content=input; body.Children.Add(sourcePanel);
        if(kind == ScreenshotAiTask.Translate) ConfigureTranslation(input, actions);
        if(kind!=ScreenshotAiTask.Translate)
        {
            if(kind==ScreenshotAiTask.Compare)
            {
                if (comparisonNotice is not null) input.Children.Add(UiLayout.Text(comparisonNotice));
                var row=new WrapPanel();input.Children.Add(row);
                pickBefore=new Button{Content="选择前图 A…",Margin=new(0,0,8,5)};row.Children.Add(pickBefore);
                dropBefore=new Button{Content="移除本次前图",Margin=new(0,0,8,5)};row.Children.Add(dropBefore);
                pickBefore.Click+=async(_,_)=>await LoadBeforeAsync();
                dropBefore.Click+=(_,_)=>{ before=null; ResetResult();DrawPictures();UpdateButtons(); };
            }
            input.Children.Add(resize);
            resize.Click+=(_,_)=>Pending=ReduceAsync();
            input.Children.Add(visuals);DrawPictures();
        }
        if(kind is ScreenshotAiTask.Translate or ScreenshotAiTask.DefectDraft)
        {
            string label=kind==ScreenshotAiTask.Translate?"待翻译的文字":"随图发送的识别文字（可编辑，可留空）";
            input.Children.Add(new Label{Content=label,Target=sourceText});AutomationProperties.SetName(sourceText,label);
            sourceText.Text=text??"";sourceText.MinHeight=48;input.Children.Add(sourceText);
            if(kind==ScreenshotAiTask.DefectDraft && current is not null)
            {
                evidence=new Button{Content="从选区提取原文（本机 OCR）", HorizontalAlignment=HorizontalAlignment.Left, Margin=new(0,3,0,3)};
                input.Children.Add(evidence);
                evidence.Click+=(_,_)=>{if(localOcr is not null)localOcr.Cancel();else Pending=ReadEvidenceAsync();};
                input.Children.Add(evidencePicker);
            }
            sourceText.TextChanged+=(_,_)=>{ ResetResult();UpdateButtons(); };
            AddTextReview(input);
        }
        var outLabel=new Label{Content=kind==ScreenshotAiTask.Table?"结果（按列粘贴到 Excel）":"结果（可选中复制）",Target=result};
        Grid.SetRow(outLabel,1);body.Children.Add(outLabel);Grid.SetRow(result,2);body.Children.Add(result);
        AutomationProperties.SetName(result,"AI 处理结果");AutomationProperties.SetName(feedback,"AI 处理状态");
        if(kind==ScreenshotAiTask.Table){result.FontFamily=new FontFamily("Consolas");result.TextWrapping=TextWrapping.NoWrap;}else result.TextWrapping=TextWrapping.Wrap;
        ConfigureResult(body, outLabel);
        switchPane.Click += (_, _) => { showingAnswer = !showingAnswer; ArrangeReview(); };
        SizeChanged += (_,e) =>
        {
            bool compact = e.NewSize.Height < 550;
            root.Margin = compact ? new Thickness(12,8,12,6) : new Thickness(20);
            title.FontSize = compact ? 18 : 22;
            body.Margin = new Thickness(0, compact ? 4 : 10, 0, compact ? 4 : 10);
            ArrangeReview();
        };
        sourcePanel.SizeChanged += (_, _) => SizePreviews();
        ArrangeReview();
        feedback.Text="尚未发送。";UpdateButtons();
        PreviewKeyDown+=(_,e)=>{if(e.Key!=Key.Escape)return; e.Handled=true;if(pending is not null) pending.Cancel();else Close();};
        workspace.Revoked+=OnRevoked;
        Closed+=(_,_)=>{closed=true;lifetime.Cancel();pending?.Cancel();workspace.Revoked-=OnRevoked;lifetime.Dispose();};
        _=new WindowWorkArea(this,_=>{});
    }

    internal static string TitleFor(ScreenshotAiTask task)=>task switch {
        ScreenshotAiTask.DefectDraft=>"生成缺陷草稿",ScreenshotAiTask.Compare=>"对比前后截图",
        ScreenshotAiTask.Translate=>"翻译选中文字",ScreenshotAiTask.Table=>"提取表格到 Excel", _=>throw new ArgumentOutOfRangeException(nameof(task)) };

    private void OnRevoked(){ if(!closed){pending?.Cancel();Close();} }
    private void ResetResult()
    {
        hasAnswer = showingAnswer = false;
        result.Clear(); ClearTable(); ArrangeReview();
        feedback.Text="内容已更改，尚未发送。";send.Content=SendCaption;
    }
    private void UpdateButtons()
    {
        bool available=!closed&&!loading&&pending is null&&localOcr is null;
        if(evidence is not null){evidence.IsEnabled=!closed&&!loading&&pending is null;evidence.Content=localOcr is null?"从选区提取原文（本机 OCR）":"取消本地提字";}
        send.IsEnabled=UpdateScope(available) && available && (kind==ScreenshotAiTask.Translate? !string.IsNullOrWhiteSpace(sourceText.Text):
            current is not null &&(kind!=ScreenshotAiTask.Compare||before is not null));
        if (kind == ScreenshotAiTask.Translate) UpdateTranslation(available);
        cancel.IsEnabled=pending is not null;copy.IsEnabled=available && result.Text.Length>0;sourceText.IsReadOnly=!available;
        if(pickBefore is not null)pickBefore.IsEnabled=available;if(dropBefore is not null)dropBefore.IsEnabled=available&&before is not null;
    }
    private void DrawPictures()
    {
        imageViewers.Clear();
        visuals.Children.Clear();visuals.ColumnDefinitions.Clear();
        void PlacePicture(ScreenshotAiPicture? picture,string role)
        {
            int col=visuals.ColumnDefinitions.Count;visuals.ColumnDefinitions.Add(new());
            var cell=new StackPanel{Margin=new(0,0,8,0)};Grid.SetColumn(cell,col);visuals.Children.Add(cell);
            cell.Children.Add(UiLayout.Text(role+(picture is null?" · 尚未选择":$" · {picture.Preview.PixelWidth} × {picture.Preview.PixelHeight} · {picture.Png.Length / 1048576d:F2} MiB"),14));
            if(picture is null){cell.Children.Add(UiLayout.Caption("请从文件选择前图，或在第一次截图时选择「记为对比前图」。")); return;}
            var image=new Image{Source=picture.Preview,Stretch=Stretch.Fill,Width=picture.Preview.PixelWidth,Height=picture.Preview.PixelHeight};
            var canvas=new Canvas{Width=image.Width,Height=image.Height};
            canvas.Children.Add(image);
            if(kind==ScreenshotAiTask.DefectDraft) AttachEvidenceMarker(canvas);
            var view=new Viewbox{Child=canvas,Stretch=Stretch.Uniform};
            AutomationProperties.SetName(image,role);var scroll=new ScrollViewer{Content=view,Height=162,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled};
            cell.Children.Add(scroll);
            var full=new CheckBox{Content="按原始大小查看",Margin=new(0,3,0,0)};cell.Children.Add(full);
            imageViewers.Add((scroll, full));
            full.Click += (_, _) => SizePreviews();
            full.Checked+=(_,_)=>{view.Stretch=Stretch.None;scroll.HorizontalScrollBarVisibility=scroll.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;};
            full.Unchecked+=(_,_)=>{view.Stretch=Stretch.Uniform;scroll.HorizontalScrollBarVisibility=scroll.VerticalScrollBarVisibility=ScrollBarVisibility.Disabled;};
        }
        if(kind==ScreenshotAiTask.Compare)PlacePicture(before,"A · 之前");
        PlacePicture(current,kind==ScreenshotAiTask.Compare?"B · 之后":"当前选区");
        SizePreviews();
    }
    private async Task ReadEvidenceAsync()
    {
        if(current is null || closed || pending is not null || localOcr is not null)return;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        localOcr=cts;feedback.Text="正在本机提取当前选区的文字，尚未发送。";UpdateButtons();
        try
        {
            var lines=await LocalRecognitionService.RecognizeTextAsync(current.Preview,cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if(!closed && lines.Count!=0){ShowEvidence(lines);
                feedback.Text="已在本机提取文字，勾选需要引用的行后再加入。图片中的内容仍会随图发送。";}
            else if(!closed)feedback.Text="本地未识别到文字，可手填或仅发图片。";
        }
        catch(OperationCanceledException){if(!closed)feedback.Text="已取消本地提字，尚未发送。";}
        catch(Exception error) when(error is not OutOfMemoryException){if(!closed)feedback.Text="本地提字未完成，可手填文字或仅发图片。";}
        finally{localOcr=null;if(!closed)UpdateButtons();}
    }

    private async Task LoadBeforeAsync()
    {
        var dialog=new OpenFileDialog{Filter="图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff",Multiselect=false};
        if(dialog.ShowDialog(this)!=true || closed)return;
        loading=true;UpdateButtons();
        try
        {
            var token=lifetime.Token;var bitmap=await ImageTransfer.LoadFileAsync(dialog.FileName,ImageTransfer.MaximumImagePixels,token);
            var image=await ScreenshotAiPicture.PrepareForReviewAsync(this,bitmap,token);token.ThrowIfCancellationRequested();
            before=image;ResetResult();DrawPictures();
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) when(ex is not OutOfMemoryException) { if(!closed)feedback.Text="无法打开前图。请选择支持的图片（不超过 1200 万像素、PNG 不超过 8 MiB）。"; }
        finally{loading=false;if(!closed)UpdateButtons();}
    }
    private async Task SendAsync()
    {
        if(closed || !send.IsEnabled || pending is not null)return;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);pending=cts;
        var input=new ScreenshotAiInput(kind,kind==ScreenshotAiTask.Translate?null:current?.Png,
            kind==ScreenshotAiTask.Compare?before?.Png:null,
            kind is ScreenshotAiTask.DefectDraft or ScreenshotAiTask.Translate ? (string.IsNullOrWhiteSpace(sourceText.Text)?null:sourceText.Text) : null);
        bool succeeded = false;
        bool translate = kind == ScreenshotAiTask.Translate;
        feedback.Text=translate && SelectedService != TranslationService.OpenAi ? "正在请求本机模型…" : "正在请求 OpenAI…";UpdateButtons();
        try{
            var answer=translate
                ? await workspace.TranslateAsync(CurrentChoice, input.Text!, epoch, cts.Token)
                : await workspace.SendAsync(input,epoch,cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if(!closed){ShowAnswer(answer);succeeded=true;feedback.Text="已完成。请核对图片与原文后使用。";}
        }
        catch(OperationCanceledException){if(!closed)feedback.Text="请求已取消。已经发出的内容无法撤回。";}
        catch(InvalidOperationException ex){if(!closed)feedback.Text=ex.Message;}
        catch(Exception ex) when(ex is not OutOfMemoryException){if(!closed)feedback.Text="请求未完成。请检查网络或 API 设置，再点重新发送。";}
        finally
        {
            pending=null;
            if(!closed)
            {
                if (!succeeded && result.Text.Length > 0) feedback.Text += " 已保留上一次结果。";
                send.Content="重新发送"; UpdateButtons();
            }
        }
    }
}
