using DailyReportAgent.Core;
using DailyReportAgent.Core.Collectors;
using DailyReportAgent.Core.Push;
using DailyReportAgent.Core.Security;

namespace DailyReportAgent.App;

/// <summary>SVN 仓库编辑对话框：别名/地址/账号/密码 + 测试连接。</summary>
public class SvnRepoDialog : Form
{
    private readonly TextBox _name = new() { Width = 200 };
    private readonly TextBox _path = new() { Width = 400 };
    private readonly TextBox _user = new() { Width = 200 };
    private readonly TextBox _pass = new() { Width = 200, UseSystemPasswordChar = true };
    private readonly Button _btnTest = new() { Text = "测试连接", Width = 92, Height = 28 };
    private readonly Label _testResult = new() { AutoSize = true, Font = UiTheme.FontLabel, Padding = new Padding(8, 5, 0, 0) };
    private readonly Button _btnOk = new() { Text = "保存", Width = 80, DialogResult = DialogResult.OK };
    private readonly Button _btnCancel = new() { Text = "取消", Width = 80, DialogResult = DialogResult.Cancel };
    private readonly AppConfig.SvnRepoConfig _repo;
    private readonly int _timeout;

    public SvnRepoDialog(AppConfig.SvnRepoConfig repo, int timeoutSeconds)
    {
        _repo = repo;
        _timeout = timeoutSeconds;
        Text = string.IsNullOrEmpty(repo.Name) ? "添加 SVN 仓库" : "编辑 SVN 仓库";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        BackColor = UiTheme.Surface;
        Font = UiTheme.FontBody;
        ClientSize = new Size(520, 262);   // 固定尺寸：AutoSize+Dock 组合在 WinForms 下会塌缩
        Padding = new Padding(16);
        UiTheme.StylePrimary(_btnOk);
        UiTheme.StyleSecondary(_btnCancel);
        UiTheme.StyleSecondary(_btnTest);

        var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top };
        void Row(string label, Control c)
        {
            var r = t.RowCount;
            t.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = UiTheme.TextMuted, Padding = new Padding(0, 7, 8, 0) }, 0, r);
            t.Controls.Add(c, 1, r);
            t.RowCount = r + 1;
        }
        Row("别名", _name);
        Row("地址", _path);
        Row("账号", _user);
        Row("密码", _pass);

        var testRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 8, 0, 0) };
        testRow.Controls.Add(_btnTest);
        testRow.Controls.Add(_testResult);

        var btnRow = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(0, 12, 0, 0) };
        btnRow.Controls.Add(_btnCancel);
        btnRow.Controls.Add(_btnOk);

        Controls.Add(btnRow);
        Controls.Add(testRow);
        Controls.Add(t);
        AcceptButton = _btnOk;
        CancelButton = _btnCancel;

        _name.Text = repo.Name;
        _path.Text = repo.Path;
        _user.Text = repo.Username;
        _pass.Text = PasswordProtector.Unprotect(repo.PasswordEnc);

        _btnTest.Click += async (_, _) => await OnTest();
        _btnOk.Click += (_, _) =>
        {
            if (_name.Text.Trim().Length == 0 || _path.Text.Trim().Length == 0)
            {
                MessageBox.Show("别名与地址不能为空");
                DialogResult = DialogResult.None;
                return;
            }
            _repo.Name = _name.Text.Trim();
            _repo.Path = _path.Text.Trim();
            _repo.Username = _user.Text.Trim();
            _repo.PasswordEnc = PasswordProtector.Protect(_pass.Text);
        };
    }

    private async Task OnTest()
    {
        _btnTest.Enabled = false;
        _testResult.ForeColor = UiTheme.TextMuted;
        _testResult.Text = "连接中…";
        try
        {
            var client = new SvnClient();
            var from = DateOnly.FromDateTime(DateTime.Today.AddDays(-7));
            var to = DateOnly.FromDateTime(DateTime.Today);
            var result = await Task.Run(() =>
            {
                try
                {
                    var (code, _, err) = client.Log(_path.Text.Trim(), from, to.AddDays(1), _timeout,
                        _user.Text.Trim(), _pass.Text);
                    return code == 0 ? (true, "") : (false, err.Length > 120 ? err[..120] : err);
                }
                catch (TimeoutException) { return (false, "超时"); }
                catch (Exception ex) { return (false, ex.Message); }
            });
            _testResult.ForeColor = result.Item1 ? UiTheme.Accent : UiTheme.Danger;
            _testResult.Text = result.Item1 ? "✓ 连接成功" : "✗ " + result.Item2;
        }
        finally
        {
            _btnTest.Enabled = true;
        }
    }
}

