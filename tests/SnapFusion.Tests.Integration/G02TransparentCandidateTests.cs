using System.IO;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;

namespace SnapFusion.Tests.Integration;

/// <summary>只对已知全局 alpha=0 的顶层窗口穿透候选；半透明/不透明/仅颜色键模式保持前景候选。</summary>
public sealed class G02TransparentCandidateTests
{
    [Theory]
    [InlineData(0, false, true)]
    [InlineData(128, false, false)]
    [InlineData(255, false, false)]
    [InlineData(0, true, false)]
    public async Task LayeredTopLevelCandidateSkipsOnlyKnownZeroGlobalAlpha(int alpha, bool colorKeyOnly, bool expectBack)
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, directory) = G02TestSupport.CreateEvidenceDirectory($"transparent-candidate-{alpha}-{colorKeyOnly}");
        string[] arguments = colorKeyOnly
            ? ["--g02-transparent", $"--g02-alpha={alpha}", "--g02-colorkey-only"]
            : ["--g02-transparent", $"--g02-alpha={alpha}"];
        using var process = G02TestSupport.StartFixture(arguments);
        nint front = 0;
        try
        {
            var fixture = await G02TestSupport.ReadFixtureJsonAsync(process, ct);
            Assert.Equal("transparent", fixture.GetProperty("mode").GetString());
            var back = (nint)fixture.GetProperty("back").GetProperty("handle").GetInt64();
            front = (nint)fixture.GetProperty("front").GetProperty("handle").GetInt64();
            var point = new PixelPoint(fixture.GetProperty("point").GetProperty("x").GetInt32(),
                fixture.GetProperty("point").GetProperty("y").GetInt32());
            await G02TestSupport.EnsureOwnedTopWindowAsync(front, point, process.Id, ct);
            var hit = G02TestSupport.WindowFromPoint(new G02TestSupport.NativePoint { X = point.X, Y = point.Y });
            var found = new Win32WindowLocator().FindCandidates(point);
            var expected = expectBack ? back : front;
            // Persist a failed baseline as well as successful observations.
            G02TestSupport.WriteJson(Path.Combine(directory, "transparent-candidate.json"), new
            {
                stage = "G02", kind = "分层顶层窗口候选", alpha, colorKeyOnly, expectBack,
                point, front = front.ToInt64(), back = back.ToInt64(),
                windowFromPoint = hit.ToInt64(), expected = expected.ToInt64(),
                candidateHandles = found.Select(c => c.Handle.ToInt64()).ToArray(),
                limitation = "仅全局 alpha；未验证子窗口、UpdateLayeredWindow 逐像素 alpha、非矩形区域或跨平台矩阵。"
            });
            Assert.Equal(expected, hit);
            var candidate = Assert.Single(found);
            Assert.Equal(expected, candidate.Handle);
            Assert.True(candidate.Bounds.Contains(point));
        }
        finally { G02TestSupport.EmergencyCleanup(process, front); }
    }
}
