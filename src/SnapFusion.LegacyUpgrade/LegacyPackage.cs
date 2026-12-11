using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using SnapFusion.Infrastructure;

namespace SnapFusion.LegacyUpgrade;

internal static class LegacyPackage
{
    internal const string Version = "1.0.2-ux.8";
    internal static readonly UpdateVersion TargetVersion = UpdateVersion.Parse(Version)!;

    internal static UpdatePackage Read()
    {
        var metadata = typeof(LegacyPackage).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal);
        string hash = metadata.GetValueOrDefault("TargetZipSha256") ?? "";
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit) ||
            !long.TryParse(metadata.GetValueOrDefault("TargetZipBytes"), NumberStyles.None,
                CultureInfo.InvariantCulture, out long size) || size <= 0 || size > GitHubUpdateClient.MaximumPackageBytes)
            throw new InvalidDataException("升级工具缺少目标版本信息，请重新下载升级工具。");
        string name = $"SnapFusion-{Version}-win-x64.zip";
        return new UpdatePackage(Version, name,
            new Uri($"{GitHubUpdateClient.ReleasesUrl}/download/v{Version}/{name}"), hash, size, "", true);
    }

    internal static async Task<string?> FindLocalAsync(UpdatePackage package, string launcherDirectory,
        string cacheDirectory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var adjacent = new FileInfo(Path.Combine(launcherDirectory, package.AssetName));
        try
        {
            if (adjacent.Exists && adjacent.Length == package.Size &&
                !adjacent.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                await using var stream = adjacent.OpenRead();
                var digest = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
                if (Convert.ToHexString(digest).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
                    return adjacent.FullName;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        return await GitHubUpdateClient.FindCachedPackageAsync(package, cacheDirectory, token).ConfigureAwait(false);
    }
}
