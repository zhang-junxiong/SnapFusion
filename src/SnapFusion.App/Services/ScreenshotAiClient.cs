using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SnapFusion.App.Services;

internal enum ScreenshotAiTask { DefectDraft, Compare, Translate, Table }

/// <summary>Only confirmed final-composition PNGs or explicitly selected OCR text are valid here.</summary>
internal sealed record ScreenshotAiInput(ScreenshotAiTask Task, byte[]? CurrentPng = null, byte[]? BeforePng = null, string? Text = null)
{
    internal TranslationTarget Target { get; init; }
    public override string ToString() => $"Screenshot AI input ({Task})";
}

internal sealed class ScreenshotAiClient
{
    internal const string DefaultModel = "gpt-4.1-mini";
    internal const int MaxImageBytes = 8 * 1024 * 1024, MaxCombinedImageBytes = 14 * 1024 * 1024, MaxTextChars = 16000;
    private const int MaxResponseBytes = 1024 * 1024;
    private static readonly HttpClient Shared = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient http;
    private readonly TimeSpan deadline;
    internal ScreenshotAiClient() : this(Shared, TimeSpan.FromSeconds(90)) { }
    internal ScreenshotAiClient(HttpClient http, TimeSpan deadline) { this.http = http; this.deadline = deadline; }

    internal async Task<string> RunAsync(ScreenshotAiInput input, string apiKey, string model, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length > 4096 || apiKey.Any(c => c < '!' || c > '~'))
            throw new InvalidOperationException("请在设置里输入有效的 OpenAI API Key。");
        if (string.IsNullOrEmpty(model) || model.Length > 160 || !model.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or ':' or '_'))
            throw new InvalidOperationException("OpenAI 模型名称无效，请检查设置。");
        ValidateScope(input);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(deadline);
        try
        {
            var prepared = await Task.Run(() => ScreenshotAiFormat.Build(input, model, limit.Token), limit.Token).ConfigureAwait(false);
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/responses");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            req.Content = new ByteArrayContent(prepared.Body);
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            using var response = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw ForStatus(response.StatusCode);
            if (response.Content.Headers.ContentLength > MaxResponseBytes) throw Malformed();
            using var buffer = new MemoryStream();
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            var chunk = new byte[16 * 1024];
            int count;
            while ((count = await stream.ReadAsync(chunk, limit.Token).ConfigureAwait(false)) != 0)
            {
                if (buffer.Length + count > MaxResponseBytes) throw Malformed();
                buffer.Write(chunk, 0, count);
            }
            limit.Token.ThrowIfCancellationRequested();
            using var doc = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
            string payload = OutputText(doc.RootElement);
            using var fields = JsonDocument.Parse(payload);
            return ScreenshotAiFormat.Render(input, fields.RootElement, prepared.Translation);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new InvalidOperationException("OpenAI 请求超时，未自动重发。"); }
        catch (HttpRequestException) { throw new InvalidOperationException("无法连接 OpenAI，请检查网络后重试。"); }
        catch (IOException) { throw new InvalidOperationException("读取 OpenAI 响应失败，未自动重发。"); }
        catch (JsonException) { throw Malformed(); }
    }

    private static void ValidateScope(ScreenshotAiInput i)
    {
        if (i.Text is { Length: > MaxTextChars }) throw new InvalidOperationException("文字超过 16,000 字，请缩小选区。");
        if (i.Task switch
        {
            ScreenshotAiTask.DefectDraft => i.CurrentPng is null || i.BeforePng is not null,
            ScreenshotAiTask.Compare => i.CurrentPng is null || i.BeforePng is null || i.Text is not null,
            ScreenshotAiTask.Translate => string.IsNullOrWhiteSpace(i.Text) || i.CurrentPng is not null || i.BeforePng is not null,
            ScreenshotAiTask.Table => i.CurrentPng is null || i.BeforePng is not null || i.Text is not null,
            _ => true
        }) throw new InvalidOperationException("所选内容与 AI 操作不符，请重新选择。");
        CheckImage(i.CurrentPng); CheckImage(i.BeforePng);
        if ((i.CurrentPng?.Length ?? 0L) + (i.BeforePng?.Length ?? 0L) > MaxCombinedImageBytes)
            throw new InvalidOperationException("两张图片合计超过 14 MiB，请缩小选区。");
    }

    private static void CheckImage(byte[]? image)
    {
        if (image is null) return;
        if (image.Length > MaxImageBytes) throw new InvalidOperationException("单张图片超过 8 MiB，请缩小选区。");
        if (image.Length < 33 || !image.AsSpan(0,8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10})
            || !image.AsSpan(8,8).SequenceEqual(new byte[] {0,0,0,13,73,72,68,82}))
            throw new InvalidOperationException("AI 图片必须为选区导出的 PNG。");
        uint w = BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(16)), h = BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(20));
        if (w is 0 or > 16384 || h is 0 or > 16384 || (long)w*h > 32_000_000)
            throw new InvalidOperationException("图片尺寸不在支持范围内，请缩小选区。");
    }

    internal static InvalidOperationException Malformed() => new("OpenAI 未返回可用的完整结果，请重试或切换模型。");
    private static InvalidOperationException ForStatus(HttpStatusCode code) => new(code switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "OpenAI 拒绝访问，请检查 API Key 和模型权限。",
        HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity => "OpenAI 无法处理请求，请检查模型是否支持图片输入及结构化输出。",
        HttpStatusCode.TooManyRequests => "OpenAI 请求受限，请检查 API 额度或稍后再试。",
        HttpStatusCode.RequestEntityTooLarge => "OpenAI 不接受当前图片大小，请缩小选区。",
        _ => $"OpenAI 请求失败（HTTP {(int)code}），未自动重发。"
    });

    private static string OutputText(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("status", out var status) ||
            status.ValueKind != JsonValueKind.String || status.GetString() != "completed" ||
            !root.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Array) throw Malformed();
        var text = new StringBuilder();
        foreach (var item in output.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("type", out var kind) ||
                kind.ValueKind != JsonValueKind.String || kind.GetString() != "message" ||
                !item.TryGetProperty("role", out var role) || role.ValueKind != JsonValueKind.String || role.GetString() != "assistant" ||
                !item.TryGetProperty("content", out var blocks) || blocks.ValueKind != JsonValueKind.Array) continue;
            foreach (var block in blocks.EnumerateArray())
            {
                if (block.ValueKind != JsonValueKind.Object || !block.TryGetProperty("type", out var t) || t.ValueKind != JsonValueKind.String) continue;
                if (t.GetString() == "refusal") throw new InvalidOperationException("模型未提供这个结果，可修改选区或取消。");
                if (t.GetString() == "output_text" && block.TryGetProperty("text", out var txt) && txt.ValueKind == JsonValueKind.String)
                    text.Append(txt.GetString());
            }
        }
        if (text.Length == 0) throw Malformed();
        return text.ToString();
    }
}
