using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SnapFusion.App.Services;

namespace SnapFusion.App;

public sealed partial class QuickEditWindow
{
    private ScreenshotAiWorkspace? translationWorkspace;
    private string[]? translatedLines;
    private Button? peekOriginal, dismissTranslation;
    private bool peeking;

    private void AddTranslationPreviewControls(Func<string, Action, Button> add)
    {
        peekOriginal = add("按住看原文", () => { });
        dismissTranslation = add("关闭译文", DismissTranslation);
        peekOriginal.Visibility = dismissTranslation.Visibility = Visibility.Collapsed;
        peekOriginal.PreviewMouseLeftButtonDown += (_, _) => Peek(true);
        peekOriginal.PreviewMouseLeftButtonUp += (_, _) => Peek(false);
        peekOriginal.LostMouseCapture += (_, _) => Peek(false);
        peekOriginal.PreviewKeyDown += (_, args) => { if (args.Key == Key.Space) Peek(true); };
        peekOriginal.PreviewKeyUp += (_, args) => { if (args.Key == Key.Space) Peek(false); };
        peekOriginal.LostKeyboardFocus += (_, _) => Peek(false);
    }

    private void Peek(bool show)
    {
        if (translatedLines is null || peeking == show) return;
        peeking = show;
        DrawReadBoxes();
    }

    internal void ShowTranslatedLines(ScreenshotAiWorkspace workspace, string[] lines)
    {
        if (!recognitionOpen || finished || !workspace.CanTranslate || lines.Length == 0 ||
            lines.Length != readRuns.Length || lines.Any(string.IsNullOrWhiteSpace)) return;
        ClearTranslationPreview();
        translatedLines = lines;
        translationWorkspace = workspace;
        workspace.Revoked += DismissTranslation;
        peekOriginal!.Visibility = dismissTranslation!.Visibility = Visibility.Visible;
        SetReadingStatus("译文仅供预览。按住看原文，Esc 关闭译文。");
        DrawReadBoxes(); RefreshLayout();
    }

    private void ClearTranslationPreview()
    {
        if (translationWorkspace is not null) translationWorkspace.Revoked -= DismissTranslation;
        translationWorkspace = null;
        translatedLines = null; peeking = false;
        if (peekOriginal is not null) peekOriginal.Visibility = Visibility.Collapsed;
        if (dismissTranslation is not null) dismissTranslation.Visibility = Visibility.Collapsed;
    }

    private void DismissTranslation()
    {
        ClearTranslationPreview();
        if (!recognitionOpen || finished) return;
        SetReadingStatus("已返回原图。");
        DrawReadBoxes(); RefreshLayout();
    }

    private bool DrawTranslationPreview()
    {
        if (translatedLines is null || readOverlay is null) return false;
        if (peeking) return true;
        for (int i = 0; i < translatedLines.Length; i++)
        {
            if (readRuns[i].Bounds is not { } b) continue;
            var cell = new Border
            {
                Background = Brushes.White, Width = b.Width / scale, Height = b.Height / scale,
                Child = new Viewbox { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left,
                    Child = new TextBlock { Text = translatedLines[i], Foreground = Brushes.Black, FontSize = 18 } }
            };
            Canvas.SetLeft(cell,b.X / scale); Canvas.SetTop(cell,b.Y / scale);
            readOverlay.Children.Add(cell);
        }
        return true;
    }
}
