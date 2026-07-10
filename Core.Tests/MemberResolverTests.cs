using DailyReportAgent.Core.Members;
using Xunit;

namespace Core.Tests;

public class MemberResolverTests
{
    [Fact] // 中文名 → 全拼小写（组员日报：svn 名自动生成规则）
    public void ToPinyin_ChineseNames()
    {
        Assert.Equal("yutaoyuan", MemberResolver.ToPinyin("余涛源"));
        Assert.Equal("zhangsan", MemberResolver.ToPinyin("张三"));
        // 空白与边界
        Assert.Equal("", MemberResolver.ToPinyin(""));
        Assert.Equal("", MemberResolver.ToPinyin("   "));
        // 混合内容：非汉字字符透传（如英文名、数字后缀）
        Assert.Equal("zhangsan2", MemberResolver.ToPinyin("张三2"));
        Assert.Equal("tomli", MemberResolver.ToPinyin("Tom李"));
    }

    [Fact] // 解析优先级：显式 svn 名 > tb 名转拼音
    public void ResolveSvnName_Priority()
    {
        Assert.Equal("zs001", MemberResolver.ResolveSvnName("张三", "zs001"));   // 显式优先
        Assert.Equal("zhangsan", MemberResolver.ResolveSvnName("张三", ""));     // 空→拼音
        Assert.Equal("zhangsan", MemberResolver.ResolveSvnName("张三", "  "));   // 空白→拼音
        Assert.Equal("", MemberResolver.ResolveSvnName("", ""));                 // 都空→空（调用方校验）
    }

    [Fact] // 多值拆分：分隔符混用、去空、去重、保序
    public void SplitNames_Behavior()
    {
        Assert.Equal(new[] { "张三", "李四", "王五" }, MemberResolver.SplitNames("张三, 李四；王五"));
        Assert.Equal(new[] { "a", "b" }, MemberResolver.SplitNames("a、b、a"));   // 去重保序
        Assert.Empty(MemberResolver.SplitNames("  ,; "));
        Assert.Empty(MemberResolver.SplitNames(""));
    }

    [Fact] // 多组员：tb/svn 按位置对应；svn 缺位转拼音；svn 多出的作为纯 svn 组员
    public void ParseMembers_PositionalPairing()
    {
        // 两个 tb 名，第二个 svn 缺位 → 拼音
        var m = MemberResolver.ParseMembers("张三, 余涛源", "zs001");
        Assert.Equal(2, m.Count);
        Assert.Equal(("张三", "zs001"), m[0]);
        Assert.Equal(("余涛源", "yutaoyuan"), m[1]);

        // svn 名多于 tb 名 → 多出的是纯 svn 组员（tb 名为空）
        var extra = MemberResolver.ParseMembers("张三", "zs001, lisi");
        Assert.Equal(2, extra.Count);
        Assert.Equal(("", "lisi"), extra[1]);

        // 全空
        Assert.Empty(MemberResolver.ParseMembers("", ""));

        // 只有 svn 名
        var svnOnly = MemberResolver.ParseMembers("", "aa bb");
        Assert.Equal(2, svnOnly.Count);
        Assert.Equal(("", "aa"), svnOnly[0]);
    }
}