/// <summary>Git 仓库编辑对话框：别名/本地路径/作者 + 测试。</summary>
public class GitRepoDialog : Form
{
    private readonly TextBox _name = new() { Width = 180 };
    private readonly TextBox _path = new() { Width = 380 };
    private readonly Button _btnBrowse = new() { Text = "浏览…", Width = 70 };
    private readonly TextBox _author = new() { Width = 180 };
    private readonly Button _btnTest = new() { Text = "测试", Width = 90 };
    private readonly Label _testResult = new() { AutoSize = true, Font = UiTheme.FontLabel, Padding = new Padding(8, 5, 0, 0) };
    private readonly Button _btnOk = new() { Text = "保存", Width = 80, DialogResult = DialogResult.OK };
    private readonly Button _btnCancel = new() { Text = "取消", Width = 80, DialogResult = DialogResult.Cancel };
    private readonly AppConfig.GitRepoConfig _repo;

    public GitRepoDialog(AppConfig.GitRepoConfig repo)
    {
        _repo = repo;
        Text = string.IsNullOrEmpty(repo.Name) ? "添加 Git 仓库" : "编辑 Git 仓库";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        BackColor = UiTheme.Surface;
        Font = UiTheme.FontBody;
        ClientSize = new Size(580, 230);   // 固定尺寸，防塌缩
        Padding = new Padding(16);
        UiTheme.StylePrimary(_btnOk);
        UiTheme.StyleSecondary(_btnCancel);
        UiTheme.StyleSecondary(_btnTest);
        UiTheme.StyleSecondary(_btnBrowse);

        var t = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Dock = DockStyle.Top };
        void Row(string label, Control c, Control? extra = null)
        {
            var r = t.RowCount;
            t.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = UiTheme.TextMuted, Padding = new Padding(0, 7, 8, 0) }, 0, r);
            t.Controls.Add(c, 1, r);
            if (extra != null) t.Controls.Add(extra, 2, r);
            t.RowCount = r + 1;
        }
        Row("别名", _name);
        Row("本地路径", _path, _btnBrowse);
        Row("作者", _author);

        var testRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 8, 0, 0) };
        testRow.Controls.Add(_btnTest);
        testRow.Controls.Add(_testResult);

        var btnRow = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(0, 12, 0, 0) };
        btnRow.Controls.Add(_btnCancel);
        btnRow.Controls.Add(_btnOk);

        Controls.Add(btnRow);
        Controls.Add(testRow);
        Controls.Add(t);
        AcceptButton = _btnOk;
        CancelButton = _btnCancel;

        _name.Text = repo.Name;
        _path.Text = repo.Path;
        _author.Text = repo.Author;

        _btnBrowse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "选择 Git 仓库根目录", UseDescriptionForTitle = true };
            if (dlg.ShowDialog(this) == DialogResult.OK) _path.Text = dlg.SelectedPath;
        };
        _btnTest.Click += async (_, _) => await OnTest();
        _btnOk.Click += (_, _) =>
        {
            if (_name.Text.Trim().Length == 0 || _path.Text.Trim().Length == 0)
            {
                MessageBox.Show("别名与路径不能为空");
                DialogResult = DialogResult.None;
                return;
            }
            _repo.Name = _name.Text.Trim();
            _repo.Path = _path.Text.Trim();
            _repo.Author = _author.Text.Trim();
        };
    }

    private async Task OnTest()
    {
        _btnTest.Enabled = false;
        _testResult.ForeColor = UiTheme.TextMuted;
        _testResult.Text = "检测中…";
        try
        {
            var client = new GitClient();
            var from = DateOnly.FromDateTime(DateTime.Today.AddDays(-7));
            var to = DateOnly.FromDateTime(DateTime.Today);
            var result = await Task.Run(() =>
            {
                try
                {
                    if (!Directory.Exists(_path.Text.Trim())) return (false, "路径不存在");
                    var (code, _, err) = client.Log(_path.Text.Trim(), from, to.AddDays(1), _author.Text.Trim(), 15);
                    return code == 0 ? (true, "") : (false, err.Length > 120 ? err[..120] : err);
                }
                catch (TimeoutException) { return (false, "超时"); }
                catch (Exception ex) { return (false, ex.Message); }
            });
            _testResult.ForeColor = result.Item1 ? UiTheme.Accent : UiTheme.Danger;
            _testResult.Text = result.Item1 ? "✓ 是合法 Git 仓库" : "✗ " + result.Item2;
        }
        finally
        {
            _btnTest.Enabled = true;
        }
    }
}

