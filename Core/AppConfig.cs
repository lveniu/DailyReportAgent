using System.Text.Json;
using System.Text.Json.Serialization;

namespace DailyReportAgent.Core;

/// <summary>配置契约（v2：SVN 账密 / Git 仓库 / 钉钉多目标 / 定时）。</summary>
public class AppConfig
{
    [JsonPropertyName("vaultPath")] public string VaultPath { get; set; } = "";
    [JsonPropertyName("reportDir")] public string ReportDir { get; set; } = "日报";
    [JsonPropertyName("svn")] public SvnConfig Svn { get; set; } = new();
    [JsonPropertyName("git")] public GitConfig Git { get; set; } = new();
    [JsonPropertyName("standingItems")] public List<string> StandingItems { get; set; } = new();
    [JsonPropertyName("llm")] public LlmConfig Llm { get; set; } = new();
    [JsonPropertyName("dingtalk")] public DingTalkListConfig DingTalk { get; set; } = new();
    [JsonPropertyName("schedule")] public ScheduleConfig Schedule { get; set; } = new();
    [JsonPropertyName("minimizeToTray")] public bool MinimizeToTray { get; set; } = true;
    [JsonPropertyName("personas")] public PersonaConfig Personas { get; set; } = new();
    [JsonPropertyName("reportTemplate")] public ReportTemplateConfig ReportTemplate { get; set; } = new();
    [JsonPropertyName("teambition")] public TbConfig Teambition { get; set; } = new();
    [JsonPropertyName("teamMembers")] public List<TeamMemberConfig> TeamMembers { get; set; } = new();

    /// <summary>组员（组员日报页）：tb 中文名必填；svn 名可选（空 = tb 名转全拼小写）。</summary>
    public class TeamMemberConfig
    {
        [JsonPropertyName("tbName")] public string TbName { get; set; } = "";
        [JsonPropertyName("svnName")] public string SvnName { get; set; } = "";
    }

    /// <summary>日志模板：章节多选 + 可排序 + 标题可改。结构由代码拼装，LLM 不参与排版。</summary>
    public class ReportTemplateConfig
    {
        [JsonPropertyName("sections")] public List<ReportSection> Sections { get; set; } = new();

        /// <summary>生效章节（勾选的，按列表顺序）；未配置过时返回默认结构。</summary>
        public List<ReportSection> EffectiveSections() =>
            (Sections.Count == 0 ? DefaultSections() : Sections).Where(s => s.Enabled).ToList();

        public static List<ReportSection> DefaultSections() => new()
        {
            new() { Kind = SectionKind.Today, Title = "【今日】", Enabled = true },
            new() { Kind = SectionKind.Yesterday, Title = "【昨日】", Enabled = false },   // 默认关闭，按需勾选
            new() { Kind = SectionKind.Week, Title = "【本周】", Enabled = true },
            new() { Kind = SectionKind.Alert, Title = "【需协调/预警】", Enabled = true },
        };
    }

    public class ReportSection
    {
        [JsonPropertyName("kind")] public SectionKind Kind { get; set; }
        [JsonPropertyName("title")] public string Title { get; set; } = "";
        [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum SectionKind
    {
        /// <summary>今日提交条目；空时输出固定 fallback 行。</summary>
        Today,
        /// <summary>本周提交条目 + 常驻工作项。</summary>
        Week,
        /// <summary>协调/预警：固定"无"，人工编辑。</summary>
        Alert,
        /// <summary>昨日（上一工作日）提交条目；无提交时整节省略。</summary>
        Yesterday,
    }

    public class PersonaConfig
    {
        /// <summary>内置模板是否已种入过；true 后即使用户删光也不再复活。</summary>
        [JsonPropertyName("seeded")] public bool Seeded { get; set; } = false;
        /// <summary>内置模板版本：v2 = 汇报对象四档（强差异化）。低于当前版本时替换旧内置模板。</summary>
        [JsonPropertyName("seedVersion")] public int SeedVersion { get; set; } = 0;
        [JsonPropertyName("templates")] public List<PersonaTemplate> Templates { get; set; } = new();

        /// <summary>被勾选模板的提示词，按列表顺序叠加；无勾选返回空串（默认风格，不加人设）。</summary>
        public string BuildPersonaPrompt() =>
            string.Join("\n", Templates.Where(t => t.Selected && !string.IsNullOrWhiteSpace(t.Prompt))
                                       .Select(t => t.Prompt.Trim()));
    }

    public class PersonaTemplate
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("prompt")] public string Prompt { get; set; } = "";
        [JsonPropertyName("selected")] public bool Selected { get; set; } = false;
    }

    public const int PersonaSeedVersion = 2;

