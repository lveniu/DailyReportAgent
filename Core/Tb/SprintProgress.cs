using System.Text;
using System.Text.Json;

namespace DailyReportAgent.Core.Tb;

/// <summary>迭代内单个任务（周进度用）。Module=customfields 首个 commongroup 的 title（模块分组，D22）。</summary>
public record SprintTask(string UniqueId, string Title, bool IsDone,
    string TaskId, string ParentId, string Module, DateTime? Created);

/// <summary>顶层单子的进度视图。PendingStations=未完成岗位（子单）阶段名；Risk=风险标签（null=无）。</summary>
public record ProgressItem(string TicketId, string Title, string Module, bool IsDone,
    int SubDone, int SubTotal, IReadOnlyList<string> PendingStations, string? Risk);

/// <summary>版本（迭代）进度汇总。Total/Done 按迭代内全部任务口径（与 tb_diag 7b 一致：783/528）。</summary>
public record SprintProgressReport(string VersionName, string PrefixDisplay,
    int Total, int Done, IReadOnlyList<ProgressItem> Items)
{
    public int Percent => Total == 0 ? 0 : (int)Math.Round(Done * 100.0 / Total);
    public IEnumerable<ProgressItem> RiskItems => Items.Where(i => i.Risk is not null);
}

/// <summary>
/// 周进度聚合（纯函数，确定性代码，不经 LLM）：
///   总单 = ParentId 为空的任务；岗位 = 其层级子单（child.ParentId == parent.TaskId）。
/// 风险规则（设计稿 D21，N=7 天）：
///   待关单   —— 总单未完成 + 岗位全部完成；
///   收尾停滞 —— 开发类岗位已完成，但验收/测试类岗位未完成；
///   未启动   —— 岗位完成数为 0 且总单创建超 7 天。
/// dueDate 全空（勘探确认无人维护），不做硬延期判定；以上均为"风险"口径，非"延期"。
/// </summary>
public static class SprintProgressBuilder
{
    public const int NotStartedDays = 7;

    public static SprintProgressReport Build(IReadOnlyList<SprintTask> tasks,
        string prefix, string prefixDisplay, string versionName, DateTime now)
    {
        var byParent = tasks.Where(t => t.ParentId.Length > 0)
                            .ToLookup(t => t.ParentId);
        var items = new List<ProgressItem>();

        foreach (var top in tasks.Where(t => t.ParentId.Length == 0)
                                 .OrderBy(t => long.TryParse(t.UniqueId, out var n) ? n : long.MaxValue))
        {
            var children = top.TaskId.Length > 0 ? byParent[top.TaskId].ToList() : new List<SprintTask>();
            var subDone = children.Count(c => c.IsDone);
            var pending = children.Where(c => !c.IsDone)
                                  .Select(c => TbClient.ExtractStage(c.Title))
                                  .Distinct().ToList();
            items.Add(new ProgressItem(
                $"{prefix}-{top.UniqueId}", top.Title, top.Module, top.IsDone,
                subDone, children.Count, pending,
                ComputeRisk(top, children, subDone, now)));
        }

        return new SprintProgressReport(versionName, prefixDisplay,
            tasks.Count, tasks.Count(t => t.IsDone), items);
    }

    internal static string? ComputeRisk(SprintTask top, IReadOnlyList<SprintTask> children, int subDone, DateTime now)
    {
        if (top.IsDone) return null;
        if (children.Count > 0 && subDone == children.Count) return "待关单";

        var devDone = children.Any(c => c.IsDone && TbClient.ExtractStage(c.Title).Contains("开发"));
        var acceptancePending = children.Any(c => !c.IsDone &&
            (TbClient.ExtractStage(c.Title).Contains("验收") || TbClient.ExtractStage(c.Title).Contains("测试")));
        if (devDone && acceptancePending) return "收尾停滞";

        if (subDone == 0 && top.Created is { } created && (now - created).TotalDays > NotStartedDays)
            return "未启动";
        return null;
    }

