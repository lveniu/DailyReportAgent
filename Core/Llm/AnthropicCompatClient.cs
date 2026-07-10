using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace DailyReportAgent.Core.Llm;

/// <summary>
/// Anthropic Messages API 兼容客户端（适配智谱 BigModel 的 /api/anthropic 端点）。
/// POST {baseUrl}/v1/messages，鉴权头 x-api-key + anthropic-version。
/// </summary>
public class AnthropicCompatClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly AppConfig.LlmConfig _cfg;

    public AnthropicCompatClient(AppConfig.LlmConfig cfg, HttpClient? http = null)
    {
        _cfg = cfg;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
    }

    /// <summary>过载/限流类状态码：自动退避重试（覆盖智谱 529 overloaded、429 限流、5xx 抖动）。</summary>
    internal static bool IsTransient(int statusCode) =>
        statusCode is 429 or 500 or 502 or 503 or 529;

    /// <summary>重试次数上限（不含首次）；退避 2s/5s/10s。</summary>
    internal const int MaxRetries = 3;
    private static readonly int[] BackoffSeconds = { 2, 5, 10 };

    public async Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        var url = _cfg.BaseUrl.TrimEnd('/') + "/v1/messages";

        var payload = new
        {
            model = _cfg.Model,
            max_tokens = 2048,
            system = systemPrompt,
            messages = new[]
            {
                new { role = "user", content = userPrompt }
            }
        };
        var json = JsonSerializer.Serialize(payload);

        HttpResponseMessage resp = null!;
        string body = "";
        for (var attempt = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Add("x-api-key", _cfg.ApiKey);
            req.Headers.Add("anthropic-version", "2023-06-01");
            req.Content = new StringContent(json, Encoding.UTF8);
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            resp?.Dispose();
            resp = await _http.SendAsync(req, ct);
            body = await resp.Content.ReadAsStringAsync(ct);

            if (resp.IsSuccessStatusCode) break;
            if (attempt >= MaxRetries || !IsTransient((int)resp.StatusCode))
            {
                resp.Dispose();
                throw new HttpRequestException($"LLM HTTP {(int)resp.StatusCode}: {Truncate(body, 300)}" +
                    (attempt > 0 ? $"（已重试 {attempt} 次）" : ""));
            }
            await Task.Delay(TimeSpan.FromSeconds(BackoffSeconds[Math.Min(attempt, BackoffSeconds.Length - 1)]), ct);
        }
        resp.Dispose();

        // Anthropic 响应结构：{"content":[{"type":"text","text":"..."}], ...}
        using var doc = JsonDocument.Parse(body);
        var sb = new StringBuilder();
        if (doc.RootElement.TryGetProperty("content", out var contentArr) && contentArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in contentArr.EnumerateArray())
            {
                if (block.TryGetProperty("type", out var t) && t.GetString() == "text"
                    && block.TryGetProperty("text", out var txt))
                    sb.Append(txt.GetString());
            }
        }

        var text = sb.ToString();
        if (string.IsNullOrWhiteSpace(text))
            throw new HttpRequestException("LLM returned empty content: " + Truncate(body, 300));
        return text;
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n];
}
