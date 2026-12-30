using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace SnapFusion.App.Services;

internal enum CaptureStage { SelectionRendered, EditorHandoff, ClipboardWrite }

/// <summary>Dispatcher-owned, bounded timings. No event payload, image, title, path, key or timer.</summary>
internal sealed class CaptureMetrics
{
    internal sealed record Series(int Count, double? LatestMs, double? P50Ms, double? P95Ms, double? MaxMs);
    private const int Limit = 60;
    private readonly Dictionary<CaptureStage,Queue<double>> samples = [];
    public void Record(CaptureStage key, long start, long end)
    {
        if (start <= 0 || end <= start) return;
        if (!samples.TryGetValue(key,out var window)) samples.Add(key,window=new Queue<double>(Limit));
        if (window.Count == Limit) window.Dequeue();
        window.Enqueue(Stopwatch.GetElapsedTime(start,end).TotalMilliseconds);
    }

    internal Series Read(CaptureStage key)
    {
        if (!samples.TryGetValue(key,out var q) || q.Count == 0) return new(0,null,null,null,null);
        var sorted = q.Order().ToArray();
        return new(q.Count,q.Last(),sorted[(int)Math.Ceiling(.5*q.Count)-1],
            q.Count >= 20 ? sorted[(int)Math.Ceiling(.95*q.Count)-1] : null, sorted[^1]);
    }

    internal void Clear() => samples.Clear();

    internal object Snapshot()
    {
        using var p = Process.GetCurrentProcess();
        return new { version=typeof(CaptureMetrics).Assembly.GetName().Version?.ToString(),
            samples=samples.ToDictionary(pair => pair.Key.ToString(), pair => pair.Value.ToArray()),
            mainProcess = new { p.WorkingSet64, p.PrivateMemorySize64, p.PeakWorkingSet64, p.HandleCount },
            timing="ms, in-process UI milestones, excludes delayed selections; not release validation" };
    }

    internal void Open(Window owner)
    {
        var dialog=new Window { Title=UiText.T("SnapFusion · 本次运行性能"), Owner=owner, Width=614, Height=386,
            MinWidth=425, MinHeight=280, WindowStartupLocation=WindowStartupLocation.CenterOwner, ShowInTaskbar=false };
        var layout = new DockPanel { Margin=new(18) };
        dialog.Content=layout;
        var content=new StackPanel();
        var commands=new WrapPanel();
        DockPanel.SetDock(commands,Dock.Bottom);
        layout.Children.Add(commands);
        layout.Children.Add(new ScrollViewer { Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
        var rows=new Grid { Margin=new(0,12,0,12) };
        for(int i=0;i<5;i++) rows.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(i==0?2:1,GridUnitType.Star) });
        var memory=UiLayout.Caption("");
        var note=UiLayout.Caption(UiText.T("每项保留最近 60 次，单位为毫秒。样本达到 20 次后显示 P95。"));
        content.Children.Add(UiLayout.PageTitle(UiText.T("性能概览")));
        content.Children.Add(note);content.Children.Add(rows);content.Children.Add(memory);
        content.Children.Add(UiLayout.Caption(UiText.T("选区计时到首帧绘制，交接计时到旧浮层关闭。两者不含真实按钮点击验证。仅统计本机当前会话，不记录图片、窗口名或文字。")));
        void Refresh()
        {
            rows.Children.Clear(); rows.RowDefinitions.Clear();
            string Ms(double? value)=>value?.ToString("F1",CultureInfo.CurrentCulture)??"—";
            void Row(params string[] labels)
            {
                int r = rows.RowDefinitions.Count;
                rows.RowDefinitions.Add(new RowDefinition{ Height=GridLength.Auto });
                for(int i=0;i<labels.Length;i++)
                {
                    var field=UiLayout.Text(labels[i],13);
                    field.Margin=new(2,4,2,4);
                    if (i>0) field.HorizontalAlignment=HorizontalAlignment.Right;
                    if(r==0) field.FontWeight=FontWeights.SemiBold;
                    Grid.SetColumn(field,i); Grid.SetRow(field,r); rows.Children.Add(field);
                }
            }
            Row(UiText.T("阶段"),UiText.T("样本"),UiText.T("最近"),"P50","P95");
            string[] labels=[UiText.T("选区绘制"),UiText.T("松手交接"),UiText.T("图片复制")];
            foreach(var stage in Enum.GetValues<CaptureStage>())
            {
                var s=Read(stage);
                Row(labels[(int)stage],s.Count.ToString(),Ms(s.LatestMs),Ms(s.P50Ms),Ms(s.P95Ms));
            }
            using var app=Process.GetCurrentProcess();
            memory.Text=$"主进程工作集 {app.WorkingSet64/1048576d:F1} MiB  ·  私有内存 {app.PrivateMemorySize64/1048576d:F1} MiB  ·  句柄 {app.HandleCount}";
        }
        void Add(string text,Action action)
        {
            var button = new Button{Content=text, Margin=new(0,8,6,0)};
            button.Click+=(_,_)=>action(); commands.Children.Add(button);
        }
        Add(UiText.T("刷新"), Refresh); Add(UiText.T("清空统计"),()=>{Clear();Refresh();});
        Add(UiText.T("导出数字…"),()=>
        {
            var save = new SaveFileDialog{ Filter="JSON|*.json", FileName=$"SnapFusion-perf-{DateTime.Now:yyyyMMdd-HHmmss}.json" };
            if (save.ShowDialog(dialog)!=true) return;
            try
            {
                using var output=new FileStream(save.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(output,Snapshot(),new JsonSerializerOptions { WriteIndented=true });
                note.Text="已导出性能数据。";
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) {note.Text="导出失败，请选择新的可写文件。";}
        });
        Add(UiText.T("关闭"),dialog.Close); Refresh(); dialog.ShowDialog();
    }
}