/// <summary>钉钉推送目标编辑对话框：群名称/webhook/secret + 测试推送。</summary>
public class DingTargetDialog : Form
{
    private readonly TextBox _name = new() { Width = 180 };
    private readonly TextBox _webhook = new() { Width = 420 };
    private readonly TextBox _secret = new() { Width = 280, UseSystemPasswordChar = true };
    private readonly Button _btnTest = new() { Text = "测试推送", Width = 90 };
    private readonly Label _testResult = new() { AutoSize = true, Font = UiTheme.FontLabel, Padding = new Padding(8, 5, 0, 0) };
    private readonly Button _btnOk = new() { Text = "保存", Width = 80, DialogResult = DialogResult.OK };
    private readonly Button _btnCancel = new() { Text = "取消", Width = 80, DialogResult = DialogResult.Cancel };
    private readonly AppConfig.DingTalkTarget _target;

    public DingTargetDialog(AppConfig.DingTalkTarget target)
    {
        _target = target;
        Text = string.IsNullOrEmpty(target.Name) ? "添加钉钉群" : "编辑钉钉群";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        BackColor = UiTheme.Surface;
        Font = UiTheme.FontBody;
        ClientSize = new Size(580, 268);   // 固定尺寸，防塌缩
        Padding = new Padding(16);
        UiTheme.StylePrimary(_btnOk);
        UiTheme.StyleSecondary(_btnCancel);
        UiTheme.StyleSecondary(_btnTest);

        var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top };
        void Row(string label, Control c)
        {
            var r = t.RowCount;
            t.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = UiTheme.TextMuted, Padding = new Padding(0, 7, 8, 0) }, 0, r);
            t.Controls.Add(c, 1, r);
            t.RowCount = r + 1;
        }
        Row("群名称", _name);
        Row("Webhook", _webhook);
        Row("Secret", _secret);

        var hint = new Label
        {
            Text = "获取方式：钉钉群 → 群设置 → 机器人 → 自定义机器人 → 安全设置选「加签」",
            AutoSize = true, ForeColor = UiTheme.TextMuted, Font = UiTheme.FontLabel, Dock = DockStyle.Top,
            Padding = new Padding(0, 6, 0, 0)
        };

        var testRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 8, 0, 0) };
        testRow.Controls.Add(_btnTest);
        testRow.Controls.Add(_testResult);

        var btnRow = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(0, 12, 0, 0) };
        btnRow.Controls.Add(_btnCancel);
        btnRow.Controls.Add(_btnOk);

        Controls.Add(btnRow);
        Controls.Add(testRow);
        Controls.Add(hint);
        Controls.Add(t);
        AcceptButton = _btnOk;
        CancelButton = _btnCancel;

        _name.Text = target.Name;
        _webhook.Text = target.Webhook;
        _secret.Text = target.Secret;

        _btnTest.Click += async (_, _) => await OnTest();
        _btnOk.Click += (_, _) =>
        {
            if (_name.Text.Trim().Length == 0 || _webhook.Text.Trim().Length == 0 || _secret.Text.Trim().Length == 0)
            {
                MessageBox.Show("群名称、Webhook、Secret 都不能为空");
                DialogResult = DialogResult.None;
                return;
            }
            if (!_webhook.Text.Trim().StartsWith("https://"))
            {
                MessageBox.Show("Webhook 应为 https:// 开头的完整地址");
                DialogResult = DialogResult.None;
                return;
            }
            _target.Name = _name.Text.Trim();
            _target.Webhook = _webhook.Text.Trim();
            _target.Secret = _secret.Text.Trim();
        };
    }

    private async Task OnTest()
    {
        _btnTest.Enabled = false;
        _testResult.ForeColor = UiTheme.TextMuted;
        _testResult.Text = "发送中…";
        try
        {
            var tmp = new AppConfig.DingTalkTarget
            {
                Name = _name.Text.Trim(), Webhook = _webhook.Text.Trim(), Secret = _secret.Text.Trim()
            };
            // 测试推送不涉及状态机，VaultWriter 传占位目录即可（SendAsync 不落盘）
            var pusher = new DingTalkPusher(new Core.Vault.VaultWriter(Path.GetTempPath(), "x"));
            var r = await pusher.SendAsync(tmp, "测试消息", $"日报 Agent 测试推送 {DateTime.Now:HH:mm:ss}");
            _testResult.ForeColor = r.Success ? UiTheme.Accent : UiTheme.Danger;
            _testResult.Text = r.Success ? "✓ 已发送，请查看群消息" : "✗ " + r.ErrMsg;
        }
        finally
        {
            _btnTest.Enabled = true;
        }
    }
}

