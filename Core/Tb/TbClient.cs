using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using DailyReportAgent.Core.Security;

namespace DailyReportAgent.Core.Tb;

/// <summary>
/// 单个工单的 Teambition 状态。Title=任务标题（content）；TaskId=tb 内部 id；
/// ParentId=父任务 id（parentTaskId/ancestorIds，空=顶层）；ExecutorId=执行者。
/// SubLabel=分层状态标签（总单未完成但子单有进展时为【后端完成】/【需求阶段-{阶段}】，否则 null）。
/// </summary>
public record TbTaskStatus(bool IsDone, int Progress, string Title = "",
    string TaskId = "", string ParentId = "", string ExecutorId = "")
{
    public string? SubLabel { get; init; }
}

/// <summary>Teambition 状态查询抽象——测试打桩点。</summary>
public interface ITbClient
{
    /// <summary>
    /// 按 uniqueId 集合批量查询任务完成态。key 为工单号（含前缀，如 YSMW-872）。
    /// 查不到/失败的工单不出现在结果中（调用方按"未知"降级处理）。
    /// </summary>
    Task<Dictionary<string, TbTaskStatus>> QueryStatusAsync(
        IReadOnlyCollection<string> ticketIds, CancellationToken ct = default);
}

/// <summary>
/// Teambition Open API 客户端（对照 tb_task_api.py）：
/// POST /appToken 换 token（缓存）；GET /v3/project/{id}/task/query?q=… 查任务。
/// 多项目：按工单号前缀路由到对应 TbProjectConfig。
/// 任何网络/解析失败静默降级为空结果 + warning，绝不阻塞日报生成。
/// </summary>
public class TbClient : ITbClient
{
    private readonly AppConfig.TbConfig _cfg;
    private readonly HttpClient _http;
    private readonly Dictionary<string, string> _tokenCache = new();   // appId -> token
    public List<string> Warnings { get; } = new();

