using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DailyReportAgent.Core.Models;
using DailyReportAgent.Core.Vault;

namespace DailyReportAgent.Core.Push;

public record PushResult(bool Success, string? ErrMsg);

/// <summary>钉钉推送（多目标版）：目标由调用方传入；前置检查 → 请求 → 判定 → 状态回写。</summary>
public class DingTalkPusher
{
    public const string AppendixMarker = "## 附：原始提交";

    private readonly VaultWriter _vault;
    private readonly HttpClient _http;

    public DingTalkPusher(VaultWriter vault, HttpClient? http = null)
    {
        _vault = vault;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    }

    public async Task<PushResult> PushAsync(DateOnly date, AppConfig.DingTalkTarget target, CancellationToken ct = default)
    {
        // 前置条件 1：文件存在且可解析
        var doc = _vault.Load(date);
        if (doc is null) return new PushResult(false, "report file missing or corrupted");

        // 前置条件 2：幂等，sent 永不重推
        if (doc.Status == ReportStatus.Sent) return new PushResult(false, "already sent");

        var text = ExtractPushText(doc.Body);
        var result = await SendAsync(target, $"日报 {date:yyyy-MM-dd}", text, ct);

        // 状态回写
        if (result.Success)
            _vault.UpdateStatus(date, ReportStatus.Sent, DateTime.Now);
        else if (result.ErrMsg != "already sent")
            _vault.UpdateStatus(date, ReportStatus.Failed, null);

        return result;
    }

    /// <summary>发送任意 markdown 消息（供「测试推送」复用，不涉及状态机）。</summary>
    public async Task<PushResult> SendAsync(AppConfig.DingTalkTarget target, string title, string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(target.Webhook) || string.IsNullOrWhiteSpace(target.Secret))
            return new PushResult(false, "target not configured");

        var payload = new
        {
            msgtype = "markdown",
            markdown = new { title, text }
        };

        try
        {
            var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var url = DingTalkSigner.BuildUrl(target.Webhook, ts, target.Secret);

            using var content = new StringContent(JsonSerializer.Serialize(
                payload, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
                Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            using var resp = await _http.PostAsync(url, content, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
                return new PushResult(false, $"HTTP {(int)resp.StatusCode}");

            using var json = JsonDocument.Parse(body);
            var errcode = json.RootElement.TryGetProperty("errcode", out var ec) ? ec.GetInt32() : -1;
            if (errcode == 0) return new PushResult(true, null);

            var errmsg = json.RootElement.TryGetProperty("errmsg", out var em) ? em.GetString() : "unknown";
            return new PushResult(false, errmsg);
        }
        catch (Exception ex)
        {
            return new PushResult(false, ex.Message);
        }
    }

    internal static string ExtractPushText(string body)
    {
        var idx = body.IndexOf(AppendixMarker, StringComparison.Ordinal);
        return ToDingTalkMarkdown((idx < 0 ? body : body[..idx]).TrimEnd());
    }

    /// <summary>
    /// 钉钉 markdown 只把空行当分段，单换行和行尾双空格都会被吞（实测）。
    /// 每个非空行独立成段（\n\n 连接）。纯确定性转换，不改动文字内容。
    /// </summary>
    public static string ToDingTalkMarkdown(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.TrimEnd())
            .Where(l => l.Length > 0);
        return string.Join("\n\n", lines);
    }
}