/// <summary>人设 Prompt 模板编辑对话框：名称 + 提示词。</summary>
public class PersonaDialog : Form
{
    private readonly TextBox _name = new() { Width = 380 };
    private readonly TextBox _prompt = new()
    {
        Width = 380, Height = 110, Multiline = true, ScrollBars = ScrollBars.Vertical
    };
    private readonly Button _btnOk = new() { Text = "保存", Width = 80, DialogResult = DialogResult.OK };
    private readonly Button _btnCancel = new() { Text = "取消", Width = 80, DialogResult = DialogResult.Cancel };
    private readonly AppConfig.PersonaTemplate _tpl;

    public PersonaDialog(AppConfig.PersonaTemplate tpl)
    {
        _tpl = tpl;
        Text = string.IsNullOrEmpty(tpl.Name) ? "新增人设" : "编辑人设";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        BackColor = UiTheme.Surface;
        Font = UiTheme.FontBody;
        ClientSize = new Size(500, 262);   // 固定尺寸，防塌缩
        Padding = new Padding(16);
        UiTheme.StylePrimary(_btnOk);
        UiTheme.StyleSecondary(_btnCancel);

        var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top };
        void Row(string label, Control c)
        {
            t.Controls.Add(new Label
            {
                Text = label, AutoSize = true, ForeColor = UiTheme.TextMuted,
                Font = UiTheme.FontLabel, Padding = new Padding(0, 8, 6, 0)
            });
            c.Margin = new Padding(0, 4, 0, 4);
            t.Controls.Add(c);
        }
        Row("名称", _name);
        Row("提示词", _prompt);

