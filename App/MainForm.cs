using DailyReportAgent.Core;
using DailyReportAgent.Core.Assembling;
using DailyReportAgent.Core.Collectors;
using DailyReportAgent.Core.Llm;
using DailyReportAgent.Core.Logging;
using DailyReportAgent.Core.Models;
using DailyReportAgent.Core.Push;
using DailyReportAgent.Core.Tb;
using DailyReportAgent.Core.Vault;

namespace DailyReportAgent.App;

/// <summary>
/// 主窗体：左导航 + 五页面（日报/仓库/定时/日志/设置）。
/// 只做 UI 绑定与 Core 调用；按钮联锁契约（SPEC §7）在日报页保持不变。
/// </summary>
public class MainForm : Form
{
    private AppConfig _cfg = new();
    private string _cfgPath = "";
    private bool _svnAvailable;
    private bool _gitAvailable;
    private ReportWorkflow.GenerateResult? _lastResult;
    private readonly AppLogger _logger = new();
    private DailyScheduler? _scheduler;
    private NotifyIcon? _tray;
    private bool _reallyClose;

    // ---- 导航 ----
    private readonly Panel _navPanel = new() { Dock = DockStyle.Left, Width = 150, BackColor = UiTheme.Surface };
    private readonly Panel _pageHost = new() { Dock = DockStyle.Fill, BackColor = UiTheme.Background };
    private readonly Dictionary<string, (Button Btn, Panel Page)> _pages = new();

    // ---- 日报页控件 ----
    private readonly DateTimePicker _datePicker = new() { Format = DateTimePickerFormat.Short, Width = 110, Font = UiTheme.FontBody };
    private readonly CheckedListBox _repoList = new()
    {
        Width = 330, Height = 48, CheckOnClick = true, Font = UiTheme.FontBody,
        BorderStyle = BorderStyle.FixedSingle, BackColor = UiTheme.Surface, MultiColumn = true, ColumnWidth = 160
    };
    private readonly Button _btnGenerate = new() { Text = "① 采集并生成日报", Width = 170, Height = 34 };
    private readonly TextBox _bodyBox = new()
    {
        Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
        Font = UiTheme.FontMono, BorderStyle = BorderStyle.None, BackColor = UiTheme.Surface
    };
    private readonly ListView _commitView = new()
    {
        View = View.Details, Dock = DockStyle.Fill, FullRowSelect = true,
        Font = UiTheme.FontBody, BorderStyle = BorderStyle.None, BackColor = UiTheme.Surface
    };
    private readonly ComboBox _targetCombo = new() { Width = 150, DropDownStyle = ComboBoxStyle.DropDownList, Font = UiTheme.FontBody };
    private readonly Button _btnPush = new() { Text = "② 推送钉钉", Width = 120, Height = 32, Enabled = false };
    private bool _dirty;   // 正文被编辑过、尚未落盘
    private readonly Label _statusDot = new() { Text = "●", AutoSize = true, Font = new Font("Segoe UI", 11f) };
    private readonly Label _statusText = new() { AutoSize = true, Font = UiTheme.FontBody, ForeColor = UiTheme.Primary };
    private readonly Label _statsText = new() { AutoSize = true, Font = UiTheme.FontLabel, ForeColor = UiTheme.TextMuted };
    private readonly Label _reportBanner = new()
    {
        Dock = DockStyle.Top, Height = 0, ForeColor = UiTheme.DangerDeep, Font = UiTheme.FontLabel,
        BackColor = UiTheme.BannerBack, Padding = new Padding(10, 7, 0, 0)
    };
    private readonly ToolTip _tooltip = new();

    // ---- 组员日报页控件 ----
    private readonly DateTimePicker _tmDatePicker = new() { Format = DateTimePickerFormat.Short, Width = 110, Font = UiTheme.FontBody };
    private readonly CheckedListBox _tmMemberList = new()                                          // 常用组员：勾选即参与生成（多选友好）
    {
        Height = 60, CheckOnClick = true, Font = UiTheme.FontBody,
        BorderStyle = BorderStyle.FixedSingle, BackColor = UiTheme.Surface, MultiColumn = true, ColumnWidth = 150,
        IntegralHeight = false   // 精确高度，防止自动取整裁掉半行文字
    };
    private readonly TextBox _tmTbName = new() { Width = 170, Font = UiTheme.FontBody };           // 新组员 tb 名（多人逗号分隔；生成后自动进常用列表）
    private readonly Label _tmResolved = new() { AutoSize = true, Font = UiTheme.FontLabel, ForeColor = UiTheme.TextMuted };
    private readonly Button _tmGenerate = new() { Text = "采集并生成", Width = 136, Height = 34 };
    private readonly TextBox _tmBodyBox = new()
    {
        Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
        Font = UiTheme.FontMono, BorderStyle = BorderStyle.None, BackColor = UiTheme.Surface
    };
    private readonly ListView _tmCommitView = new()
    {
        View = View.Details, Dock = DockStyle.Fill, FullRowSelect = true,
        Font = UiTheme.FontBody, BorderStyle = BorderStyle.None, BackColor = UiTheme.Surface
    };
    private readonly Button _tmCopy = new() { Text = "复制正文", Width = 100, Height = 30, Enabled = false };
    private readonly Label _tmStats = new() { AutoSize = true, Font = UiTheme.FontLabel, ForeColor = UiTheme.TextMuted };

    // ---- 周进度页控件 ----
    // 可输入下拉：候选来自配置的迭代映射 + 近30日 SVN 提交标题提取（实机反馈"没得输入"后改造）
    private readonly ComboBox _spVersionCombo = new() { Width = 220, DropDownStyle = ComboBoxStyle.DropDown, Font = UiTheme.FontBody };
    private readonly Button _spGenerate = new() { Text = "生成周进度", Width = 120, Height = 34 };
    private readonly Label _spStats = new() { AutoSize = true, Font = UiTheme.FontSection, ForeColor = UiTheme.Primary };
    private readonly TextBox _spBodyBox = new()
    {
        Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
        Font = UiTheme.FontMono, BorderStyle = BorderStyle.None, BackColor = UiTheme.Surface
    };
    private readonly ListView _spRiskView = new()
    {
        View = View.Details, Dock = DockStyle.Fill, FullRowSelect = true,
        Font = UiTheme.FontBody, BorderStyle = BorderStyle.None, BackColor = UiTheme.Surface
    };
    private readonly Button _spCopy = new() { Text = "复制正文", Width = 100, Height = 30, Enabled = false };
    private readonly Button _spPush = new() { Text = "推送钉钉", Width = 100, Height = 30, Enabled = false };
    private readonly ComboBox _spTargetCombo = new() { Width = 150, DropDownStyle = ComboBoxStyle.DropDownList, Font = UiTheme.FontBody };

    // ---- 仓库页控件 ----
    private readonly ListView _svnListView = MakeRepoList();
    private readonly ListView _gitListView = MakeRepoList();

    // ---- 定时页控件 ----
    private readonly Label _schCurrent = new()
    {
        AutoSize = true, Font = UiTheme.FontBody, ForeColor = UiTheme.Primary, Padding = new Padding(0, 2, 0, 2)
    };
    private readonly CheckBox _schEnabled = new() { Text = "启用定时生成", AutoSize = true, Font = UiTheme.FontBody };
    private readonly DateTimePicker _schTime = new() { Format = DateTimePickerFormat.Time, ShowUpDown = true, Width = 90, Font = UiTheme.FontBody };
    private readonly ComboBox _schAction = new() { Width = 260, DropDownStyle = ComboBoxStyle.DropDownList, Font = UiTheme.FontBody };
    private readonly CheckBox _schWorkdays = new() { Text = "仅工作日", AutoSize = true, Font = UiTheme.FontBody, Checked = true };
    private readonly CheckBox _trayEnabled = new() { Text = "关闭窗口时最小化到系统托盘（定时器需要程序常驻）", AutoSize = true, Font = UiTheme.FontBody };
    private readonly Label _schNext = new() { AutoSize = true, Font = UiTheme.FontLabel, ForeColor = UiTheme.TextMuted };

    // ---- 日志页控件 ----
    private readonly ListView _logView = new()
    {
        View = View.Details, Dock = DockStyle.Fill, FullRowSelect = true,
        Font = UiTheme.FontBody, BorderStyle = BorderStyle.None, BackColor = UiTheme.Surface
    };
    private readonly ComboBox _logFilter = new() { Width = 110, DropDownStyle = ComboBoxStyle.DropDownList, Font = UiTheme.FontBody };

    // ---- 设置页控件 ----
    private readonly TextBox _setVault = new() { Width = 360, Font = UiTheme.FontBody };
    private readonly TextBox _setReportDir = new() { Width = 140, Font = UiTheme.FontBody };
    private readonly TextBox _setAuthor = new() { Width = 140, Font = UiTheme.FontBody };
    private readonly TextBox _setLlmUrl = new() { Width = 360, Font = UiTheme.FontBody };
    private readonly TextBox _setLlmModel = new() { Width = 140, Font = UiTheme.FontBody };
    private readonly TextBox _setLlmKey = new() { Width = 300, UseSystemPasswordChar = true, Font = UiTheme.FontBody };
    private readonly ListView _dingListView = MakeRepoList();

    // ---- Teambition 控件 ----
    private readonly CheckBox _tbEnabled = new() { Text = "启用 Teambition 状态判定（【进行中】/【完成】由 tb 任务完成态决定）", AutoSize = true, Font = UiTheme.FontBody };
    private readonly ListView _tbListView = MakeRepoList();
    private readonly CheckBox _fetchDiff = new() { Text = "生成时拉取代码差异供 AI 归纳（SVN 走网络，仓库多时会变慢）", AutoSize = true, Font = UiTheme.FontBody };
    // ---- 日志模板控件 ----
    private readonly CheckedListBox _tplList = new()
    {
        Width = 240, Height = 96, CheckOnClick = true, Font = UiTheme.FontBody, BorderStyle = BorderStyle.FixedSingle
    };
    private readonly TextBox _tplPreview = new()
    {
        Width = 430, Height = 96, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        Font = UiTheme.FontLabel, BackColor = UiTheme.SurfaceTint, BorderStyle = BorderStyle.FixedSingle
    };

    // ---- 人设 Prompt 控件 ----
    private readonly CheckedListBox _personaList = new()
    {
        Width = 240, Height = 150, CheckOnClick = true, Font = UiTheme.FontBody, BorderStyle = BorderStyle.FixedSingle
    };
    private readonly TextBox _personaPreview = new()
    {
        Width = 430, Height = 150, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        Font = UiTheme.FontLabel, BackColor = UiTheme.SurfaceTint, BorderStyle = BorderStyle.FixedSingle
    };

    public MainForm()
    {
        Text = "日报 Agent";
        Width = 1120;
        Height = 760;
        MinimumSize = new Size(960, 620);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = UiTheme.Background;
        Font = UiTheme.FontBody;

        BuildNav();
        BuildReportPage();
        BuildTeamReportPage();
        BuildSprintPage();
        BuildReposPage();
        BuildSchedulePage();
        BuildLogsPage();
        BuildSettingsPage();
        SwitchPage("日报");

        Load += (_, _) => Initialize();
        FormClosing += OnFormClosing;
    }

    private static ListView MakeRepoList() => new()
    {
        View = View.Details, FullRowSelect = true, Height = 130, Dock = DockStyle.Top,
        Font = UiTheme.FontBody, BorderStyle = BorderStyle.FixedSingle, BackColor = UiTheme.Surface
    };

    // ================= 导航骨架 =================

