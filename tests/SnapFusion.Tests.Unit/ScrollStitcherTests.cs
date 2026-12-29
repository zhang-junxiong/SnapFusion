using SnapFusion.Scroll;

namespace SnapFusion.Tests.Unit;

public sealed class ScrollStitcherTests
{
    [Fact]
    public void UndoAfterRejectedSeamRestoresPixelsAndAllowsASmallerRecapture()
    {
        var page = Pattern(74, 300);
        var first = Slice(page, 0, 100);
        var stitcher = new ScrollStitcher(first, new ScrollOptions { FixedHeaderRows = 0, FixedFooterRows = 0 });
        Assert.False(stitcher.CanUndo);
        Assert.Equal(ScrollAppendStatus.Appended, Append(stitcher, Slice(page, 40, 100)).Status);
        Assert.NotEqual(ScrollAppendStatus.Appended, Append(stitcher, Slice(page, 198, 100)).Status);
        Assert.True(stitcher.CanUndo);
        Assert.Equal(ScrollAppendStatus.Reverted, stitcher.UndoLastAppend().Status);
        Assert.False(stitcher.CanUndo);
        AssertFrame(first, stitcher.Export());
        Assert.Equal(ScrollAppendStatus.Appended, Append(stitcher, Slice(page, 24, 100)).Status);
        AssertFrame(Slice(page, 0, 124), stitcher.Export());
    }

    [Fact]
    public void SparseBlackTextOnWhiteStitchesMultipleUnevenStepsToExactGoldenPixels()
    {
        var page = TextPage(180, 400);
        var stitcher = new ScrollStitcher(Slice(page, 0, 120));
        int previous = 0;
        foreach (int offset in new[] { 37, 68, 102, 151 })
        {
            var result = Append(stitcher, Slice(page, offset, 120));
            Assert.Equal(ScrollAppendStatus.Appended, result.Status);
            Assert.Equal(offset - previous, result.AddedRows);
            Assert.Equal(0, result.HeaderRows); Assert.Equal(0, result.FooterRows);
            Assert.Equal(0d, result.MeanAbsoluteError); Assert.Equal(0d, result.ChangedPixelFraction);
            AssertFrame(Slice(page, 0, offset + 120), stitcher.Export());
            previous = offset;
        }
    }

    [Fact]
    public void StructuredPixelPageProducesExactLongImageWithoutDroppingOrDuplicatingRows()
    {
        var page = Pattern(83, 390);
        var stitcher = new ScrollStitcher(Slice(page, 0, 128), ExplicitEdges());
        foreach (int offset in new[] { 1, 29, 76, 101, 170 })
        {
            Assert.Equal(ScrollAppendStatus.Appended, Append(stitcher, Slice(page, offset, 128)).Status);
            AssertFrame(Slice(page, 0, offset + 128), stitcher.Export());
        }
    }

    [Fact]
    public void AutomaticFixedTexturedHeaderAndFooterAreKeptExactlyOnce()
    {
        var body = Pattern(80, 220);
        var header = Pattern(80, 12, seed: 1000);
        var footer = Pattern(80, 8, seed: 2000);
        var stitcher = new ScrollStitcher(Join(header, Slice(body, 0, 80), footer));
        var result = Append(stitcher, Join(header, Slice(body, 21, 80), footer));
        Assert.Equal(ScrollAppendStatus.Appended, result.Status);
        Assert.Equal(12, result.HeaderRows); Assert.Equal(8, result.FooterRows);
        Assert.Equal(21, result.AddedRows);
        AssertFrame(Join(header, Slice(body, 0, 101), footer), stitcher.Export());
    }