    /// <summary>正文拼装（确定性；LLM 只填 summary 段）。分组：模块（空归"其他"），组内按工单号。</summary>
    public static string BuildBody(SprintProgressReport r, string summary)
    {
        var sb = new StringBuilder();
        var display = r.PrefixDisplay.Length > 0 ? $"{r.VersionName}（{r.PrefixDisplay}）" : r.VersionName;
        sb.AppendLine($"【版本进度】{display}  完成 {r.Done}/{r.Total}（{r.Percent}%）");
        sb.AppendLine();
        sb.AppendLine("【版本总结】");
        sb.AppendLine(summary.Trim());
        sb.AppendLine();

        var risks = r.RiskItems.ToList();
        if (risks.Count > 0)
        {
            sb.AppendLine("【风险单子】");
            var i = 0;
            foreach (var item in risks)
            {
                var stations = item.PendingStations.Count > 0
                    ? $" — 未完成岗位：{string.Join("、", item.PendingStations)}" : "";
                sb.AppendLine($"{++i} {item.TicketId} {item.Title}{stations} [{item.Risk}]");
            }
            sb.AppendLine();
        }

        var undone = r.Items.Where(x => !x.IsDone).ToList();
        if (undone.Count > 0)
        {
            sb.AppendLine("【未完成单子】");
            foreach (var g in undone.GroupBy(x => x.Module.Length > 0 ? x.Module : "其他"))
            {
                sb.AppendLine($"{g.Key}：");
                foreach (var item in g)
                    sb.AppendLine($"  {item.TicketId} {item.Title}（{item.SubDone}/{item.SubTotal}）");
            }
        }
        return sb.ToString().TrimEnd() + "\n";
    }

    /// <summary>解析 task/query 响应为迭代任务列表（含模块与创建时间；缺 uniqueId 跳过）。</summary>
    public static List<SprintTask> ParseSprintTasks(string json)
    {
        var list = new List<SprintTask>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var t in arr.EnumerateArray())
        {
            if (!t.TryGetProperty("uniqueId", out var uid)) continue;
            var uidStr = uid.ValueKind == JsonValueKind.Number ? uid.GetInt64().ToString() : uid.GetString();
            if (string.IsNullOrEmpty(uidStr)) continue;

            var isDone = t.TryGetProperty("isDone", out var d) && d.ValueKind == JsonValueKind.True;
            var title = t.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String
                ? c.GetString()!.Trim() : "";
            var taskId = t.TryGetProperty("id", out var tid) && tid.ValueKind == JsonValueKind.String
                ? tid.GetString()! : "";
            var parentId = t.TryGetProperty("parentTaskId", out var pid) && pid.ValueKind == JsonValueKind.String
                ? pid.GetString()! : "";
            if (parentId.Length == 0 && t.TryGetProperty("ancestorIds", out var anc)
                && anc.ValueKind == JsonValueKind.Array && anc.GetArrayLength() > 0)
            {
                var last = anc[anc.GetArrayLength() - 1];
                if (last.ValueKind == JsonValueKind.String) parentId = last.GetString()!;
            }

            // 模块 = customfields 首个 commongroup 的 value[0].title（勘探样本："基础功能"）
            var module = "";
            if (t.TryGetProperty("customfields", out var cfs) && cfs.ValueKind == JsonValueKind.Array)
            {
                foreach (var cf in cfs.EnumerateArray())
                {
                    if (!cf.TryGetProperty("type", out var ty) || ty.GetString() != "commongroup") continue;
                    if (cf.TryGetProperty("value", out var vals) && vals.ValueKind == JsonValueKind.Array
                        && vals.GetArrayLength() > 0
                        && vals[0].TryGetProperty("title", out var mt) && mt.ValueKind == JsonValueKind.String)
                        module = mt.GetString()!;
                    break;
                }
            }

            DateTime? created = null;
            if (t.TryGetProperty("created", out var cr) && cr.ValueKind == JsonValueKind.String
                && DateTime.TryParse(cr.GetString(), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var dt))
                created = dt;

            list.Add(new SprintTask(uidStr!, title, isDone, taskId, parentId, module, created));
        }
        return list;
    }
}