    private void BuildNav()
    {
        var title = new Label
        {
            Text = "日报 Agent", Font = UiTheme.FontTitle, ForeColor = UiTheme.Primary,
            Dock = DockStyle.Top, Height = 52, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(16, 0, 0, 0)
        };
        _navPanel.Controls.Add(title);
        _navPanel.Paint += (s, e) =>
        {
            using var pen = new Pen(UiTheme.Border);
            e.Graphics.DrawLine(pen, _navPanel.Width - 1, 0, _navPanel.Width - 1, _navPanel.Height);
        };

        foreach (var name in new[] { "日报", "组员日报", "周进度", "仓库", "定时", "日志", "设置" })  // 实机确认：先添加的在上，按使用频率正序
        {
            var btn = new Button
            {
                Text = "    " + name, Dock = DockStyle.Top, Height = 42, TextAlign = ContentAlignment.MiddleLeft,
            };
            UiTheme.StyleNavButton(btn);
            btn.Click += (_, _) => SwitchPage(name.Trim());
            _navPanel.Controls.Add(btn);
            _navPanel.Controls.SetChildIndex(btn, 0);

            var page = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Background, Padding = new Padding(14, 10, 14, 10), Visible = false, AutoScroll = true };
            _pageHost.Controls.Add(page);
            _pages[name] = (btn, page);
        }
        // title 顶置
        _navPanel.Controls.SetChildIndex(title, _navPanel.Controls.Count - 1);