    [Fact]
    public void FlatColoredHeaderWithExactUniqueBodyRecoversTheRecordedEdgeRoiGeometry()
    {
        // Both G06B browser captures were 824x580: a clipped 19-row #123456 header,
        // followed by a body with a unique exact 400-row translation. The header itself
        // has no horizontal texture; rejecting it previously produced DynamicContent.
        var header = Solid(824, 19, 0x12, 0x34, 0x56);
        var body = Pattern(824, 1200);
        var stitcher = new ScrollStitcher(Join(header, Slice(body, 0, 561)));
        var result = Append(stitcher, Join(header, Slice(body, 400, 561)));
        Assert.Equal(ScrollAppendStatus.Appended, result.Status);
        Assert.Equal(19, result.HeaderRows); Assert.Equal(0, result.FooterRows);
        Assert.Equal(400, result.AddedRows); Assert.Equal(0d, result.ChangedPixelFraction);
        AssertFrame(Join(header, Slice(body, 0, 961)), stitcher.Export());
        var next = Append(stitcher, Join(header, Slice(body, 600, 561)));
        Assert.Equal(ScrollAppendStatus.Appended, next.Status); Assert.Equal(200, next.AddedRows);
        AssertFrame(Join(header, Slice(body, 0, 1161)), stitcher.Export());
    }

    [Fact]
    public void FlatColoredHeaderAndFooterAreKeptOnceAndStillRequireExactPixels()
    {
        var header = Solid(80, 12, 0x12, 0x34, 0x56);
        var footer = Solid(80, 8, 0x92, 0x51, 0x17);
        var body = Pattern(80, 220);
        var first = Join(header, Slice(body, 0, 80), footer);
        var next = Join(header, Slice(body, 21, 80), footer);
        var animated = next with { Bgra32 = next.Bgra32.ToArray() };
        animated.Bgra32[((12 + 25) * 80 + 40) * 4] ^= 1; // Even one changed channel is disallowed.
        var stitcher = new ScrollStitcher(first);
        var rejected = Append(stitcher, animated);
        Assert.Equal(ScrollAppendStatus.DynamicContent, rejected.Status);
        Assert.True(rejected.ChangedPixelFraction > 0); AssertFrame(first, stitcher.Export());
        var accepted = Append(stitcher, next);
        Assert.Equal(ScrollAppendStatus.Appended, accepted.Status);
        Assert.Equal(12, accepted.HeaderRows); Assert.Equal(8, accepted.FooterRows);
        AssertFrame(Join(header, Slice(body, 0, 101), footer), stitcher.Export());
    }

    [Theory]
    [InlineData(255, 255, 255, 255)]
    [InlineData(80, 80, 80, 255)]
    [InlineData(18, 52, 86, 0)]
    public void FlatWhiteGrayAndTransparentMarginsAreNotInferredAsFixedBars(int red, int green, int blue, int alpha)
    {
        var header = Solid(80, 12, (byte)red, (byte)green, (byte)blue, (byte)alpha);
        var body = Pattern(80, 220);
        var first = Join(header, Slice(body, 0, 80));
        var stitcher = new ScrollStitcher(first);
        var result = Append(stitcher, Join(header, Slice(body, 21, 80)));
        Assert.Equal(ScrollAppendStatus.DynamicContent, result.Status);
        Assert.Equal(0, result.HeaderRows); AssertFrame(first, stitcher.Export());
    }

    [Fact]
    public void ColoredPageMarginsSharingTheBodyBackgroundAreNotInferredAsFixedBars()
    {
        var header = Solid(80, 12, 0x12, 0x34, 0x56);
        var body = Pattern(80, 220);
        for (int row = 0; row < body.Height; row++)
        {
            Buffer.BlockCopy(header.Bgra32, 0, body.Bgra32, row * body.Width * 4, 4);
            Buffer.BlockCopy(header.Bgra32, 0, body.Bgra32, ((row + 1) * body.Width - 1) * 4, 4);
        }
        var first = Join(header, Slice(body, 0, 80));
        var stitcher = new ScrollStitcher(first);
        var result = Append(stitcher, Join(header, Slice(body, 21, 80)));
        Assert.Equal(ScrollAppendStatus.DynamicContent, result.Status);
        Assert.Equal(0, result.HeaderRows); AssertFrame(first, stitcher.Export());
    }

