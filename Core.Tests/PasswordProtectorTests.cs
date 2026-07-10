using DailyReportAgent.Core.Security;
using Xunit;

namespace DailyReportAgent.Core.Tests;

public class PasswordProtectorTests
{
    [Fact] // 往返：加密后可解回原文
    public void Protect_Unprotect_RoundTrip()
    {
        var stored = PasswordProtector.Protect("p@ssw0rd 中文");
        Assert.NotEqual("p@ssw0rd 中文", stored);
        Assert.Equal("p@ssw0rd 中文", PasswordProtector.Unprotect(stored));
    }

    [Fact] // 空串往返
    public void Protect_Empty_ReturnsEmpty()
    {
        Assert.Equal("", PasswordProtector.Protect(""));
        Assert.Equal("", PasswordProtector.Unprotect(""));
    }

    [Fact] // 损坏数据 → 空串（按"未设置密码"处理，不抛异常）
    public void Unprotect_Corrupted_ReturnsEmpty()
    {
        Assert.Equal("", PasswordProtector.Unprotect("dpapi:!!!notbase64!!!"));
        Assert.Equal("", PasswordProtector.Unprotect("b64:!!!notbase64!!!"));
        Assert.Equal("", PasswordProtector.Unprotect("unknown-prefix-data"));
    }
}
