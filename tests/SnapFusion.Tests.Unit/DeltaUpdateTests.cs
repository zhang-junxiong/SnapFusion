using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Unit;

public sealed class DeltaUpdateTests
{
    private const string From = "1.0.2-ux.19", To = "1.0.2-ux.20";
    private static readonly string FullName = $"SnapFusion-{To}-win-x64.zip";
    private static readonly string PatchName = DeltaArchive.Name(From,To);
    private const string Base = "https://github.com/" + GitHubUpdateClient.Repository + "/releases/download/v" + To + "/";

    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("changed")]
    [InlineData("invalid-hash")]
    [InlineData("invalid-payload")]
    [InlineData("wrong-target")]
    [InlineData("malformed")]
    [InlineData("escape")]
    [InlineData("missing-asset")]
    [InlineData("link")]
    [InlineData("wrong-version")]
    [InlineData("cancel")]
    public async Task OnlyExactReconstructionCanReplaceTheDownloadAndCancellationNeverRetries(string scenario)
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var folder = Path.Combine(Path.GetTempPath(),"SnapFusion-delta-" + Guid.NewGuid().ToString("N"));
        var app = Directory.CreateDirectory(Path.Combine(folder,"app")).FullName;
        string cache = Path.Combine(folder,"cache");
        try
        {
            byte[] plain = new byte[60000];
            new Random(1001).NextBytes(plain);
            var source = Path.Combine(app, "worker", "shared.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            if (scenario != "missing") await File.WriteAllBytesAsync(source,plain,token);
            using var zip = new MemoryStream();
            using (var archive = new ZipArchive(zip,ZipArchiveMode.Create,true))
            {
                using (var stable = archive.CreateEntry("worker/shared.dll").Open()) stable.Write(plain);
                using var changed = archive.CreateEntry("SnapFusion.dll").Open();
                changed.Write([1,2,3,4]);
            }
            var full = zip.ToArray();
            using var packed = new MemoryStream();
            var hash = DeltaArchive.Deflate(new MemoryStream(plain),packed,plain.Length,new byte[131072],token);
            int pos = full.AsSpan().IndexOf(packed.ToArray());
            Assert.True(pos > 0);
            using var delta = new MemoryStream();
            string path = scenario == "escape" ? "../startup.dll" : "worker/shared.dll";
            string zipHash = scenario == "wrong-target" ? new string('0',64) : Convert.ToHexString(SHA256.HashData(full));
            DeltaArchive.WriteHeader(delta,new(From,To,zipHash,full.Length,
                [new(path,pos,packed.Length,plain.Length,hash)]));
            delta.Write(full.AsSpan(0,pos));
            delta.Write(full.AsSpan(pos+(int)packed.Length));
            var patch = delta.ToArray();
            if (scenario == "changed") { plain[0] ^= 23; await File.WriteAllBytesAsync(source,plain,token); }
            if (scenario == "invalid-payload") patch[^1] ^= 1;
            if (scenario == "malformed") patch[7] = 0x7f;
            object Asset(string name,byte[] bytes,bool isPatch) => new
            {
                name, state="uploaded", size=bytes.Length,
                digest="sha256:"+(isPatch && scenario=="invalid-hash" ? new string('b',64) : Convert.ToHexString(SHA256.HashData(bytes))),
                browser_download_url=isPatch && scenario=="link" ? "https://example.invalid/file" : Base+name
            };
            string metadata=JsonSerializer.Serialize(new[] { new { tag_name="v"+To, draft=false, prerelease=true,
                assets=new[] { Asset(FullName,full,false),Asset(PatchName,patch,true) } } });
            var handler=new DownloadFixture(metadata,full,patch,scenario);
            using var http = new HttpClient(handler);
            using var client = new GitHubUpdateClient(http);
            var release=Assert.IsType<UpdatePackage>(await client.CheckAsync(
                scenario=="wrong-version" ? "1.0.2-ux.18" : From+"+local",true,token));
            bool eligible = scenario is not ("link" or "wrong-version");
            Assert.Equal(eligible,release.Delta is not null);
            var phases = new List<TransferStage>();
            var reporter = new TransferRecorder(p =>
            {
                phases.Add(p.Stage);
                Assert.InRange(p.Bytes,0,p.Total);
                if (scenario=="cancel" && p.Stage==TransferStage.Rebuilding) cancellation.Cancel();
            });
            if (scenario=="cancel")
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    client.DownloadBestAsync(release,cache,app,reporter,cancellation.Token));
                Assert.Equal(0,handler.FullRequests);
                Assert.Null(await GitHubUpdateClient.FindCachedPackageAsync(release,cache,token));
            }
            else
            {
                var output=await client.DownloadBestAsync(release,cache,app,reporter,token);
                Assert.Equal(full,await File.ReadAllBytesAsync(output,token));
                Assert.Equal(output,await GitHubUpdateClient.FindCachedPackageAsync(release,cache,token));
                Assert.Equal(scenario=="valid" ? 0 : 1,handler.FullRequests);
                Assert.Contains(scenario=="valid" ? TransferStage.Rebuilding : eligible ? TransferStage.Fallback : TransferStage.Full,phases);
            }
            Assert.Equal(eligible ? 1 : 0,handler.PatchRequests);
            Assert.False(File.Exists(Path.Combine(folder,"startup.dll")));
            if (File.Exists(source)) Assert.Equal(plain,await File.ReadAllBytesAsync(source,token));
            Assert.Empty(Directory.EnumerateFiles(cache,"*.partial",SearchOption.AllDirectories));
            Assert.Empty(Directory.EnumerateFiles(cache,"*.sfd",SearchOption.AllDirectories));
        }
        finally { Directory.Delete(folder,true); }
    }

    private sealed class TransferRecorder(Action<UpdateTransfer> report) : IProgress<UpdateTransfer>
    {
        public void Report(UpdateTransfer value) => report(value);
    }

    private sealed class DownloadFixture(string json, byte[] full, byte[] delta, string scenario) : HttpMessageHandler
    {
        internal int FullRequests, PatchRequests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.RequestUri!.Host=="api.github.com")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(json) });
            Assert.Null(request.Headers.Authorization);
            bool patch=request.RequestUri.AbsoluteUri==Base+PatchName;
            if (patch)
            {
                PatchRequests++;
                if(scenario=="missing-asset") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            else { Assert.Equal(Base+FullName,request.RequestUri.AbsoluteUri); FullRequests++; }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){ Content=new ByteArrayContent(patch ? delta : full) });
        }
    }
}