    [Fact]
    public void ColoredFixedBarDoesNotResolveAmbiguousRepeatedBodyContent()
    {
        var header = Solid(80, 12, 0x12, 0x34, 0x56);
        var period = Pattern(80, 24);
        var repeated = new ScrollFrame(new byte[80 * 240 * 4], 80, 240);
        for (int row = 0; row < repeated.Height; row++)
            Buffer.BlockCopy(period.Bgra32, row % 24 * 80 * 4, repeated.Bgra32, row * 80 * 4, 80 * 4);
        var first = Join(header, Slice(repeated, 0, 120));
        var stitcher = new ScrollStitcher(first);
        Assert.Equal(ScrollAppendStatus.AmbiguousOverlap, Append(stitcher, Join(header, Slice(repeated, 8, 120))).Status);
        AssertFrame(first, stitcher.Export());
    }

    [Fact]
    public void UnchangedColoredBarPageIsNotAppendedAndAChangedEstablishedBarIsRejected()
    {
        var header = Solid(80, 12, 0x12, 0x34, 0x56);
        var body = Pattern(80, 220);
        var first = Join(header, Slice(body, 0, 80));
        var stitcher = new ScrollStitcher(first);
        Assert.Equal(ScrollAppendStatus.NoMovement, Append(stitcher, first).Status);
        Assert.Equal(ScrollAppendStatus.Appended, Append(stitcher, Join(header, Slice(body, 20, 80))).Status);
        var before = stitcher.Export();
        var changedHeader = Solid(80, 12, 0x12, 0x34, 0x57);
        Assert.Equal(ScrollAppendStatus.FixedEdgesChanged, Append(stitcher, Join(changedHeader, Slice(body, 40, 80))).Status);
        AssertFrame(before, stitcher.Export());
    }

    [Fact]
    public void ExplicitEdgesRetainTheInitialHeaderAndLatestFooterIncludingTheirDifferentContents()
    {
        var body = Pattern(80, 240);
        var firstHeader = Pattern(80, 12, seed: 1000);
        var firstFooter = Pattern(80, 8, seed: 2000);
        var stitcher = new ScrollStitcher(Join(firstHeader, Slice(body, 0, 80), firstFooter), ExplicitEdges(12, 8));
        foreach (int offset in new[] { 19, 44, 63 })
        {
            var nextHeader = Pattern(80, 12, seed: 3000 + offset);
            var nextFooter = Pattern(80, 8, seed: 4000 + offset);
            Assert.Equal(ScrollAppendStatus.Appended, Append(stitcher, Join(nextHeader, Slice(body, offset, 80), nextFooter)).Status);
            AssertFrame(Join(firstHeader, Slice(body, 0, offset + 80), nextFooter), stitcher.Export());
        }
    }

    [Fact]
    public void ChangingAnAutomaticallyEstablishedFixedEdgeRefusesAndKeepsTheLastGoodImage()
    {
        var body = Pattern(80, 220);
        var header = Pattern(80, 12, seed: 1000);
        var footer = Pattern(80, 8, seed: 2000);
        var stitcher = new ScrollStitcher(Join(header, Slice(body, 0, 80), footer));
        Assert.Equal(ScrollAppendStatus.Appended, Append(stitcher, Join(header, Slice(body, 20, 80), footer)).Status);
        var before = stitcher.Export();
        var changedFooter = Pattern(80, 8, seed: 2001);
        Assert.Equal(ScrollAppendStatus.FixedEdgesChanged, Append(stitcher, Join(header, Slice(body, 40, 80), changedFooter)).Status);
        AssertFrame(before, stitcher.Export());
        var retry = Append(stitcher, Join(header, Slice(body, 40, 80), footer));
        Assert.Equal(ScrollAppendStatus.Appended, retry.Status); Assert.Equal(20, retry.AddedRows);
    }