        Controls.Add(_pageHost);
        Controls.Add(_navPanel);
    }

    private void SwitchPage(string name)
    {
        foreach (var (n, (btn, page)) in _pages)
        {
            var active = n == name;
            page.Visible = active;
            btn.Tag = active;                       // 驱动左侧强调指示条（UiTheme.StyleNavButton）
            btn.BackColor = active ? UiTheme.NavActiveBack : UiTheme.Surface;
            btn.ForeColor = active ? UiTheme.Accent : UiTheme.TextMuted;
            btn.Font = active ? UiTheme.FontSection : UiTheme.FontBody;
            btn.Invalidate();
        }
        if (name == "日志") RefreshLogView();
        if (name == "定时") RefreshScheduleView();
        if (name == "周进度") _ = LoadVersionCandidatesAsync();   // 近30日 SVN 版本候选，后台加载一次
    }

    private static Panel Card(string title, Control content, int? height = null)
    {
        var card = UiTheme.Card();
        card.Dock = DockStyle.Top;
        if (height.HasValue) card.Height = height.Value;
        else card.AutoSize = true;
        var lbl = new Label
        {
            Text = title, Font = UiTheme.FontSection, ForeColor = UiTheme.Primary,
            Dock = DockStyle.Top, Height = 26
        };
        content.Dock = height.HasValue ? DockStyle.Fill : DockStyle.Top;
        card.Controls.Add(content);
        card.Controls.Add(lbl);
        card.Margin = new Padding(0, 0, 0, 10);
        return card;
    }

    // ================= 页面 1：日报 =================

    private void BuildReportPage()
    {
        var page = _pages["日报"].Page;

        UiTheme.StylePrimary(_btnGenerate);
        UiTheme.StylePrimary(_btnPush);

        // 参数卡：TableLayout 固定分栏（Flow 布局在窄窗口下会重叠/裁剪按钮）
        // 用户名框已移除：SVN 按仓库账号名过滤、Git 按仓库作者名过滤（均在仓库页配置）
        var paramTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1 };
        paramTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));            // 日期label
        paramTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));            // 日期
        paramTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));            // 仓库label
        paramTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));            // 仓库列表（定宽，不再拉满全屏）
        paramTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));        // 弹性空白
        paramTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));            // 生成按钮
        void AddCell(Control c, int topPad)
        {
            c.Anchor = AnchorStyles.Left;
            c.Margin = new Padding(2, topPad, 4, 0);
            paramTable.Controls.Add(c);
        }
        AddCell(UiTheme.MutedLabel("日期"), 8);
        AddCell(_datePicker, 4);
        AddCell(UiTheme.MutedLabel("仓库"), 8);
        _repoList.Width = 300;   // 紧凑宽度：仓库名不长，480 会留大片空白
        _repoList.Margin = new Padding(2, 4, 8, 4);
        paramTable.Controls.Add(_repoList);
        paramTable.Controls.Add(new Panel { Width = 1, Height = 1 });   // 弹性占位
        _btnGenerate.Anchor = AnchorStyles.Right;
        _btnGenerate.Margin = new Padding(0, 6, 8, 0);
        paramTable.Controls.Add(_btnGenerate);

        var paramCard = UiTheme.Card();
        paramCard.Dock = DockStyle.Top;
        paramCard.Height = 74;
        paramCard.Controls.Add(paramTable);

        // 中部左右
        _commitView.Columns.Add("仓库", 100);
        _commitView.Columns.Add("版本", 76);
        _commitView.Columns.Add("Message / 状态", 320);

        var leftCard = UiTheme.Card();
        leftCard.Controls.Add(_bodyBox);
        var rightCard = UiTheme.Card();
        rightCard.Controls.Add(_commitView);

        var split = new SplitContainer { Dock = DockStyle.Fill, BackColor = UiTheme.Background, SplitterWidth = 6 };
        split.Panel1.Controls.Add(leftCard);
        split.Panel2.Controls.Add(rightCard);
        leftCard.Dock = rightCard.Dock = DockStyle.Fill;
        split.SplitterDistance = 560;

        var mid = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 8), BackColor = UiTheme.Background };
        mid.Controls.Add(split);

        // 操作卡：TableLayout 固定列 + 垂直居中对齐——左侧"目标群+推送"操作组，右侧状态组，中间弹性
        var actionTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 1 };
        for (var i = 0; i < 3; i++) actionTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actionTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // 弹性：状态组推到右侧
        for (var i = 0; i < 3; i++) actionTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actionTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        void AddAction(Control c, int left = 0, int right = 8)
        {
            c.Anchor = AnchorStyles.Left;   // 行高 100%，Anchor Left = 垂直居中
            c.Margin = new Padding(left, 0, right, 0);
            actionTable.Controls.Add(c);
        }
        AddAction(UiTheme.MutedLabel("目标群"), 2, 6);
        AddAction(_targetCombo, 0, 10);
        AddAction(_btnPush);
        actionTable.Controls.Add(new Panel { Width = 1, Height = 1 });          // 弹性占位
        AddAction(_statusDot, 0, 2);
        AddAction(_statusText, 0, 10);
        AddAction(_statsText, 0, 6);
        var actionCard = UiTheme.Card();
        actionCard.Dock = DockStyle.Bottom;
        actionCard.Height = 58;
        actionCard.Controls.Add(actionTable);

        page.Controls.Add(mid);
        page.Controls.Add(paramCard);
        page.Controls.Add(_reportBanner);
        page.Controls.Add(actionCard);

        _btnGenerate.Click += async (_, _) => await OnGenerateAsync();
        _btnPush.Click += async (_, _) => await OnPushAsync();
        _bodyBox.TextChanged += (_, _) => _dirty = true;   // 推送前自动重新落盘
        SetStatus(null, "未生成");
    }

    // ================= 页面 1b：组员日报 =================
    // 输入 tb 名（+可选 svn 名，留空自动转拼音），用同一条生成链路给组员出日报。
    // 只生成+复制，不写 Vault、不推送（组员日报由本人过目后自行处理）。

    private void BuildTeamReportPage()
    {
        var page = _pages["组员日报"].Page;

        UiTheme.StylePrimary(_tmGenerate);
        UiTheme.StyleSecondary(_tmCopy);

        // 三行布局：第1行 日期 | 新增输入 | 弹性 | 生成按钮；第2行 组员勾选列表独占整行；第3行 解析预览独占。
        // 此前单行横排：列表+输入框总宽超过窗口，新增框被裁到窗口外（实机截图）——改为纵向分层，宽度自适应不再溢出。
        var paramTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 3 };
        for (var i = 0; i < 4; i++) paramTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        paramTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // 弹性空白
        paramTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));       // 生成按钮
        paramTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        paramTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        paramTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        void AddCell(Control c, int topPad)
        {
            c.Anchor = AnchorStyles.Left;
            c.Margin = new Padding(2, topPad, 6, 0);
            paramTable.Controls.Add(c);
        }
        AddCell(UiTheme.MutedLabel("日期"), 8);
        AddCell(_tmDatePicker, 4);
        AddCell(UiTheme.MutedLabel("新增"), 8);
        AddCell(_tmTbName, 4);
        paramTable.Controls.Add(new Panel { Width = 1, Height = 1 });          // 弹性占位
        _tmGenerate.Anchor = AnchorStyles.Right;
        _tmGenerate.Margin = new Padding(0, 5, 8, 0);
        paramTable.Controls.Add(_tmGenerate);
        // 第2行：组员勾选列表独占整行，左右锚定随窗口伸缩（固定高 52，两行多列）
        _tmMemberList.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
        _tmMemberList.Margin = new Padding(4, 6, 8, 2);
        paramTable.Controls.Add(_tmMemberList, 0, 1);
        paramTable.SetColumnSpan(_tmMemberList, 6);
        // 第3行：预览标签跨全部列，防溢出
        _tmResolved.AutoSize = true;
        _tmResolved.MaximumSize = new Size(1200, 0);
        _tmResolved.Margin = new Padding(4, 2, 4, 2);
        paramTable.Controls.Add(_tmResolved, 0, 2);
        paramTable.SetColumnSpan(_tmResolved, 6);

        _tooltip.SetToolTip(_tmMemberList, "勾选参与本次生成的常用组员（生成过一次即自动记住）；右键可移除");
        _tooltip.SetToolTip(_tmTbName, "首次生成的新组员填这里：Teambition 中文名，多人用逗号分隔；svn 名自动按拼音生成");

        var paramCard = UiTheme.Card();
        paramCard.Dock = DockStyle.Top;
        paramCard.Height = 150;   // 三行：参数行 42 + 勾选列表 60 + 预览行
        paramCard.Controls.Add(paramTable);

        // 右键移除常用组员
        _tmMemberList.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            var idx = _tmMemberList.IndexFromPoint(e.Location);
            if (idx < 0) return;
            var name = (string)_tmMemberList.Items[idx]!;
            if (MessageBox.Show($"从常用组员中移除「{name}」？", "移除", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            _cfg.TeamMembers.RemoveAll(x => x.TbName == name);
            _cfg.Save(_cfgPath);
            RefreshTeamMemberCombo();
            UpdateResolved();
        };

        _tmCommitView.Columns.Add("仓库", 100);
        _tmCommitView.Columns.Add("版本", 76);
        _tmCommitView.Columns.Add("Message / 状态", 320);

        var leftCard = UiTheme.Card();
        leftCard.Controls.Add(_tmBodyBox);
        var rightCard = UiTheme.Card();
        rightCard.Controls.Add(_tmCommitView);
        var split = new SplitContainer { Dock = DockStyle.Fill, BackColor = UiTheme.Background, SplitterWidth = 6 };
        split.Panel1.Controls.Add(leftCard);
        split.Panel2.Controls.Add(rightCard);
        leftCard.Dock = rightCard.Dock = DockStyle.Fill;
        split.SplitterDistance = 560;
        var mid = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 8), BackColor = UiTheme.Background };
        mid.Controls.Add(split);

        // 操作卡：与日报页同构——左操作、右状态、垂直居中
        var actionTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1 };
        actionTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actionTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actionTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actionTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _tmCopy.Anchor = AnchorStyles.Left;
        _tmCopy.Margin = new Padding(2, 0, 8, 0);
        actionTable.Controls.Add(_tmCopy);
        actionTable.Controls.Add(new Panel { Width = 1, Height = 1 });
        _tmStats.Anchor = AnchorStyles.Right;
        _tmStats.Margin = new Padding(0, 0, 6, 0);
        actionTable.Controls.Add(_tmStats);
        var actionCard = UiTheme.Card();
        actionCard.Dock = DockStyle.Bottom;
        actionCard.Height = 58;
        actionCard.Controls.Add(actionTable);

        page.Controls.Add(mid);
        page.Controls.Add(paramCard);
        page.Controls.Add(actionCard);

        // svn 名实时预览（拼音自动生成的透明化：让你看到实际将用哪个名字过滤）
        void UpdateResolved()
        {
            var members = ParseTeamMembers();
            _tmResolved.Text = members.Count == 0 ? ""
                : "过滤名单：" + string.Join("   ", members.Select(m =>
                      m.TbName.Length > 0 ? $"{m.TbName} → {m.SvnName}" : m.SvnName));
        }
        _tmTbName.TextChanged += (_, _) => UpdateResolved();
        _tmMemberList.ItemCheck += (_, _) => BeginInvoke(UpdateResolved);   // ItemCheck 触发时勾选态未更新，延后读取

        _tmGenerate.Click += async (_, _) => await OnTeamGenerateAsync();
        _tmCopy.Click += (_, _) =>
        {
            if (_tmBodyBox.Text.Length > 0) { Clipboard.SetText(_tmBodyBox.Text); _tmCopy.Text = "已复制 ✓"; }
        };
        _tmBodyBox.TextChanged += (_, _) => _tmCopy.Text = "复制正文";
    }

    // ================= 页面 1c：周进度 =================
    // 链路（勘探已验证）：配置迭代映射 → TQL q=sprintId 拉版本全部单子（7b: 783/957 过滤生效）
    // → 岗位子单聚合 + 三条风险规则（确定性代码）→ LLM 仅写版本总结（事实校验+fallback）。
    // dueDate 无人维护 → 不提"延期"，统一"风险"口径。不写 Vault、无状态机。

    private void BuildSprintPage()
    {
        var page = _pages["周进度"].Page;

        UiTheme.StylePrimary(_spGenerate);
        UiTheme.StyleSecondary(_spCopy);
        UiTheme.StylePrimary(_spPush);

        // 参数卡：版本下拉 | 弹性 | 生成按钮
        var paramTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1 };
        paramTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        paramTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        paramTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        paramTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var verLabel = UiTheme.MutedLabel("版本");
        verLabel.Anchor = AnchorStyles.Left;
        verLabel.Margin = new Padding(2, 8, 4, 0);
        paramTable.Controls.Add(verLabel);
        _spVersionCombo.Anchor = AnchorStyles.Left;
        _spVersionCombo.Margin = new Padding(2, 5, 4, 0);
        paramTable.Controls.Add(_spVersionCombo);
        paramTable.Controls.Add(new Panel { Width = 1, Height = 1 });
        _spGenerate.Anchor = AnchorStyles.Right;
        _spGenerate.Margin = new Padding(0, 6, 8, 0);
        paramTable.Controls.Add(_spGenerate);
        _tooltip.SetToolTip(_spVersionCombo, "版本 = tb 迭代。在「设置 → Teambition 项目 → 迭代映射」里配置 sprintId 与版本名");

        var paramCard = UiTheme.Card();
        paramCard.Dock = DockStyle.Top;
        paramCard.Height = 74;
        paramCard.Controls.Add(paramTable);

        // 统计条：完成率 + 风险数
        var statsCard = UiTheme.Card();
        statsCard.Dock = DockStyle.Top;
        statsCard.Height = 44;
        _spStats.Dock = DockStyle.Fill;
        _spStats.TextAlign = ContentAlignment.MiddleLeft;
        _spStats.Text = "尚未生成";
        statsCard.Controls.Add(_spStats);
        statsCard.Margin = new Padding(0, 6, 0, 0);

        // 中部：左正文（可编辑）/ 右风险列表（只读）
        _spRiskView.Columns.Add("工单", 110);
        _spRiskView.Columns.Add("标题", 190);
        _spRiskView.Columns.Add("未完成岗位 / 风险", 220);
        var leftCard = UiTheme.Card();
        leftCard.Controls.Add(_spBodyBox);
        var rightCard = UiTheme.Card();
        rightCard.Controls.Add(_spRiskView);
        var split = new SplitContainer { Dock = DockStyle.Fill, BackColor = UiTheme.Background, SplitterWidth = 6 };
        split.Panel1.Controls.Add(leftCard);
        split.Panel2.Controls.Add(rightCard);
        leftCard.Dock = rightCard.Dock = DockStyle.Fill;
        split.SplitterDistance = 560;
        var mid = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 8), BackColor = UiTheme.Background };
        mid.Controls.Add(split);

        // 操作卡：复制 | 目标群 | 推送 | 弹性
        var actionTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1 };
        for (var i = 0; i < 4; i++) actionTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actionTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actionTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        void AddAction(Control c, int left = 2, int right = 8)
        {
            c.Anchor = AnchorStyles.Left;
            c.Margin = new Padding(left, 0, right, 0);
            actionTable.Controls.Add(c);
        }
        AddAction(_spCopy);
        AddAction(UiTheme.MutedLabel("目标群"), 8, 6);
        AddAction(_spTargetCombo, 0, 10);
        AddAction(_spPush);
        actionTable.Controls.Add(new Panel { Width = 1, Height = 1 });
        var actionCard = UiTheme.Card();
        actionCard.Dock = DockStyle.Bottom;
        actionCard.Height = 58;
        actionCard.Controls.Add(actionTable);

        page.Controls.Add(mid);
        page.Controls.Add(statsCard);
        page.Controls.Add(paramCard);
        page.Controls.Add(actionCard);

        _spGenerate.Click += async (_, _) => await OnSprintGenerateAsync();
        _spCopy.Click += (_, _) =>
        {
            if (_spBodyBox.Text.Length > 0) { Clipboard.SetText(_spBodyBox.Text); _spCopy.Text = "已复制 ✓"; }
        };
        _spBodyBox.TextChanged += (_, _) => _spCopy.Text = "复制正文";
        _spPush.Click += async (_, _) => await OnSprintPushAsync();
    }

    /// <summary>
    /// 版本候选：Map 非空 = 已配置迭代映射（可直接生成）；Map 空 = 近30日 SVN 提交标题提取的
    /// （前缀, 版本）对，选择时引导补一次 sprintId 并持久化到该前缀的 tb 项目配置。
    /// </summary>
    private sealed record SprintChoice(AppConfig.TbProjectConfig? Proj, AppConfig.SprintMapping? Map, string Prefix, string Version);
    private readonly List<SprintChoice> _spVersions = new();
    private List<(string Prefix, string Version, List<string> Tickets)> _svnVersionCandidates = new();
    private bool _svnCandidatesLoaded;

    private void RefreshSprintVersions()
    {
        var typed = _spVersionCombo.Text;
        _spVersions.Clear();
        _spVersionCombo.Items.Clear();
        foreach (var proj in _cfg.Teambition.Projects)
            foreach (var m in proj.SprintMappings.Where(m => m.SprintId.Length > 0))
            {
                _spVersions.Add(new SprintChoice(proj, m, proj.Prefix, m.VersionName));
                var tag = proj.DisplayName.Length > 0 ? proj.DisplayName : proj.Prefix;
                _spVersionCombo.Items.Add($"{m.VersionName} ({tag})");
            }
        // 近30日 SVN 提交标题候选（已被映射覆盖的不重复列出）
        foreach (var (prefix, ver, _) in _svnVersionCandidates)
        {
            if (_spVersions.Any(c => c.Version == ver && c.Prefix.Equals(prefix, StringComparison.OrdinalIgnoreCase)))
                continue;
            var proj = _cfg.Teambition.Projects.FirstOrDefault(p =>
                p.Prefix.Equals(prefix, StringComparison.OrdinalIgnoreCase));
            _spVersions.Add(new SprintChoice(proj, null, prefix, ver));
            _spVersionCombo.Items.Add($"{ver} ({prefix} · 近30日提交)");
        }
        if (typed.Length > 0) _spVersionCombo.Text = typed;                       // 保留手输内容
        else if (_spVersionCombo.Items.Count > 0) _spVersionCombo.SelectedIndex = 0;
        _spGenerate.Enabled = _cfg.Teambition.Enabled;
        _tooltip.SetToolTip(_spGenerate, _spGenerate.Enabled ? "" : "需先在「设置」启用 Teambition");

        _spTargetCombo.Items.Clear();
        foreach (var t in _cfg.DingTalk.Targets) _spTargetCombo.Items.Add(t.Name);
        var def = _spTargetCombo.Items.IndexOf(_cfg.DingTalk.DefaultTarget);
        if (_spTargetCombo.Items.Count > 0) _spTargetCombo.SelectedIndex = def >= 0 ? def : 0;
    }

    /// <summary>
    /// 后台加载近30日 SVN 提交标题里的版本候选（不按作者过滤，团队全量；每会话一次）。
    /// 失败静默降级——候选只是便利项，不阻塞手输/已配置映射。
    /// </summary>
    private async Task LoadVersionCandidatesAsync()
    {
        if (_svnCandidatesLoaded || !_svnAvailable || _cfg.Svn.Repos.Count == 0) return;
        _svnCandidatesLoaded = true;
        try
        {
            var from = DateOnly.FromDateTime(DateTime.Today.AddDays(-30));
            var to = DateOnly.FromDateTime(DateTime.Today);
            var entries = await Task.Run(() =>
            {
                var collector = new SvnCollector(new SvnClient());
                var list = new List<CommitEntry>();
                foreach (var repo in _cfg.Svn.Repos)
                {
                    var r = collector.Collect(repo, from, to, "", _cfg.Svn.TimeoutSeconds);
                    if (r.Success) list.AddRange(r.Entries);
                }
                return list;
            });
            _svnVersionCandidates = Core.Grouping.VersionCandidates.ExtractDetailed(entries);
            _logger.Log("周进度", true, $"近30日 SVN 版本候选 {_svnVersionCandidates.Count} 个");
            if (_svnVersionCandidates.Count > 0) RefreshSprintVersions();
        }
        catch (Exception ex)
        {
            _logger.Log("周进度", false, $"版本候选加载失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 解析当前下拉选择/手输文本 → (tb 项目, 含 sprintId 的映射)。
    /// 候选无映射时自动定位：用该版本的工单号查 tb，从任务体读 sprintId（勘探[6]确认任务自带），
    /// 成功即持久化；仅自动定位失败才弹框手填兜底。无法解析返回 null（已提示）。
    /// </summary>
    private async Task<(AppConfig.TbProjectConfig Proj, AppConfig.SprintMapping Map)?> ResolveSprintChoiceAsync()
    {
        SprintChoice? sel = null;
        var idx = _spVersionCombo.SelectedIndex;
        if (idx >= 0 && idx < _spVersions.Count
            && _spVersionCombo.Text == _spVersionCombo.Items[idx].ToString())
            sel = _spVersions[idx];
        else
        {
            var text = _spVersionCombo.Text.Trim();
            if (text.Length == 0) { MessageBox.Show("请选择或输入版本号（如 0.3.1.0）"); return null; }
            // 手输匹配：优先已配置映射，其次 SVN 候选（按显示文本或纯版本号）
            sel = _spVersions
                .Where(c => c.Version == text || $"{c.Version} ({c.Prefix})" == text)
                .OrderBy(c => c.Map is null ? 1 : 0)
                .FirstOrDefault();
            if (sel is null)
            {
                // 纯手输且无候选：唯一 tb 项目时直接挂靠，否则无法确定前缀
                if (_cfg.Teambition.Projects.Count == 1)
                    sel = new SprintChoice(_cfg.Teambition.Projects[0], null,
                        _cfg.Teambition.Projects[0].Prefix, text);
                else
                {
                    MessageBox.Show("存在多个 tb 项目，无法确定该版本属于哪个项目，请从下拉选择带前缀的候选");
                    return null;
                }
            }
        }

        if (sel.Map is not null && sel.Proj is not null) return (sel.Proj, sel.Map);
        if (sel.Proj is null)
        {
            MessageBox.Show($"工单前缀 {sel.Prefix} 尚未配置 Teambition 项目（设置 → Teambition 项目）");
            return null;
        }
        // 已有同版本名映射则复用
        var existing = sel.Proj.SprintMappings.FirstOrDefault(m => m.VersionName == sel.Version && m.SprintId.Length > 0);
        if (existing is not null) return (sel.Proj, existing);

        // 自动定位：该版本近30日提交涉及的工单 → 查 tb 任务体的 sprintId
        var proj2 = sel.Proj;
        var version = sel.Version;
        var tickets = _svnVersionCandidates
            .FirstOrDefault(c => c.Version == version && c.Prefix.Equals(sel.Prefix, StringComparison.OrdinalIgnoreCase))
            .Tickets?.Select(t => t[(t.IndexOf('-') + 1)..]).ToList() ?? new List<string>();
        string? sid = null;
        if (tickets.Count > 0)
        {
            _spGenerate.Text = "定位迭代…";
            try
            {
                var tb = new TbClient(_cfg.Teambition);
                var (found, detail) = await tb.FindSprintIdAsync(proj2, tickets);
                sid = found;
                _logger.Log("周进度", found is not null,
                    $"自动定位迭代 {version}（{sel.Prefix}）: {detail}" + (found is null ? "" : $" → {found}"));
            }
            catch (Exception ex)
            {
                _logger.Log("周进度", false, $"自动定位迭代失败: {ex.Message}");
            }
            finally { _spGenerate.Text = "生成周进度"; }
        }
        // 自动定位失败才手填兜底
        sid ??= TextPromptDialog.Show(this, "补充迭代映射",
            $"未能自动定位版本 {version}（{sel.Prefix}）的 tb 迭代 ID，请手填（24 位，tb_diag.py 可提取）：", "");
        if (string.IsNullOrWhiteSpace(sid)) return null;
        var map = new AppConfig.SprintMapping { SprintId = sid.Trim(), VersionName = version };
        proj2.SprintMappings.Add(map);
        _cfg.Save(_cfgPath);
        RefreshSprintVersions();
        _logger.Log("周进度", true, $"迭代映射已保存：{sid.Trim()} → {version}（{sel.Prefix}）");
        return (proj2, map);
    }

    private async Task OnSprintGenerateAsync()
    {
        _spGenerate.Enabled = false;
        var choice = await ResolveSprintChoiceAsync();
        if (choice is null)
        {
            _spGenerate.Enabled = _cfg.Teambition.Enabled;
            return;
        }
        var (proj, map) = choice.Value;

        _spGenerate.Text = "拉取中…";
        try
        {
            var tb = new TbClient(_cfg.Teambition);
            var (tasks, detail) = await tb.FetchSprintTasksAsync(proj, map.SprintId);
            _logger.Log("周进度", true, $"{map.VersionName}: {detail}");
            if (tasks.Count == 0)
            {
                _spStats.Text = $"迭代 {map.VersionName} 未拉到任务（检查 sprintId 是否正确）";
                return;
            }

            var report = SprintProgressBuilder.Build(
                tasks, proj.Prefix, proj.DisplayName, map.VersionName, DateTime.Now);

            // 风险列表即刻可见，AI 总结随后填充
            _spRiskView.Items.Clear();
            foreach (var item in report.RiskItems)
                _spRiskView.Items.Add(new ListViewItem(new[]
                {
                    item.TicketId, item.Title,
                    $"{string.Join("、", item.PendingStations)} [{item.Risk}]"
                }));
            var riskCount = report.RiskItems.Count();
            _spStats.Text = $"● 版本 {report.VersionName} 完成率 {report.Percent}%（{report.Done}/{report.Total}）   风险 {riskCount} 项";

            _spGenerate.Text = "AI 总结中…";
            var summaryGen = new SprintSummaryGenerator(new AnthropicCompatClient(_cfg.Llm));
            var summary = await summaryGen.GenerateAsync(report);

            _spBodyBox.Text = SprintProgressBuilder.BuildBody(report, summary)
                .Replace("\r\n", "\n").Replace("\n", "\r\n");
            _spCopy.Enabled = true;
            _spPush.Enabled = _spTargetCombo.SelectedItem != null;
            _logger.Log("周进度", true, $"{map.VersionName} 生成完成（{report.Done}/{report.Total}，风险 {riskCount}）");
        }
        catch (Exception ex)
        {
            _logger.Log("周进度", false, $"{ex.GetType().Name}: {ex.Message}");
            MessageBox.Show($"周进度生成失败：{ex.Message}", "错误");
        }
        finally
        {
            _spGenerate.Text = "生成周进度";
            _spGenerate.Enabled = _cfg.Teambition.Enabled;
        }
    }

    private async Task OnSprintPushAsync()
    {
        var targetName = _spTargetCombo.SelectedItem?.ToString();
        var target = _cfg.DingTalk.Targets.FirstOrDefault(t => t.Name == targetName);
        if (target is null || _spBodyBox.Text.Length == 0) return;

        _spPush.Enabled = false;
        try
        {
            var pusher = new DingTalkPusher(new VaultWriter(_cfg.VaultPath, _cfg.ReportDir));
            var title = _spStats.Text.Length > 1 ? $"周进度 {DateTime.Today:yyyy-MM-dd}" : "周进度";
            var result = await pusher.SendAsync(target, title,
                DingTalkPusher.ToDingTalkMarkdown(_spBodyBox.Text));
            _logger.Log("周进度", result.Success,
                result.Success ? $"已推送到 {targetName}" : $"推送失败: {result.ErrMsg}");
            if (!result.Success) MessageBox.Show($"推送失败：{result.ErrMsg}", "错误");
            else _spPush.Text = "已推送 ✓";
        }
        finally { _spPush.Enabled = true; }
    }

    /// <summary>刷新常用组员勾选列表（保留已勾选状态）。</summary>
    private void RefreshTeamMemberCombo()
    {
        var wasChecked = _tmMemberList.CheckedItems.Cast<string>().ToHashSet();
        _tmMemberList.Items.Clear();
        foreach (var m in _cfg.TeamMembers)
            _tmMemberList.Items.Add(m.TbName, wasChecked.Contains(m.TbName));
    }

    /// <summary>
    /// 解析组员：常用列表勾选项 + 新增输入框（多值拆分），去重保序；
    /// svn 名优先取历史记录中该组员的显式配置，否则 tb 名转拼音。
    /// </summary>
    private List<(string TbName, string SvnName)> ParseTeamMembers()
    {
        var names = _tmMemberList.CheckedItems.Cast<string>()
            .Concat(Core.Members.MemberResolver.SplitNames(_tmTbName.Text))
            .Distinct().ToList();
        return names
            .Select(tb =>
            {
                var saved = _cfg.TeamMembers.FirstOrDefault(x => x.TbName == tb)?.SvnName ?? "";
                return (tb, Core.Members.MemberResolver.ResolveSvnName(tb, saved));
            })
            .Where(m => m.Item2.Length > 0)
            .ToList();
    }

    private async Task OnTeamGenerateAsync()
    {
        // 多名支持：tb 名多值（逗号/分号/顿号/空格分隔），svn 名自动生成（历史配置优先，其次拼音）
        var members = ParseTeamMembers();
        if (members.Count == 0) { MessageBox.Show("请勾选常用组员，或在「新增」框输入组员 tb 名（多人用逗号分隔）"); return; }
        if (!_cfg.LlmConfigured) { MessageBox.Show("LLM 未配置（API Key 为空），请到「设置」页填写"); return; }
        var svnRepos = _cfg.Svn.Repos;
        var gitRepos = _cfg.Git.Repos;
        if (svnRepos.Count + gitRepos.Count == 0) { MessageBox.Show("未配置仓库，请到「仓库」页添加"); return; }

        _tmGenerate.Enabled = false;
        try
        {
            var date = DateOnly.FromDateTime(_tmDatePicker.Value.Date);
            var bodies = new List<string>();
            var statsParts = new List<string>();
            var anySuccess = false;
            _tmCommitView.Items.Clear();

            for (var i = 0; i < members.Count; i++)
            {
                var (tbName, svnName) = members[i];
                var label = tbName.Length > 0 ? tbName : svnName;
                _tmGenerate.Text = members.Count == 1 ? "采集中…" : $"采集中 {i + 1}/{members.Count}…";

                try
                {
                    // 组员链路与本人一致：tb 状态判定按工单前缀路由，与执行人无关，天然适用
                    var result = await BuildWorkflow(tbMemberName: tbName)
                        .GenerateAsync(date, svnRepos, gitRepos, svnName, authorOverride: svnName);

                    foreach (var r in result.WeekResults)
                        _logger.Log("组员", r.Success, $"[{label}] {r.RepoName}: {(r.Success ? $"{r.Entries.Count} 条" : r.FailReason)}");
                    foreach (var w in result.TbWarnings)
                        _logger.Log("组员", w.Contains(" hit ["), w);

                    if (result.AllReposFailed)
                    {
                        bodies.Add($"====== {label}（{svnName}） ======\n（全部仓库采集失败）");
                        statsParts.Add($"{label} ✗");
                        continue;
                    }

                    anySuccess = true;
                    // 多人时每人一段，段首带姓名分隔头；单人保持原样
                    bodies.Add(members.Count == 1
                        ? result.AssembledBody
                        : $"====== {label}（{svnName}） ======\n{result.AssembledBody}");
                    AppendCommitList(_tmCommitView, result, members.Count == 1 ? null : label);
                    statsParts.Add($"{label} 今日{result.TodayCommits}/本周{result.WeekCommits}");
                    _logger.Log("组员", true, $"[{label}] 日报生成完成（今日 {result.TodayCommits}，本周 {result.WeekCommits}）");

                    // 记住组员（tb 名），下次下拉直选；已有的显式 svn 名配置保留不覆盖
                    if (tbName.Length > 0 && _cfg.TeamMembers.All(x => x.TbName != tbName))
                        _cfg.TeamMembers.Add(new AppConfig.TeamMemberConfig { TbName = tbName, SvnName = "" });
                }
                catch (ReportGenerationException ex)
                {
                    _logger.Log("组员", false, $"[{label}] {Describe(ex)}");
                    bodies.Add($"====== {label}（{svnName}） ======\n（LLM 生成失败：{ex.Message}）");
                    statsParts.Add($"{label} ✗");
                }
            }

            _cfg.Save(_cfgPath);
            // 本次参与的组员在常用列表中保持勾选，新增输入框清空（下次直接勾选即可）
            RefreshTeamMemberCombo();
            var used = members.Select(m => m.TbName).ToHashSet();
            for (var i = 0; i < _tmMemberList.Items.Count; i++)
                _tmMemberList.SetItemChecked(i, used.Contains((string)_tmMemberList.Items[i]!));
            _tmTbName.Text = "";
            _tmBodyBox.Text = string.Join("\n\n", bodies).Replace("\r\n", "\n").Replace("\n", "\r\n");
            _tmStats.Text = string.Join(" · ", statsParts);
            _tmCopy.Enabled = anySuccess;
        }
        catch (Exception ex)
        {
            _logger.Log("组员", false, Describe(ex));
            MessageBox.Show(ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _tmGenerate.Text = "采集并生成";
            _tmGenerate.Enabled = true;
        }
    }

    // ================= 页面 2：仓库 =================

    private void BuildReposPage()
    {
        var page = _pages["仓库"].Page;

        _svnListView.Columns.Add("别名", 110);
        _svnListView.Columns.Add("地址", 320);
        _svnListView.Columns.Add("账号", 100);
        _svnListView.Columns.Add("密码", 70);

        _gitListView.Columns.Add("别名", 110);
        _gitListView.Columns.Add("本地路径", 320);
        _gitListView.Columns.Add("作者", 100);

        var svnBar = RepoButtonBar(
            onAdd: () => EditSvnRepo(null),
            onEdit: () => { if (_svnListView.SelectedIndices.Count > 0) EditSvnRepo(_svnListView.SelectedIndices[0]); },
            onDel: () =>
            {
                if (_svnListView.SelectedIndices.Count == 0) return;
                _cfg.Svn.Repos.RemoveAt(_svnListView.SelectedIndices[0]);
                SaveCfgAndRefreshRepos();
            });

        var gitBar = RepoButtonBar(
            onAdd: () => EditGitRepo(null),
            onEdit: () => { if (_gitListView.SelectedIndices.Count > 0) EditGitRepo(_gitListView.SelectedIndices[0]); },
            onDel: () =>
            {
                if (_gitListView.SelectedIndices.Count == 0) return;
                _cfg.Git.Repos.RemoveAt(_gitListView.SelectedIndices[0]);
                SaveCfgAndRefreshRepos();
            });

        var svnGroup = new Panel { Dock = DockStyle.Top, AutoSize = true };
        svnGroup.Controls.Add(svnBar);
        svnGroup.Controls.Add(_svnListView);
        var svnNote = new Label
        {
            Text = "密码经 Windows DPAPI 加密存储在本机，仅当前用户可解密；留空则使用本机已缓存的 SVN 凭证",
            AutoSize = true, ForeColor = UiTheme.TextMuted, Font = UiTheme.FontLabel, Dock = DockStyle.Bottom, Padding = new Padding(0, 4, 0, 0)
        };
        svnGroup.Controls.Add(svnNote);

        var gitGroup = new Panel { Dock = DockStyle.Top, AutoSize = true };
        gitGroup.Controls.Add(gitBar);
        gitGroup.Controls.Add(_gitListView);
        var gitNote = new Label
        {
            Text = "Git 仓库只读本地，无需密码；作者留空表示不过滤",
            AutoSize = true, ForeColor = UiTheme.TextMuted, Font = UiTheme.FontLabel, Dock = DockStyle.Bottom, Padding = new Padding(0, 4, 0, 0)
        };
        gitGroup.Controls.Add(gitNote);

        page.Controls.Add(Card("Git 仓库（读本地 · 无需密码）", gitGroup));
        page.Controls.Add(Card("SVN 仓库（服务器采集 · 账号密码）", svnGroup));
        // Dock=Top 逆序：SVN 在上
    }

    private FlowLayoutPanel RepoButtonBar(Action onAdd, Action onEdit, Action onDel)
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(0, 6, 0, 0) };
        var btnAdd = new Button { Text = "＋ 添加", Width = 76, Height = 27 };
        var btnEdit = new Button { Text = "编辑", Width = 64, Height = 27 };
        var btnDel = new Button { Text = "删除", Width = 64, Height = 27 };
        UiTheme.StyleSecondary(btnAdd);
        UiTheme.StyleSecondary(btnEdit);
        UiTheme.StyleDanger(btnDel);
        btnAdd.Click += (_, _) => onAdd();
        btnEdit.Click += (_, _) => onEdit();
        btnDel.Click += (_, _) => onDel();
        bar.Controls.Add(btnAdd);
        bar.Controls.Add(btnEdit);
        bar.Controls.Add(btnDel);
        return bar;
    }

    private void EditSvnRepo(int? index)
    {
        var repo = index.HasValue ? _cfg.Svn.Repos[index.Value] : new AppConfig.SvnRepoConfig();
        using var dlg = new SvnRepoDialog(repo, _cfg.Svn.TimeoutSeconds);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (!index.HasValue) _cfg.Svn.Repos.Add(repo);
        SaveCfgAndRefreshRepos();
    }

    private void EditGitRepo(int? index)
    {
        var repo = index.HasValue ? _cfg.Git.Repos[index.Value] : new AppConfig.GitRepoConfig();
        using var dlg = new GitRepoDialog(repo);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (!index.HasValue) _cfg.Git.Repos.Add(repo);
        SaveCfgAndRefreshRepos();
    }

    private void SaveCfgAndRefreshRepos()
    {
        _cfg.Save(_cfgPath);
        RefreshRepoViews();
        RefreshReportBanner();
    }

    private void RefreshRepoViews()
    {
        _svnListView.Items.Clear();
        foreach (var r in _cfg.Svn.Repos)
            _svnListView.Items.Add(new ListViewItem(new[]
            {
                r.Name, r.Path, r.Username,
                string.IsNullOrEmpty(r.PasswordEnc) ? "（未设）" : "••••••"
            }));

        _gitListView.Items.Clear();
        foreach (var r in _cfg.Git.Repos)
            _gitListView.Items.Add(new ListViewItem(new[] { r.Name, r.Path, r.Author }));

        // 日报页仓库勾选列表（带类型标注）
        _repoList.Items.Clear();
        foreach (var r in _cfg.Svn.Repos) _repoList.Items.Add($"{r.Name} (svn)", true);
        foreach (var r in _cfg.Git.Repos) _repoList.Items.Add($"{r.Name} (git)", true);
    }

    // ================= 页面 3：定时 =================

    private void BuildSchedulePage()
    {
        var page = _pages["定时"].Page;

        _schAction.Items.AddRange(new object[] { "采集 + 生成 + 保存草稿到 Vault", "仅弹提醒，不执行" });
        _schAction.SelectedIndex = 0;

        var flow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.TopDown };
        var row1 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row1.Controls.Add(_schEnabled);
        row1.Controls.Add(UiTheme.MutedLabel("  每天"));
        row1.Controls.Add(_schTime);
        row1.Controls.Add(_schWorkdays);
        var row2 = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
        row2.Controls.Add(UiTheme.MutedLabel("自动执行"));
        row2.Controls.Add(_schAction);
        var row3 = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
        row3.Controls.Add(_schNext);
        var note = new Label
        {
            Text = "完成后弹 Windows 通知，点击程序图标审阅。推送钉钉始终需要人工点击「② 推送钉钉」。",
            AutoSize = true, ForeColor = UiTheme.TextMuted, Font = UiTheme.FontLabel, Padding = new Padding(0, 8, 0, 0)
        };
        flow.Controls.Add(row1);
        flow.Controls.Add(row2);
        flow.Controls.Add(row3);
        flow.Controls.Add(note);

        var trayFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        trayFlow.Controls.Add(_trayEnabled);

        var btnApply = new Button { Text = "保存定时设置", Width = 120, Height = 30 };
        UiTheme.StylePrimary(btnApply);
        var applyFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 10, 0, 0) };
        applyFlow.Controls.Add(btnApply);

        var currentHolder = new Panel { Dock = DockStyle.Top, AutoSize = true };
        currentHolder.Controls.Add(_schCurrent);

        page.Controls.Add(applyFlow);
        page.Controls.Add(Card("运行方式", trayFlow));
        page.Controls.Add(Card("定时生成设置", flow));
        page.Controls.Add(Card("当前定时任务", currentHolder));
        // Dock=Top 逆序：当前任务在最上

        btnApply.Click += (_, _) =>
        {
            _cfg.Schedule.Enabled = _schEnabled.Checked;
            _cfg.Schedule.Time = _schTime.Value.ToString("HH:mm");
            _cfg.Schedule.Action = _schAction.SelectedIndex == 0 ? "generate" : "remind";
            _cfg.Schedule.WorkdaysOnly = _schWorkdays.Checked;
            _cfg.MinimizeToTray = _trayEnabled.Checked;
            _cfg.Save(_cfgPath);
            RefreshScheduleView();
            _logger.Log("定时", true, $"定时设置已更新: enabled={_cfg.Schedule.Enabled}, {_cfg.Schedule.Time}, {_cfg.Schedule.Action}");
        };
    }

    private void RefreshScheduleView()
    {
        _schEnabled.Checked = _cfg.Schedule.Enabled;
        if (TimeOnly.TryParse(_cfg.Schedule.Time, out var t))
            _schTime.Value = DateTime.Today + t.ToTimeSpan();
        _schAction.SelectedIndex = _cfg.Schedule.Action == "remind" ? 1 : 0;
        _schWorkdays.Checked = _cfg.Schedule.WorkdaysOnly;
        _trayEnabled.Checked = _cfg.MinimizeToTray;
        var next = _scheduler?.NextRunDescription();
        _schNext.Text = next is null ? "定时未启用" : $"下次运行：{next}";

        // 当前任务概要卡
        if (!_cfg.Schedule.Enabled)
        {
            _schCurrent.Text = "暂无定时任务（在下方启用）";
            _schCurrent.ForeColor = UiTheme.TextMuted;
        }
        else
        {
            var action = _cfg.Schedule.Action == "remind" ? "仅提醒" : "采集 + 生成 + 保存草稿";
            var days = _cfg.Schedule.WorkdaysOnly ? "工作日" : "每天";
            _schCurrent.Text = $"✓ 已启用：{days} {_cfg.Schedule.Time} 自动执行「{action}」" +
                               (next is null ? "" : $"　·　下次运行 {next}");
            _schCurrent.ForeColor = UiTheme.Accent;
        }
    }

    // ================= 页面 4：日志 =================

    private void BuildLogsPage()
    {
        var page = _pages["日志"].Page;

        _logView.Columns.Add("时间", 130);
        _logView.Columns.Add("类别", 60);
        _logView.Columns.Add("结果", 50);
        _logView.Columns.Add("详情", 500);

        _logFilter.Items.AddRange(new object[] { "全部", "采集", "生成", "保存", "推送", "定时" });
        _logFilter.SelectedIndex = 0;
        _logFilter.SelectedIndexChanged += (_, _) => RefreshLogView();

        var btnOpenDir = new Button { Text = "打开日志文件夹", Width = 120, Height = 27 };
        UiTheme.StyleSecondary(btnOpenDir);
        btnOpenDir.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start("explorer.exe", _logger.LogDirectory); }
            catch (Exception ex) { MessageBox.Show(ex.Message); }
        };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36 };
        bar.Controls.Add(UiTheme.MutedLabel("类别"));
        bar.Controls.Add(_logFilter);
        bar.Controls.Add(btnOpenDir);

        var card = UiTheme.Card();
        card.Dock = DockStyle.Fill;
        card.Controls.Add(_logView);
        card.Controls.Add(bar);

        page.Controls.Add(card);

        _logger.EntryAdded += entry =>
        {
            if (InvokeRequired) { BeginInvoke(RefreshLogView); }
            else if (_pages["日志"].Page.Visible) RefreshLogView();
        };
    }

    private void RefreshLogView()
    {
        var filter = _logFilter.SelectedIndex <= 0 ? null : _logFilter.SelectedItem?.ToString();
        var entries = _logger.Snapshot(filter);
        _logView.BeginUpdate();
        _logView.Items.Clear();
        foreach (var e in entries)
        {
            var item = new ListViewItem(new[]
            {
                e.Time.ToString("MM-dd HH:mm:ss"), e.Category, e.Success ? "✓" : "✗", e.Detail
            });
            if (!e.Success) item.ForeColor = UiTheme.Danger;
            _logView.Items.Add(item);
        }
        _logView.EndUpdate();
    }

    // ================= 页面 5：设置 =================

    private void BuildSettingsPage()
    {
        var page = _pages["设置"].Page;

        // Vault 卡
        var vaultFlow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = false };
        vaultFlow.Controls.Add(UiTheme.MutedLabel("Vault 路径"));
        vaultFlow.Controls.Add(_setVault);
        var btnBrowse = new Button { Text = "浏览…", Width = 66, Height = 26 };
        UiTheme.StyleSecondary(btnBrowse);
        btnBrowse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "选择 Obsidian vault 根目录", UseDescriptionForTitle = true };
            if (dlg.ShowDialog(this) == DialogResult.OK) _setVault.Text = dlg.SelectedPath;
        };
        vaultFlow.Controls.Add(btnBrowse);
        vaultFlow.Controls.Add(UiTheme.MutedLabel(" 子目录"));
        vaultFlow.Controls.Add(_setReportDir);

        // SVN 全局卡
        var svnFlow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var svnRow1 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        svnRow1.Controls.Add(UiTheme.MutedLabel("SVN 用户名"));
        svnRow1.Controls.Add(_setAuthor);
        var svnRow2 = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
        svnRow2.Controls.Add(_fetchDiff);
        svnFlow.Controls.Add(svnRow1);
        svnFlow.Controls.Add(svnRow2);
        _fetchDiff.CheckedChanged += (_, _) => { _cfg.Svn.FetchDiff = _fetchDiff.Checked; _cfg.Save(_cfgPath); };

        // LLM 卡
        var llmFlow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var llmRow1 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        llmRow1.Controls.Add(UiTheme.MutedLabel("Base URL"));
        llmRow1.Controls.Add(_setLlmUrl);
        var llmRow2 = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
        llmRow2.Controls.Add(UiTheme.MutedLabel("模型"));
        llmRow2.Controls.Add(_setLlmModel);
        llmRow2.Controls.Add(UiTheme.MutedLabel(" API Key"));
        llmRow2.Controls.Add(_setLlmKey);
        llmFlow.Controls.Add(llmRow1);
        llmFlow.Controls.Add(llmRow2);

        // 钉钉多目标卡
        _dingListView.Columns.Add("群名称", 140);
        _dingListView.Columns.Add("Webhook", 340);
        _dingListView.Columns.Add("默认", 50);
        var dingBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(0, 6, 0, 0) };
        var btnDingAdd = new Button { Text = "＋ 添加群", Width = 86, Height = 27 };
        var btnDingEdit = new Button { Text = "编辑", Width = 64, Height = 27 };
        var btnDingDel = new Button { Text = "删除", Width = 64, Height = 27 };
        var btnDingDefault = new Button { Text = "设为默认", Width = 84, Height = 27 };
        UiTheme.StyleSecondary(btnDingAdd);
        UiTheme.StyleSecondary(btnDingEdit);
        UiTheme.StyleDanger(btnDingDel);
        UiTheme.StyleSecondary(btnDingDefault);
        dingBar.Controls.Add(btnDingAdd);
        dingBar.Controls.Add(btnDingEdit);
        dingBar.Controls.Add(btnDingDel);
        dingBar.Controls.Add(btnDingDefault);
        var dingGroup = new Panel { Dock = DockStyle.Top, AutoSize = true };
        dingGroup.Controls.Add(dingBar);
        dingGroup.Controls.Add(_dingListView);

        btnDingAdd.Click += (_, _) => EditDingTarget(null);
        btnDingEdit.Click += (_, _) => { if (_dingListView.SelectedIndices.Count > 0) EditDingTarget(_dingListView.SelectedIndices[0]); };
        btnDingDel.Click += (_, _) =>
        {
            if (_dingListView.SelectedIndices.Count == 0) return;
            _cfg.DingTalk.Targets.RemoveAt(_dingListView.SelectedIndices[0]);
            _cfg.Save(_cfgPath);
            RefreshDingViews();
        };
        btnDingDefault.Click += (_, _) =>
        {
            if (_dingListView.SelectedIndices.Count == 0) return;
            _cfg.DingTalk.DefaultTarget = _cfg.DingTalk.Targets[_dingListView.SelectedIndices[0]].Name;
            _cfg.Save(_cfgPath);
            RefreshDingViews();
        };

        // Teambition 卡：启用开关 + 多项目列表（前缀路由）
        _tbListView.Columns.Add("工单前缀", 90);
        _tbListView.Columns.Add("tb 人名", 100);
        _tbListView.Columns.Add("ProjectId", 180);
        _tbListView.Columns.Add("AppId", 160);
        var tbBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(0, 6, 0, 0) };
        var btnTbAdd = new Button { Text = "＋ 添加项目", Width = 96, Height = 27 };
        var btnTbEdit = new Button { Text = "编辑", Width = 64, Height = 27 };
        var btnTbDel = new Button { Text = "删除", Width = 64, Height = 27 };
        var btnTbTest = new Button { Text = "测试连接", Width = 84, Height = 27 };
        UiTheme.StyleSecondary(btnTbAdd);
        UiTheme.StyleSecondary(btnTbEdit);
        UiTheme.StyleDanger(btnTbDel);
        UiTheme.StyleSecondary(btnTbTest);
        tbBar.Controls.Add(btnTbAdd);
        tbBar.Controls.Add(btnTbEdit);
        tbBar.Controls.Add(btnTbDel);
        tbBar.Controls.Add(btnTbTest);
        var tbGroup = new Panel { Dock = DockStyle.Top, AutoSize = true };
        var tbTop = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 6) };
        tbTop.Controls.Add(_tbEnabled);
        tbGroup.Controls.Add(tbBar);
        tbGroup.Controls.Add(_tbListView);
        tbGroup.Controls.Add(tbTop);

        _tbEnabled.CheckedChanged += (_, _) => { _cfg.Teambition.Enabled = _tbEnabled.Checked; _cfg.Save(_cfgPath); };
        btnTbTest.Click += async (_, _) =>
        {
            if (_tbListView.SelectedIndices.Count == 0)
            {
                MessageBox.Show("请先选中一个项目行", "测试连接");
                return;
            }
            var proj = _cfg.Teambition.Projects[_tbListView.SelectedIndices[0]];
            btnTbTest.Enabled = false;
            btnTbTest.Text = "测试中…";
            try
            {
                var (ok, msg) = await new TbClient(_cfg.Teambition).TestAsync(proj);
                _logger.Log("设置", ok, $"tb[{proj.Prefix}] 测试: {msg}");
                MessageBox.Show(msg, ok ? "Teambition 连接成功" : "Teambition 连接失败",
                    MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
            }
            finally
            {
                btnTbTest.Enabled = true;
                btnTbTest.Text = "测试连接";
            }
        };
        btnTbAdd.Click += (_, _) => EditTbProject(null);
        btnTbEdit.Click += (_, _) => { if (_tbListView.SelectedIndices.Count > 0) EditTbProject(_tbListView.SelectedIndices[0]); };
        btnTbDel.Click += (_, _) =>
        {
            if (_tbListView.SelectedIndices.Count == 0) return;
            _cfg.Teambition.Projects.RemoveAt(_tbListView.SelectedIndices[0]);
            _cfg.Save(_cfgPath);
            RefreshTbViews();
        };

        // 日志模板卡：左章节勾选（支持上移/下移/改标题）+ 右结构预览
        var tplPanel = new Panel { Dock = DockStyle.Top, AutoSize = true };
        var tplRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        _tplPreview.Margin = new Padding(10, 0, 0, 0);
        tplRow.Controls.Add(_tplList);
        tplRow.Controls.Add(_tplPreview);
        var tplBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(0, 6, 0, 0) };
        var btnTplUp = new Button { Text = "上移", Width = 64, Height = 27 };
        var btnTplDown = new Button { Text = "下移", Width = 64, Height = 27 };
        var btnTplRename = new Button { Text = "改标题", Width = 72, Height = 27 };
        UiTheme.StyleSecondary(btnTplUp);
        UiTheme.StyleSecondary(btnTplDown);
        UiTheme.StyleSecondary(btnTplRename);
        tplBar.Controls.Add(btnTplUp);
        tplBar.Controls.Add(btnTplDown);
        tplBar.Controls.Add(btnTplRename);
        tplPanel.Controls.Add(tplBar);
        tplPanel.Controls.Add(tplRow);

        _tplList.ItemCheck += (_, e) =>
        {
            if (e.Index >= 0 && e.Index < _cfg.ReportTemplate.Sections.Count)
            {
                _cfg.ReportTemplate.Sections[e.Index].Enabled = e.NewValue == CheckState.Checked;
                _cfg.Save(_cfgPath);
                BeginInvoke(RefreshTemplatePreview);
            }
        };
        btnTplUp.Click += (_, _) => MoveTplSection(-1);
        btnTplDown.Click += (_, _) => MoveTplSection(+1);
        btnTplRename.Click += (_, _) => RenameTplSection();

        // 人设 Prompt 卡：左勾选列表 + 右提示词预览 + 底部按钮
        var personaPanel = new Panel { Dock = DockStyle.Top, AutoSize = true };
        var personaRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        _personaPreview.Margin = new Padding(10, 0, 0, 0);
        personaRow.Controls.Add(_personaList);
        personaRow.Controls.Add(_personaPreview);
        var personaBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(0, 6, 0, 0) };
        var btnPersonaAdd = new Button { Text = "＋ 新增", Width = 74, Height = 27 };
        var btnPersonaEdit = new Button { Text = "编辑", Width = 64, Height = 27 };
        var btnPersonaDel = new Button { Text = "删除", Width = 64, Height = 27 };
        UiTheme.StyleSecondary(btnPersonaAdd);
        UiTheme.StyleSecondary(btnPersonaEdit);
        UiTheme.StyleDanger(btnPersonaDel);
        personaBar.Controls.Add(btnPersonaAdd);
        personaBar.Controls.Add(btnPersonaEdit);
        personaBar.Controls.Add(btnPersonaDel);
        personaPanel.Controls.Add(personaBar);
        personaPanel.Controls.Add(personaRow);

        // 勾选变化：写回配置并即时刷新预览（勾选即生效，无需点保存）
        _personaList.ItemCheck += (_, e) =>
        {
            if (e.Index >= 0 && e.Index < _cfg.Personas.Templates.Count)
            {
                _cfg.Personas.Templates[e.Index].Selected = e.NewValue == CheckState.Checked;
                _cfg.Save(_cfgPath);
                BeginInvoke(RefreshPersonaPreview);   // ItemCheck 时 CheckedItems 尚未更新
            }
        };
        _personaList.SelectedIndexChanged += (_, _) => RefreshPersonaPreview();
        btnPersonaAdd.Click += (_, _) => EditPersona(null);
        btnPersonaEdit.Click += (_, _) => { if (_personaList.SelectedIndex >= 0) EditPersona(_personaList.SelectedIndex); };
        btnPersonaDel.Click += (_, _) =>
        {
            if (_personaList.SelectedIndex < 0) return;
            _cfg.Personas.Templates.RemoveAt(_personaList.SelectedIndex);
            _cfg.Save(_cfgPath);
            RefreshPersonaViews();
        };

        // 保存按钮
        var btnSaveAll = new Button { Text = "保存全部设置", Width = 120, Height = 32 };
        UiTheme.StylePrimary(btnSaveAll);
        var saveFlow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
        saveFlow.Controls.Add(btnSaveAll);
        var saveNote = new Label
        {
            Text = "保存后立即生效，无需重启", AutoSize = true, ForeColor = UiTheme.TextMuted,
            Font = UiTheme.FontLabel, Padding = new Padding(8, 15, 0, 0)
        };
        saveFlow.Controls.Add(saveNote);

        btnSaveAll.Click += (_, _) =>
        {
            if (_setVault.Text.Trim().Length > 0 && !Directory.Exists(_setVault.Text.Trim()))
            {
                MessageBox.Show("Vault 路径不存在，请检查或用「浏览…」选择", "校验失败");
                return;
            }
            _cfg.VaultPath = _setVault.Text.Trim();
            _cfg.ReportDir = _setReportDir.Text.Trim().Length == 0 ? "日报" : _setReportDir.Text.Trim();
            _cfg.Svn.Author = _setAuthor.Text.Trim();
            _cfg.Llm.BaseUrl = _setLlmUrl.Text.Trim();
            _cfg.Llm.Model = _setLlmModel.Text.Trim();
            _cfg.Llm.ApiKey = _setLlmKey.Text.Trim();
            _cfg.Save(_cfgPath);
            RefreshReportBanner();
            _logger.Log("保存", true, "设置已保存");
        };

        page.Controls.Add(saveFlow);
        page.Controls.Add(Card("日志模板（勾选章节 · 可排序 · 可改标题；结构由程序拼装保证格式）", tplPanel));
        page.Controls.Add(Card("汇报人设（按汇报对象选择：向上/同级/向下/跨部门；默认不勾选=原始风格）", personaPanel));
        page.Controls.Add(Card("Teambition 项目（按工单前缀路由，判定【进行中】/【完成】）", tbGroup));
        page.Controls.Add(Card("钉钉推送目标（每群一个机器人 · 加签模式）", dingGroup));
        page.Controls.Add(Card("LLM（智谱 BigModel · Anthropic 兼容）", llmFlow));
        page.Controls.Add(Card("SVN 全局", svnFlow));
        page.Controls.Add(Card("Obsidian Vault", vaultFlow));
    }

    /// <summary>重建 Teambition 项目列表。</summary>
    private void RefreshTbViews()
    {
        _tbListView.Items.Clear();
        foreach (var p in _cfg.Teambition.Projects)
        {
            var item = new ListViewItem(p.DisplayName.Length > 0 ? $"{p.Prefix}({p.DisplayName})" : p.Prefix);
            item.SubItems.Add(string.IsNullOrEmpty(p.MemberName) ? "(未设置)" : p.MemberName);
            item.SubItems.Add(p.ProjectId);
            item.SubItems.Add(p.AppId);
            _tbListView.Items.Add(item);
        }
        RefreshSprintVersions();   // 迭代映射随项目配置联动，周进度页版本下拉同步
    }

    private void EditTbProject(int? index)
    {
        var proj = index.HasValue ? _cfg.Teambition.Projects[index.Value] : new AppConfig.TbProjectConfig();
        using var dlg = new TbProjectDialog(proj);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (!index.HasValue) _cfg.Teambition.Projects.Add(proj);
        _cfg.Save(_cfgPath);
        RefreshTbViews();
    }

    /// <summary>重建日志模板章节列表与预览。</summary>
    private void RefreshTemplateViews()
    {
        _tplList.Items.Clear();
        foreach (var s in _cfg.ReportTemplate.Sections)
            _tplList.Items.Add($"{s.Title}（{SectionKindLabel(s.Kind)}）", s.Enabled);
        RefreshTemplatePreview();
    }

    private static string SectionKindLabel(AppConfig.SectionKind kind) => kind switch
    {
        AppConfig.SectionKind.Today => "今日提交",
        AppConfig.SectionKind.Yesterday => "昨日提交（上一工作日）",
        AppConfig.SectionKind.Week => "本周提交+常驻项",
        AppConfig.SectionKind.Alert => "协调/预警",
        _ => "?",
    };

    /// <summary>预览生成后的结构骨架（用示例条目占位）。</summary>
    private void RefreshTemplatePreview()
    {
        var sb = new System.Text.StringBuilder();
        var enabled = _cfg.ReportTemplate.Sections.Where(s => s.Enabled).ToList();
        if (enabled.Count == 0)
        {
            sb.Append("（未勾选任何章节，日报正文将为空）");
        }
        else
        {
            foreach (var s in enabled)
            {
                switch (s.Kind)
                {
                    case AppConfig.SectionKind.Today:
                        sb.AppendLine(s.Title);
                        sb.AppendLine();
                        sb.AppendLine("1【需求】XXXX-123【0.0.1.0】【模块】tb任务标题 <AI归纳的进展> 【进行中】");
                        break;
                    case AppConfig.SectionKind.Yesterday:
                        sb.AppendLine(s.Title);
                        sb.AppendLine();
                        sb.AppendLine("1【需求】XXXX-123【0.0.1.0】【模块】tb任务标题 <AI归纳的进展> 【进行中】");
                        sb.AppendLine("(昨日无提交时整节省略)");
                        break;
                    case AppConfig.SectionKind.Week:
                        // 紧凑排版：标题后不空行
                        sb.AppendLine(s.Title);
                        sb.AppendLine("1【需求】XXXX-456【0.0.1.0】【模块】tb任务标题 <AI归纳的进展> 【后端完成】/【需求阶段-美术】");
                        break;
                    case AppConfig.SectionKind.Alert:
                        sb.AppendLine($"({s.Title}默认省略，需要预警时在生成后的正文中手工补写)");
                        break;
                }
                sb.AppendLine();
            }
        }
        _tplPreview.Text = sb.ToString().TrimEnd().Replace("\n", "\r\n").Replace("\r\r", "\r");
    }

    private void MoveTplSection(int delta)
    {
        var i = _tplList.SelectedIndex;
        var j = i + delta;
        var list = _cfg.ReportTemplate.Sections;
        if (i < 0 || j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        _cfg.Save(_cfgPath);
        RefreshTemplateViews();
        _tplList.SelectedIndex = j;
    }

    private void RenameTplSection()
    {
        var i = _tplList.SelectedIndex;
        if (i < 0) return;
        var sec = _cfg.ReportTemplate.Sections[i];
        var input = TextPromptDialog.Show(this, "修改章节标题", "章节标题（含括号，例如【今日主攻】）：", sec.Title);
        if (string.IsNullOrWhiteSpace(input)) return;
        sec.Title = input.Trim();
        _cfg.Save(_cfgPath);
        RefreshTemplateViews();
    }

    /// <summary>重建人设列表与预览。</summary>
    private void RefreshPersonaViews()
    {
        _personaList.Items.Clear();
        foreach (var t in _cfg.Personas.Templates)
            _personaList.Items.Add(t.Name, t.Selected);
        RefreshPersonaPreview();
    }

    /// <summary>预览框展示：选中项的提示词原文 + 当前叠加生效的完整人设。</summary>
    private void RefreshPersonaPreview()
    {
        var sb = new System.Text.StringBuilder();
        if (_personaList.SelectedIndex >= 0 && _personaList.SelectedIndex < _cfg.Personas.Templates.Count)
        {
            var t = _cfg.Personas.Templates[_personaList.SelectedIndex];
            sb.AppendLine($"【{t.Name}】提示词：");
            sb.AppendLine(t.Prompt);
            sb.AppendLine();
        }
        var combined = _cfg.Personas.BuildPersonaPrompt();
        var selectedCount = _cfg.Personas.Templates.Count(t => t.Selected);
        sb.AppendLine(combined.Length == 0
            ? "（未勾选任何人设 = 默认原始风格，不做改写）"
            : "当前生效的汇报风格：\r\n" + combined);
        if (selectedCount > 1)
            sb.AppendLine("\r\n⚠ 汇报对象类人设建议单选：多选会互相稀释效果");
        _personaPreview.Text = sb.ToString().Replace("\n", "\r\n").Replace("\r\r", "\r");
    }

    private void EditPersona(int? index)
    {
        var tpl = index.HasValue ? _cfg.Personas.Templates[index.Value] : new AppConfig.PersonaTemplate();
        using var dlg = new PersonaDialog(tpl);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (!index.HasValue) _cfg.Personas.Templates.Add(tpl);
        _cfg.Save(_cfgPath);
        RefreshPersonaViews();
    }

    private void EditDingTarget(int? index)
    {
        var target = index.HasValue ? _cfg.DingTalk.Targets[index.Value] : new AppConfig.DingTalkTarget();
        using var dlg = new DingTargetDialog(target);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (!index.HasValue) _cfg.DingTalk.Targets.Add(target);
        if (_cfg.DingTalk.Targets.Count == 1) _cfg.DingTalk.DefaultTarget = target.Name;
        _cfg.Save(_cfgPath);
        RefreshDingViews();
        RefreshReportBanner();
    }

    private void RefreshDingViews()
    {
        _dingListView.Items.Clear();
        foreach (var t in _cfg.DingTalk.Targets)
        {
            var wh = t.Webhook.Length > 60 ? t.Webhook[..60] + "…" : t.Webhook;
            _dingListView.Items.Add(new ListViewItem(new[]
            {
                t.Name, wh, t.Name == _cfg.DingTalk.DefaultTarget ? "✓" : ""
            }));
        }

        _targetCombo.Items.Clear();
        foreach (var t in _cfg.DingTalk.Targets) _targetCombo.Items.Add(t.Name);
        var def = _targetCombo.Items.IndexOf(_cfg.DingTalk.DefaultTarget);
        if (_targetCombo.Items.Count > 0) _targetCombo.SelectedIndex = def >= 0 ? def : 0;

        // 周进度页目标群下拉同步
        _spTargetCombo.Items.Clear();
        foreach (var t in _cfg.DingTalk.Targets) _spTargetCombo.Items.Add(t.Name);
        var spDef = _spTargetCombo.Items.IndexOf(_cfg.DingTalk.DefaultTarget);
        if (_spTargetCombo.Items.Count > 0) _spTargetCombo.SelectedIndex = spDef >= 0 ? spDef : 0;
    }

    // ================= 初始化 / 托盘 / 定时 =================

    private void Initialize()
    {
        var load = AppConfig.Load();
        _cfg = load.Config;
        _cfgPath = load.ConfigPath;

        if (load.State == AppConfig.LoadState.Corrupted)
        {
            ShowReportBanner("配置文件损坏，请修复后重启（原文件未被覆盖）");
            _btnGenerate.Enabled = _btnPush.Enabled = false;
            return;
        }

        _datePicker.Value = DateTime.Today;
        _tmDatePicker.Value = DateTime.Today;
        RefreshTeamMemberCombo();
        _svnAvailable = new SvnClient().Detect();
        _gitAvailable = new GitClient().Detect();

        // 设置页回填
        _setVault.Text = _cfg.VaultPath;
        _setReportDir.Text = _cfg.ReportDir;
        _setAuthor.Text = _cfg.Svn.Author;
        _setLlmUrl.Text = _cfg.Llm.BaseUrl;
        _setLlmModel.Text = _cfg.Llm.Model;
        _setLlmKey.Text = _cfg.Llm.ApiKey;

        RefreshRepoViews();
        RefreshDingViews();
        RefreshTbViews();
        RefreshSprintVersions();   // 启动时装载迭代映射，否则周进度页版本下拉为空（实机截图暴露）
        _tbEnabled.Checked = _cfg.Teambition.Enabled;
        _fetchDiff.Checked = _cfg.Svn.FetchDiff;
        RefreshTemplateViews();
        RefreshPersonaViews();
        RefreshReportBanner();
        RefreshScheduleView();

        SetupTray();
        _scheduler = new DailyScheduler(() => _cfg, () => _cfg.Save(_cfgPath), OnScheduledRun);

        _logger.Log("定时", true, "程序启动");
    }

    private void RefreshReportBanner()
    {
        if (!_svnAvailable && _cfg.Svn.Repos.Count > 0)
            ShowReportBanner("未检测到 svn 命令行客户端（安装 TortoiseSVN 时勾选 command line client tools）");
        else if (!_gitAvailable && _cfg.Git.Repos.Count > 0)
            ShowReportBanner("未检测到 git 命令行客户端");
        else if (!_cfg.AnyRepoConfigured)
            ShowReportBanner("未配置仓库，请到「仓库」页添加");
        else if (!_cfg.LlmConfigured)
            ShowReportBanner("LLM API Key 未配置，请到「设置」页填写");
        else if (!_cfg.VaultUsable)
            ShowReportBanner("Obsidian Vault 路径未配置，请到「设置」页填写");
        else
            _reportBanner.Height = 0;

        _btnGenerate.Enabled = _cfg.AnyRepoConfigured
                               && (!(_cfg.Svn.Repos.Count > 0) || _svnAvailable)
                               && (!(_cfg.Git.Repos.Count > 0) || _gitAvailable);
    }

    private void ShowReportBanner(string msg)
    {
        _reportBanner.Text = "⚠  " + msg;
        _reportBanner.Height = 30;
    }

    private void SetupTray()
    {
        _tray = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "日报 Agent",
            Visible = true
        };
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开", null, (_, _) => RestoreFromTray());
        menu.Items.Add("退出", null, (_, _) => { _reallyClose = true; Close(); });
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_reallyClose && _cfg.MinimizeToTray && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            _tray?.ShowBalloonTip(1500, "日报 Agent", "已最小化到托盘，双击图标恢复", ToolTipIcon.Info);
        }
        else
        {
            _tray?.Dispose();
            _scheduler?.Dispose();
        }
    }

    /// <summary>定时触发（D16）：generate=完整生成草稿；remind=仅通知。结果记日志 + 气泡通知。</summary>
    private async Task OnScheduledRun()
    {
        if (_cfg.Schedule.Action == "remind")
        {
            _tray?.ShowBalloonTip(3000, "日报提醒", "该写今天的日报了，点击打开程序", ToolTipIcon.Info);
            _logger.Log("定时", true, "已提醒（仅提醒模式）");
            return;
        }

        _logger.Log("定时", true, "定时生成开始");
        try
        {
            var date = DateOnly.FromDateTime(DateTime.Today);
            var workflow = BuildWorkflow();
            var result = await workflow.GenerateAsync(date, _cfg.Svn.Repos, _cfg.Git.Repos, _cfg.Svn.Author);

            if (result.AllReposFailed)
            {
                _logger.Log("定时", false, "全部仓库采集失败");
                _tray?.ShowBalloonTip(3000, "日报生成失败", "全部仓库采集失败，请打开程序查看", ToolTipIcon.Error);
                return;
            }

            // 与手动生成一致：当周已有日报则【本周】叠加合并
            var schedBody = result.AssembledBody;
            var schedWeekTitle = _cfg.ReportTemplate.EffectiveSections()
                .FirstOrDefault(s => s.Kind == AppConfig.SectionKind.Week)?.Title?.Trim();
            var schedPrior = FindLatestReportThisWeek(date);
            if (schedWeekTitle is not null && schedPrior is not null)
                schedBody = WeekMerger.MergeWeekSection(schedPrior, schedBody, schedWeekTitle);

            var writer = new VaultWriter(_cfg.VaultPath, _cfg.ReportDir);
            var doc = new ReportDocument
            {
                Date = date,
                TodayCommits = result.TodayCommits,
                WeekCommits = result.WeekCommits,
                CollectFailed = result.CollectFailedRepos,
                Body = schedBody + "\n\n" + result.Appendix + "\n"
            };
            var outcome = writer.Save(doc);   // sent 状态文件不覆盖（NeedsConfirm 直接跳过）
            if (outcome == VaultWriter.SaveOutcome.Written)
            {
                _logger.Log("定时", true, $"草稿已保存（今日 {result.TodayCommits} 条，本周 {result.WeekCommits} 条）");
                _tray?.ShowBalloonTip(3000, "日报草稿已生成", $"今日 {result.TodayCommits} 条提交，请打开程序审阅后推送", ToolTipIcon.Info);
            }
            else
            {
                _logger.Log("定时", false, "当日日报已推送过，跳过覆盖");
            }
        }
        catch (Exception ex)
        {
            _logger.Log("定时", false, Describe(ex));
            _tray?.ShowBalloonTip(3000, "日报生成失败", ex.Message, ToolTipIcon.Error);
        }
    }

    /// <param name="tbMemberName">组员日报：组员 tb 中文名（当前仅用于日志标识；tb 状态判定按工单前缀路由，与人无关）。</param>
    private ReportWorkflow BuildWorkflow(string? tbMemberName = null) => new(
        _cfg,
        new SvnCollector(new SvnClient()),
        new GitCollector(new GitClient()),
        new ReportGenerator(new AnthropicCompatClient(_cfg.Llm), _cfg.Personas.BuildPersonaPrompt()),
        new DiffFetcher(new SvnClient(), new GitClient()),
        new TbClient(_cfg.Teambition));

    // ================= 日报页动作 =================

    private (List<AppConfig.SvnRepoConfig> Svn, List<AppConfig.GitRepoConfig> Git) CheckedRepos()
    {
        var names = _repoList.CheckedItems.Cast<string>().ToHashSet();
        return (
            _cfg.Svn.Repos.Where(r => names.Contains($"{r.Name} (svn)")).ToList(),
            _cfg.Git.Repos.Where(r => names.Contains($"{r.Name} (git)")).ToList());
    }

    private async Task OnGenerateAsync()
    {
        var (svnRepos, gitRepos) = CheckedRepos();
        if (svnRepos.Count + gitRepos.Count == 0) { MessageBox.Show("请至少勾选一个仓库"); return; }
        if (!_cfg.LlmConfigured) { MessageBox.Show("LLM 未配置（API Key 为空），请到「设置」页填写"); return; }

        _btnGenerate.Enabled = false;
        _btnGenerate.Text = "采集中…";
        try
        {
            var date = DateOnly.FromDateTime(_datePicker.Value.Date);
            var result = await BuildWorkflow().GenerateAsync(date, svnRepos, gitRepos, _cfg.Svn.Author);

            foreach (var r in result.WeekResults)
                _logger.Log("采集", r.Success, $"{r.RepoName}: {(r.Success ? $"{r.Entries.Count} 条" : r.FailReason)}");
            foreach (var w in result.TbWarnings)
                _logger.Log("生成", w.Contains(" hit ["), w);   // 命中详情 OK；其余警告 FAIL（均不阻塞）

            if (result.AllReposFailed)
            {
                var reasons = string.Join("\n", result.WeekResults.Select(r => $"{r.RepoName}: {r.FailReason}"));
                MessageBox.Show("全部仓库采集失败：\n" + reasons, "采集失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            _lastResult = result;

            // 用户规则：当周已有日报时【本周】叠加合并——同工单覆盖，旧行（人工编辑）保留
            var mergedBody = result.AssembledBody;
            if (_cfg.VaultUsable)
            {
                var weekTitle = _cfg.ReportTemplate.EffectiveSections()
                    .FirstOrDefault(s => s.Kind == AppConfig.SectionKind.Week)?.Title?.Trim();
                var prior = FindLatestReportThisWeek(date);
                if (weekTitle is not null && prior is not null)
                {
                    mergedBody = WeekMerger.MergeWeekSection(prior, mergedBody, weekTitle);
                    if (!ReferenceEquals(mergedBody, result.AssembledBody) && mergedBody != result.AssembledBody)
                        _logger.Log("生成", true, "已叠加合并本周既有日报（同工单覆盖，其余保留）");
                }
            }

            // WinForms TextBox 仅识别 CRLF；合并器输出 LF 会导致整段挤成一行
            _bodyBox.Text = mergedBody.Replace("\r\n", "\n").Replace("\n", "\r\n");
            _dirty = false;   // TextChanged 会置 true，这里复位
            FillCommitView(result);
            _statsText.Text = $"今日 {result.TodayCommits} 条 · 本周 {result.WeekCommits} 条";
            _logger.Log("生成", true, $"日报生成完成（今日 {result.TodayCommits}，本周 {result.WeekCommits}）");

            // 自动保存到 Vault（无需手动点保存）
            if (AutoSave(date))
            {
                SetStatus(ReportStatus.Draft, "draft（已自动保存）");
                SetPushEnabled(_cfg.DingTalkConfigured && _targetCombo.SelectedItem != null,
                    _cfg.DingTalkConfigured ? null : "钉钉推送目标未配置，请到「设置」页添加");
            }
            else
            {
                SetStatus(ReportStatus.Draft, "draft（未保存：Vault 未配置或已拒绝覆盖）");
                SetPushEnabled(false, "日报未保存到 Vault，无法推送");
            }
        }
        catch (ReportGenerationException ex)
        {
            _logger.Log("生成", false, Describe(ex));
            MessageBox.Show(ex.Message, "LLM 生成失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception ex)
        {
            _logger.Log("生成", false, Describe(ex));
            MessageBox.Show(ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _btnGenerate.Text = "① 采集并生成日报";
            _btnGenerate.Enabled = true;
        }
    }

    private void FillCommitView(ReportWorkflow.GenerateResult result) => FillCommitList(_commitView, result);

    /// <summary>通用提交列表填充（日报页/组员日报页共用）。</summary>
    private static void FillCommitList(ListView view, ReportWorkflow.GenerateResult result)
    {
        view.Items.Clear();
        AppendCommitList(view, result, null);
    }

    /// <summary>追加式填充：多组员时不清空，memberLabel 非空则仓库列显示"组员/仓库"。</summary>
    private static void AppendCommitList(ListView view, ReportWorkflow.GenerateResult result, string? memberLabel)
    {
        foreach (var r in result.WeekResults)
        {
            var repoLabel = memberLabel is null ? r.RepoName : $"{memberLabel}/{r.RepoName}";
            if (!r.Success)
            {
                var item = new ListViewItem(new[] { repoLabel, "❌", $"采集失败: {r.FailReason}" });
                item.ForeColor = UiTheme.Danger;
                view.Items.Add(item);
                continue;
            }
            foreach (var e in r.Entries)
                view.Items.Add(new ListViewItem(new[]
                    { repoLabel, e.Revision, e.Message.Split('\n')[0] }));
        }
    }

    private ReportDocument BuildDoc(DateOnly date) => new()
    {
        Date = date,
        TodayCommits = _lastResult!.TodayCommits,
        WeekCommits = _lastResult.WeekCommits,
        CollectFailed = _lastResult.CollectFailedRepos,
        Body = _bodyBox.Text + "\n\n" + _lastResult.Appendix + "\n"
    };

    /// <summary>
    /// 当周（周一 ~ date 前一天）最近一份日报的正文；没有则 null——据此判断"是否是新的一周"。
    /// 当天自己的旧文件也算（重复生成场景，date 当天优先）。
    /// </summary>
    private string? FindLatestReportThisWeek(DateOnly date)
    {
        var writer = new VaultWriter(_cfg.VaultPath, _cfg.ReportDir);
        var monday = ReportWorkflow.WeekMonday(date);
        for (var d = date; d >= monday; d = d.AddDays(-1))
        {
            var doc = writer.Load(d);
            if (doc is not null && doc.Body.Trim().Length > 0) return doc.Body;
        }
        return null;
    }

    private bool AutoSave(DateOnly date)
    {
        if (_lastResult is null || !_cfg.VaultUsable) return false;

        var writer = new VaultWriter(_cfg.VaultPath, _cfg.ReportDir);
        var doc = BuildDoc(date);

        var outcome = writer.Save(doc);
        if (outcome == VaultWriter.SaveOutcome.NeedsConfirm)
        {
            var answer = MessageBox.Show(
                "该日报已推送过（或文件已损坏），覆盖将重置状态为 draft。确定覆盖？",
                "确认覆盖", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.OK) return false;
            writer.Save(doc, force: true);
        }

        _dirty = false;
        _logger.Log("保存", true, writer.GetReportPath(date));
        return true;
    }

    private async Task OnPushAsync()
    {
        var targetName = _targetCombo.SelectedItem?.ToString();
        var target = _cfg.ResolveTarget(targetName);
        if (target is null) { MessageBox.Show("未配置钉钉推送目标"); return; }

        var date = DateOnly.FromDateTime(_datePicker.Value.Date);

        // 正文有编辑 → 推送前自动重新落盘
        if (_dirty && !AutoSave(date))
        {
            MessageBox.Show("日报保存失败（Vault 未配置或已拒绝覆盖），无法推送", "无法推送");
            return;
        }
        var writer = new VaultWriter(_cfg.VaultPath, _cfg.ReportDir);
        var pusher = new DingTalkPusher(writer);

        SetPushEnabled(false, null);
        var result = await pusher.PushAsync(date, target);
        _logger.Log("推送", result.Success, result.Success ? $"→ {target.Name}" : $"→ {target.Name}: {result.ErrMsg}");

        if (result.Success)
        {
            SetStatus(ReportStatus.Sent, "sent（已推送）");
            SetPushEnabled(false, "该日报已推送，不可重复推送");
        }
        else
        {
            SetStatus(ReportStatus.Failed, $"failed: {result.ErrMsg}");
            var retryable = result.ErrMsg != "already sent";
            SetPushEnabled(retryable, retryable ? null : "该日报已推送，不可重复推送");
        }
    }

    /// <summary>报错详情：异常类型 + 消息 + 内部异常链 + 堆栈首帧，供日志页定位。</summary>
    private static string Describe(Exception ex)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(ex.GetType().Name).Append(": ").Append(ex.Message);
        for (var inner = ex.InnerException; inner is not null; inner = inner.InnerException)
            sb.Append(" ← ").Append(inner.GetType().Name).Append(": ").Append(inner.Message);
        var frame = ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim();
        if (frame is not null) sb.Append(" @ ").Append(frame);
        return sb.ToString();
    }

    private void SetPushEnabled(bool enabled, string? disabledReason)
    {
        _btnPush.Enabled = enabled;
        _tooltip.SetToolTip(_btnPush, enabled ? "" : disabledReason ?? "");
    }

    private void SetStatus(ReportStatus? status, string text)
    {
        _statusDot.ForeColor = status switch
        {
            ReportStatus.Sent => UiTheme.StatusSent,
            ReportStatus.Failed => UiTheme.StatusFailed,
            ReportStatus.Draft => UiTheme.StatusDraft,
            _ => UiTheme.TextMuted
        };
        _statusText.Text = text;
    }
}