    /// <summary>
    /// 内置人设模板 v2：按汇报对象分四档，要求整句按风格重写（差异必须肉眼可辨）。
    /// 默认全部不勾选 = 不加人设。每档带改写示例，LLM 对示例的遵循远好于抽象形容词。
    /// </summary>
    public static List<PersonaTemplate> DefaultPersonaTemplates() => new()
    {
        new()
        {
            Name = "向上汇报（领导）",
            Prompt = "【向上汇报风格——每条说明必须按此重写】面向上级：只讲结果、价值与影响面，隐去实现细节与技术名词；" +
                     "用\"完成/落地/保障/推进\"等结果动词开头；体现该事项对版本/玩家/业务的意义。\n" +
                     "改写示例：原\"修复 login_server 会话超时bug\" → \"解决影响玩家登录的线上稳定性问题，保障当前版本体验\"；" +
                     "原\"副本怪物表字段迁移已提交\" → \"完成副本配置结构升级，为后续玩法扩展打好基础\"",
        },
        new()
        {
            Name = "同级汇报（技术同侪）",
            Prompt = "【同级汇报风格——每条说明必须按此重写】面向同组工程师：专业精确，写明涉及的模块/接口/表/协议与关键实现方式，" +
                     "让同事看完能接手；避免空泛的\"优化了\"\"处理了\"。\n" +
                     "改写示例：原\"修复登录bug\" → \"修复 login 会话 TTL 未续期问题，调整心跳续期逻辑并自测\"；" +
                     "原\"配置迁移\" → \"副本怪物表 6 字段迁移至战斗_角色模板表，协议与读表逻辑同步更新\"",
        },
        new()
        {
            Name = "向下同步（组员）",
            Prompt = "【向下同步风格——每条说明必须按此重写】面向组员：抽象到方向与目标层面，讲清这件事属于哪条主线、当前阶段与下一步，" +
                     "不展开具体实现；便于组员理解优先级。\n" +
                     "改写示例：原\"修复 login_server 会话超时bug\" → \"登录链路稳定性专项收尾，本周转入观察期\"；" +
                     "原\"副本怪物表字段迁移\" → \"副本配置重构主线推进中，数据层调整基本就位\"",
        },
        new()
        {
            Name = "跨部门汇报（非技术）",
            Prompt = "【跨部门风格——每条说明必须按此重写】面向策划/运营/美术等非技术同事：零技术术语，从功能与使用者视角描述，" +
                     "用日常语言讲清\"什么东西发生了什么变化、对谁有什么影响\"。\n" +
                     "改写示例：原\"修复 login 会话 TTL bug\" → \"修好了部分玩家挂机后被踢下线的问题\"；" +
                     "原\"副本怪物表字段迁移\" → \"副本里怪物数值的配置方式调整了，策划配表更简单\"",
        },
    };

    public class SvnConfig
    {
        [JsonPropertyName("author")] public string Author { get; set; } = "";
        [JsonPropertyName("timeoutSeconds")] public int TimeoutSeconds { get; set; } = 30;
        [JsonPropertyName("repos")] public List<SvnRepoConfig> Repos { get; set; } = new();
        /// <summary>是否逐提交拉取代码差异供 LLM 归纳（SVN 走网络，会拖慢生成）。</summary>
        [JsonPropertyName("fetchDiff")] public bool FetchDiff { get; set; } = true;
    }

    /// <summary>Teambition 接入：多项目，按工单号前缀路由。</summary>
    public class TbConfig
    {
        [JsonPropertyName("enabled")] public bool Enabled { get; set; } = false;
        [JsonPropertyName("projects")] public List<TbProjectConfig> Projects { get; set; } = new();
    }

    public class TbProjectConfig
    {
        /// <summary>工单号前缀（如 YSMW / WLZQ），大写字母，用于路由到本项目。</summary>
        [JsonPropertyName("prefix")] public string Prefix { get; set; } = "";
        /// <summary>前缀显示名（如 QT05）：日报按前缀分组时组头显示为 前缀(显示名)；空则只显示前缀。</summary>
        [JsonPropertyName("displayName")] public string DisplayName { get; set; } = "";
        [JsonPropertyName("appId")] public string AppId { get; set; } = "";
        /// <summary>DPAPI 加密后的 appSecret；空串表示未设置。</summary>
        [JsonPropertyName("appSecretEnc")] public string AppSecretEnc { get; set; } = "";
        [JsonPropertyName("projectId")] public string ProjectId { get; set; } = "";
        [JsonPropertyName("tenantId")] public string TenantId { get; set; } = "";
        [JsonPropertyName("baseUrl")] public string BaseUrl { get; set; } = "https://open.teambition.com/api";
        /// <summary>tb 里的人名（执行者显示名）：按人查任务判定状态；空则退化为项目全量扫描。</summary>
        [JsonPropertyName("memberName")] public string MemberName { get; set; } = "";
        /// <summary>执行者 ID（可选）：已知时直接填，跳过人名解析。</summary>
        [JsonPropertyName("executorId")] public string ExecutorId { get; set; } = "";
        /// <summary>迭代映射（周进度用）：sprint/list 接口在该租户 421 不可用，版本名只能手工配置。</summary>
        [JsonPropertyName("sprintMappings")] public List<SprintMapping> SprintMappings { get; set; } = new();
    }