    [Fact]
    public void OversizedAutomaticEdgeIsExplicitlyUncertainAndManualBoundsCanRecover()
    {
        var body = Pattern(80, 160);
        var header = Pattern(80, 38, seed: 1000);
        var footer = Pattern(80, 6, seed: 2000);
        var first = Join(header, Slice(body, 0, 56), footer);
        var next = Join(header, Slice(body, 17, 56), footer);
        var automatic = new ScrollStitcher(first);
        Assert.Equal(ScrollAppendStatus.FixedEdgesUncertain, Append(automatic, next).Status);
        AssertFrame(first, automatic.Export());
        var manual = new ScrollStitcher(first, ExplicitEdges(38, 6));
        Assert.Equal(ScrollAppendStatus.Appended, Append(manual, next).Status);
        AssertFrame(Join(header, Slice(body, 0, 73), footer), manual.Export());
    }

    [Fact]
    public void RepeatedTextureWithSeveralPerfectAlignmentsIsRejectedInsteadOfGuessing()
    {
        var period = Pattern(80, 24);
        var repeated = new ScrollFrame(new byte[80 * 240 * 4], 80, 240);
        for (int y = 0; y < repeated.Height; y++)
            Buffer.BlockCopy(period.Bgra32, y % 24 * 80 * 4, repeated.Bgra32, y * 80 * 4, 80 * 4);
        var first = Slice(repeated, 0, 120);
        var stitcher = new ScrollStitcher(first, ExplicitEdges());
        var result = Append(stitcher, Slice(repeated, 8, 120));
        Assert.Equal(ScrollAppendStatus.AmbiguousOverlap, result.Status);
        Assert.Equal(0, result.AddedRows); Assert.Equal(1, result.AcceptedFrames);
        AssertFrame(first, stitcher.Export());
    }

    [Fact]
    public void FlatAndNearlyBlankFramesDoNotPretendToHaveEnoughAlignmentEvidence()
    {
        var first = White(80, 120);
        var changed = White(80, 120);
        int pixel = (35 * 80 + 20) * 4; changed.Bgra32[pixel] = 0; changed.Bgra32[pixel + 1] = 0; changed.Bgra32[pixel + 2] = 0;
        var stitcher = new ScrollStitcher(first, ExplicitEdges());
        Assert.Equal(ScrollAppendStatus.InsufficientTexture, Append(stitcher, changed).Status);
        AssertFrame(first, stitcher.Export());
    }

    [Fact]
    public void UnchangedFrameReportsNoMovementWithoutCountingOrAppendingIt()
    {
        var first = TextPage(180, 120);
        var stitcher = new ScrollStitcher(first);
        var result = Append(stitcher, first with { Bgra32 = first.Bgra32.ToArray() });
        Assert.Equal(ScrollAppendStatus.NoMovement, result.Status);
        Assert.Equal(1, result.AcceptedFrames); Assert.Equal(120, result.Height);
        Assert.Equal(0d, result.ChangedPixelFraction);
        AssertFrame(first, stitcher.Export());
    }

    [Fact]
    public void ReverseMotionAndHorizontalDriftHaveDifferentTypedFailures()
    {
        var page = Pattern(80, 260);
        var first = Slice(page, 40, 120);
        var reversed = new ScrollStitcher(first, ExplicitEdges());
        Assert.Equal(ScrollAppendStatus.ReverseScroll, Append(reversed, Slice(page, 20, 120)).Status);
        AssertFrame(first, reversed.Export());

        var text = TextPage(180, 260);
        var initial = Slice(text, 0, 120);
        var translated = White(180, 120);
        var shifted = Slice(text, 27, 120);
        for (int y = 0; y < 120; y++) Buffer.BlockCopy(shifted.Bgra32, (y * 180 + 3) * 4, translated.Bgra32, y * 180 * 4, 177 * 4);
        var horizontal = new ScrollStitcher(initial, ExplicitEdges());
        Assert.Equal(ScrollAppendStatus.HorizontalShift, Append(horizontal, translated).Status);
        AssertFrame(initial, horizontal.Export());
    }

