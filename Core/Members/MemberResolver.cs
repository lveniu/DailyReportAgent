namespace DailyReportAgent.Core.Members;

/// <summary>
/// 组员身份解析：tb 中文名 → svn 账号名。
/// 规则（确定性）：显式填写的 svn 名优先；未填时用 tb 名的全拼小写（如 余涛源 → yutaoyuan）。
/// </summary>
public static class MemberResolver
{
    /// <summary>中文姓名 → 全拼小写。非汉字字符原样保留（字母数字直接透传）。</summary>
    public static string ToPinyin(string chineseName)
    {
        if (string.IsNullOrWhiteSpace(chineseName)) return "";
        var sb = new System.Text.StringBuilder();
        foreach (var ch in chineseName.Trim())
        {
            if (TinyPinyin.PinyinHelper.IsChinese(ch))
                sb.Append(TinyPinyin.PinyinHelper.GetPinyin(ch));
            else if (!char.IsWhiteSpace(ch))
                sb.Append(ch);
        }
        return sb.ToString().ToLowerInvariant();
    }

    /// <summary>解析组员的 svn 账号名：显式 svn 名优先，空则 tb 名转拼音。</summary>
    public static string ResolveSvnName(string tbName, string svnName)
        => !string.IsNullOrWhiteSpace(svnName) ? svnName.Trim() : ToPinyin(tbName);

    private static readonly char[] Delims = { ',', '，', ';', '；', '、', ' ' };

    /// <summary>多值拆分：支持逗号/分号/顿号/空格混用，去空去重（保序）。</summary>
    public static List<string> SplitNames(string text) =>
        (text ?? "").Split(Delims, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Distinct().ToList();

    /// <summary>
    /// 解析多组员：tb 名与 svn 名按位置一一对应；svn 名缺位/留空 = 对应 tb 名转拼音。
    /// svn 名多于 tb 名时，多出的部分作为"仅 svn 名"组员（无 tb 名，跳过 tb 状态标题注入不受影响）。
    /// </summary>
    public static List<(string TbName, string SvnName)> ParseMembers(string tbText, string svnText)
    {
        var tbNames = SplitNames(tbText);
        var svnNames = SplitNames(svnText);
        var result = new List<(string, string)>();
        for (var i = 0; i < Math.Max(tbNames.Count, svnNames.Count); i++)
        {
            var tb = i < tbNames.Count ? tbNames[i] : "";
            var svn = i < svnNames.Count ? svnNames[i] : "";
            var resolved = ResolveSvnName(tb, svn);
            if (resolved.Length > 0) result.Add((tb, resolved));
        }
        return result;
    }
}