        var hint = new Label
        {
            Text = "提示词只影响措辞风格；禁止编造进度等硬性规则始终生效",
            AutoSize = true, ForeColor = UiTheme.TextMuted, Font = UiTheme.FontLabel, Dock = DockStyle.Top,
            Padding = new Padding(0, 4, 0, 0)
        };

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 42, Padding = new Padding(0, 8, 0, 0)
        };
        buttons.Controls.Add(_btnCancel);
        buttons.Controls.Add(_btnOk);

        Controls.Add(hint);
        Controls.Add(t);
        Controls.Add(buttons);
        Controls.SetChildIndex(t, 0);

        _name.Text = tpl.Name;
        _prompt.Text = tpl.Prompt;
        AcceptButton = _btnOk;
        CancelButton = _btnCancel;

        FormClosing += (_, e) =>
        {
            if (DialogResult != DialogResult.OK) return;
            if (_name.Text.Trim().Length == 0 || _prompt.Text.Trim().Length == 0)
            {
                MessageBox.Show("名称和提示词均不能为空", "校验失败");
                e.Cancel = true;
                return;
            }
            _tpl.Name = _name.Text.Trim();
            _tpl.Prompt = _prompt.Text.Trim();
        };
    }
}

/// <summary>通用单行文本输入对话框。</summary>
public static class TextPromptDialog
{
    public static string? Show(IWin32Window owner, string title, string label, string initial)
    {
        using var form = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false,
            BackColor = UiTheme.Surface,
            Font = UiTheme.FontBody,
            ClientSize = new Size(420, 128),
            Padding = new Padding(16)
        };
        var lbl = new Label { Text = label, AutoSize = true, Dock = DockStyle.Top, ForeColor = UiTheme.TextMuted, Font = UiTheme.FontLabel };
        var box = new TextBox { Dock = DockStyle.Top, Text = initial, Margin = new Padding(0, 6, 0, 0) };
        var ok = new Button { Text = "确定", Width = 80, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "取消", Width = 80, DialogResult = DialogResult.Cancel };
        UiTheme.StylePrimary(ok);
        UiTheme.StyleSecondary(cancel);
        var bar = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(0, 8, 0, 0) };
        bar.Controls.Add(cancel);
        bar.Controls.Add(ok);
        form.Controls.Add(box);
        form.Controls.Add(lbl);
        form.Controls.Add(bar);
        form.Controls.SetChildIndex(lbl, 0);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        box.SelectAll();
        return form.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }
}

/// <summary>Teambition 项目配置对话框：前缀路由 + 四项凭证（appSecret DPAPI 加密存储）。</summary>
public class TbProjectDialog : Form
{
    private readonly TextBox _prefix = new() { Width = 140 };
    private readonly TextBox _displayName = new() { Width = 140 };
    private readonly TextBox _appId = new() { Width = 320 };
    private readonly TextBox _appSecret = new() { Width = 320, UseSystemPasswordChar = true };
    private readonly TextBox _projectId = new() { Width = 320 };
    private readonly TextBox _tenantId = new() { Width = 320 };
    private readonly TextBox _memberName = new() { Width = 320 };
    private readonly TextBox _executorId = new() { Width = 320 };
    private readonly TextBox _sprintMap = new()
    {
        Width = 320, Height = 64, Multiline = true, ScrollBars = ScrollBars.Vertical,
        PlaceholderText = "每行: sprintId 版本名，如\n695f6fa51a55336811a12f0c 0.0.1.0"
    };
    private readonly Button _btnOk = new() { Text = "保存", Width = 80, DialogResult = DialogResult.OK };
    private readonly Button _btnCancel = new() { Text = "取消", Width = 80, DialogResult = DialogResult.Cancel };
    private readonly AppConfig.TbProjectConfig _proj;