    [Fact]
    public void AChangedBlockInsideAnOtherwiseCorrectOverlapRefusesAndRetryUsesTheOriginalPreviousFrame()
    {
        var page = Pattern(80, 300);
        var first = Slice(page, 0, 120);
        var next = Slice(page, 35, 120);
        var animated = next with { Bgra32 = next.Bgra32.ToArray() };
        for (int y = 25; y < 35; y++)
        for (int x = 20; x < 43; x++) animated.Bgra32[(y * 80 + x) * 4] ^= 0x7f;
        var stitcher = new ScrollStitcher(first, ExplicitEdges());
        var failed = Append(stitcher, animated);
        Assert.Equal(ScrollAppendStatus.DynamicContent, failed.Status);
        Assert.True(failed.MeanAbsoluteError > 0); Assert.True(failed.ChangedPixelFraction > 0);
        AssertFrame(first, stitcher.Export());
        var retried = Append(stitcher, next);
        Assert.Equal(ScrollAppendStatus.Appended, retried.Status); Assert.Equal(35, retried.AddedRows);
        AssertFrame(Slice(page, 0, 155), stitcher.Export());
    }

    [Fact]
    public void NoOverlapAndFrameSizeChangesCannotAdvanceTheSession()
    {
        var page = Pattern(80, 500);
        var first = Slice(page, 0, 120);
        var stitcher = new ScrollStitcher(first, ExplicitEdges());
        var result = Append(stitcher, Slice(page, 280, 120));
        Assert.Equal(ScrollAppendStatus.NoOverlap, result.Status);
        Assert.Null(result.MeanAbsoluteError); Assert.Null(result.ChangedPixelFraction);
        Assert.Equal(ScrollAppendStatus.FrameSizeChanged, Append(stitcher, Pattern(81, 120)).Status);
        AssertFrame(first, stitcher.Export());
        Assert.Equal(ScrollAppendStatus.Appended, Append(stitcher, Slice(page, 30, 120)).Status);
        AssertFrame(Slice(page, 0, 150), stitcher.Export());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PixelAndHeightLimitsPreserveTheValidResultAndPermitASmallerStep(bool pixelLimit)
    {
        var page = Pattern(80, 260);
        var first = Slice(page, 0, 120);
        var options = ExplicitEdges() with { MaximumOutputPixels = pixelLimit ? 10_000 : ScrollStitcher.PixelLimit,
            MaximumOutputHeight = pixelLimit ? ScrollStitcher.DimensionLimit : 130 };
        var stitcher = new ScrollStitcher(first, options);
        Assert.Equal(ScrollAppendStatus.LimitExceeded, Append(stitcher, Slice(page, 20, 120)).Status);
        AssertFrame(first, stitcher.Export());
        Assert.Equal(ScrollAppendStatus.Appended, Append(stitcher, Slice(page, 2, 120)).Status);
        AssertFrame(Slice(page, 0, 122), stitcher.Export());
    }

    [Fact]
    public void OneHundredAcceptedFramesIsAHardSessionLimit()
    {
        var page = Pattern(48, 800);
        var stitcher = new ScrollStitcher(Slice(page, 0, 64), ExplicitEdges() with { MinimumOverlapRows = 12 });
        for (int index = 1; index < 100; index++)
            Assert.Equal(ScrollAppendStatus.Appended, Append(stitcher, Slice(page, index * 7, 64)).Status);
        var result = Append(stitcher, Slice(page, 700, 64));
        Assert.Equal(ScrollAppendStatus.LimitExceeded, result.Status); Assert.Equal(100, result.AcceptedFrames);
        AssertFrame(Slice(page, 0, 757), stitcher.Export());
    }

    [Fact]
    public void CancellationPreservesTheLastCommittedImageAndAllowsRetry()
    {
        var page = Pattern(80, 260);
        var stitcher = new ScrollStitcher(Slice(page, 0, 120), ExplicitEdges());
        Assert.Equal(ScrollAppendStatus.Appended, Append(stitcher, Slice(page, 20, 120)).Status);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => stitcher.Append(Slice(page, 40, 120), cancellation.Token));
        AssertFrame(Slice(page, 0, 140), stitcher.Export());
        var retry = Append(stitcher, Slice(page, 40, 120));
        Assert.Equal(ScrollAppendStatus.Appended, retry.Status); Assert.Equal(20, retry.AddedRows); Assert.Equal(3, retry.AcceptedFrames);
    }

