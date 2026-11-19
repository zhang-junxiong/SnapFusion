using System.Windows.Media.Imaging;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed class CaptureRangeExpansionTests
{
    private static readonly PixelRect Initial = new(-12, -4, 12, 10);
    private static readonly PixelRect Expanded = new(-16, -8, 22, 18);

    [Fact]
    public void PreparingOrAbandoningExpansionLeavesPixelsDocumentHistoryAndRevisionUntouched()
    {
        var session = Session(); session.Document.Add(Rectangle());
        string before = session.Document.ToJson(); int revision = session.Revision;
        CaptureFrame originalRegion = session.Region;
        byte[] source = session.Source.Bgra32.ToArray();
        var change = session.PrepareOutputBounds(Expanded);
        Assert.True(change.BackingChanged); Assert.Equal(Expanded, change.Selection);
        Assert.Equal(Expanded, change.OutputBounds);
        Assert.Equal(session.Source.Crop(Expanded).Bgra32, change.Region.Bgra32);
        Assert.Same(originalRegion, session.Region); Assert.Equal(Initial, session.Selection);
        Assert.Equal(before, session.Document.ToJson()); Assert.Equal(revision, session.Revision);
        Assert.Equal(source, session.Source.Bgra32);
        // A host can now fail/cancel bitmap preparation without committing the plan.
        session.Document.Undo(); Assert.Empty(session.Document.Items); Assert.False(session.Document.CanUndo);
    }

    [Fact]
    public void ExpansionKeepsGlobalAnchorsPointsDocumentIdentityAndOneRangeUndoStep()
    {
        var session = Session(); var document = session.Document;
        var annotation = new AnnotationObject
        {
            Kind = AnnotationKind.Pen, Bounds = new(1, 2, 8, 6),
            Points = new[] { new AnnotationPoint(0, 0), new AnnotationPoint(.5, .25), new AnnotationPoint(1, 1) }
        };
        document.Add(annotation);
        AnnotationObject original = Assert.Single(document.Items);
        int revision = session.Revision; int events = 0;
        document.Changed += (_, _) =>
        {
            events++;
            Assert.Equal(session.Region.Width, document.ImageWidth);
            Assert.Equal(session.Region.Height, document.ImageHeight);
        };
        session.ApplyOutputBounds(session.PrepareOutputBounds(Expanded));
        Assert.Same(document, session.Document); Assert.Equal(revision + 1, session.Revision); Assert.Equal(1, events);
        Assert.Equal(Initial, session.InitialSelection); Assert.Equal(Expanded, session.OutputBounds);
        AnnotationObject shifted = Assert.Single(document.Items);
        Assert.Equal(original.Id, shifted.Id); Assert.Same(original.Points, shifted.Points);
        Assert.Equal(Initial.X + original.Bounds.X, session.Selection.X + shifted.Bounds.X);
        Assert.Equal(Initial.Y + original.Bounds.Y, session.Selection.Y + shifted.Bounds.Y);
        document.Undo();
        Assert.Equal(Initial, session.OutputBounds); Assert.Equal(Expanded, session.Selection);
        Assert.Equal(new ImageCrop(4, 4, 12, 10), document.Presentation.Crop);
        Assert.Single(document.Items);
        document.Undo(); Assert.Empty(document.Items); Assert.False(document.CanUndo);
        Assert.Equal(Initial, session.OutputBounds); // The original null crop must not reveal the enlarged canvas.
        document.Redo(); Assert.Single(document.Items);
        document.Redo(); Assert.Equal(Expanded, session.OutputBounds);
    }

    [Fact]
    public void MultipleExpansionsRebaseOldCropsAndKeepTheBackingImageWhenUndoing()
    {
        var session = Session(); session.Document.Add(Rectangle());
        var crop = new PixelRect(-10, -2, 6, 6);
        session.ApplyOutputBounds(session.PrepareOutputBounds(crop));
        session.ApplyOutputBounds(session.PrepareOutputBounds(Expanded));
        var further = new PixelRect(-18, -9, 30, 24);
        session.ApplyOutputBounds(session.PrepareOutputBounds(further));
        CaptureFrame backing = session.Region;
        session.Document.Undo(); Assert.Equal(Expanded, session.OutputBounds);
        session.Document.Undo(); Assert.Equal(crop, session.OutputBounds);
        session.Document.Undo(); Assert.Equal(Initial, session.OutputBounds);
        Assert.Same(backing, session.Region); Assert.Equal(further, session.Selection);
        AnnotationObject item = Assert.Single(session.Document.Items);
        Assert.Equal(Initial.X + 1, session.Selection.X + item.Bounds.X);
        Assert.Equal(Initial.Y + 1, session.Selection.Y + item.Bounds.Y);
        session.Document.Redo(); Assert.Equal(crop, session.OutputBounds);
        session.Document.Redo(); Assert.Equal(Expanded, session.OutputBounds);
        session.Document.Redo(); Assert.Equal(further, session.OutputBounds);
    }

    [Fact]
    public void NewRangeRetainsNormalRedoBranchRulesAndNoOpDoesNotEdit()
    {
        var session = Session(); session.Document.Add(Rectangle());
        session.Document.Crop(new ImageCrop(2, 2, 6, 6)); session.Document.Undo();
        Assert.True(session.Document.CanRedo);
        int revision = session.Revision;
        session.ApplyOutputBounds(session.PrepareOutputBounds(session.OutputBounds));
        Assert.Equal(revision, session.Revision); Assert.True(session.Document.CanRedo);
        session.ApplyOutputBounds(session.PrepareOutputBounds(Expanded));
        Assert.False(session.Document.CanRedo);
        session.Document.Undo(); Assert.True(session.Document.CanRedo); Assert.Equal(Initial, session.OutputBounds);
        session.Document.Redo(); Assert.Equal(Expanded, session.OutputBounds);
    }

    [Fact]
    public void StaleOrForeignPlansCannotChangeSourceHistoryOrRevision()
    {
        var session = Session(); var stale = session.PrepareOutputBounds(Expanded);
        session.Document.Add(Rectangle());
        var foreign = Session().PrepareOutputBounds(Expanded);
        CaptureFrame before = session.Region; string json = session.Document.ToJson(); int revision = session.Revision;
        Assert.Throws<InvalidOperationException>(() => session.ApplyOutputBounds(stale));
        Assert.Throws<InvalidOperationException>(() => session.ApplyOutputBounds(foreign));
        Assert.Same(before, session.Region); Assert.Equal(json, session.Document.ToJson()); Assert.Equal(revision, session.Revision);
        session.Document.Undo(); Assert.Empty(session.Document.Items); Assert.False(session.Document.CanUndo);
    }

    [Fact]
    public void InvalidFrozenBoundsAndOutputOrClosedStatesRejectWithoutMutation()
    {
        var session = Session(); var plan = session.PrepareOutputBounds(Expanded);
        Assert.Throws<ArgumentOutOfRangeException>(() => session.PrepareOutputBounds(new(-21, -10, 10, 10)));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.PrepareOutputBounds(new(-12, -4, 0, 10)));
        session.BeginOutput();
        Assert.Throws<InvalidOperationException>(() => session.PrepareOutputBounds(Expanded));
        Assert.Throws<InvalidOperationException>(() => session.ApplyOutputBounds(plan));
        session.EndOutput(); session.Close();
        Assert.Throws<InvalidOperationException>(() => session.PrepareOutputBounds(Expanded));
        Assert.Throws<InvalidOperationException>(() => session.ApplyOutputBounds(plan));
        Assert.Equal(Initial, session.Selection); Assert.Equal(0, session.Revision); Assert.False(session.Document.CanUndo);
    }

    [Fact]
    public void CanvasBudgetAndInvalidExpansionAreCheckedBeforeChangingAnyHistory()
    {
        var document = new AnnotationDocument(12, 10); document.Add(Rectangle());
        string json = document.ToJson(); long revision = document.Revision;
        Assert.Throws<ArgumentOutOfRangeException>(() => document.PrepareCanvasExpansion(16384, 4096, 0, 0, new(0, 0, 16384, 4096)));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.PrepareCanvasExpansion(12, 10, 1, 0, new(0, 0, 12, 10)));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.PrepareCanvasExpansion(24, 20, 4, 4, new(-1, 0, 24, 20)));
        Assert.Equal(json, document.ToJson()); Assert.Equal(revision, document.Revision);
        document.Undo(); Assert.Empty(document.Items); Assert.False(document.CanUndo);
    }

    [Fact]
    public void InitialSessionChecksTheBudgetBeforeAllocatingAnotherOversizedCrop()
    {
        int width = checked((int)(AnnotationDocument.MaximumImageBytes / 4 + 1));
        var source = new CaptureFrame(new(0, 0), width, 1, checked(width * 4), new byte[checked(width * 4)]);
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => new CaptureSession(source, source.Bounds));
        Assert.Contains("128 MiB", error.Message);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 1024 * 1024,
            "Rejecting an oversized initial ROI must not allocate another pixel-sized buffer first.");
        GC.KeepAlive(source);
    }

    [Fact]
    public Task ExpandedAndRestoredPrivacyPixelsStayAnchoredAndSharedEditorDataRoundTrips() => OnSta(() =>
    {
        var session = Session();
        session.Document.Add(new AnnotationObject { Kind = AnnotationKind.Mosaic, Bounds = new(2, 2, 7, 6), StrokeWidth = 4 });
        byte[] before = Pixels(Render(session));
        byte[] frozen = session.Source.Bgra32.ToArray();
        session.ApplyOutputBounds(session.PrepareOutputBounds(Expanded));
        BitmapSource expanded = Render(session);
        byte[] oldArea = new byte[Initial.Width * Initial.Height * 4];
        expanded.CopyPixels(new System.Windows.Int32Rect(Initial.X - Expanded.X, Initial.Y - Expanded.Y, Initial.Width, Initial.Height),
            oldArea, Initial.Width * 4, 0);
        Assert.Equal(before, oldArea);
        var reopened = AnnotationDocument.FromJson(session.Document.ToJson());
        Assert.Equal(session.Region.Width, reopened.ImageWidth); Assert.Equal(session.Region.Height, reopened.ImageHeight);
        var editorOutput = new AnnotationRenderer(ImageTransfer.ToBitmap(session.Region)).Render(reopened);
        Assert.Equal(Pixels(expanded), Pixels(editorOutput));
        Assert.Equal(Expanded.Origin, session.OutputOrigin);
        session.Document.Undo(); Assert.Equal(Initial, session.OutputBounds); Assert.Equal(before, Pixels(Render(session)));
        session.Document.Redo(); Assert.Equal(Pixels(expanded), Pixels(Render(session)));
        Assert.Equal(frozen, session.Source.Bgra32);
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public Task UndoPreservesRotatedPaddedPrivacyOutputAfterCanvasRebasing(int turns) => OnSta(() =>
    {
        var session = Session();
        session.Document.Add(new AnnotationObject { Kind = AnnotationKind.Mosaic, Bounds = new(2, 2, 7, 6), StrokeWidth = 4 });
        session.Document.SetPresentation(new ImagePresentation
        {
            QuarterTurns = turns, Padding = 2, BorderWidth = 1, BorderColor = "#123456", BackgroundColor = "#ABCDEF"
        });
        BitmapSource before = Render(session);
        session.ApplyOutputBounds(session.PrepareOutputBounds(Expanded));
        session.Document.Undo();
        BitmapSource restored = Render(session);
        Assert.Equal(before.PixelWidth, restored.PixelWidth); Assert.Equal(before.PixelHeight, restored.PixelHeight);
        Assert.Equal(Pixels(before), Pixels(restored)); Assert.Equal(Initial, session.OutputBounds);
        session.Document.Redo(); Assert.Equal(turns, session.Document.Presentation.QuarterTurns);
        Assert.Equal(2, session.Document.Presentation.Padding); Assert.Equal(1, session.Document.Presentation.BorderWidth);
    });

    [Fact]
    public void ExpansionKeepsTheExistingHundredStepUndoLimitAndAllRemainingRedoStates()
    {
        var session = Session(); session.Document.Add(Rectangle());
        AnnotationObject item = Assert.Single(session.Document.Items);
        for (int index = 0; index < 105; index++)
            session.Document.Replace(item with { Bounds = item.Bounds with { X = index % 2 == 0 ? 2 : 1 } });
        session.ApplyOutputBounds(session.PrepareOutputBounds(Expanded));
        string expanded = session.Document.ToJson(); CaptureFrame source = session.Region;
        int undos = 0;
        while (session.Document.CanUndo) { session.Document.Undo(); undos++; Assert.Same(source, session.Region); }
        Assert.Equal(AnnotationDocument.MaximumUndoSteps, undos); Assert.Equal(Initial, session.OutputBounds);
        int redos = 0;
        while (session.Document.CanRedo) { session.Document.Redo(); redos++; }
        Assert.Equal(undos, redos); Assert.Equal(expanded, session.Document.ToJson());
    }

    private static AnnotationObject Rectangle() => new() { Kind = AnnotationKind.Rectangle, Bounds = new(1, 1, 4, 4) };

    private static CaptureSession Session()
    {
        const int width = 36, height = 28;
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        {
            int index = (y * width + x) * 4;
            pixels[index] = (byte)(x * 7); pixels[index + 1] = (byte)(y * 9);
            pixels[index + 2] = (byte)((x + y) * 3); pixels[index + 3] = 255;
        }
        return new(new CaptureFrame(new(-20, -10), width, height, width * 4, pixels), Initial);
    }

    private static BitmapSource Render(CaptureSession session) =>
        new AnnotationRenderer(ImageTransfer.ToBitmap(session.Region)).Render(session.Document);

    private static byte[] Pixels(BitmapSource bitmap)
    {
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0); return pixels;
    }

    private static Task OnSta(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.TrySetResult(); }
            catch (Exception error) { completion.TrySetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
