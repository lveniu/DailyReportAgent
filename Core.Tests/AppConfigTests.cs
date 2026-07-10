using DailyReportAgent.Core;
using Xunit;

namespace DailyReportAgent.Core.Tests;

/// <summary>SPEC §2 行为契约表逐行覆盖。</summary>
public class AppConfigTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dra-test-" + Guid.NewGuid().ToString("N"));
    private string CfgPath => Path.Combine(_dir, "config.json");

    public AppConfigTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact] // 行 1：文件不存在 → 生成模板
    public void Load_MissingFile_CreatesTemplate()
    {
        var r = AppConfig.Load(CfgPath);
        Assert.Equal(AppConfig.LoadState.CreatedTemplate, r.State);
        Assert.True(File.Exists(CfgPath));
        Assert.Equal("日报", r.Config.ReportDir);
        Assert.Equal(30, r.Config.Svn.TimeoutSeconds);
    }

    [Fact] // 行 2：JSON 损坏 → Corrupted 且不覆盖原文件
    public void Load_CorruptJson_ReportsCorrupted_DoesNotOverwrite()
    {
        File.WriteAllText(CfgPath, "{ not valid json !!");
        var before = File.ReadAllText(CfgPath);
        var r = AppConfig.Load(CfgPath);
        Assert.Equal(AppConfig.LoadState.Corrupted, r.State);
        Assert.Equal(before, File.ReadAllText(CfgPath));
    }

    [Fact] // 行 3：vaultPath 为空/不存在 → VaultUsable=false
    public void VaultUsable_EmptyOrMissing_False()
    {
        Assert.False(new AppConfig { VaultPath = "" }.VaultUsable);
        Assert.False(new AppConfig { VaultPath = Path.Combine(_dir, "nope") }.VaultUsable);
        Assert.True(new AppConfig { VaultPath = _dir }.VaultUsable);
    }

    [Fact] // 行 4：timeoutSeconds 缺失 → 默认 30
    public void Load_MissingTimeout_Defaults30()
    {
        File.WriteAllText(CfgPath, """{"svn":{"author":"a","repos":[]}}""");
        var r = AppConfig.Load(CfgPath);
        Assert.Equal(AppConfig.LoadState.Loaded, r.State);
        Assert.Equal(30, r.Config.Svn.TimeoutSeconds);
    }

    [Fact] // 行 5：svn+git 仓库均为空 → AnyRepoConfigured=false
    public void AnyRepoConfigured_Empty_False()
    {
        Assert.False(new AppConfig().AnyRepoConfigured);
        var withGit = new AppConfig();
        withGit.Git.Repos.Add(new AppConfig.GitRepoConfig { Name = "g", Path = "/x" });
        Assert.True(withGit.AnyRepoConfigured);
    }

    [Fact] // 多目标解析：默认名匹配 → 命中；无匹配 → 第一个；空列表 → null
    public void ResolveTarget_Behavior()
    {
        var cfg = new AppConfig();
        Assert.Null(cfg.ResolveTarget());

        cfg.DingTalk.Targets.Add(new AppConfig.DingTalkTarget { Name = "A", Webhook = "w1", Secret = "s1" });
        cfg.DingTalk.Targets.Add(new AppConfig.DingTalkTarget { Name = "B", Webhook = "w2", Secret = "s2" });

        cfg.DingTalk.DefaultTarget = "B";
        Assert.Equal("B", cfg.ResolveTarget()!.Name);
        Assert.Equal("A", cfg.ResolveTarget("A")!.Name);
        Assert.Equal("A", cfg.ResolveTarget("missing")!.Name);   // 回退第一个
    }

    [Fact] // 行 6：standingItems 缺失 → 空列表
    public void Load_MissingStandingItems_EmptyList()
    {
        File.WriteAllText(CfgPath, """{"vaultPath":"x"}""");
        var r = AppConfig.Load(CfgPath);
        Assert.NotNull(r.Config.StandingItems);
        Assert.Empty(r.Config.StandingItems);
    }

    [Fact] // v1→v2 迁移：旧版单 webhook 钉钉配置自动转为目标列表并落盘
    public void Load_LegacyDingTalk_MigratesToTargets()
    {
        File.WriteAllText(CfgPath,
            """{"vaultPath":"x","dingtalk":{"webhook":"https://oapi.dingtalk.com/robot/send?access_token=old","secret":"SEC123"}}""");
        var r = AppConfig.Load(CfgPath);

        Assert.Equal(AppConfig.LoadState.Loaded, r.State);
        var t = Assert.Single(r.Config.DingTalk.Targets);
        Assert.Equal("默认群", t.Name);
        Assert.Contains("access_token=old", t.Webhook);
        Assert.Equal("SEC123", t.Secret);
        Assert.Equal("默认群", r.Config.DingTalk.DefaultTarget);

        // 迁移结果已写回文件：重新加载不再依赖旧字段
        var again = AppConfig.Load(CfgPath);
        Assert.Single(again.Config.DingTalk.Targets);
        Assert.Contains("targets", File.ReadAllText(CfgPath));
    }

    [Fact] // v2 已有 targets 时不重复迁移
    public void Load_V2Config_NoMigration()
    {
        File.WriteAllText(CfgPath,
            """{"dingtalk":{"targets":[{"name":"A","webhook":"w","secret":"s"}],"defaultTarget":"A","webhook":"legacy"}}""");
        var r = AppConfig.Load(CfgPath);
        Assert.Single(r.Config.DingTalk.Targets);
        Assert.Equal("A", r.Config.DingTalk.Targets[0].Name);
    }

    [Fact] // 保存时旧文件备份为 .bak；内容为保存前的版本
    public void Save_CreatesBackupOfPrevious()
    {
        var cfg = new AppConfig { VaultPath = "v1-value" };
        cfg.Save(CfgPath);
        cfg.VaultPath = "v2-value";
        cfg.Save(CfgPath);

        Assert.Contains("v2-value", File.ReadAllText(CfgPath));
        Assert.Contains("v1-value", File.ReadAllText(CfgPath + ".bak"));
    }

    [Fact] // 人设：首次加载种入 v2 四档模板并落盘 seeded 标记；默认全不勾选（不加人设）
    public void Load_SeedsDefaultPersonas_Once()
    {
        File.WriteAllText(CfgPath, """{"vaultPath":"x"}""");
        var r = AppConfig.Load(CfgPath);
        Assert.True(r.Config.Personas.Seeded);
        Assert.Equal(AppConfig.PersonaSeedVersion, r.Config.Personas.SeedVersion);
        Assert.Equal(4, r.Config.Personas.Templates.Count);
        Assert.All(r.Config.Personas.Templates, t => Assert.False(t.Selected)); // 默认不勾选 = 不加人设
        Assert.All(r.Config.Personas.Templates, t => Assert.Contains("改写示例", t.Prompt)); // 每档带示例

        // 用户删光后重新加载：不复活
        r.Config.Personas.Templates.Clear();
        r.Config.Save(CfgPath);
        var again = AppConfig.Load(CfgPath);
        Assert.True(again.Config.Personas.Seeded);
        Assert.Empty(again.Config.Personas.Templates);
    }

    [Fact] // 人设 v1→v2 升级：v1 内置模板被替换为四档；用户自定义模板保留；勾选清零
    public void Load_UpgradesV1Personas_KeepsCustom()
    {
        File.WriteAllText(CfgPath,
            """
            {"personas":{"seeded":true,"templates":[
              {"name":"简洁工程师","prompt":"旧内置","selected":true},
              {"name":"我的自定义","prompt":"自定义风格","selected":true},
              {"name":"协作视角","prompt":"旧内置","selected":false}
            ]}}
            """);
        var r = AppConfig.Load(CfgPath);
        Assert.Equal(AppConfig.PersonaSeedVersion, r.Config.Personas.SeedVersion);
        Assert.Equal(5, r.Config.Personas.Templates.Count);                       // 4 内置 + 1 自定义
        Assert.DoesNotContain(r.Config.Personas.Templates, t => t.Name == "简洁工程师");
        var custom = r.Config.Personas.Templates.Single(t => t.Name == "我的自定义");
        Assert.Equal("自定义风格", custom.Prompt);
        Assert.True(custom.Selected);                                             // 自定义勾选状态不动
        Assert.All(r.Config.Personas.Templates.Where(t => t.Name != "我的自定义"),
            t => Assert.False(t.Selected));                                       // 新内置默认不勾选
    }

    [Fact] // 人设：多选叠加按顺序；未勾选/空提示词跳过；全不选为空串
    public void BuildPersonaPrompt_Behavior()
    {
        var p = new AppConfig.PersonaConfig();
        p.Templates.Add(new() { Name = "A", Prompt = "风格A", Selected = true });
        p.Templates.Add(new() { Name = "B", Prompt = "风格B", Selected = false });
        p.Templates.Add(new() { Name = "C", Prompt = "风格C", Selected = true });
        p.Templates.Add(new() { Name = "D", Prompt = "  ", Selected = true });

        Assert.Equal("风格A\n风格C", p.BuildPersonaPrompt());

        foreach (var t in p.Templates) t.Selected = false;
        Assert.Equal("", p.BuildPersonaPrompt());
    }

    [Fact] // 损坏文件 → 备份为 .corrupt.bak，原文件不被覆盖
    public void Load_Corrupt_BacksUpOriginal()
    {
        File.WriteAllText(CfgPath, "{ broken json");
        var r = AppConfig.Load(CfgPath);
        Assert.Equal(AppConfig.LoadState.Corrupted, r.State);
        Assert.Equal("{ broken json", File.ReadAllText(CfgPath));
        Assert.Equal("{ broken json", File.ReadAllText(CfgPath + ".corrupt.bak"));
    }
}