    [Fact]
    public void InputExportAndPreviewBuffersAreIndependentAndThumbnailContainsActualSampledPixels()
    {
        var page = Pattern(80, 240);
        var first = Slice(page, 0, 120);
        var next = Slice(page, 20, 120);
        var firstCopy = first.Bgra32.ToArray(); var nextCopy = next.Bgra32.ToArray();
        var stitcher = new ScrollStitcher(first, ExplicitEdges());
        Assert.Equal(ScrollAppendStatus.Appended, Append(stitcher, next).Status);
        Assert.Equal(firstCopy, first.Bgra32); Assert.Equal(nextCopy, next.Bgra32);
        Array.Clear(first.Bgra32); Array.Clear(next.Bgra32);
        var golden = Slice(page, 0, 140);
        AssertFrame(golden, stitcher.Export());
        var preview = stitcher.Preview(20, 30);
        Assert.Equal(17, preview.Width); Assert.Equal(30, preview.Height);
        for (int y = 0; y < preview.Height; y++)
        for (int x = 0; x < preview.Width; x++)
        {
            int sourceX = (int)((2L * x + 1) * golden.Width / (2L * preview.Width));
            int sourceY = (int)((2L * y + 1) * golden.Height / (2L * preview.Height));
            Assert.Equal(golden.Bgra32.AsSpan((sourceY * golden.Width + sourceX) * 4, 4).ToArray(),
                preview.Bgra32.AsSpan((y * preview.Width + x) * 4, 4).ToArray());
        }
        Array.Clear(preview.Bgra32); Array.Clear(stitcher.Export().Bgra32);
        AssertFrame(golden, stitcher.Export()); AssertFrame(golden, stitcher.Preview());
    }