    public TbProjectDialog(AppConfig.TbProjectConfig proj)
    {
        _proj = proj;
        Text = string.IsNullOrEmpty(proj.Prefix) ? "添加 Teambition 项目" : "编辑 Teambition 项目";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        BackColor = UiTheme.Surface;
        Font = UiTheme.FontBody;
        ClientSize = new Size(480, 400);   // 固定尺寸，防塌缩
        Padding = new Padding(16);
        UiTheme.StylePrimary(_btnOk);
        UiTheme.StyleSecondary(_btnCancel);

        var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top };
        void Row(string label, Control c)
        {
            t.Controls.Add(new Label
            {
                Text = label, AutoSize = true, ForeColor = UiTheme.TextMuted,
                Font = UiTheme.FontLabel, Padding = new Padding(0, 8, 6, 0)
            });
            c.Margin = new Padding(0, 4, 0, 4);
            t.Controls.Add(c);
        }
        Row("工单前缀", _prefix);
        Row("前缀显示名", _displayName);
        Row("AppId", _appId);
        Row("AppSecret", _appSecret);
        Row("ProjectId", _projectId);
        Row("TenantId", _tenantId);
        Row("tb 人名", _memberName);
        Row("executorId", _executorId);
        Row("迭代映射", _sprintMap);

        var hint = new Label
        {
            Text = "前缀示例：YSMW（匹配 YSMW-xxx 工单）。AppSecret 加密存储于本机。\n" +
                   "前缀显示名（选填）：如 QT05，日报条目将显示 YSMW-872(QT05)。\n" +
                   "tb 人名 = Teambition 显示名，按执行者查任务（成员接口可用时生效）。\n" +
                   "executorId = 执行者 ID（tb_diag.py 可提取），填写后免全量扫描，最优先。",
            AutoSize = true, ForeColor = UiTheme.TextMuted, Font = UiTheme.FontLabel, Dock = DockStyle.Top,
            Padding = new Padding(0, 4, 0, 0)
        };

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 42, Padding = new Padding(0, 8, 0, 0)
        };
        buttons.Controls.Add(_btnCancel);
        buttons.Controls.Add(_btnOk);

        Controls.Add(hint);
        Controls.Add(t);
        Controls.Add(buttons);
        Controls.SetChildIndex(t, 0);

        _prefix.Text = proj.Prefix;
        _displayName.Text = proj.DisplayName;
        _appId.Text = proj.AppId;
        _appSecret.Text = "";   // 密文不回显；留空表示保持原值
        _projectId.Text = proj.ProjectId;
        _tenantId.Text = proj.TenantId;
        _memberName.Text = proj.MemberName;
        _executorId.Text = proj.ExecutorId;
        if (!string.IsNullOrEmpty(proj.AppSecretEnc))
            ((TextBox)_appSecret).PlaceholderText = "已设置（留空保持不变）";
        AcceptButton = _btnOk;
        CancelButton = _btnCancel;

        FormClosing += (_, e) =>
        {
            if (DialogResult != DialogResult.OK) return;
            if (_prefix.Text.Trim().Length == 0 || _appId.Text.Trim().Length == 0
                || _projectId.Text.Trim().Length == 0 || _tenantId.Text.Trim().Length == 0)
            {
                MessageBox.Show("除 AppSecret 外均为必填（编辑时 Secret 留空表示保持不变）", "校验失败");
                e.Cancel = true;
                return;
            }
            _proj.Prefix = _prefix.Text.Trim().ToUpperInvariant();
            _proj.DisplayName = _displayName.Text.Trim();
            _proj.AppId = _appId.Text.Trim();
            _proj.ProjectId = _projectId.Text.Trim();
            _proj.TenantId = _tenantId.Text.Trim();
            _proj.MemberName = _memberName.Text.Trim();
            _proj.ExecutorId = _executorId.Text.Trim();
            _proj.SprintMappings = _sprintMap.Text
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Where(p => p.Length == 2)
                .Select(p => new AppConfig.SprintMapping { SprintId = p[0], VersionName = p[1] })
                .ToList();
            if (_appSecret.Text.Length > 0)
                _proj.AppSecretEnc = DailyReportAgent.Core.Security.PasswordProtector.Protect(_appSecret.Text);
        };
    }
}
