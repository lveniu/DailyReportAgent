namespace DailyReportAgent.App;

/// <summary>
/// 设计 token —— 来源：awesome-design-md / Notion 设计系统（references/notion.md）。
/// 核心语言：暖白纸感底色、whisper 级细边框（黑 10% 透明度）、近黑正文（黑 95%）、
/// 单一 Notion Blue 强调色、克制的状态色。集中定义，窗体只引用不硬编码。
/// </summary>
public static class UiTheme
{
    // ---- 颜色（Notion palette） ----
    public static readonly Color Primary = Color.FromArgb(242, 0, 0, 0);            // 近黑正文 rgba(0,0,0,0.95)
    public static readonly Color Accent = ColorTranslator.FromHtml("#0075DE");      // Notion Blue：主按钮/激活态
    public static readonly Color AccentDark = ColorTranslator.FromHtml("#005BAB");  // 主按钮 hover（Active Blue）
    public static readonly Color Background = ColorTranslator.FromHtml("#F6F5F4");  // 暖白窗体底（黄褐底调）
    public static readonly Color Surface = Color.White;                             // 纯白卡片面
    public static readonly Color Border = Color.FromArgb(26, 0, 0, 0);              // whisper 边框 rgba(0,0,0,0.1)
    public static readonly Color BorderSolid = ColorTranslator.FromHtml("#E6E4E2"); // 需要不透明边框时的等效暖灰
    public static readonly Color Danger = ColorTranslator.FromHtml("#DD5B00");      // Notion 警示橙（替代刺眼红）
    public static readonly Color DangerDeep = ColorTranslator.FromHtml("#B34A00");  // 警示文字加深（小字对比度）
    public static readonly Color TextMuted = ColorTranslator.FromHtml("#615D59");   // 暖灰次要文字 Warm Gray 500
    public static readonly Color TextFaint = ColorTranslator.FromHtml("#A39E98");   // 占位/禁用 Warm Gray 300
    public static readonly Color StatusDraft = ColorTranslator.FromHtml("#A39E98");
    public static readonly Color StatusSent = ColorTranslator.FromHtml("#1AAE39");  // Notion 完成绿
    public static readonly Color StatusFailed = ColorTranslator.FromHtml("#DD5B00");
    public static readonly Color DisabledBack = ColorTranslator.FromHtml("#EDECEA");// 暖调禁用底
    public static readonly Color DisabledText = ColorTranslator.FromHtml("#A39E98");

    // ---- 派生表面（Notion 的 tinted surfaces） ----
    public static readonly Color SurfaceTint = ColorTranslator.FromHtml("#F6F5F4"); // 预览框/只读区底
    public static readonly Color NavHover = Color.FromArgb(13, 0, 0, 0);            // 悬停 rgba(0,0,0,0.05)
    public static readonly Color NavActiveBack = ColorTranslator.FromHtml("#F2F9FF");// 激活底：Badge Blue Bg
    public static readonly Color AccentSoft = ColorTranslator.FromHtml("#F2F9FF");  // 蓝调徽章底
    public static readonly Color BannerBack = ColorTranslator.FromHtml("#FDF1E8");  // 警示条底（暖橙 tint）

    // ---- 字体（Segoe UI 作为 NotionInter/Inter 的系统回退；层级对齐 Notion 的 400/500/600 三级） ----
    public static readonly Font FontBody = new("Segoe UI", 9.5f);                          // Body 400
    public static readonly Font FontLabel = new("Segoe UI", 9f);                           // Caption
    public static readonly Font FontTitle = new("Segoe UI Semibold", 13.5f);               // 页标题（600）
    public static readonly Font FontSection = new("Segoe UI Semibold", 9.5f);              // 卡片标题（600）
    public static readonly Font FontMono = new("Consolas", 10f);                           // 正文编辑区

    // ---- 控件样式 ----

    /// <summary>主操作按钮：Notion Blue 底白字，4px 视觉圆角由扁平近似。</summary>
    public static void StylePrimary(Button b)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 0;
        b.BackColor = Accent;
        b.ForeColor = Color.White;
        b.Font = new Font("Segoe UI Semibold", 9.5f);   // Notion 按钮字重 600
        b.Cursor = Cursors.Hand;
        b.FlatAppearance.MouseOverBackColor = AccentDark;
        b.EnabledChanged += (_, _) => ApplyPrimaryEnabledState(b);
        ApplyPrimaryEnabledState(b);
    }

    private static void ApplyPrimaryEnabledState(Button b)
    {
        // 禁用态明确可辨（Flat 按钮默认禁用观感不明显）
        b.BackColor = b.Enabled ? Accent : DisabledBack;
        b.ForeColor = b.Enabled ? Color.White : DisabledText;
    }

    /// <summary>次要按钮：白底 + whisper 边框 + 近黑字（Notion Secondary）。</summary>
    public static void StyleSecondary(Button b)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderColor = BorderSolid;
        b.FlatAppearance.BorderSize = 1;
        b.BackColor = Surface;
        b.ForeColor = Primary;
        b.Font = FontBody;
        b.Cursor = Cursors.Hand;
        b.FlatAppearance.MouseOverBackColor = Background;
    }

    /// <summary>危险按钮：白底警示橙字橙描边。</summary>
    public static void StyleDanger(Button b)
    {
        StyleSecondary(b);
        b.ForeColor = Danger;
        b.FlatAppearance.BorderColor = Danger;
    }

    /// <summary>卡片面板：纯白底 + whisper 细边框（Notion 卡片语言：边框如耳语，结构无重量）。</summary>
    public static Panel Card()
    {
        var p = new Panel { BackColor = Surface, Padding = new Padding(14) };
        p.Paint += (s, e) =>
        {
            var panel = (Panel)s!;
            using var pen = new Pen(Border);
            e.Graphics.DrawRectangle(pen, 0, 0, panel.Width - 1, panel.Height - 1);
        };
        return p;
    }

    public static Label SectionLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = FontSection,
        ForeColor = Primary,
        Padding = new Padding(0, 10, 0, 2)
    };

    public static Label MutedLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = FontLabel,
        ForeColor = TextMuted,
        Padding = new Padding(0, 6, 4, 0)
    };

    /// <summary>
    /// 导航按钮：悬停暖灰反馈 + 激活时左侧 3px Notion Blue 指示条。
    /// 激活状态由 Tag 驱动（true=激活），SwitchPage 设置 Tag 后 Invalidate 即可。
    /// </summary>
    public static void StyleNavButton(Button b)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 0;
        b.BackColor = Surface;
        b.ForeColor = TextMuted;
        b.Font = FontBody;
        b.Cursor = Cursors.Hand;
        b.FlatAppearance.MouseOverBackColor = ColorTranslator.FromHtml("#F1EFED");
        b.Paint += (s, e) =>
        {
            var btn = (Button)s!;
            if (btn.Tag is true)
            {
                using var brush = new SolidBrush(Accent);
                e.Graphics.FillRectangle(brush, 0, 6, 3, btn.Height - 12);
            }
        };
    }

    /// <summary>状态胶囊底色（Notion pill badge：tinted 底 + 加深前景）。</summary>
    public static (Color Back, Color Fore) StatusPill(string status) => status switch
    {
        "sent" => (ColorTranslator.FromHtml("#EAF7ED"), ColorTranslator.FromHtml("#147A2B")),
        "failed" => (ColorTranslator.FromHtml("#FDF1E8"), ColorTranslator.FromHtml("#B34A00")),
        _ => (ColorTranslator.FromHtml("#F1EFED"), ColorTranslator.FromHtml("#615D59")),
    };
}