    [Fact]
    public void InvalidBuffersAndOptionsCannotRelaxHardLimits()
    {
        Assert.Throws<ArgumentException>(() => new ScrollStitcher(new([], 16385, 1)));
        Assert.Throws<ArgumentException>(() => new ScrollStitcher(new(new byte[15], 2, 2)));
        var first = Pattern(80, 120);
        Assert.Throws<ArgumentException>(() => new ScrollStitcher(first, new() { FixedHeaderRows = 10 }));
        Assert.Throws<ArgumentException>(() => new ScrollStitcher(first, new() { MaximumFrames = 101 }));
        Assert.Throws<ArgumentException>(() => new ScrollStitcher(first, new() { MaximumOutputPixels = ScrollStitcher.PixelLimit + 1 }));
        Assert.Throws<ArgumentException>(() => new ScrollStitcher(first, new() { MaximumOutputHeight = 16385 }));
        var stitcher = new ScrollStitcher(first, ExplicitEdges());
        Assert.Throws<ArgumentException>(() => Append(stitcher, new(new byte[7], 1, 2)));
        AssertFrame(first, stitcher.Export());
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(18, false)]
    [InlineData(18, true)]
    public void TrackingExtendsBothEndsWithoutDuplicatingBodyOrEdges(int fixedRows, bool detect)
    {
        var page = Pattern(176,950);
        var head = Pattern(176, fixedRows, 55);
        var foot = Pattern(176, fixedRows, 101);
        ScrollFrame View(int start, int height = 192) =>
            Join(head, Slice(page,start,height - 2 * fixedRows), foot);
        var stitcher = new ScrollStitcher(View(275), detect ? null :
            new ScrollOptions { FixedHeaderRows=fixedRows, FixedFooterRows=fixedRows });
        ScrollAppendResult Track(int row) => stitcher.TrackViewport(View(row), TestContext.Current.CancellationToken);
        Assert.Equal(ScrollAppendStatus.Prepended, Track(223).Status);
        var old = Track(275);
        Assert.Equal(ScrollAppendStatus.Revisited, old.Status);
        Assert.Equal(2,old.AcceptedFrames); Assert.Equal(52,old.ViewTop);
        Assert.Equal(ScrollAppendStatus.Appended,Track(327).Status);
        Assert.Equal(ScrollAppendStatus.Appended,Track(379).Status);
        Assert.Equal(ScrollAppendStatus.Revisited,Track(327).Status);
        var last = Track(431);
        Assert.Equal(52,last.AddedRows); Assert.Equal(5,last.AcceptedFrames);
        Assert.Equal(View(223,400).Bgra32,stitcher.Export().Bgra32);
        Assert.Equal(ScrollAppendStatus.Reverted,stitcher.UndoLastAppend().Status);
        Assert.Equal(View(223,348).Bgra32,stitcher.Export().Bgra32);
        Assert.Equal(ScrollAppendStatus.Reverted,stitcher.UndoLastAppend().Status);
        Assert.Equal(View(223,296).Bgra32,stitcher.Export().Bgra32);
        stitcher.UndoLastAppend();
        stitcher.UndoLastAppend();
        Assert.Equal(View(275).Bgra32,stitcher.Export().Bgra32);
        Assert.False(stitcher.CanUndo);
    }

    [Fact]
    public void RevisitChecksPreviouslyStoredContentOutsideTheMostRecentFrame()
    {
        var page=Pattern(95,500);
        var s=new ScrollStitcher(Slice(page,30,120),new() { FixedHeaderRows=0, FixedFooterRows=0 });
        var ct=TestContext.Current.CancellationToken;
        Assert.Equal(ScrollAppendStatus.Appended, s.TrackViewport(Slice(page,100,120),ct).Status);
        var changed=Slice(page,60,120);
        changed.Bgra32[15] ^= 0x3c;
        Assert.Equal(ScrollAppendStatus.DynamicContent,s.TrackViewport(changed,ct).Status);
        Assert.Equal(Slice(page,30,190).Bgra32,s.Export().Bgra32);
        Assert.Equal(ScrollAppendStatus.Revisited,s.TrackViewport(Slice(page,60,120),ct).Status);
        Assert.Equal(ScrollAppendStatus.Prepended,s.TrackViewport(Slice(page,0,120),ct).Status);
        Assert.Equal(Slice(page,0,220).Bgra32,s.Export().Bgra32);
    }

