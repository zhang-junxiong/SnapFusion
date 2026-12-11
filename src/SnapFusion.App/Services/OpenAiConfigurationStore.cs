using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SnapFusion.App.Services;

// Never expose the key in object formatting, settings exports, telemetry or the clipboard.
internal sealed class OpenAiUserConfiguration(string apiKey, string model)
{
    internal string ApiKey { get; } = apiKey;
    internal string Model { get; } = model;
    public override string ToString() => "OpenAI configuration (credential hidden)";
}

/// <summary>Local, per-profile configuration. Only the key is sensitive; it is always protected before any disk write.</summary>
internal sealed class OpenAiConfigurationStore
{
    internal const string DefaultModel = ScreenshotAiClient.DefaultModel;
    private const int MaximumFileBytes = 24 * 1024;
    private const int MaximumCiphertextBytes = 12 * 1024;
    private static readonly byte[] Context = "SnapFusion/OpenAI/credentials/v1"u8.ToArray();
    private readonly string path;

    internal OpenAiConfigurationStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        path = Path.Combine(Path.GetFullPath(dataDirectory), "credentials", "openai.user");
    }

    internal static OpenAiConfigurationStore ForCurrentUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnapFusion"));

    internal bool IsConfigured => File.Exists(path);
    internal string? ReadModel() => ReadEnvelope()?.Model;

    internal OpenAiUserConfiguration? Read()
    {
        var saved = ReadEnvelope();
        if (saved is null) return null;
        try
        {
            var plain = ProtectedData.Unprotect(saved.ProtectedKey, Context, DataProtectionScope.CurrentUser);
            try
            {
                var key = Encoding.ASCII.GetString(plain);
                if (!ValidKey(key)) throw new InvalidDataException("本机的 AI 密钥无效，请重新保存。");
                return new(key, saved.Model);
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (CryptographicException)
        {
            throw new InvalidDataException("当前 Windows 用户无法解锁 AI 密钥，请重新保存。");
        }
    }

    internal void Save(string apiKey, string model)
    {
        if (!ValidKey(apiKey)) throw new ArgumentException("请输入有效的 API Key，不能包含空白或换行。", nameof(apiKey));
        ValidateModel(model);
        var plain = Encoding.ASCII.GetBytes(apiKey);
        try
        {
            var cipher = ProtectedData.Protect(plain, Context, DataProtectionScope.CurrentUser);
            Write(new(1, model, cipher));
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal void UpdateModel(string model)
    {
        ValidateModel(model);
        var saved = ReadEnvelope() ?? throw new InvalidOperationException("请先输入 API Key。");
        Write(saved with { Model = model });
    }

    internal void Remove()
    {
        // File.Delete succeeds for an absent file but throws if its directory is absent.
        try { File.Delete(path); } catch (DirectoryNotFoundException) { }
    }

    private static bool ValidKey(string? value) => value is { Length: >= 1 and <= 4096 } &&
        value.All(c => c is >= '!' and <= '~');

    private static void ValidateModel(string model)
    {
        if (string.IsNullOrEmpty(model) || model.Length > 150 || !char.IsAsciiLetterOrDigit(model[0]) ||
            !model.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':'))
            throw new ArgumentException("请输入有效的 OpenAI 模型名称。", nameof(model));
    }

    private sealed record Envelope(int Version, string Model, byte[] ProtectedKey);

    private Envelope? ReadEnvelope()
    {
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length is < 1 or > MaximumFileBytes) throw new InvalidDataException("本机 AI 配置无效，请重新保存。");
            var envelope = JsonSerializer.Deserialize<Envelope>(input);
            if (envelope is not { Version: 1, ProtectedKey.Length: > 0 and < MaximumCiphertextBytes })
                throw new InvalidDataException("本机 AI 配置无效，请重新保存。");
            ValidateModel(envelope.Model);
            return envelope;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            throw new InvalidDataException("本机 AI 配置无效，请重新保存。");
        }
    }

    private void Write(Envelope value)
    {
        var dir = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = Path.Combine(dir.FullName, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