    public TbClient(AppConfig.TbConfig cfg, HttpClient? http = null)
    {
        _cfg = cfg;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public async Task<Dictionary<string, TbTaskStatus>> QueryStatusAsync(
        IReadOnlyCollection<string> ticketIds, CancellationToken ct = default)
    {
        var result = new Dictionary<string, TbTaskStatus>();
        if (!_cfg.Enabled || _cfg.Projects.Count == 0) return result;

        // 按前缀路由：YSMW-872 → prefix=YSMW 的项目
        foreach (var group in ticketIds.GroupBy(TicketPrefix))
        {
            var project = _cfg.Projects.FirstOrDefault(p =>
                p.Prefix.Equals(group.Key, StringComparison.OrdinalIgnoreCase));
            if (project is null)
            {
                Warnings.Add($"tb: no project for prefix '{group.Key}'");
                continue;
            }

            foreach (var ticketId in group)
            {
                try
                {
                    var (status, detail) = await QueryOneAsync(project, ticketId, ct);
                    if (status is not null)
                    {
                        result[ticketId] = status;
                        // 命中详情进日志：核对拿到的是哪条任务（如 872/1005 同标题双单场景）
                        Warnings.Add($"tb: {ticketId} hit [{detail}] isDone={status.IsDone}" +
                                     (status.SubLabel is null ? "" : $" sub={status.SubLabel}") +
                                     $" title={Head(status.Title)}");
                    }
                    else Warnings.Add($"tb: {ticketId} not found — {detail}");
                }
                catch (Exception ex)
                {
                    Warnings.Add($"tb: {ticketId} query failed: {Head(ex.Message)}");
                }
            }
        }
        return result;
    }

    /// <summary>项目扫描页数上限（100 条/页）。诊断实测：QT05 项目 #872 在第 8 页命中（700+ 任务），
    /// 10 页已接近极限，放宽到 30（3000 任务），索引每次生成只建一次，成本可控。</summary>
    internal const int MaxScanPages = 30;

    // 任务索引缓存：ProjectId → 索引。每次生成建一次，供该项目全部工单复用。
    private readonly Dictionary<string, TaskIndex> _scanCache = new();

    private async Task<(TbTaskStatus? Status, string Detail)> QueryOneAsync(
        AppConfig.TbProjectConfig project, string ticketId, CancellationToken ct)
    {
        var token = await GetTokenAsync(project, ct);
        // uniqueId 为数字部分（Python 脚本中 #uniqueId 即工单序号）
        var uniqueId = ticketId[(ticketId.IndexOf('-') + 1)..];
        var details = new List<string>();

        // 第一层：q 搜索（轻量；部分租户可直接命中）
        var searchUrl = $"{project.BaseUrl.TrimEnd('/')}/v3/project/{project.ProjectId}/task/query" +
                        $"?q={Uri.EscapeDataString(uniqueId)}&pageSize=20";
        var (qBody, qErr) = await GetAsync(searchUrl, token, project, ct);
        if (qErr is not null) details.Add($"q-search: {qErr}");
        else
        {
            var hit = ParseTaskStatus(qBody!, uniqueId);
            if (hit is not null) return (hit, "q-search");
            details.Add($"q-search: {DescribeResult(qBody!)}");
        }

        // 第二层：项目任务索引（优先按执行人过滤——按人查页数少且准；
        // 无 executorId/人名则全量扫描）
        if (!_scanCache.TryGetValue(project.ProjectId, out var idx))
        {
            idx = await BuildTaskIndexAsync(project, token, byExecutor: true, details, ct);
            _scanCache[project.ProjectId] = idx;
        }
        if (idx.Map.TryGetValue(uniqueId, out var found))
            return (found with { SubLabel = ComputeSubLabel(found, idx.Map.Values) },
                    idx.Filtered ? "by-executor" : "full-scan");

        // 第三层：按人索引未命中 → 回退全量扫描一次（防 TQL 不生效或执行人是别人）
        if (idx.Filtered)
        {
            details.Add($"by-executor miss ({idx.Map.Count} tasks), fallback to full scan");
            idx = await BuildTaskIndexAsync(project, token, byExecutor: false, details, ct);
            _scanCache[project.ProjectId] = idx;   // 全量结果覆盖缓存，后续工单直接复用
            if (idx.Map.TryGetValue(uniqueId, out found))
                return (found with { SubLabel = ComputeSubLabel(found, idx.Map.Values) }, "full-scan");
        }
        details.Add($"miss: uniqueId {uniqueId} not in {idx.Map.Count} indexed tasks");
        return (null, string.Join("; ", details));
    }

    /// <summary>任务索引：Map=uniqueId→状态；Filtered=是否按执行人过滤（miss 时需回退全量）。</summary>
    internal sealed record TaskIndex(Dictionary<string, TbTaskStatus> Map, bool Filtered);

    /// <summary>
    /// 分层状态标签：总单未完成但存在已完成子单时给出分层文案。
    /// 判定用 tb 原生层级字段（child.ParentId == parent.TaskId），非编号大小/执行者猜测。
    /// 规则（确定性，不经 LLM）：
    ///   总单 isDone=true → null（外层照常【完成】）；
    ///   无子单或子单全未完成 → null（照常【进行中】）；
    ///   有已完成子单 → 【后端完成】；若还能定位当前未完成阶段 → 【后端完成】/【需求阶段-{阶段}】。
    /// 阶段名提取（QT05 实测子单标题为"美术阶段：UI设计"式）：
    ///   ① 冒号(：/:)前的部分（去掉尾部"阶段"二字）→"美术"；
    ///   ② 无冒号则取【tag】前缀；③ 都没有取前 8 字。
    /// </summary>
    internal static string? ComputeSubLabel(TbTaskStatus parent, IEnumerable<TbTaskStatus> all)
    {
        if (parent.IsDone || parent.TaskId.Length == 0) return null;
        var children = all.Where(t => t.ParentId.Length > 0 && t.ParentId == parent.TaskId).ToList();
        if (children.Count == 0 || !children.Any(c => c.IsDone)) return null;

        var pending = children.FirstOrDefault(c => !c.IsDone && c.Title.Length > 0);
        if (pending is null) return "【后端完成】";
        return $"【后端完成】/【需求阶段-{ExtractStage(pending.Title)}】";
    }

    /// <summary>从子单标题提取阶段名，规则见 ComputeSubLabel 注释。</summary>
    internal static string ExtractStage(string title)
    {
        var colon = title.IndexOfAny(new[] { '：', ':' });
        if (colon > 0)
        {
            var head = title[..colon].Trim();
            if (head.EndsWith("阶段")) head = head[..^2];
            if (head.Length is > 0 and <= 8) return head;
        }
        var m = System.Text.RegularExpressions.Regex.Match(title, @"^【(?<t>[^】]{1,8})】");
        if (m.Success) return m.Groups["t"].Value;
        return title[..Math.Min(8, title.Length)];
    }

    /// <summary>
    /// 建索引：byExecutor 且 executorId 已配置 → TQL 按执行人查（q=executorId=…，页数少）；
    /// 只配了人名 → 先解析项目成员列表拿 executorId（成员接口 421 时自动放弃）；否则全量扫描。
    /// </summary>
    private async Task<TaskIndex> BuildTaskIndexAsync(
        AppConfig.TbProjectConfig project, string token, bool byExecutor, List<string> details, CancellationToken ct)
    {
        var baseUrl = $"{project.BaseUrl.TrimEnd('/')}/v3/project/{project.ProjectId}/task/query";
        var executorId = byExecutor ? project.ExecutorId : "";

        // 人名 → executorId（项目成员列表按显示名匹配）
        if (byExecutor && string.IsNullOrEmpty(executorId) && !string.IsNullOrEmpty(project.MemberName))
        {
            var memberUrl = $"{project.BaseUrl.TrimEnd('/')}/v3/project/{project.ProjectId}/member/list?pageSize=100";
            var (mBody, mErr) = await GetAsync(memberUrl, token, project, ct);
            if (mErr is not null)
            {
                details.Add($"member-list: {mErr}");
            }
            else
            {
                executorId = FindMemberId(mBody!, project.MemberName);
                details.Add(executorId is null
                    ? $"member '{project.MemberName}' not found in: {DescribeMembers(mBody!)}"
                    : $"member '{project.MemberName}' → {executorId}");
            }
        }

        var map = new Dictionary<string, TbTaskStatus>();
        // TQL 过滤（Python 脚本同款）：executorId=xxx；无执行人则全量。
        // 注意：不带 orderBy 等未验证参数——曾导致部分租户返回空结果集
        var q = string.IsNullOrEmpty(executorId) ? "" : $"&q={Uri.EscapeDataString($"executorId={executorId}")}";
        string? pageToken = null;
        var pages = 0;
        for (; pages < MaxScanPages; pages++)
        {
            var url = $"{baseUrl}?pageSize=100{q}" +
                      (pageToken is null ? "" : $"&pageToken={Uri.EscapeDataString(pageToken)}");
            var (body, err) = await GetAsync(url, token, project, ct);
            if (err is not null) { details.Add($"scan p{pages + 1}: {err}"); break; }
            var parsed = ParseAllTasks(body!);
            if (parsed.Count == 0 && pages == 0)
                details.Add($"scan p1 raw: {Head(body!)}");   // 首页即空：记录原始响应排查参数/权限
            foreach (var (uid, st) in parsed)
                map[uid] = st;
            pageToken = ParseNextPageToken(body!);
            if (string.IsNullOrEmpty(pageToken)) { pages++; break; }
        }
        details.Add($"index: {(string.IsNullOrEmpty(executorId) ? "full" : "by-executor")}, {pages} pages, {map.Count} tasks");
        return new TaskIndex(map, !string.IsNullOrEmpty(executorId));
    }

    /// <summary>成员列表按显示名精确匹配（name/nickname 字段），返回 userId；找不到 null。</summary>
    internal static string? FindMemberId(string json, string memberName)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var m in arr.EnumerateArray())
        {
            var name = m.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            var nick = m.TryGetProperty("nickname", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
            if (name == memberName || nick == memberName)
                return m.TryGetProperty("userId", out var u) && u.ValueKind == JsonValueKind.String
                    ? u.GetString()
                    : m.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null;
        }
        return null;
    }

