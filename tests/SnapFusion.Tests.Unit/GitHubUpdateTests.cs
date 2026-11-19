using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Unit;

public sealed class GitHubUpdateTests
{
    [Theory]
    [InlineData("1.0.1", "1.0.0", 1)]
    [InlineData("1.0.1", "1.0.1-rc.1", 1)]
    [InlineData("1.0.1-ux.10", "1.0.1-ux.2", 1)]
    [InlineData("1.0.1-rc.1", "1.0.1-ux.1", -1)]
    [InlineData("v1.0.1+hash", "1.0.1", 0)]
    [InlineData("1.0.1-1", "1.0.1-beta", -1)]
    public void VersionsUseSemanticOrdering(string left, string right, int order) =>
        Assert.Equal(order, Math.Sign(UpdateVersion.Parse(left)!.CompareTo(UpdateVersion.Parse(right))));

    [Theory]
    [InlineData("../1.0.0")]
    [InlineData("1.0")]
    [InlineData("01.0.0")]
    [InlineData("1.0.0-rc..1")]
    [InlineData("1.0.0-01")]
    [InlineData("1.0.0/evil")]
    public void MalformedVersionsAreRejected(string value) => Assert.Null(UpdateVersion.Parse(value));

    [Fact]
    public async Task StableAndPreviewChannelsIgnoreDraftsAndPreventDowngrades()
    {
        using var handler = new Handler(_ => Json(new[] { Release("2.0.0", draft: true), Release("1.2.0-rc.2", preview: true), Release("1.1.0") }));
        using var http = new HttpClient(handler); using var client = new GitHubUpdateClient(http);
        Assert.Equal("1.1.0", (await client.CheckAsync("1.0.0", false, TestContext.Current.CancellationToken))!.Version);
        Assert.Equal("1.2.0-rc.2", (await client.CheckAsync("1.0.0", true, TestContext.Current.CancellationToken))!.Version);
        Assert.Null(await client.CheckAsync("1.2.0", true, TestContext.Current.CancellationToken));
        Assert.All(handler.Requests, request => Assert.DoesNotContain("Authorization", request));
    }

    [Theory]
    [InlineData("http://github.com/zhang-junxiong/SnapFusion-Releases/releases/download/v1.1.0/SnapFusion-1.1.0-win-x64.zip")]
    [InlineData("https://evil.example/SnapFusion-1.1.0-win-x64.zip")]
    [InlineData("https://github.com/other/repository/releases/download/v1.1.0/SnapFusion-1.1.0-win-x64.zip")]
    public async Task UntrustedDownloadUrlsAreRejected(string url)
    {
        using var handler = new Handler(_ => Json(new[] { Release("1.1.0", url: url) }));
        using var http = new HttpClient(handler); using var client = new GitHubUpdateClient(http);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.CheckAsync("1.0.0", false, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MalformedAssetSizeIsReportedAsInvalidUpdateData()
    {
        string json = JsonSerializer.Serialize(new[] { Release("1.1.0") }).Replace("\"size\":4", "\"size\":\"invalid\"");
        using var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent(json) });
        using var http = new HttpClient(handler); using var client = new GitHubUpdateClient(http);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.CheckAsync("1.0.0", false, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DownloadIsStreamedVerifiedAndExistingFilesArePreserved()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SnapFusion-update-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory); string existing = Path.Combine(directory, "keep.txt"); await File.WriteAllTextAsync(existing, "unchanged", TestContext.Current.CancellationToken);
        byte[] bytes = Encoding.UTF8.GetBytes("owned package fixture");
        using var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        using var http = new HttpClient(handler); using var client = new GitHubUpdateClient(http);
        try
        {
            string result = await client.DownloadAsync(Package(bytes), directory, null, TestContext.Current.CancellationToken);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(result, TestContext.Current.CancellationToken)); Assert.EndsWith(".zip", result);
            Assert.Equal("unchanged", await File.ReadAllTextAsync(existing, TestContext.Current.CancellationToken));
            Assert.Empty(Directory.GetFiles(directory, "*.partial", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BadHashOrLengthLeavesNoPackage(bool hash)
    {
        string directory = Path.Combine(Path.GetTempPath(), "SnapFusion-update-tests", Guid.NewGuid().ToString("N"));
        byte[] bytes = [1, 2, 3, 4];
        using var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        using var http = new HttpClient(handler); using var client = new GitHubUpdateClient(http);
        try
        {
            var package = hash ? Package(bytes) with { Sha256 = new string('0', 64) } : Package(bytes) with { Size = 8 };
            await Assert.ThrowsAsync<InvalidDataException>(() => client.DownloadAsync(package, directory, null, TestContext.Current.CancellationToken));
            Assert.Empty(Directory.GetFiles(directory, "*", SearchOption.AllDirectories));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task DownloadCancellationRemovesPartialAndDoesNotModifyInstalledFiles()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SnapFusion-update-tests", Guid.NewGuid().ToString("N"));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var handler = new Handler(_ => { cancellation.Cancel(); return new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }; });
        using var http = new HttpClient(handler); using var client = new GitHubUpdateClient(http);
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.DownloadAsync(Package([1, 2, 3]), directory, null, cancellation.Token));
            Assert.Empty(Directory.GetFiles(directory, "*", SearchOption.AllDirectories));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task RedirectToNonGithubHostIsRejectedBeforeTheSecondRequest()
    {
        string directory = Path.Combine(Path.GetTempPath(), "SnapFusion-update-tests", Guid.NewGuid().ToString("N"));
        using var handler = new Handler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new("https://evil.example/package.zip"); return response;
        });
        using var http = new HttpClient(handler); using var client = new GitHubUpdateClient(http);
        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => client.DownloadAsync(Package([1, 2, 3]), directory, null, TestContext.Current.CancellationToken));
            Assert.Single(handler.Requests);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static UpdatePackage Package(byte[] bytes) => new("1.1.0", "SnapFusion-1.1.0-win-x64.zip",
        new($"https://github.com/{GitHubUpdateClient.Repository}/releases/download/v1.1.0/SnapFusion-1.1.0-win-x64.zip"),
        Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length, "Owned fixture", false);

    private static object Release(string version, bool preview = false, bool draft = false, string? url = null) => new
    {
        tag_name = "v" + version, prerelease = preview, draft, body = "Owned release notes",
        assets = new[] { new { name = $"SnapFusion-{version}-win-x64.zip", state = "uploaded", size = 4,
            digest = "sha256:" + new string('a', 64), browser_download_url = url ?? $"https://github.com/{GitHubUpdateClient.Repository}/releases/download/v{version}/SnapFusion-{version}-win-x64.zip" } }
    };
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.ToString()); return Task.FromResult(respond(request));
        }
    }
}