    private static ScrollAppendResult Append(ScrollStitcher stitcher, ScrollFrame frame) => stitcher.Append(frame, TestContext.Current.CancellationToken);
    private static ScrollOptions ExplicitEdges(int header = 0, int footer = 0) => new() { FixedHeaderRows = header, FixedFooterRows = footer };
    private static void AssertFrame(ScrollFrame expected, ScrollFrame actual)
    {
        Assert.Equal(expected.Width, actual.Width); Assert.Equal(expected.Height, actual.Height); Assert.Equal(expected.Bgra32, actual.Bgra32);
    }
    private static ScrollFrame White(int width, int height) => new(Enumerable.Repeat((byte)255, width * height * 4).ToArray(), width, height);
    private static ScrollFrame Solid(int width, int height, byte red, byte green, byte blue, byte alpha = 255)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        { pixels[i] = blue; pixels[i + 1] = green; pixels[i + 2] = red; pixels[i + 3] = alpha; }
        return new(pixels, width, height);
    }
    private static ScrollFrame Pattern(int width, int height, int seed = 0)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int at = (y * width + x) * 4, row = y + seed;
            pixels[at] = (byte)((x * 13 + row * 29) % 251);
            pixels[at + 1] = (byte)((x * 7 + row * 11) % 253);
            pixels[at + 2] = (byte)(((row >> 4) + x * 3) % 255); pixels[at + 3] = 255;
        }
        return new(pixels, width, height);
    }
    private static ScrollFrame Slice(ScrollFrame image, int top, int height)
    {
        byte[] pixels = new byte[image.Width * height * 4];
        Buffer.BlockCopy(image.Bgra32, top * image.Width * 4, pixels, 0, pixels.Length);
        return new(pixels, image.Width, height);
    }
    private static ScrollFrame Join(params ScrollFrame[] images)
    {
        int width = images[0].Width, height = images.Sum(image => image.Height), offset = 0;
        byte[] pixels = new byte[width * height * 4];
        foreach (var image in images) { Assert.Equal(width, image.Width); Buffer.BlockCopy(image.Bgra32, 0, pixels, offset, image.Bgra32.Length); offset += image.Bgra32.Length; }
        return new(pixels, width, height);
    }

    private static ScrollFrame TextPage(int width, int height)
    {
        // An actual tiny bitmap font on a mostly white page, with changing row numbers. No random noise or screen reads.
        var glyphs = new Dictionary<char, string[]>
        {
            ['L'] = ["10000", "10000", "10000", "10000", "10000", "10000", "11111"],
            ['O'] = ["01110", "10001", "10001", "10001", "10001", "10001", "01110"],
            ['C'] = ["01111", "10000", "10000", "10000", "10000", "10000", "01111"],
            ['A'] = ["01110", "10001", "10001", "11111", "10001", "10001", "10001"],
            ['R'] = ["11110", "10001", "10001", "11110", "10100", "10010", "10001"],
            ['W'] = ["10001", "10001", "10001", "10101", "10101", "11011", "10001"],
            ['0'] = ["01110", "10001", "10011", "10101", "11001", "10001", "01110"],
            ['1'] = ["00100", "01100", "00100", "00100", "00100", "00100", "01110"],
            ['2'] = ["01110", "10001", "00001", "00010", "00100", "01000", "11111"],
            ['3'] = ["11110", "00001", "00001", "01110", "00001", "00001", "11110"],
            ['4'] = ["00010", "00110", "01010", "10010", "11111", "00010", "00010"],
            ['5'] = ["11111", "10000", "10000", "11110", "00001", "00001", "11110"],
            ['6'] = ["01110", "10000", "10000", "11110", "10001", "10001", "01110"],
            ['7'] = ["11111", "00001", "00010", "00100", "01000", "01000", "01000"],
            ['8'] = ["01110", "10001", "10001", "01110", "10001", "10001", "01110"],
            ['9'] = ["01110", "10001", "10001", "01111", "00001", "00001", "01110"]
        };
        var page = White(width, height);
        for (int line = 0; line * 18 + 11 < height; line++)
        {
            string text = $"LOCAL ROW {line:0000}";
            for (int character = 0; character < text.Length; character++)
            {
                if (!glyphs.TryGetValue(text[character], out var glyph)) continue;
                for (int y = 0; y < 7; y++)
                for (int x = 0; x < 5; x++)
                {
                    int px = 8 + character * 6 + x, py = line * 18 + 4 + y;
                    if (px >= width || glyph[y][x] != '1') continue;
                    int at = (py * width + px) * 4;
                    page.Bgra32[at] = page.Bgra32[at + 1] = page.Bgra32[at + 2] = 0;
                }
            }
        }
        return page;
    }
}
