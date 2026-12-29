namespace SnapFusion.Scroll;

/// <summary>Packed, top-down BGRA32 pixels. Do not mutate the supplied buffer until the call returns.</summary>
public sealed record ScrollFrame(byte[] Bgra32, int Width, int Height);

public sealed record ScrollOptions
{
    /// <summary>Both null selects conservative automatic detection; supply both (including zero) for explicit edges.</summary>
    public int? FixedHeaderRows { get; init; }
    public int? FixedFooterRows { get; init; }
    public int MinimumOverlapRows { get; init; } = 24;
    public int MaximumFrames { get; init; } = 100;
    public int MaximumOutputPixels { get; init; } = 16_777_216;
    public int MaximumOutputHeight { get; init; } = 16_384;
}

public enum ScrollAppendStatus
{
    Appended, NoMovement, AmbiguousOverlap, InsufficientTexture, NoOverlap,
    ReverseScroll, HorizontalShift, DynamicContent, FixedEdgesUncertain,
    FixedEdgesChanged, FrameSizeChanged, LimitExceeded, Busy, Reverted, Prepended, Revisited
}

/// <summary>
/// Dimensions/edge counts always describe the retained result, including after refusal.
/// Error is an actual BGRA channel mean absolute difference (0..255) and fraction of changed pixels (0..1)
/// for the tested alignment, never a confidence probability. Null means no alignment was measured.
/// </summary>
public sealed record ScrollAppendResult(ScrollAppendStatus Status, int AddedRows, int HeaderRows, int FooterRows,
    int Width, int Height, int AcceptedFrames, double? MeanAbsoluteError = null, double? ChangedPixelFraction = null, int ViewTop = 0);
