using System.IO.Compression;
using System.Security.Cryptography;
using SnapFusion.Scroll;

namespace SnapFusion.Tests.Unit;

/// <summary>
/// Exact BGRA captures of the project's own local HTML page/container fixtures in Edge.
/// Sources: G06B/dev-20261109-01-browser and dev-20261109-02-div, frames/step-0.png and step-1.png.
/// The 31 KiB embedded gzip fixtures are independent of artifact directories, Edge and the desktop.
/// Both captures are 824x580, contain a clipped 19-row #123456 navigation bar, and move by 400 rows.
/// </summary>
public sealed class ScrollBrowserFrameRegressionTests
{
    [Theory]
    [InlineData("page", "A9AB4D6C16078B14C4E2247E2784B1A1985952CB4BFDF33D90E3E56FB9502B54", "D0F9F4317866E25D081029A7D0CF593606777F265CD368DB3232A670AED1738C")]
    [InlineData("div", "BF079ACDA20D0099760896EFF3C4D7732002B888C6C2C18FFD873D7CB3D94A1C", "DE1F1FD45A7A1AEABD0DCD2A99B72DA9F9016FF4C65A8FB9D6D2E58C92A84AEE")]
    public void RecordedBrowserFramesStitchWithZeroToleranceAndNoLostOrDuplicatedRows(string fixture, string firstHash, string nextHash)
    {
        const int width = 824, height = 580, header = 19, movement = 400, stride = width * 4;
        byte[] first = Load($"edge-{fixture}-first.bgra.gz", firstHash);
        byte[] next = Load($"edge-{fixture}-next.bgra.gz", nextHash);
        Assert.True(first.AsSpan((header + movement) * stride, (height - header - movement) * stride)
            .SequenceEqual(next.AsSpan(header * stride, (height - header - movement) * stride)));
        Assert.False(first.AsSpan((header + movement - 1) * stride, 160 * stride).SequenceEqual(next.AsSpan(header * stride, 160 * stride)));
        Assert.False(first.AsSpan((header + movement + 1) * stride, 160 * stride).SequenceEqual(next.AsSpan(header * stride, 160 * stride)));

        var stitcher = new ScrollStitcher(new ScrollFrame(first, width, height));
        var result = stitcher.Append(new ScrollFrame(next, width, height), TestContext.Current.CancellationToken);
        Assert.Equal(ScrollAppendStatus.Appended, result.Status);
        Assert.Equal(movement, result.AddedRows); Assert.Equal(header, result.HeaderRows); Assert.Equal(0, result.FooterRows);
        Assert.Equal(0d, result.MeanAbsoluteError); Assert.Equal(0d, result.ChangedPixelFraction);
        byte[] expected = new byte[(height + movement) * stride];
        first.CopyTo(expected, 0);
        Buffer.BlockCopy(next, (height - movement) * stride, expected, first.Length, movement * stride);
        ScrollFrame actual = stitcher.Export();
        Assert.Equal(height + movement, actual.Height); Assert.Equal(expected, actual.Bgra32);
    }

    private static byte[] Load(string name, string expectedHash)
    {
        using Stream resource = typeof(ScrollBrowserFrameRegressionTests).Assembly.GetManifestResourceStream(
            $"SnapFusion.Tests.Unit.Fixtures.Scroll.{name}") ?? throw new InvalidDataException("Missing recorded scroll fixture.");
        using var gzip = new GZipStream(resource, CompressionMode.Decompress);
        byte[] bytes = new byte[824 * 580 * 4];
        gzip.ReadExactly(bytes);
        Assert.Equal(-1, gzip.ReadByte());
        Assert.Equal(expectedHash, Convert.ToHexString(SHA256.HashData(bytes)));
        return bytes;
    }
}