    /// <summary>成员名清单（诊断用，最多 10 个）。</summary>
    internal static string DescribeMembers(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return "no result array: " + Head(json);
            var names = arr.EnumerateArray().Take(10)
                .Select(m => m.TryGetProperty("name", out var n) ? n.GetString() ?? "?" : "?");
            return $"[{string.Join(",", names)}{(arr.GetArrayLength() > 10 ? ",…" : "")}]";
        }
        catch { return "unparsable: " + Head(json); }
    }

    private async Task<(string? Body, string? Error)> GetAsync(
        string url, string token, AppConfig.TbProjectConfig project, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        req.Headers.TryAddWithoutValidation("X-Tenant-Id", project.TenantId);
        req.Headers.TryAddWithoutValidation("X-Tenant-Type", "organization");
        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            return (null, $"HTTP {(int)resp.StatusCode}: {Head(body)}");

        // tb 把业务错误藏在 HTTP 200 里（诊断脚本实测：{"code":403,"errorCode":"00003",
        // "errorMessage":"应用在该企业未安装…","result":null}）——必须识别，否则被当成"成功 0 条"
        var bizErr = ExtractBizError(body);
        return bizErr is null ? (body, null) : (null, bizErr);
    }

    /// <summary>HTTP 200 内嵌业务错误：code 存在且非 200 时返回 "tb code:xxx errorMessage"；正常返回 null。</summary>
    internal static string? ExtractBizError(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty("code", out var c) || c.ValueKind != JsonValueKind.Number)
                return null;
            var code = c.GetInt32();
            if (code == 200) return null;
            var msg = doc.RootElement.TryGetProperty("errorMessage", out var m) && m.ValueKind == JsonValueKind.String
                ? m.GetString() : null;
            var errCode = doc.RootElement.TryGetProperty("errorCode", out var e) && e.ValueKind == JsonValueKind.String
                ? e.GetString() : null;
            return $"tb code:{code}{(errCode is null ? "" : $" [{errCode}]")}: {msg ?? Head(json)}";
        }
        catch { return null; }   // 非 JSON 交给上层解析器处理
    }

    /// <summary>解析响应中全部任务：uniqueId → 状态（缺 uniqueId 的条目跳过）。</summary>
    internal static Dictionary<string, TbTaskStatus> ParseAllTasks(string json)
    {
        var map = new Dictionary<string, TbTaskStatus>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return map;
        foreach (var t in arr.EnumerateArray())
        {
            if (!t.TryGetProperty("uniqueId", out var uid)) continue;
            var uidStr = uid.ValueKind == JsonValueKind.Number ? uid.GetInt64().ToString() : uid.GetString();
            if (string.IsNullOrEmpty(uidStr)) continue;
            var isDone = t.TryGetProperty("isDone", out var d) && d.ValueKind == JsonValueKind.True;
            var progress = t.TryGetProperty("progress", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 0;
            var title = t.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()!.Trim() : "";
            var taskId = t.TryGetProperty("id", out var tid) && tid.ValueKind == JsonValueKind.String
                ? tid.GetString()! : "";
            // 父任务：parentTaskId 优先；缺失时取 ancestorIds 最后一项（直接父级）
            var parentId = t.TryGetProperty("parentTaskId", out var pid) && pid.ValueKind == JsonValueKind.String
                ? pid.GetString()! : "";
            if (parentId.Length == 0 && t.TryGetProperty("ancestorIds", out var anc)
                && anc.ValueKind == JsonValueKind.Array && anc.GetArrayLength() > 0)
            {
                var last = anc[anc.GetArrayLength() - 1];
                if (last.ValueKind == JsonValueKind.String) parentId = last.GetString()!;
            }
            var executor = t.TryGetProperty("executorId", out var ex) && ex.ValueKind == JsonValueKind.String
                ? ex.GetString()! : "";
            map[uidStr!] = new TbTaskStatus(isDone, progress, title, taskId, parentId, executor);
        }
        return map;
    }

    /// <summary>nextPageToken；无或空返回 null。</summary>
    internal static string? ParseNextPageToken(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("nextPageToken", out var t)
               && t.ValueKind == JsonValueKind.String
               && !string.IsNullOrEmpty(t.GetString()) ? t.GetString() : null;
    }

    /// <summary>结果集概况：条数 + 前 5 个 uniqueId 样本（诊断用）。</summary>
    internal static string DescribeResult(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return "no result array: " + Head(json);
            var ids = arr.EnumerateArray().Take(5)
                .Select(t => t.TryGetProperty("uniqueId", out var u)
                    ? (u.ValueKind == JsonValueKind.Number ? u.GetInt64().ToString() : u.GetString() ?? "?")
                    : "?");
            var count = arr.GetArrayLength();
            return $"{count} tasks returned, uniqueIds: [{string.Join(",", ids)}{(count > 5 ? ",…" : "")}]";
        }
        catch
        {
            return "unparsable: " + Head(json);
        }
    }

    /// <summary>解析 task/query 响应，精确匹配 uniqueId。</summary>
    internal static TbTaskStatus? ParseTaskStatus(string json, string uniqueId)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var t in arr.EnumerateArray())
        {
            // uniqueId 可能是数字或字符串，统一转字符串比较
            if (!t.TryGetProperty("uniqueId", out var uid)) continue;
            var uidStr = uid.ValueKind == JsonValueKind.Number ? uid.GetInt64().ToString() : uid.GetString();
            if (uidStr != uniqueId) continue;

            var isDone = t.TryGetProperty("isDone", out var d) && d.ValueKind == JsonValueKind.True;
            var progress = t.TryGetProperty("progress", out var p) && p.ValueKind == JsonValueKind.Number
                ? p.GetInt32() : 0;
            var title = t.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()!.Trim() : "";
            return new TbTaskStatus(isDone, progress, title);
        }
        return null;
    }

    private async Task<string> GetTokenAsync(AppConfig.TbProjectConfig project, CancellationToken ct)
    {
        if (_tokenCache.TryGetValue(project.AppId, out var cached)) return cached;

        var secret = PasswordProtector.Unprotect(project.AppSecretEnc);
        using var resp = await _http.PostAsJsonAsync(
            $"{project.BaseUrl.TrimEnd('/')}/appToken",
            new { appId = project.AppId, appSecret = secret }, ct);
        var raw = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"appToken HTTP {(int)resp.StatusCode}: {Head(raw)}");
        using var doc = JsonDocument.Parse(raw);
        var token = doc.RootElement.TryGetProperty("appToken", out var t) ? t.GetString() : null;
        if (string.IsNullOrEmpty(token))
            throw new InvalidOperationException($"appToken missing in response: {Head(raw)}");

        _tokenCache[project.AppId] = token;
        return token;
    }

    /// <summary>
    /// 周进度：TQL q=sprintId=… 分页拉取迭代全部任务（tb_diag 7b 已验证：783/957 过滤生效）。
    /// 返回 (任务列表, 诊断详情)；失败抛异常（周进度是显式操作，不做静默降级）。
    /// </summary>
    public async Task<(List<SprintTask> Tasks, string Detail)> FetchSprintTasksAsync(
        AppConfig.TbProjectConfig project, string sprintId, CancellationToken ct = default)
    {
        var token = await GetTokenAsync(project, ct);
        var baseUrl = $"{project.BaseUrl.TrimEnd('/')}/v3/project/{project.ProjectId}/task/query";
        var q = $"&q={Uri.EscapeDataString($"sprintId={sprintId}")}";

        var all = new List<SprintTask>();
        var seen = new HashSet<string>();
        string? pageToken = null;
        var pages = 0;
        for (; pages < MaxScanPages; pages++)
        {
            var url = $"{baseUrl}?pageSize=100{q}" +
                      (pageToken is null ? "" : $"&pageToken={Uri.EscapeDataString(pageToken)}");
            var (body, err) = await GetAsync(url, token, project, ct);
            if (err is not null)
                throw new InvalidOperationException($"sprint scan p{pages + 1}: {err}");
            foreach (var t in SprintProgressBuilder.ParseSprintTasks(body!))
                if (seen.Add(t.UniqueId)) all.Add(t);
            pageToken = ParseNextPageToken(body!);
            if (string.IsNullOrEmpty(pageToken)) { pages++; break; }
        }
        return (all, $"sprint index: {pages} pages, {all.Count} tasks");
    }

    /// <summary>
    /// 自动定位迭代 ID：用该版本涉及的工单号（SVN 提交标题提取）查任务，
    /// 从任务体读 sprintId（勘探 [6] 实测任务自带该字段）。免手填映射。
    /// 链路：q 搜索逐工单尝试（轻量）→ 全量分页扫描（该租户 q 不索引 uniqueId 的兜底）。
    /// 返回 (sprintId 或 null, 诊断详情)。
    /// </summary>
    public async Task<(string? SprintId, string Detail)> FindSprintIdAsync(
        AppConfig.TbProjectConfig project, IReadOnlyList<string> uniqueIds, CancellationToken ct = default)
    {
        var token = await GetTokenAsync(project, ct);
        var baseUrl = $"{project.BaseUrl.TrimEnd('/')}/v3/project/{project.ProjectId}/task/query";

        foreach (var uid in uniqueIds.Take(3))
        {
            var (body, err) = await GetAsync(
                $"{baseUrl}?q={Uri.EscapeDataString(uid)}&pageSize=20", token, project, ct);
            if (err is not null) continue;
            var sid = ExtractSprintId(body!, uid);
            if (sid is not null) return (sid, $"q-search #{uid}");
        }

        var want = uniqueIds.ToHashSet();
        string? pageToken = null;
        for (var pages = 0; pages < MaxScanPages; pages++)
        {
            var url = $"{baseUrl}?pageSize=100" +
                      (pageToken is null ? "" : $"&pageToken={Uri.EscapeDataString(pageToken)}");
            var (body, err) = await GetAsync(url, token, project, ct);
            if (err is not null) return (null, $"scan p{pages + 1}: {err}");
            foreach (var uid in want)
            {
                var sid = ExtractSprintId(body!, uid);
                if (sid is not null) return (sid, $"full-scan p{pages + 1} #{uid}");
            }
            pageToken = ParseNextPageToken(body!);
            if (string.IsNullOrEmpty(pageToken)) break;
        }
        return (null, $"tickets [{string.Join(",", uniqueIds.Take(5))}] not found (or tasks carry no sprintId)");
    }

    /// <summary>响应中按 uniqueId 精确匹配任务并取其 sprintId；无匹配/无 sprintId 返回 null。</summary>
    internal static string? ExtractSprintId(string json, string uniqueId)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var t in arr.EnumerateArray())
        {
            if (!t.TryGetProperty("uniqueId", out var uid)) continue;
            var uidStr = uid.ValueKind == JsonValueKind.Number ? uid.GetInt64().ToString() : uid.GetString();
            if (uidStr != uniqueId) continue;
            return t.TryGetProperty("sprintId", out var s) && s.ValueKind == JsonValueKind.String
                   && !string.IsNullOrEmpty(s.GetString()) ? s.GetString() : null;
        }
        return null;
    }

    /// <summary>
    /// 测试连接：换 token + 查项目任务 1 条。返回 (成功, 详情)。
    /// 成功时详情为示例任务标题，便于确认连到了正确项目。
    /// </summary>
    public async Task<(bool Ok, string Message)> TestAsync(
        AppConfig.TbProjectConfig project, CancellationToken ct = default)
    {
        try
        {
            var token = await GetTokenAsync(project, ct);
            var url = $"{project.BaseUrl.TrimEnd('/')}/v3/project/{project.ProjectId}/task/query?pageSize=1";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
            req.Headers.TryAddWithoutValidation("X-Tenant-Id", project.TenantId);
            req.Headers.TryAddWithoutValidation("X-Tenant-Type", "organization");
            using var resp = await _http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return (false, $"HTTP {(int)resp.StatusCode}: {Head(body)}");

            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("result", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return (false, "响应缺少 result 数组: " + Head(body));
            var first = arr.EnumerateArray().FirstOrDefault();
            var sample = first.ValueKind == JsonValueKind.Object
                         && first.TryGetProperty("content", out var c) ? c.GetString() : "(项目为空)";
            return (true, $"连接成功，示例任务：{sample}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>YSMW-872 → YSMW；无连字符返回原串。</summary>
    internal static string TicketPrefix(string ticketId)
    {
        var i = ticketId.IndexOf('-');
        return i <= 0 ? ticketId : ticketId[..i];
    }

    private static string Head(string s) => s.Length <= 400 ? s : s[..400];
}
