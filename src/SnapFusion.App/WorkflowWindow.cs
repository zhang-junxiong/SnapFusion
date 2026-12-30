using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SnapFusion.App.Services;
using SnapFusion.Compare;

namespace SnapFusion.App;

/// <summary>Works only on the approved composite. All long-running work begins after an explicit selection.</summary>
internal sealed class WorkflowWindow : Window
{
    private enum Flow { Share, Code, Evidence, Compare, Privacy }
    private readonly ComboBox choice=new() { ItemsSource=new[]{UiText.T("日常分享"),UiText.T("复制错误码"),UiText.T("测试取证"),UiText.T("缺陷分析"),UiText.T("隐私分享")},MinWidth=172 };
    private readonly TextBox caseId=new(){ MaxLength=72,MinWidth=115 };
    private readonly ComboBox codes=new(){ IsEditable=true,MinWidth=170 };
    private readonly TextBlock hint=UiLayout.Caption("");
    private readonly TextBlock feedback=UiLayout.Text("",13);
    private readonly TextBlock attachments=UiLayout.Caption("");
    private readonly TextBox result=new(){ IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MinHeight=70,MaxHeight=150,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new(0,6,0,8) };
    private readonly StackPanel form=new();
    private readonly StackPanel areas=new();
    private readonly WrapPanel actions=new();
    private readonly WrapPanel views=new();
    private readonly Canvas marks=new(){Background=Brushes.Transparent};
    private readonly Grid imageHost=new();
    private readonly Image preview=new(){Stretch=Stretch.Fill};
    private readonly Button run=new(){ Margin=new(2,6,8,2) };
    private readonly Button commit=new(){ Margin=new(2,6,8,2) };
    private readonly Button exit=new(){ Content=UiText.T("返回"),Margin=new(2,6,0,2) };
    private readonly List<(CheckBox Selection,ComparisonRegion Box)> entries=[];
    private readonly CancellationToken session;
    private CancellationTokenSource? operation;
    private BitmapSource current;
    private BitmapSource? before,masked;
    private EvidenceBundle? bundle;
    private EvidenceOcr? analysis;
    private Point? anchor;
    private Button? previewMasks,useRedacted;
    private bool closed,usedMask;
    private Flow Mode => (Flow)choice.SelectedIndex;
    internal bool CopyOriginal { get; private set; }
    internal string? Completed { get; private set; }