    /// <summary>sprintId → 版本名（如 0.0.1.0）。周进度页按 TQL q=sprintId 拉取版本全部单子。</summary>
    public class SprintMapping
    {
        [JsonPropertyName("sprintId")] public string SprintId { get; set; } = "";
        [JsonPropertyName("versionName")] public string VersionName { get; set; } = "";
    }

    public class SvnRepoConfig
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("path")] public string Path { get; set; } = "";          // URL 或 working copy
        [JsonPropertyName("username")] public string Username { get; set; } = "";
        /// <summary>DPAPI 加密后的 Base64；空串表示未设置（走本机缓存凭证）。</summary>
        [JsonPropertyName("passwordEnc")] public string PasswordEnc { get; set; } = "";
    }

    public class GitConfig
    {
        [JsonPropertyName("repos")] public List<GitRepoConfig> Repos { get; set; } = new();
    }

    public class GitRepoConfig
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("path")] public string Path { get; set; } = "";          // 本地仓库路径
        [JsonPropertyName("author")] public string Author { get; set; } = "";      // git log --author
    }

    public class LlmConfig
    {
        [JsonPropertyName("baseUrl")] public string BaseUrl { get; set; } = "https://open.bigmodel.cn/api/anthropic";
        [JsonPropertyName("model")] public string Model { get; set; } = "glm-4.7";
        [JsonPropertyName("apiKey")] public string ApiKey { get; set; } = "";
    }

    public class DingTalkListConfig
    {
        [JsonPropertyName("targets")] public List<DingTalkTarget> Targets { get; set; } = new();
        [JsonPropertyName("defaultTarget")] public string DefaultTarget { get; set; } = "";
    }

    public class DingTalkTarget
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";          // 群名称（本地备注）
        [JsonPropertyName("webhook")] public string Webhook { get; set; } = "";
        [JsonPropertyName("secret")] public string Secret { get; set; } = "";
    }

    public class ScheduleConfig
    {
        [JsonPropertyName("enabled")] public bool Enabled { get; set; } = false;
        [JsonPropertyName("time")] public string Time { get; set; } = "17:30";     // HH:mm
        /// <summary>generate=采集+生成+保存草稿+通知；remind=仅通知。</summary>
        [JsonPropertyName("action")] public string Action { get; set; } = "generate";
        [JsonPropertyName("workdaysOnly")] public bool WorkdaysOnly { get; set; } = true;
        [JsonPropertyName("lastRunDate")] public string LastRunDate { get; set; } = ""; // yyyy-MM-dd，防同日重复触发
    }

    // ---- 加载/保存 ----

    public static string AppDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DailyReportAgent");

    public static string DefaultConfigPath => Path.Combine(AppDataDir, "config.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public enum LoadState { Loaded, CreatedTemplate, Corrupted }

    public record LoadResult(LoadState State, AppConfig Config, string ConfigPath);

    public static LoadResult Load(string? configPath = null)
    {
        var path = configPath ?? DefaultConfigPath;
        if (!File.Exists(path))
        {
            var template = new AppConfig();
            template.Personas.Templates.AddRange(DefaultPersonaTemplates());
            template.Personas.Seeded = true;
            template.Personas.SeedVersion = PersonaSeedVersion;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(template, JsonOpts));
            return new LoadResult(LoadState.CreatedTemplate, template, path);
        }

        try
        {
            var text = File.ReadAllText(path);
            var cfg = JsonSerializer.Deserialize<AppConfig>(text, JsonOpts);
            if (cfg is null) return CorruptedWithBackup(path);
            if (cfg.Svn.TimeoutSeconds <= 0) cfg.Svn.TimeoutSeconds = 30;

            // v1 → v2 迁移：旧版钉钉是单 webhook/secret 字段，静默丢弃会让用户以为配置"被刷掉"
            var dirty = MigrateLegacy(text, cfg);

            // 人设模板：首次种入内置模板（seeded 标记保证删光不复活）
            if (!cfg.Personas.Seeded)
            {
                cfg.Personas.Templates.AddRange(DefaultPersonaTemplates());
                cfg.Personas.Seeded = true;
                cfg.Personas.SeedVersion = PersonaSeedVersion;
                dirty = true;
            }
            // 内置人设 v2 升级：移除 v1 内置模板（按 v1 固定名单识别），种入四档汇报对象模板；
            // 用户自定义模板（名字不在 v1 名单内）原样保留。默认全不勾选 = 不加人设。
            else if (cfg.Personas.SeedVersion < PersonaSeedVersion)
            {
                var v1Names = new[] { "简洁工程师", "汇报给领导", "技术详实", "稳重保守", "积极正向", "协作视角" };
                cfg.Personas.Templates.RemoveAll(t => v1Names.Contains(t.Name));
                cfg.Personas.Templates.InsertRange(0, DefaultPersonaTemplates());
                cfg.Personas.SeedVersion = PersonaSeedVersion;
                dirty = true;
            }

            // 日志模板章节：空则种入默认章节（章节是固定积木集，不存在"删光不复活"问题）
            if (cfg.ReportTemplate.Sections.Count == 0)
            {
                cfg.ReportTemplate.Sections.AddRange(ReportTemplateConfig.DefaultSections());
                dirty = true;
            }
            // 老配置迁移：缺【昨日】积木则补入（默认关闭，紧跟今日章节之后）
            if (cfg.ReportTemplate.Sections.All(s => s.Kind != SectionKind.Yesterday))
            {
                var todayIdx = cfg.ReportTemplate.Sections.FindIndex(s => s.Kind == SectionKind.Today);
                cfg.ReportTemplate.Sections.Insert(todayIdx + 1,
                    new ReportSection { Kind = SectionKind.Yesterday, Title = "【昨日】", Enabled = false });
                dirty = true;
            }

            if (dirty) cfg.Save(path);
            return new LoadResult(LoadState.Loaded, cfg, path);
        }
        catch (JsonException)
        {
            return CorruptedWithBackup(path);
        }
    }

    /// <summary>损坏时把原文件备份为 config.json.corrupt.bak（含用户数据，便于手工找回），绝不覆盖原文件。</summary>
    private static LoadResult CorruptedWithBackup(string path)
    {
        try { File.Copy(path, path + ".corrupt.bak", overwrite: true); } catch { /* 备份失败不阻塞 */ }
        return new LoadResult(LoadState.Corrupted, new AppConfig(), path);
    }

    /// <summary>识别 v1 字段并迁入 v2 结构。返回是否发生迁移。</summary>
    private static bool MigrateLegacy(string rawJson, AppConfig cfg)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (cfg.DingTalk.Targets.Count == 0
                && doc.RootElement.TryGetProperty("dingtalk", out var ding)
                && ding.ValueKind == JsonValueKind.Object
                && ding.TryGetProperty("webhook", out var wh)
                && wh.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(wh.GetString()))
            {
                var secret = ding.TryGetProperty("secret", out var se) && se.ValueKind == JsonValueKind.String
                    ? se.GetString()! : "";
                cfg.DingTalk.Targets.Add(new DingTalkTarget { Name = "默认群", Webhook = wh.GetString()!, Secret = secret });
                cfg.DingTalk.DefaultTarget = "默认群";
                return true;
            }
        }
        catch { /* 迁移探测失败不影响正常加载 */ }
        return false;
    }

    /// <summary>原子保存：先写临时文件再替换，保存前把旧文件备份为 config.json.bak。</summary>
    public void Save(string? configPath = null)
    {
        var path = configPath ?? DefaultConfigPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
        if (File.Exists(path))
        {
            try { File.Copy(path, path + ".bak", overwrite: true); } catch { /* 备份失败不阻塞保存 */ }
        }
        File.Move(tmp, path, overwrite: true);
    }

    // ---- 可用性判定（供 UI 联锁） ----

    public bool VaultUsable => !string.IsNullOrWhiteSpace(VaultPath) && Directory.Exists(VaultPath);
    public bool AnyRepoConfigured => Svn.Repos.Count > 0 || Git.Repos.Count > 0;
    public bool LlmConfigured => !string.IsNullOrWhiteSpace(Llm.BaseUrl)
                                 && !string.IsNullOrWhiteSpace(Llm.Model)
                                 && !string.IsNullOrWhiteSpace(Llm.ApiKey);
    public bool DingTalkConfigured => DingTalk.Targets.Any(t =>
        !string.IsNullOrWhiteSpace(t.Webhook) && !string.IsNullOrWhiteSpace(t.Secret));

    public DingTalkTarget? ResolveTarget(string? name = null)
    {
        var pick = name ?? DingTalk.DefaultTarget;
        return DingTalk.Targets.FirstOrDefault(t => t.Name == pick)
               ?? DingTalk.Targets.FirstOrDefault();
    }
}
