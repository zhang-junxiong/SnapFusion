using System.Runtime.InteropServices;

namespace SnapFusion.Scroll;

/// <summary>
/// Lossless vertical stitching of stable captures. Sparse non-flat row evidence proposes translations;
/// every overlapping pixel must then agree. Ambiguity is a refusal, never a guessed seam.
/// This CPU work belongs in the isolated worker, not on the capture/UI thread.
/// </summary>
public sealed class ScrollStitcher
{
    public const int PixelLimit = 16_777_216;
    public const int DimensionLimit = 16_384;
    public const int FrameLimit = 100;
    private const int MaximumBucketRows = 64;
    private const int MaximumHypotheses = 4096;
    private const int MaximumCandidates = 256;
    private readonly object gate = new();
    private readonly ScrollOptions options;
    private readonly ScrollFrame initial;
    private readonly bool automaticEdges;
    private State state;
    private readonly List<State> undo = [];
    public bool CanUndo { get { lock (gate) return undo.Count != 0; } }
    private int appending;

    public ScrollStitcher(ScrollFrame initialFrame, ScrollOptions? options = null)
    {
        ValidateFrame(initialFrame);
        this.options = options ?? new ScrollOptions();
        ValidateOptions(this.options, initialFrame);
        automaticEdges = this.options.FixedHeaderRows is null;
        initial = Clone(initialFrame);
        state = new(initial, initial.Bgra32, initial.Height, 1,
            this.options.FixedHeaderRows ?? 0, this.options.FixedFooterRows ?? 0, EdgesEstablished: !automaticEdges);
    }

    /// <summary>Default auto-scroll remains forward only. Explicit manual tracking may grow either end.</summary>
    public ScrollAppendResult Append(ScrollFrame frame, CancellationToken cancellationToken = default) =>
        AppendCore(frame, false, cancellationToken);

    public ScrollAppendResult TrackViewport(ScrollFrame frame, CancellationToken cancellationToken = default) =>
        AppendCore(frame, true, cancellationToken);

