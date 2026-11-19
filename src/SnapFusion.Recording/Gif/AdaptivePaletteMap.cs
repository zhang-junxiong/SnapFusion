namespace SnapFusion.Recording.Gif;

// Bounded exact nearest-color lookup. A balanced 256-point tree avoids scanning the palette per pixel.
internal sealed class AdaptivePaletteMap
{
    private readonly Point[] points = new Point[256];
    private readonly byte[] axes = new byte[256];
    private readonly uint[] keys = new uint[32768];
    private readonly byte[] values = new byte[32768];
    private static readonly IComparer<Point>[] Comparers = Enumerable.Range(0, 3)
        .Select(axis => Comparer<Point>.Create((a, b) => a.Channel(axis).CompareTo(b.Channel(axis)))).ToArray();

    internal void Map(uint[] colors, int count, byte[] bgra, byte[] indexed, CancellationToken token)
    {
        for (int i = 0; i < count; i++) points[i] = new((byte)(colors[i] >> 16), (byte)(colors[i] >> 8), (byte)colors[i], (byte)i);
        Build(0, count, 0); Array.Clear(keys);
        for (int i = 0; i < indexed.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            int offset = i * 4, r = bgra[offset + 2], g = bgra[offset + 1], b = bgra[offset];
            uint color = 0xff000000u | (uint)r << 16 | (uint)g << 8 | (uint)b;
            int slot = (int)(unchecked(color * 2654435761u) >> 17);
            if (keys[slot] != color)
            {
                int distance = int.MaxValue; byte nearest = 0;
                Find(r, g, b, 0, count, ref distance, ref nearest);
                keys[slot] = color; values[slot] = nearest;
            }
            indexed[i] = values[slot];
        }
    }
    private void Build(int start, int count, int depth)
    {
        if (count == 0) return;
        int axis = depth % 3, left = count / 2, middle = start + left;
        Array.Sort(points, start, count, Comparers[axis]); axes[middle] = (byte)axis;
        Build(start, left, depth + 1); Build(middle + 1, count - left - 1, depth + 1);
    }
    private void Find(int r, int g, int b, int start, int count, ref int best, ref byte index)
    {
        if (count == 0 || best == 0) return;
        int left = count / 2, middle = start + left, right = count - left - 1;
        Point point = points[middle]; int dr = r - point.R, dg = g - point.G, db = b - point.B;
        int distance = dr * dr + dg * dg + db * db;
        if (distance < best) { best = distance; index = point.Index; }
        int delta = axes[middle] switch { 0 => dr, 1 => dg, _ => db };
        if (delta < 0)
        {
            Find(r, g, b, start, left, ref best, ref index);
            if (delta * delta < best) Find(r, g, b, middle + 1, right, ref best, ref index);
        }
        else
        {
            Find(r, g, b, middle + 1, right, ref best, ref index);
            if (delta * delta < best) Find(r, g, b, start, left, ref best, ref index);
        }
    }
    private readonly record struct Point(byte R, byte G, byte B, byte Index)
    { internal int Channel(int axis) => axis switch { 0 => R, 1 => G, _ => B }; }
}
