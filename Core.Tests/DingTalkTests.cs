using System.Net;
using System.Text;
using DailyReportAgent.Core;
using DailyReportAgent.Core.Models;
using DailyReportAgent.Core.Push;
using DailyReportAgent.Core.Vault;
using Xunit;

namespace DailyReportAgent.Core.Tests;

/// <summary>钉钉推送（多目标版）：加签、判定分支、幂等。</summary>
public class DingTalkTests : IDisposable
{
    private readonly string _vault = Path.Combine(Path.GetTempPath(), "dra-ding-" + Guid.NewGuid().ToString("N"));
    private VaultWriter Writer => new(_vault, "日报");
    private static readonly DateOnly D = new(2026, 7, 3);
    private static readonly AppConfig.DingTalkTarget Target = new()
    {
        Name = "测试群", Webhook = "https://x/robot/send?access_token=t", Secret = "s"
    };

    public DingTalkTests() => Directory.CreateDirectory(_vault);
    public void Dispose() => Directory.Delete(_vault, true);

    // ---- 加签纯函数 ----

    [Fact]
    public void Sign_Deterministic_UrlEncoded()
    {
        var sign1 = DingTalkSigner.Sign(1719999999000, "SECabc123");
        var sign2 = DingTalkSigner.Sign(1719999999000, "SECabc123");
        Assert.Equal(sign1, sign2);
        Assert.DoesNotContain("+", sign1);
        Assert.DoesNotContain("/", sign1);
        var url = DingTalkSigner.BuildUrl("https://oapi.dingtalk.com/robot/send?access_token=t", 1719999999000, "SECabc123");
        Assert.Contains("&timestamp=1719999999000&sign=", url);
    }

    // ---- 打桩 ----

    private class StubHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Body = """{"errcode":0,"errmsg":"ok"}""";
        public string? CapturedRequestBody;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            CapturedRequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(Status)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json")
            };
        }
    }

    private DingTalkPusher Pusher(StubHandler handler) => new(Writer, new HttpClient(handler));

    private void SeedReport(ReportStatus status)
    {
        var doc = new ReportDocument
        {
            Date = D, TodayCommits = 1, WeekCommits = 1, CollectFailed = new List<string>(),
            Body = "【今日】\n\n1【需求】X-1 摘要 【进行中】\n\n【需协调/预警】无\n\n## 附：原始提交（本周范围)\n### a (1)\n- r1 m"
        };
        Writer.Save(doc);
        if (status != ReportStatus.Draft) Writer.UpdateStatus(D, status, status == ReportStatus.Sent ? DateTime.Now : null);
    }

    [Fact] // errcode=0 → sent + sent_at；推送内容不含附录
    public async Task Push_Success_SetsSent()
    {
        SeedReport(ReportStatus.Draft);
        var handler = new StubHandler();
        var r = await Pusher(handler).PushAsync(D, Target);
        Assert.True(r.Success);
        var doc = Writer.Load(D);
        Assert.Equal(ReportStatus.Sent, doc!.Status);
        Assert.NotNull(doc.SentAt);
        Assert.DoesNotContain("附：原始提交", handler.CapturedRequestBody);
        Assert.Contains("今日", handler.CapturedRequestBody);
    }

    [Fact] // errcode!=0 → failed + errmsg
    public async Task Push_ErrCode_SetsFailed()
    {
        SeedReport(ReportStatus.Draft);
        var handler = new StubHandler { Body = """{"errcode":310000,"errmsg":"sign not match"}""" };
        var r = await Pusher(handler).PushAsync(D, Target);
        Assert.False(r.Success);
        Assert.Equal("sign not match", r.ErrMsg);
        Assert.Equal(ReportStatus.Failed, Writer.Load(D)!.Status);
    }

    [Fact] // HTTP 非 200 → failed
    public async Task Push_HttpError_SetsFailed()
    {
        SeedReport(ReportStatus.Draft);
        var handler = new StubHandler { Status = HttpStatusCode.InternalServerError };
        var r = await Pusher(handler).PushAsync(D, Target);
        Assert.False(r.Success);
        Assert.Equal(ReportStatus.Failed, Writer.Load(D)!.Status);
    }

    [Fact] // 幂等：sent → 零 HTTP 请求
    public async Task Push_AlreadySent_NoHttpCall()
    {
        SeedReport(ReportStatus.Sent);
        var handler = new StubHandler();
        var r = await Pusher(handler).PushAsync(D, Target);
        Assert.False(r.Success);
        Assert.Equal("already sent", r.ErrMsg);
        Assert.Equal(0, handler.Calls);
    }

    [Fact] // failed 状态允许重试
    public async Task Push_FailedState_CanRetry()
    {
        SeedReport(ReportStatus.Failed);
        var handler = new StubHandler();
        var r = await Pusher(handler).PushAsync(D, Target);
        Assert.True(r.Success);
        Assert.Equal(ReportStatus.Sent, Writer.Load(D)!.Status);
    }

    [Fact] // 文件缺失 → 失败且零请求
    public async Task Push_MissingFile_Fails()
    {
        var handler = new StubHandler();
        var r = await Pusher(handler).PushAsync(D, Target);
        Assert.False(r.Success);
        Assert.Equal(0, handler.Calls);
    }

    [Fact] // 目标未配置 → 直接失败，零请求（SendAsync 前置检查）
    public async Task Send_UnconfiguredTarget_Fails()
    {
        var handler = new StubHandler();
        var r = await Pusher(handler).SendAsync(new AppConfig.DingTalkTarget(), "t", "x");
        Assert.False(r.Success);
        Assert.Equal(0, handler.Calls);
    }

    [Fact] // SendAsync 测试消息：不涉及状态机
    public async Task Send_TestMessage_NoStateChange()
    {
        var handler = new StubHandler();
        var r = await Pusher(handler).SendAsync(Target, "测试", "hello");
        Assert.True(r.Success);
        Assert.Equal(1, handler.Calls);
        Assert.Null(Writer.Load(D)); // 未创建任何文件
    }

    [Fact] // ExtractPushText：附录截断 + 钉钉分段转换
    public void ExtractPushText_CutsAppendix()
    {
        var body = "正文部分\n\n## 附：原始提交（本周范围）\n### a (1)\n- r1 m";
        Assert.Equal("正文部分", DingTalkPusher.ExtractPushText(body));
    }

    [Fact] // 钉钉 markdown 仅空行分段（硬换行双空格实测也被吞）：每个非空行独立成段
    public void ToDingTalkMarkdown_ParagraphPerLine()
    {
        var text = "【今日】\n\n1【需求】A-1 x 【进行中】\n2【需求】B-2 y 【完成】";
        var expected = "【今日】\n\n1【需求】A-1 x 【进行中】\n\n2【需求】B-2 y 【完成】";
        Assert.Equal(expected, DingTalkPusher.ToDingTalkMarkdown(text));

        // CRLF 归一化 + 行尾空白清理 + 多空行合并
        Assert.Equal("a\n\nb", DingTalkPusher.ToDingTalkMarkdown("a  \r\n\n\nb"));
    }
}