    private ScrollAppendResult AppendCore(ScrollFrame frame, bool bidirectional, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref appending, 1, 0) != 0) return Result(ScrollAppendStatus.Busy);
        try
        {
            ValidateFrame(frame);
            State before;
            lock (gate) before = state;
            if (frame.Width != initial.Width || frame.Height != initial.Height) return Result(ScrollAppendStatus.FrameSizeChanged);
            if (before.AcceptedFrames >= options.MaximumFrames) return Result(ScrollAppendStatus.LimitExceeded);
            var next = Clone(frame);
            cancellationToken.ThrowIfCancellationRequested();
            if (before.Previous.Bgra32.AsSpan().SequenceEqual(next.Bgra32))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Result(ScrollAppendStatus.NoMovement, error: new(0, 0));
            }

            int header = before.HeaderRows, footer = before.FooterRows;
            if (automaticEdges && !before.EdgesEstablished)
            {
                (header, footer) = CommonEdges(before.Previous, next, cancellationToken);
                // Blank page margins are not evidence of a fixed bar. Keeping them in the overlap
                // avoids locking an accidental white run as chrome on an ordinary text page.
                int proposedBodyStart = header, proposedBodyHeight = frame.Height - header - footer;
                if (!HasEdgeTexture(initial, 0, header, cancellationToken) &&
                    !HasSolidColoredEdge(before.Previous, next, 0, header, proposedBodyStart, proposedBodyHeight, cancellationToken)) header = 0;
                if (!HasEdgeTexture(initial, frame.Height - footer, footer, cancellationToken) &&
                    !HasSolidColoredEdge(before.Previous, next, frame.Height - footer, footer, proposedBodyStart, proposedBodyHeight, cancellationToken)) footer = 0;
                // Large unchanged areas may be white page content rather than fixed chrome. Ask the user to specify.
                if (header > frame.Height / 3 || footer > frame.Height / 3 || frame.Height - header - footer < options.MinimumOverlapRows + 1)
                    return Result(ScrollAppendStatus.FixedEdgesUncertain);
            }
            else if (automaticEdges && (!RowsEqual(initial, next, 0, header) ||
                !RowsEqual(before.Previous, next, frame.Height - footer, footer)))
                return Result(ScrollAppendStatus.FixedEdgesChanged);

            int bodyHeight = frame.Height - header - footer;
            if (bodyHeight <= options.MinimumOverlapRows) return Result(ScrollAppendStatus.InsufficientTexture);
            var oldRows = DescribeRows(before.Previous, cancellationToken);
            var newRows = DescribeRows(next, cancellationToken);
            var hypotheses = FindCandidates(oldRows, newRows, header, bodyHeight, frame.Width, cancellationToken);
            if (hypotheses.TooMany) return Result(ScrollAppendStatus.AmbiguousOverlap);
            if (hypotheses.OldDistinct < 3 || hypotheses.NewDistinct < 3)
                return Result(ScrollAppendStatus.InsufficientTexture);

            var candidates = hypotheses.Candidates.Where(pair => pair.Value.IsMeaningful).ToArray();
            if (candidates.Length > MaximumCandidates) return Result(ScrollAppendStatus.AmbiguousOverlap);
            Alignment? exact = null;
            CandidateQuality? best = null;
            foreach (var pair in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var quality = InspectRows(oldRows, newRows, pair.Key, header, bodyHeight);
                if (quality.MismatchedRows == 0)
                {
                    // Check real pixels even after hashes agree; a hash is never an acceptance proof.
                    var measured = Compare(before.Previous, next, pair.Key, header, bodyHeight, cancellationToken);
                    if (measured.ChangedFraction == 0)
                    {
                        if (exact is not null) return Result(ScrollAppendStatus.AmbiguousOverlap, error: measured);
                        exact = pair.Key;
                    }
                }
                if (best is null || quality.TextureMatchRatio > best.Value.TextureMatchRatio ||
                    quality.TextureMatchRatio == best.Value.TextureMatchRatio && quality.MatchedTexturedRows > best.Value.MatchedTexturedRows)
                    best = quality;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (exact is not { } chosen)
            {
                if (best is { TextureMatchRatio: >= .55, MatchedTexturedRows: >= 4 } likely)
                    return Result(ScrollAppendStatus.DynamicContent,
                        error: Compare(before.Previous, next, likely.Alignment, header, bodyHeight, cancellationToken));
                return Result(hypotheses.OverflowedBuckets && candidates.Length == 0
                    ? ScrollAppendStatus.AmbiguousOverlap : ScrollAppendStatus.NoOverlap);
            }
            if (chosen.X != 0) return Result(ScrollAppendStatus.HorizontalShift, error: new(0, 0));
            if (chosen.Y < 0 && !bidirectional) return Result(ScrollAppendStatus.ReverseScroll, error: new(0, 0));
            if (chosen.Y == 0) return Result(ScrollAppendStatus.NoMovement, error: new(0, 0));

            // ViewTop is the body's position relative to the first stitched body row.
            // A reverse movement can simply revisit an interior region, or extend the top.
            int position = before.ViewTop + chosen.Y;
            int tail = before.Height - initial.Height;
            int above = Math.Max(0, -position);
            int below = Math.Max(0, position - tail);
            int added = above + below;
            int stride = checked(initial.Width * 4);
            // The previous viewport may cover only part of the known interval. Validate the
            // rest too, otherwise revisiting a changed row could silently corrupt the seam.
            if (added < Math.Abs(chosen.Y))
            {
                int overlap = checked((bodyHeight - added) * stride);
                var existing = before.Composed.AsSpan((header + Math.Max(0, position)) * stride, overlap);
                if (!existing.SequenceEqual(next.Bgra32.AsSpan((header + above) * stride, overlap)))
                    return Result(ScrollAppendStatus.DynamicContent);
            }
            if (added == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lock (gate) state = before with { Previous = next, ViewTop = position };
                return Result(ScrollAppendStatus.Revisited, error: new(0, 0));
            }
            long height = (long)before.Height + added;
            if (height > options.MaximumOutputHeight || height * initial.Width > options.MaximumOutputPixels)
                return Result(ScrollAppendStatus.LimitExceeded, error: new(0, 0));
            byte[] composed = GC.AllocateUninitializedArray<byte>(checked((int)height * stride));
            if (above > 0)
            {
                // Replace the top edge once. Keep all existing body pixels and the far footer.
                int topBytes = checked((header + above) * stride);
                Buffer.BlockCopy(next.Bgra32, 0, composed, 0, topBytes);
                Buffer.BlockCopy(before.Composed, header * stride, composed, topBytes, (before.Height - header) * stride);
            }
            else
            {
                int keepBytes = checked((before.Height - footer) * stride);
                Buffer.BlockCopy(before.Composed, 0, composed, 0, keepBytes);
                Buffer.BlockCopy(next.Bgra32, (next.Height - footer - below) * stride, composed, keepBytes, (below + footer) * stride);
            }
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                // Always retain the latest successful seam. Small manual frames can keep
                // additional chronological checkpoints within a bounded memory allowance.
                if (!bidirectional) undo.Clear();
                undo.Add(before);
                long retained = before.Cost;
                for (int i = undo.Count - 2; i >= 0; i--)
                {
                    retained += undo[i].Cost;
                    if (retained <= 48L * 1024 * 1024) continue;
                    undo.RemoveRange(0, i + 1);
                    break;
                }
                state = new(next, composed, (int)height, before.AcceptedFrames + 1, header, footer, true, Math.Max(0, position));
            }
            return Result(above > 0 ? ScrollAppendStatus.Prepended : ScrollAppendStatus.Appended, added, new(0, 0));
        }
        finally { Volatile.Write(ref appending, 0); }
    }

    /// <summary>Only new pixels create a checkpoint. Rejected or revisited frames leave undo untouched.</summary>
    public ScrollAppendResult UndoLastAppend()
    {
        if (Interlocked.CompareExchange(ref appending, 1, 0) != 0) return Result(ScrollAppendStatus.Busy);
        try
        {
            lock (gate)
            {
                if (undo.Count == 0) return Result(ScrollAppendStatus.NoMovement);
                state = undo[^1];
                undo.RemoveAt(undo.Count - 1);
                return Result(ScrollAppendStatus.Reverted);
            }
        }
        finally { Volatile.Write(ref appending, 0); }
    }

    public ScrollFrame Export()
    {
        lock (gate) return new(state.Composed.ToArray(), initial.Width, state.Height);
    }

    /// <summary>A real nearest-neighbor thumbnail, never enlarged; exported buffers are caller-owned.</summary>
    public ScrollFrame Preview(int maxWidth = 320, int maxHeight = 640)
    {
        if (maxWidth is < 1 or > DimensionLimit || maxHeight is < 1 or > DimensionLimit)
            throw new ArgumentOutOfRangeException(nameof(maxWidth));
        State snapshot;
        lock (gate) snapshot = state;
        double ratio = Math.Min(1, Math.Min(maxWidth / (double)initial.Width, maxHeight / (double)snapshot.Height));
        int width = Math.Max(1, (int)Math.Floor(initial.Width * ratio));
        int height = Math.Max(1, (int)Math.Floor(snapshot.Height * ratio));
        byte[] pixels = new byte[checked(width * height * 4)];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int sourceX = (int)((2L * x + 1) * initial.Width / (2L * width));
            int sourceY = (int)((2L * y + 1) * snapshot.Height / (2L * height));
            Buffer.BlockCopy(snapshot.Composed, (sourceY * initial.Width + sourceX) * 4, pixels, (y * width + x) * 4, 4);
        }
        return new(pixels, width, height);
    }

    private ScrollAppendResult Result(ScrollAppendStatus status, int added = 0, PixelError? error = null)
    {
        lock (gate) return new(status, added, state.HeaderRows, state.FooterRows, initial.Width, state.Height,
            state.AcceptedFrames, error?.MeanAbsoluteError, error?.ChangedFraction, state.ViewTop);
    }

    private static void ValidateFrame(ScrollFrame? frame)
    {
        if (frame is null || frame.Bgra32 is null || frame.Width is < 1 or > DimensionLimit || frame.Height is < 1 or > DimensionLimit ||
            (long)frame.Width * frame.Height > PixelLimit || frame.Bgra32.LongLength != (long)frame.Width * frame.Height * 4)
            throw new ArgumentException("拼接帧必须是有效的 BGRA32 图像，且不超过尺寸与像素上限。", nameof(frame));
    }

    private static void ValidateOptions(ScrollOptions options, ScrollFrame frame)
    {
        if (options.FixedHeaderRows.HasValue != options.FixedFooterRows.HasValue ||
            options.FixedHeaderRows is < 0 || options.FixedFooterRows is < 0 ||
            (long)(options.FixedHeaderRows ?? 0) + (options.FixedFooterRows ?? 0) >= frame.Height ||
            options.MinimumOverlapRows is < 4 or > DimensionLimit ||
            options.MaximumFrames is < 1 or > FrameLimit || options.MaximumOutputHeight < frame.Height ||
            options.MaximumOutputHeight > DimensionLimit || options.MaximumOutputPixels < (long)frame.Width * frame.Height ||
            options.MaximumOutputPixels > PixelLimit)
            throw new ArgumentException("拼接参数无效。固定头尾必须同时指定；输出上限只能下调。", nameof(options));
    }

    private static ScrollFrame Clone(ScrollFrame frame) => new(frame.Bgra32.ToArray(), frame.Width, frame.Height);

    private static (int Header, int Footer) CommonEdges(ScrollFrame previous, ScrollFrame current, CancellationToken token)
    {
        int header = 0, footer = 0;
        while (header < previous.Height && RowsEqual(previous, current, header, 1))
        { if ((header & 63) == 0) token.ThrowIfCancellationRequested(); header++; }
        while (footer < previous.Height - header && RowsEqual(previous, current, previous.Height - footer - 1, 1))
        { if ((footer & 63) == 0) token.ThrowIfCancellationRequested(); footer++; }
        return (header, footer);
    }

    private static bool RowsEqual(ScrollFrame first, ScrollFrame second, int start, int rows)
    {
        int stride = first.Width * 4;
        return first.Bgra32.AsSpan(start * stride, rows * stride).SequenceEqual(second.Bgra32.AsSpan(start * stride, rows * stride));
    }

    private static bool HasEdgeTexture(ScrollFrame frame, int start, int count, CancellationToken token)
    {
        var pixels = MemoryMarshal.Cast<byte, uint>(frame.Bgra32.AsSpan());
        int textured = 0;
        for (int y = start; y < start + count; y++)
        {
            if ((y & 31) == 0) token.ThrowIfCancellationRequested();
            var row = pixels.Slice(y * frame.Width, frame.Width);
            for (int x = 1; x < row.Length; x++)
                if (row[x] != row[0]) { textured++; break; }
            if (textured >= 2) return true;
        }
        return false;
    }

    // A clipped navigation bar can be entirely flat. Propose only an unchanged opaque chromatic
    // band with a visibly different body background in BOTH frames. White/gray margins and a
    // same-colored page background remain unsupported. This is never an acceptance proof:
    // the body must still yield one meaningful alignment and every overlap pixel must match.
    private static bool HasSolidColoredEdge(ScrollFrame previous, ScrollFrame current, int start, int count,
        int bodyStart, int bodyHeight, CancellationToken token)
    {
        if (count < 2 || bodyHeight < 1) return false;
        var oldPixels = MemoryMarshal.Cast<byte, uint>(previous.Bgra32.AsSpan());
        var newPixels = MemoryMarshal.Cast<byte, uint>(current.Bgra32.AsSpan());
        uint color = oldPixels[start * previous.Width];
        byte blue = (byte)color, green = (byte)(color >> 8), red = (byte)(color >> 16);
        if (color >> 24 != 255 || blue == green && green == red) return false;
        for (int y = start; y < start + count; y++)
        {
            if ((y & 31) == 0) token.ThrowIfCancellationRequested();
            foreach (uint pixel in oldPixels.Slice(y * previous.Width, previous.Width))
                if (pixel != color) return false;
        }
        for (int y = bodyStart; y < bodyStart + bodyHeight; y++)
        {
            if ((y & 31) == 0) token.ThrowIfCancellationRequested();
            int left = y * previous.Width, right = left + previous.Width - 1;
            if (oldPixels[left] == color || oldPixels[right] == color || newPixels[left] == color || newPixels[right] == color)
                return false;
        }
        return true;
    }

    private static RowFeature[] DescribeRows(ScrollFrame frame, CancellationToken token)
    {
        var pixels = MemoryMarshal.Cast<byte, uint>(frame.Bgra32.AsSpan());
        var rows = new RowFeature[frame.Height];
        for (int y = 0; y < frame.Height; y++)
        {
            if ((y & 31) == 0) token.ThrowIfCancellationRequested();
            var row = pixels.Slice(y * frame.Width, frame.Width);
            uint background = row[0];
            int left = -1, right = -1;
            ulong hash = 14695981039346656037;
            for (int x = 0; x < row.Length; x++)
            {
                hash = unchecked((hash ^ row[x]) * 1099511628211);
                if (row[x] != background) { if (left < 0) left = x; right = x; }
            }
            ulong contentHash = 14695981039346656037;
            if (left >= 0)
                for (int x = left; x <= right; x++) contentHash = unchecked((contentHash ^ row[x]) * 1099511628211);
            rows[y] = new(hash, contentHash, background, left, left < 0 ? 0 : right - left + 1);
        }
        return rows;
    }

    private CandidateSet FindCandidates(RowFeature[] previous, RowFeature[] current, int header, int bodyHeight, int width, CancellationToken token)
    {
        var fullRows = new Dictionary<ulong, List<int>>();
        var contents = new Dictionary<ContentKey, List<int>>();
        var oldDistinct = new HashSet<ulong>();
        var newDistinct = new HashSet<ulong>();
        bool overflowed = false;
        for (int y = header; y < header + bodyHeight; y++)
        {
            if (!previous[y].Textured) continue;
            oldDistinct.Add(previous[y].FullHash);
            Add(fullRows, previous[y].FullHash, y);
            Add(contents, previous[y].Content, y);
        }
        var hypotheses = new Dictionary<Alignment, Evidence>();
        int maximumDelta = bodyHeight - options.MinimumOverlapRows;
        for (int y = header; y < header + bodyHeight; y++)
        {
            if ((y & 31) == 0) token.ThrowIfCancellationRequested();
            var row = current[y];
            if (!row.Textured) continue;
            newDistinct.Add(row.FullHash);
            if (fullRows.TryGetValue(row.FullHash, out var exactRows) && exactRows.Count <= MaximumBucketRows)
                foreach (int oldY in exactRows) Vote(new(0, oldY - y), y, row.ContentHash);
            if (contents.TryGetValue(row.Content, out var contentRows) && contentRows.Count <= MaximumBucketRows)
                foreach (int oldY in contentRows)
                {
                    int deltaX = previous[oldY].FirstContent - row.FirstContent;
                    if (deltaX != 0 && Math.Abs(deltaX) <= width / 4) Vote(new(deltaX, oldY - y), y, row.ContentHash);
                }
            if (hypotheses.Count > MaximumHypotheses)
                return new(hypotheses, oldDistinct.Count, newDistinct.Count, true, overflowed);
        }
        return new(hypotheses, oldDistinct.Count, newDistinct.Count, false, overflowed);

        void Add<TKey>(Dictionary<TKey, List<int>> dictionary, TKey key, int y) where TKey : notnull
        {
            if (!dictionary.TryGetValue(key, out var bucket)) dictionary[key] = bucket = [];
            if (bucket.Count <= MaximumBucketRows) bucket.Add(y);
            if (bucket.Count > MaximumBucketRows) overflowed = true;
        }
        void Vote(Alignment alignment, int y, ulong hash)
        {
            if (Math.Abs(alignment.Y) > maximumDelta) return;
            if (!hypotheses.TryGetValue(alignment, out var evidence)) hypotheses[alignment] = evidence = new();
            evidence.Add(y, hash);
        }
    }

    private static CandidateQuality InspectRows(RowFeature[] previous, RowFeature[] current, Alignment alignment, int header, int bodyHeight)
    {
        int oldY = header + Math.Max(alignment.Y, 0), newY = header + Math.Max(-alignment.Y, 0);
        int overlap = bodyHeight - Math.Abs(alignment.Y);
        int mismatched = 0, textured = 0, matchedTextured = 0;
        for (int y = 0; y < overlap; y++)
        {
            var first = previous[oldY + y]; var second = current[newY + y];
            bool same = alignment.X == 0 ? first.FullHash == second.FullHash :
                first.Content == second.Content && (!first.Textured || first.FirstContent - second.FirstContent == alignment.X);
            if (!same) mismatched++;
            if (first.Textured || second.Textured) { textured++; if (same) matchedTextured++; }
        }
        return new(alignment, mismatched, matchedTextured, textured == 0 ? 0 : matchedTextured / (double)textured);
    }

    private static PixelError Compare(ScrollFrame previous, ScrollFrame current, Alignment alignment, int header, int bodyHeight, CancellationToken token)
    {
        int oldY = header + Math.Max(alignment.Y, 0), newY = header + Math.Max(-alignment.Y, 0);
        int oldX = Math.Max(alignment.X, 0), newX = Math.Max(-alignment.X, 0);
        int overlap = bodyHeight - Math.Abs(alignment.Y), width = previous.Width - Math.Abs(alignment.X);
        long absolute = 0, changed = 0;
        for (int y = 0; y < overlap; y++)
        {
            if ((y & 15) == 0) token.ThrowIfCancellationRequested();
            int first = ((oldY + y) * previous.Width + oldX) * 4;
            int second = ((newY + y) * current.Width + newX) * 4;
            for (int x = 0; x < width; x++)
            {
                int pixelError = 0;
                for (int channel = 0; channel < 4; channel++)
                    pixelError += Math.Abs(previous.Bgra32[first + x * 4 + channel] - current.Bgra32[second + x * 4 + channel]);
                absolute += pixelError;
                if (pixelError != 0) changed++;
            }
        }
        long pixels = (long)width * overlap;
        return new(absolute / (double)(pixels * 4), changed / (double)pixels);
    }

    private sealed record State(ScrollFrame Previous, byte[] Composed, int Height, int AcceptedFrames, int HeaderRows, int FooterRows, bool EdgesEstablished, int ViewTop = 0)
    {
        internal long Cost => Composed.LongLength + (ReferenceEquals(Composed, Previous.Bgra32) ? 0 : Previous.Bgra32.LongLength);
    }
    private readonly record struct Alignment(int X, int Y);
    private readonly record struct ContentKey(ulong Hash, uint Background, int Width);
    private readonly record struct RowFeature(ulong FullHash, ulong ContentHash, uint Background, int FirstContent, int ContentWidth)
    {
        public bool Textured => ContentWidth >= 2;
        public ContentKey Content => new(ContentHash, Background, ContentWidth);
    }
    private readonly record struct PixelError(double MeanAbsoluteError, double ChangedFraction);
    private readonly record struct CandidateQuality(Alignment Alignment, int MismatchedRows, int MatchedTexturedRows, double TextureMatchRatio);
    private sealed record CandidateSet(Dictionary<Alignment, Evidence> Candidates, int OldDistinct, int NewDistinct, bool TooMany, bool OverflowedBuckets);
    private sealed class Evidence
    {
        private int count, firstRow = int.MaxValue, lastRow = int.MinValue, distinct;
        private ulong firstHash, secondHash;
        public bool IsMeaningful => count >= 4 && distinct >= 3 && lastRow - firstRow >= 4;
        public void Add(int row, ulong hash)
        {
            count++; firstRow = Math.Min(firstRow, row); lastRow = Math.Max(lastRow, row);
            if (distinct == 0) { firstHash = hash; distinct = 1; }
            else if (distinct == 1 && hash != firstHash) { secondHash = hash; distinct = 2; }
            else if (distinct == 2 && hash != firstHash && hash != secondHash) distinct = 3;
        }
    }
}
