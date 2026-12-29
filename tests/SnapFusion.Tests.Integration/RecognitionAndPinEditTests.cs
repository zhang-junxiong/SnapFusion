using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;
using SnapFusion.Infrastructure;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

public sealed partial class InlineCaptureEditingTests
{
    [Fact]
    public void CharacterOffsetsUseGraphemesInBothDirectionsAndFallbackToWholeLines()
    {
        var lines = new RecognitionItem[]
        {
            new("A中😀e\u0301", new Int32Rect(20, 3, 42, 15), [0, 9, 21, 35, 42]),
            new("v1.2", new Int32Rect(2, 21, 32, 12))
        };
        var part = Assert.Single(RecognitionRun.Between(lines, 0, 0, 51, 30));
        Assert.Equal("中😀", part.Text);
        Assert.Equal(new Int32Rect(29,3,26,15), part.Bounds);
        var spans = RecognitionRun.Between(lines, 1, 0, 7, 46);
        Assert.Equal("😀e\u0301", spans[0].Text);
        Assert.Equal("v1.2", spans[1].Text);
    }

    [Fact]
    public Task DirectTextDragHighlightsTwoLinesInOneUndoWithoutEditingPixels() => OnSta(async () =>
    {
        var session = InputSession(132,80);
        var window = new QuickEditWindow(session,NoOutputServices());
        var lines = new RecognitionItem[]
        {
            new("Code E42", new Int32Rect(4,6,80,10), [0,10,20,30,40,50,60,70,80]),
            new("v1.2",new Int32Rect(4,30,40,10), [0,10,20,30,40])
        };
        window.OcrReader=(_,_)=>Task.FromResult<IReadOnlyList<RecognitionItem>>(lines);
        try
        {
            _ = window.RunAsync();
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await window.PreviewReady;
            var source = session.Source.Bgra32.ToArray();
            window.EnterRecognition(); await window.StartRecognition(false);
            window.SelectRecognizedRange(0,0,56,82);
            Assert.Equal("E42", window.SelectedRecognitionText());
            window.SelectRecognizedRange(1,0,24,56);
            Assert.Equal("E42"+Environment.NewLine+"v1.", window.SelectedRecognitionText());
            window.HighlightRecognizedText();
            await window.PreviewReady;
            Assert.Equal(2,session.Document.Items.Count);
            Assert.All(session.Document.Items, item => Assert.Equal(AnnotationKind.Highlighter,item.Kind));
            Assert.Equal(54,session.Document.Items[0].Bounds.X - session.Document.Items[0].StrokeWidth / 2);
            session.Document.Undo();
            Assert.Empty(session.Document.Items);
            Assert.False(session.Document.CanUndo);
            session.Document.Redo(); Assert.Equal(2,session.Document.Items.Count);
            Assert.Equal(source,session.Source.Bgra32);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task QuickTextRecognizesOnlyOnExplicitRequestAndUsesNormalHotkeyValidation() => OnSta(async () =>
    {
        var settings = new AppSettings();
        Assert.False(settings.QuickTextHotkeyEnabled);
        (settings with { QuickTextHotkeyEnabled = true }).Validate();
        Assert.Throws<InvalidDataException>(() => (settings with { QuickTextHotkeyEnabled = true,
            QuickTextKey = settings.CaptureKey, QuickTextModifiers = settings.CaptureModifiers }).Validate());
        int calls = 0;
        var window = new QuickEditWindow(InputSession(),NoOutputServices());
        window.OcrReader = (_,_) => { calls++; return Task.FromResult<IReadOnlyList<RecognitionItem>>([new("A",new(0,0,10,12))]); };
        try
        {
            _ = window.RunAsync(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(0,calls);
            window.RecognizeOnOpen();
            await G02TestSupport.UntilAsync(()=>calls==1, TestContext.Current.CancellationToken);
            window.RecognizeOnOpen(); Assert.Equal(1,calls);
            Assert.Empty(window.Session.Document.Items);
        }
        finally { window.CancelSession(); await window.CleanupTask; }
    });

    [Fact]
    public Task ClipboardTextRemainsExactUntilAnEditInvalidatesTheOriginal() => OnSta(async () =>
    {
        int calls = 0;
        var plain = "Build 001230   0x80070005";
        using var pins = new PinManager(selectText: (_,_) =>
        {
            calls++;
            return Task.FromResult<IReadOnlyList<PinTextLine>>([new("masked",new Int32Rect(0,0,30,12))]);
        });
        var image = SolidPin(10);
        var pin = pins.Create(image, originalText:plain);
        string? content = null;
        var copying = pin.CopyAllTextAsync(text => content = text);
        Assert.Equal(plain,content); Assert.Equal(0,calls);
        pins.ReplaceImage(pin,image,SolidPin(20));
        await copying;
        var second = pin.CopyAllTextAsync(text => content = text);
        Assert.Equal("masked",content); Assert.Equal(1,calls);
        pin.Close();
        await second;
    });

    private static BitmapSource SolidPin(byte color, int w = 92, int h = 56)
    {
        var pixels = Enumerable.Repeat(color,w*h*4).ToArray();
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var image = BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
        image.Freeze(); return image;
    }

    [Fact]
    public Task PinReplacementPreservesAppearanceAndInvalidatesOldTextAndRecovery() => OnSta(async () =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "SnapFusion-pin-edit-" + Guid.NewGuid().ToString("N"));
        var storage = new PinSessionService(Path.Combine(directory,"pins"), new SafeDiagnosticsLog(Path.Combine(directory,"logs")));
        var pending = new TaskCompletionSource<IReadOnlyList<PinTextLine>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var pins = new PinManager(selectText: (_, _) => pending.Task);
        string? copied = null;
        try
        {
            await storage.ConfigureAsync(true, false);
            var original = SolidPin(140);
            var pin = pins.Create(original, new PixelPoint(80,100));
            pin.SetZoom(1.5); pin.SetOpacity(.7); pin.SetGroup("A");
            await storage.CheckpointAsync(pins);
            var before = pin.GetSnapshot();
            var reading = pin.CopyAllTextAsync(s => copied = s);
            var replacement = SolidPin(24);
            pins.ReplaceImage(pin,original,replacement);
            pending.SetResult([new("stale",new(1,2,10,12))]);
            await reading;
            Assert.Null(copied);
            Assert.Equal(before with { ContentRevision = 1 }, pin.GetSnapshot());
            await storage.CheckpointAsync(pins);
            var saved = Assert.Single(await storage.LoadAsync());
            byte[] sample = new byte[4];
            saved.Image.CopyPixels(new Int32Rect(0,0,1,1),sample,4,0);
            Assert.Equal(24,sample[0]);
            Assert.Throws<InvalidOperationException>(()=>pins.ReplaceImage(pin,original,SolidPin(99)));
            Assert.Same(replacement,pin.GetImage());
            Assert.Equal(1,pins.Count);
        }
        finally
        {
            pending.TrySetResult([]);
            await storage.ConfigureAsync(false,true);
            if (Directory.Exists(directory)) Directory.Delete(directory,true);
        }
    });

    [Fact]
    public Task PinEditsHonorPixelBudgetsAndReleaseTheCurrentSize() => OnSta(() =>
    {
        using var pins = new PinManager(maxPixels: 6000);
        var original = SolidPin(180); var pin = pins.Create(original);
        Assert.Throws<InvalidOperationException>(() => pins.ReplaceImage(pin,original,SolidPin(1,100,66)));
        var cropped = SolidPin(2,40,40);
        pin.SetLocked(true);
        Assert.Throws<InvalidOperationException>(()=>pins.ReplaceImage(pin,original,cropped));
        pin.SetLocked(false);
        pins.ReplaceImage(pin,original,cropped);
        pins.Create(SolidPin(1,60,60));
        pin.Close();
        Assert.Throws<InvalidOperationException>(()=>pins.Create(original));
        pins.Create(SolidPin(1,60,40));
        return Task.CompletedTask;
    });

    [Fact]
    public Task PinDialogKeepsOriginalOnCancelAndCommitsOneEditedCopy() => OnSta(async () =>
    {
        var original = SolidPin(180);
        int calls = 0;
        foreach(bool cancel in new[] { true, false })
        {
            var dialog = new PinEditWindow(original, (image, another) =>
            {
                calls++;
                Assert.False(another); Assert.Equal(80,image.PixelWidth);
                return Task.FromResult<string?>(null);
            });
            try
            {
                dialog.Show();
                var editor = Descendants<EditorView>(dialog).Single();
                Assert.True(editor.CropImage(new ImageCrop(0,0,80,40)));
                Descendants<Button>(dialog).Single(b => b.Content as string == (cancel ? "取消" : "更新原贴图"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await dialog.Pending;
                Assert.False(dialog.IsVisible);
                Assert.Equal(cancel ? 0 : 1,calls);
            }
            finally
            {
                if (dialog.IsVisible) Descendants<Button>(dialog).First(b=>b.Content as string=="取消").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
        }
    });
}
