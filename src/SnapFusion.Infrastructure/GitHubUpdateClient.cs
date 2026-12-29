using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SnapFusion.Infrastructure;

public sealed record UpdatePackage(string Version, string AssetName, Uri DownloadUrl, string Sha256,
    long Size, string Notes, bool IsPrerelease)
{
    public UpdateDelta? Delta { get; init; }
}

public sealed record UpdateDelta(string From, string AssetName, Uri DownloadUrl, string Sha256, long Size);
public enum TransferStage { Full, Delta, Rebuilding, Fallback }
public readonly record struct UpdateTransfer(TransferStage Stage, long Bytes, long Total);

/// <summary>Explicit, anonymous update requests only. No application data or credentials leave the device.</summary>
public sealed class GitHubUpdateClient : IDisposable
{
    public const string Repository = "zhang-junxiong/SnapFusion-Releases";
    public const string ReleasesUrl = "https://github.com/" + Repository + "/releases";
    public const long MaximumPackageBytes = 600L * 1024 * 1024;
    private readonly HttpClient client;
    private readonly bool ownsClient;

    public GitHubUpdateClient(HttpClient? client = null)
    {
        ownsClient = client is null;
        this.client = client ?? new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(15)
        }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task<UpdatePackage?> CheckAsync(string currentVersion, bool includePrerelease, CancellationToken token)
    {
        var current = UpdateVersion.Parse(currentVersion) ?? throw new ArgumentException("Invalid current version.", nameof(currentVersion));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await SendAsync(new Uri($"https://api.github.com/repos/{Repository}/releases?per_page=30"), false, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var bounded = new MemoryStream();
        byte[] buffer = new byte[8192];
        int count;
        while ((count = await body.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
        {
            if (bounded.Length + count > 2 * 1024 * 1024) throw new InvalidDataException("Release metadata is too large.");
            bounded.Write(buffer, 0, count);
        }
        using var document = JsonDocument.Parse(bounded.ToArray());
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Invalid release metadata.");
        UpdatePackage? result = null; UpdateVersion? resultVersion = null; bool invalidCandidate = false;
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid release entry.");
            if (Flag(release, "draft")) continue;
            string tag = Text(release, "tag_name");
            var version = UpdateVersion.Parse(tag);
            bool preview = Flag(release, "prerelease") || version?.Prerelease.Length > 0;
            if (version is null || version.CompareTo(current) <= 0 || preview && !includePrerelease) continue;
            if (resultVersion is not null && version.CompareTo(resultVersion) <= 0) continue;
            string name = $"SnapFusion-{version}-win-x64.zip";
            if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) { invalidCandidate = true; continue; }
            UpdatePackage? candidate = null;
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object) continue;
                if (Text(asset, "name") != name || Text(asset, "state") != "uploaded") continue;
                string digest = Text(asset, "digest");
                if (!digest.StartsWith("sha256:", StringComparison.Ordinal) || !asset.TryGetProperty("size", out var size) ||
                    size.ValueKind != JsonValueKind.Number || !size.TryGetInt64(out long bytes) ||
                    !Uri.TryCreate(Text(asset, "browser_download_url"), UriKind.Absolute, out var uri)) continue;
                candidate = new(version.ToString(), name, uri, digest[7..], bytes, Text(release, "body"), preview);
                try { Validate(candidate); }
                catch (InvalidDataException) { candidate = null; }
                if (candidate is not null) break;
            }
            if (candidate is null) { invalidCandidate = true; continue; }
            var delta = FindDelta(assets, current.ToString(), candidate);
            result = candidate with { Delta = delta }; resultVersion = version;
        }
        if (result is null && invalidCandidate) throw new InvalidDataException("A newer release has no valid Windows package and SHA256 digest.");
        return result;
    }

    public static async Task<string?> FindCachedPackageAsync(UpdatePackage package, string directory, CancellationToken token)
    {
        Validate(package);
        var root = new DirectoryInfo(directory);
        if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        try
        {
            foreach (var folder in root.EnumerateDirectories("*", options))
            {
                token.ThrowIfCancellationRequested();
                if (!Guid.TryParseExact(folder.Name, "N", out _)) continue;
                var file = new FileInfo(Path.Combine(folder.FullName, package.AssetName));
                try
                {
                    if (!file.Exists || file.Length != package.Size || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    await using var stream = file.OpenRead();
                    string hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
                    if (hash.Equals(package.Sha256, StringComparison.OrdinalIgnoreCase)) return file.FullName;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception error) when (error is DirectoryNotFoundException or UnauthorizedAccessException) { }
        return null;
    }

    public Task<string> DownloadAsync(UpdatePackage package, string directory, IProgress<double>? progress, CancellationToken token)
    {
        Validate(package);
        return DownloadFileAsync(package, directory, bytes => progress?.Report(bytes / (double)package.Size), token);
    }

    private static UpdateDelta? FindDelta(JsonElement assets, string from, UpdatePackage target)
    {
        string name = DeltaArchive.Name(from, target.Version);
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object || Text(asset, "name") != name || Text(asset, "state") != "uploaded" ||
                !asset.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number ||
                !size.TryGetInt64(out long length) || length <= 0 || length >= target.Size ||
                !Uri.TryCreate(Text(asset, "browser_download_url"), UriKind.Absolute, out var uri)) continue;
            string digest = Text(asset, "digest");
            if (!digest.StartsWith("sha256:",StringComparison.Ordinal)) continue;
            var delta = new UpdateDelta(from,name,uri,digest[7..],length);
            try { _ = ValidateDelta(target, delta); return delta; }
            catch (InvalidDataException) { /* An optional malformed asset cannot block a valid full ZIP. */ }
        }
        return null;
    }

    private static UpdatePackage ValidateDelta(UpdatePackage target, UpdateDelta delta)
    {
        var source = UpdateVersion.Parse(delta.From);
        if (source is null || source.ToString() != delta.From || source.CompareTo(UpdateVersion.Parse(target.Version)) >= 0 ||
            delta.Size >= target.Size) throw new InvalidDataException("Invalid source version or delta size.");
        var asset = new UpdatePackage(target.Version,delta.AssetName,delta.DownloadUrl,delta.Sha256,delta.Size,"",target.IsPrerelease);
        Validate(asset, DeltaArchive.Name(delta.From, target.Version));
        return asset;
    }

    public async Task<string> DownloadBestAsync(UpdatePackage target, string directory, string applicationDirectory,
        IProgress<UpdateTransfer>? progress, CancellationToken token)
    {
        Validate(target);
        token.ThrowIfCancellationRequested();
        if (target.Delta is { } delta)
        {
            string? patch = null;
            bool complete = false;
            try
            {
                var asset = ValidateDelta(target, delta);
                progress?.Report(new(TransferStage.Delta, 0, delta.Size));
                patch = await DownloadFileAsync(asset, directory, n =>
                    progress?.Report(new(TransferStage.Delta, n, delta.Size)), token).ConfigureAwait(false);
                var path = Path.Combine(Path.GetDirectoryName(patch)!,target.AssetName);
                int last = -1;
                await Task.Run(() => DeltaArchive.Rebuild(patch, applicationDirectory, path + ".partial", target, delta.From, token, bytes =>
                {
                    int percent = (int)(bytes * 100 / target.Size);
                    if (last == percent) return;
                    last = percent;
                    progress?.Report(new(TransferStage.Rebuilding, bytes, target.Size));
                }), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                File.Move(path + ".partial", path);
                complete = true;
                return path;
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException or
                    OperationCanceledException or ArgumentException or NotSupportedException)
            {
                // A mismatched installation or an unavailable patch is recoverable. Never
                // retry on user cancellation, and never install the partial reconstruction.
            }
            finally
            {
                if (patch is not null)
                {
                    try
                    {
                        string folder = Path.GetDirectoryName(patch)!;
                        InPlaceUpdate.EnsureRegularPath(folder);
                        File.Delete(patch);
                        if (!complete)
                        {
                            File.Delete(Path.Combine(folder, target.AssetName + ".partial"));
                            Directory.Delete(folder);
                        }
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { }
                }
            }
        }
        token.ThrowIfCancellationRequested();
        var stage = target.Delta is null ? TransferStage.Full : TransferStage.Fallback;
        progress?.Report(new(stage, 0, target.Size));
        return await DownloadFileAsync(target,directory,n => progress?.Report(new(stage,n,target.Size)), token).ConfigureAwait(false);
    }

    private async Task<string> DownloadFileAsync(UpdatePackage package, string directory, Action<long> report, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromMinutes(15));
        token = timeout.Token;
        string destination = Path.Combine(Path.GetFullPath(directory), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(destination);
        string final = Path.Combine(destination, package.AssetName), partial = final + ".partial";
        try
        {
            using var response = await SendAsync(package.DownloadUrl, true, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is { } length && length != package.Size)
                throw new InvalidDataException("Package length differs from the release metadata.");
            await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[65536]; long total = 0; int count; int lastPercent = -1;
                while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    total += count;
                    if (total > package.Size) throw new InvalidDataException("Package is larger than expected.");
                    hash.AppendData(buffer, 0, count); await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    int percent = (int)(total * 100 / package.Size);
                    if (percent != lastPercent) { lastPercent = percent; report(total); }
                }
                if (total != package.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Package SHA256 or length validation failed.");
                await file.FlushAsync(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested(); File.Move(partial, final);
            return final;
        }
        catch
        {
            // Only remove this invocation's incomplete file; never touch installed versions or user data.
            try { File.Delete(partial); Directory.Delete(destination); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(Uri uri, bool download, CancellationToken token)
    {
        for (int redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("SnapFusion-Updater/1.0");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(download ? "application/octet-stream" : "application/vnd.github+json"));
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            Uri? location = response.Headers.Location;
            response.Dispose();
            if (!download || redirects >= 3 || location is null) throw new InvalidDataException("Unexpected update redirect.");
            uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
            if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length > 0 ||
                uri.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException("Unexpected update download host.");
        }
    }

    private static void Validate(UpdatePackage package, string? deltaName = null)
    {
        var version = UpdateVersion.Parse(package.Version);
        string expected = deltaName ?? $"SnapFusion-{version}-win-x64.zip";
        if (version is null || package.AssetName != expected || package.Size <= 0 || package.Size > MaximumPackageBytes ||
            !Regex.IsMatch(package.Sha256, "^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
            throw new InvalidDataException("Invalid update package.");
        var uri = package.DownloadUrl;
        string prefix = $"/{Repository}/releases/download/";
        string[] parts = uri.AbsolutePath.Split('/');
        if (uri.Scheme != "https" || uri.Host != "github.com" || !uri.IsDefaultPort || uri.UserInfo.Length > 0 ||
            uri.Query.Length > 0 || uri.Fragment.Length > 0 || !uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal) ||
            parts.Length != 7 || UpdateVersion.Parse(parts[5]) != version || parts[6] != expected)
            throw new InvalidDataException("The download is not an asset of the configured repository.");
    }

    private static string Text(JsonElement node, string key) => node.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static bool Flag(JsonElement node, string key) => node.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
    public void Dispose() { if (ownsClient) client.Dispose(); }
}