    internal WorkflowWindow(BitmapSource image, CancellationToken token)
    {
        session=token;
        current=image.IsFrozen?image:image.CloneCurrentValue();
        if(!current.IsFrozen)current.Freeze();
        Title=UiText.T("SnapFusion · 截图工作流");
        Width=920;Height=648;MinWidth=620;MinHeight=400;ShowInTaskbar=false;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new(16)};
        Content=root;
        var bar=new WrapPanel { Margin=new(0,0,0,12) };
        bar.Children.Add(UiLayout.PageTitle(UiText.T("截图工作流")));
        bar.Children.Add(choice);
        var dimensions=UiLayout.Caption($"{current.PixelWidth} × {current.PixelHeight}  ·  {UiText.T("仅本机处理")}");
        dimensions.Margin=new Thickness(12,0,0,0);
        dimensions.VerticalAlignment=VerticalAlignment.Center;
        bar.Children.Add(dimensions);
        hint.Margin=new Thickness(0,4,4,12);
        attachments.Margin=new Thickness(0,8,4,4);
        feedback.VerticalAlignment=VerticalAlignment.Center;
        result.Visibility=Visibility.Collapsed;
        result.TextChanged+=(_,_)=>result.Visibility=result.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        DockPanel.SetDock(bar,Dock.Top); root.Children.Add(bar);
        var footer=new DockPanel { Margin=new(0,10,0,0) };
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        DockPanel.SetDock(actions,Dock.Right);footer.Children.Add(actions);footer.Children.Add(feedback);
        actions.Children.Add(run);actions.Children.Add(commit);actions.Children.Add(exit);
        run.SetResourceReference(StyleProperty,"PrimaryButton");
        var columns=new Grid();
        columns.ColumnDefinitions.Add(new(){Width=new GridLength(3,GridUnitType.Star)});
        columns.ColumnDefinitions.Add(new(){Width=new GridLength(2,GridUnitType.Star),MinWidth=250});
        root.Children.Add(columns);
        var left=new DockPanel();
        DockPanel.SetDock(views,Dock.Top);left.Children.Add(views);
        imageHost.Children.Add(preview);imageHost.Children.Add(marks);
        left.Children.Add(new Viewbox{Stretch=Stretch.Uniform,Child=imageHost,ClipToBounds=true});
        var card=UiLayout.Card(left,new Thickness(10));card.Margin=new(0,0,12,0);columns.Children.Add(card);
        var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=form,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        Grid.SetColumn(scroll,1);columns.Children.Add(scroll);
        choice.SelectionChanged+=(_,_)=>Configure();
        choice.SelectedIndex=0;
        caseId.TextChanged+=(_,_)=>InvalidateResult();
        run.Click+=(_,_)=>Execute(PrepareAsync);
        commit.Click+=(_,_)=>Execute(PublishAsync);
        exit.Click+=(_,_)=>{if(operation is null)Close();else operation.Cancel();};
        marks.MouseLeftButtonDown+=(_,e)=>
        {
            if(!CanDraw())return;
            anchor=e.GetPosition(marks);
            if(!marks.CaptureMouse())anchor=null;
        };
        marks.MouseMove+=(_,e)=>{if(anchor is not null)Draw(DragBox(e.GetPosition(marks)));};
        marks.MouseLeftButtonUp+=(_,e)=>
        {
            if(anchor is null)return;
            var r=DragBox(e.GetPosition(marks));anchor=null;marks.ReleaseMouseCapture();
            if(r is { } box && CanDraw())
            {
                AddArea(Mode==Flow.Compare?UiText.T("忽略"):"补充遮盖",box);
                InvalidateResult();
            }
            Draw();
        };
        marks.LostMouseCapture+=(_,_)=>{anchor=null;Draw();};
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){if(operation is null) Close(); else operation.Cancel();e.Handled=true;}};
        Closing+=(_,e)=>{ if(operation is not null) {operation.Cancel();e.Cancel=true;} };
        Closed+=(_,_)=>{closed=true;operation?.Cancel();};
    }

    internal static WorkflowWindow Open(Window owner,BitmapSource image,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var dialog=new WorkflowWindow(image,token){ Owner=owner };
        using var close=token.Register(()=>dialog.Dispatcher.InvokeAsync(()=>{if(!dialog.closed)dialog.Close();}));
        dialog.ShowDialog();
        return dialog;
    }

    private void Configure()
    {
        previewMasks=useRedacted=null;
        form.Children.Clear();entries.Clear();areas.Children.Clear();views.Children.Clear();
        bundle=null;before=null;analysis=null;masked=null;feedback.Text="";result.Clear();codes.ItemsSource=null;codes.Text="";
        hint.Text=Mode switch
        {
            Flow.Share=>UiText.T("复制当前合成图，保留裁剪和已完成的标注。"),
            Flow.Code=>UiText.T("本地提取编号及错误码。请对照左侧截图校对后再复制，数字前的零会保留。"),
            Flow.Evidence=>UiText.T("按 Case 编号生成本地 ZIP，包含当前图片、OCR 原文和坐标、缺陷草稿和校验清单。"),
            Flow.Compare=>UiText.T("选择改动前的图片。可在左图拖出时间、光标等要忽略的区域。忽略只影响计数，附件中这些位置仍然可见。"),
            _=>UiText.T("本地识别可能的邮箱、序列号、路径等。请检查整张图，拖动补充遮盖范围，取消勾选可撤销。识别可能遗漏。")
        };
        form.Children.Add(hint);
        if(Mode is Flow.Evidence or Flow.Compare)
        {
            form.Children.Add(UiLayout.Text(UiText.T("Case 编号"),13));form.Children.Add(caseId);
            if(Mode==Flow.Compare)AddButton(form,UiText.T("选择对比前的图片…"),()=>Execute(ChooseBeforeAsync));
            form.Children.Add(attachments);
        }
        if(Mode==Flow.Code)form.Children.Add(codes);
        if(Mode is Flow.Privacy or Flow.Compare)form.Children.Add(areas);
        if(Mode is Flow.Code or Flow.Evidence or Flow.Compare)form.Children.Add(result);
        run.Content=Mode switch { Flow.Share=>UiText.T("复制截图"),Flow.Privacy=>UiText.T("识别敏感行"),Flow.Code=>UiText.T("识别编号"),_=>UiText.T("生成预览") };
        commit.Content=Mode switch{Flow.Privacy=>UiText.T("确认复制打码图"),Flow.Code=>UiText.T("复制所选文字"),_=>UiText.T("保存证据包…")};
        commit.Visibility=Mode==Flow.Share?Visibility.Collapsed:Visibility.Visible;
        commit.IsEnabled=false;
        if(Mode==Flow.Privacy)
        {
            previewMasks=AddButton(form,UiText.T("预览不透明遮盖"),()=>Execute(PreviewMaskAsync));
            useRedacted=AddButton(form,UiText.T("将打码图用于取证"),()=>
            {
                if(masked is null || !ReferenceEquals(preview.Source,masked)) {feedback.Text=UiText.T("请先预览确认遮盖效果。");return;}
                current=masked;
                usedMask=true;
                choice.SelectedIndex=(int)Flow.Evidence;
                feedback.Text=UiText.T("工作流已改用打码图，将重新识别。编辑器原图不变。");
            });
        }
        attachments.Text="";
        ShowImage(current);
    }

    private static Button AddButton(Panel to,string text,Action action)
    {
        var button=new Button{Content=text,Margin=new(0,5,6,5)};
        button.Click+=(_,_)=>action();to.Children.Add(button);return button;
    }

    private async void Execute(Func<CancellationToken,Task> action)
    {
        if(operation is not null || closed)return;
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(session);
        operation=cancel;
        exit.Content=UiText.T("取消处理");
        choice.IsEnabled=form.IsEnabled=run.IsEnabled=views.IsEnabled=false;
        bool wasReady=commit.IsEnabled;
        commit.IsEnabled=false;
        feedback.Text=UiText.T("正在本机处理…");
        try
        {
            cancel.Token.ThrowIfCancellationRequested();
            await action(cancel.Token);
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){ feedback.Text=UiText.T("已停止处理。"); }
        catch(Exception e) when(e is not OutOfMemoryException)
        {
            feedback.Text=e is ArgumentException or InvalidDataException ? e.Message : UiErrors.Describe(e);
            if(wasReady && action==PublishAsync)commit.IsEnabled=true;
        }
        finally
        {
            operation=null;
            choice.IsEnabled=form.IsEnabled=run.IsEnabled=views.IsEnabled=true;
            exit.Content=UiText.T("返回");
            marks.Cursor=CanDraw()?Cursors.Cross:Cursors.Arrow;
            if(!closed && (Completed is not null||CopyOriginal||session.IsCancellationRequested)) Close();
        }
    }

    private async Task ChooseBeforeAsync(CancellationToken token)
    {
        var select=new OpenFileDialog{Title="选择改动前的图片",Filter="图片|*.png;*.jpg;*.jpeg;*.bmp"};
        if(select.ShowDialog(this)!=true){feedback.Text="未更换图片。";return;}
        before=await ImageTransfer.LoadFileAsync(select.FileName,ImageRegistration.MaximumInputPixels,token);
        entries.Clear();areas.Children.Clear();
        InvalidateResult();
        feedback.Text="可在前图拖选忽略范围。";
    }

    private async Task PrepareAsync(CancellationToken token)
    {
        if(Mode==Flow.Share) {
            if(usedMask) {await ImageTransfer.CopyAsync(current,token); Completed=UiText.T("已复制打码图。");}
            else CopyOriginal=true;
            return;
        }
        if(Mode is Flow.Evidence or Flow.Compare) EvidenceBundle.ValidateCase(caseId.Text.Trim());
        if(Mode==Flow.Compare && before is null) {feedback.Text=UiText.T("请先选择改动前的图片。");return;}
        result.Clear();
        var ocr=analysis ??= await EvidenceAnalysis.ReadAsync(current,token);
        token.ThrowIfCancellationRequested();
        string summary=ocr.Status switch {
            "EMPTY"=>UiText.T("未识别到文字，请核对图片。"),
            "REVIEW"=>UiText.T("存在疑似误读或定位缺失，请对照原图。"),
            _=>string.Format(UiText.T("共识别 {0} 行。"),ocr.Lines.Length)
        };
        if(Mode==Flow.Privacy)
        {
            foreach(var line in ocr.Lines)
            {
                if(line.Sensitive.Length==0 || line.Bounds is not { } rect || entries.Any(x=>x.Box==rect))continue;
                AddArea(string.Join("、",line.Sensitive.Select(Label)),rect);
            }
            ShowImage(current);
            int missing=ocr.Lines.Count(l=>l.Sensitive.Length>0 && l.Bounds is null);
            feedback.Text=$"{summary} 可能敏感 {ocr.SensitiveLines} 行，{missing} 行无法定位。";
            if(entries.Count>0)hint.Text=UiText.T("勾选项会整行遮盖。未识别到的字段、二维码和头像请手动框选。");
            return;
        }
        if(Mode==Flow.Code)
        {
            codes.ItemsSource=ocr.Codes;
            if(ocr.Codes.Length>0)codes.SelectedIndex=0;
            result.Text=string.Join(Environment.NewLine,ocr.Lines.Select(l=>l.Text));
            feedback.Text=summary+(ocr.Codes.Length==0?" "+UiText.T("未匹配到编号，可手动选取或输入。"):"");
            commit.IsEnabled=true;return;
        }
        EvidenceComparison? diff=null;
        if(before is not null) diff=await EvidenceAnalysis.CompareAsync(before,current,Selected(),0,token);
        token.ThrowIfCancellationRequested();
        bundle=new(caseId.Text.Trim(),current,ocr,before,diff);
        result.Text=bundle.Draft()+"\n\nOCR 原文\n"+string.Join(Environment.NewLine,ocr.Lines.Select(l=>l.Text));
        attachments.Text=(diff is null?UiText.T("将写入 4 个文件。"):UiText.T("将写入 7 个文件，包含前后图与差异图。"))+
            UiText.T(" 图片和识别原文可能含隐私信息，请先检查。");
        if(diff is not null)
        {
            views.Children.Clear();
            AddButton(views,UiText.T("前图"),()=>ShowImage(before!));
            AddButton(views,UiText.T("后图"),()=>ShowImage(current));
            AddButton(views,UiText.T("差异"),()=>ShowImage(diff.Difference));
            ShowImage(diff.Difference);
        }
        feedback.Text=summary+(ocr.SensitiveLines>0?$" 检出 {ocr.SensitiveLines} 行疑似敏感信息，建议先打码。":"");
        if(diff?.Metrics.ComparedPixels==0)feedback.Text="无有效比较像素，无法判断。可返回前图调整忽略范围。";
        commit.IsEnabled=true;
    }

    private static string Label(string kind)=>kind switch
    {
        "email"=>UiText.T("邮箱"),"path"=>UiText.T("路径"),"serial"=>UiText.T("序列号"),"secret"=>UiText.T("凭据"),"phone"=>UiText.T("电话"),_=>UiText.T("身份或账户编号")
    };

    private async Task PreviewMaskAsync(CancellationToken token)
    {
        var selected=Selected();
        if(selected.Length==0){feedback.Text=UiText.T("请先勾选或手动画出遮盖区域。");return;}
        masked=await Task.Run(()=>EvidenceAnalysis.Mask(current,selected,token),token);
        token.ThrowIfCancellationRequested();
        ShowImage(masked);
        feedback.Text=UiText.T("请检查遮盖效果。点击原图可继续补充。");
        views.Children.Clear();
        AddButton(views,UiText.T("原图和选框"),()=>{ShowImage(current);commit.IsEnabled=false;});
        AddButton(views,UiText.T("打码效果"),()=>{if(masked is not null){ShowImage(masked);commit.IsEnabled=true;}});
        commit.IsEnabled=true;
    }

    private async Task PublishAsync(CancellationToken token)
    {
        commit.IsEnabled=true;
        if(Mode==Flow.Code)
        {
            var content=codes.Text.Trim();
            if(content.Length==0){feedback.Text=UiText.T("请先选择或输入要复制的文字。");return;}
            await CopyTextAsync(content,token);Completed=UiText.T("已复制校对后的文字。");return;
        }
        if(Mode==Flow.Privacy && masked is not null && ReferenceEquals(preview.Source,masked))
        {
            await ImageTransfer.CopyAsync(masked,token);
            Completed=UiText.T("已复制打码图。");return;
        }
        if(bundle is null)return;
        var picker=new OpenFolderDialog { Title="选择本地证据包目录" };
        if(picker.ShowDialog(this)!=true){feedback.Text="尚未保存，预览已保留。";return;}
        var path=Path.Combine(picker.FolderName,$"Case-{bundle.CaseId}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.zip");
        string items=before is null?"当前图、OCR 原文与坐标、缺陷草稿和清单":"前后图、差异图、对比数据、OCR 原文与坐标、缺陷草稿和清单";
        if(MessageBox.Show(this,$"将保存{items}。\n\n{path}\n\n忽略区域不打码。确认已检查隐私并保存到此处？",
            "保存本地证据",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)
        {feedback.Text="尚未保存。";return;}
        await bundle.SaveAsync(path,token);
        Completed=$"已保存 {path}";
        try { await CopyTextAsync(path,token); Completed=$"已保存并复制路径 {path}"; }
        catch(Exception e) when(e is ExternalException or OperationCanceledException) { Completed+="。路径未复制。"; }
    }

    private static async Task CopyTextAsync(string value,CancellationToken token)
    {
        for(int i=0;;i++)
        {
            token.ThrowIfCancellationRequested();
            try {Clipboard.SetText(value);return;}
            catch(ExternalException) when(i<4) { await Task.Delay(40*(i+1),token); }
        }
    }

    private void InvalidateResult()
    {
        bundle=null;masked=null;commit.IsEnabled=false;
        views.Children.Clear();result.Clear();attachments.Text="";
        ShowImage(before??current);
        feedback.Text=UiText.T("内容有变化，请重新预览。");
    }

    private void ShowImage(BitmapSource source)
    {
        preview.Source=source;
        if(previewMasks is not null)previewMasks.IsEnabled=entries.Any(row=>row.Selection.IsChecked==true);
        if(useRedacted is not null)useRedacted.IsEnabled=masked is not null && ReferenceEquals(source,masked);
        imageHost.Width=source.PixelWidth;imageHost.Height=source.PixelHeight;
        marks.Cursor=CanDraw()?Cursors.Cross:Cursors.Arrow;
        Draw();
    }

    private bool CanDraw() => operation is null && ((Mode==Flow.Privacy && ReferenceEquals(preview.Source,current)) ||
        (Mode==Flow.Compare && before is not null && ReferenceEquals(preview.Source,before)));

    private ComparisonRegion? DragBox(Point end)
    {
        if(anchor is not { } p)return null;
        var area=Rect.Intersect(new Rect(p,end),new Rect(0,0,imageHost.Width,imageHost.Height));
        if(area.IsEmpty || area.Width<2 || area.Height<2)return null;
        int x=(int)area.X,y=(int)area.Y;
        return new(x,y,(int)Math.Ceiling(area.Right)-x,(int)Math.Ceiling(area.Bottom)-y);
    }

    private void AddArea(string name,ComparisonRegion box)
    {
        var check=new CheckBox{ Content=$"{name} · {box.X}, {box.Y} · {box.Width} × {box.Height}",
            Margin=new(0,4,0,2),IsChecked=true };
        check.Click+=(_,_)=>InvalidateResult();
        entries.Add((check,box));areas.Children.Add(check);
    }

    private ComparisonRegion[] Selected()=>entries.Where(x=>x.Selection.IsChecked==true).Select(x=>x.Box).ToArray();

    private void Draw(ComparisonRegion? drag=null)
    {
        marks.Children.Clear();
        if(Mode==Flow.Privacy && !ReferenceEquals(preview.Source,current) ||
            Mode==Flow.Compare && !ReferenceEquals(preview.Source,before))return;
        void Paint(ComparisonRegion r)
        {
            var mark=new System.Windows.Shapes.Rectangle{Width=r.Width,Height=r.Height,Stroke=Brushes.OrangeRed,
                StrokeThickness=Math.Max(1,imageHost.Width/410),Fill=new SolidColorBrush(Color.FromArgb(52,240,82,48)),
                IsHitTestVisible=false};
            Canvas.SetLeft(mark,r.X);Canvas.SetTop(mark,r.Y);marks.Children.Add(mark);
        }
        foreach(var r in Selected())Paint(r);
        if(drag is { } box)Paint(box);
    }
}
