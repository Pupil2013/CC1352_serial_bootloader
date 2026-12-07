using CC1352Flasher.Core;
using CC1352Flasher.UI;

namespace CC1352Flasher;

/// <summary>烧录页：量产 IEEE 次地址（手动/自动递增 或 Excel/CSV 列表）。</summary>
internal sealed partial class MainForm
{
    private CheckBox _chkAssignIeee = null!, _chkIeeeInc = null!, _chkKeepExistingIeee = null!;
    private RadioButton _rbIeeeManual = null!, _rbIeeeList = null!;
    private TextBox _txtAssignIeee = null!, _txtIeeeList = null!;
    private NumericUpDown _numIeeeStep = null!;
    private Label _lblIeeeList = null!, _lblNextIeee = null!;
    private Control _ieeeManualRow = null!, _ieeeListRow = null!, _ieeeBody = null!;
    private AddressList? _ieeeList;

    private static string BurnLogPath => Path.Combine(AppContext.BaseDirectory, "burn_log.csv");

    private Control BuildIeeeSection()
    {
        _chkAssignIeee = Ui.Check("烧录时写入次 IEEE 地址");
        _chkAssignIeee.Font = Theme.UiBold;
        _rbIeeeManual = Ui.Radio("指定地址 / 自动递增", true);
        _rbIeeeList = Ui.Radio("从 Excel / CSV 列表依次取用");
        _rbIeeeManual.Margin = new Padding(24, 4, 12, 4);

        _txtAssignIeee = Ui.TextBox("", 270, mono: true);
        _txtAssignIeee.Font = Theme.MonoBig;
        _txtAssignIeee.PlaceholderText = "00:12:4B:00:00:00:00:01";
        _chkIeeeInc = Ui.Check("成功后自动加", true);
        _chkIeeeInc.Margin = new Padding(4, 8, 4, 0);
        _numIeeeStep = Ui.Number(1, 65535, 1, 64);
        var btnFromChip = Busy(new FlatButton("读取芯片当前值", ButtonKind.Ghost));
        _ieeeManualRow = Ui.Row(Ui.Label("本次地址", Theme.Muted), _txtAssignIeee, _chkIeeeInc, _numIeeeStep, btnFromChip);

        _txtIeeeList = Ui.TextBox("", 360);
        _txtIeeeList.ReadOnly = true;
        _txtIeeeList.BackColor = Color.White;
        var btnList = Busy(new FlatButton("选择…"));
        var btnListReload = Busy(new FlatButton("刷新", ButtonKind.Ghost));
        var btnListOpen = Busy(new FlatButton("使用记录", ButtonKind.Ghost));
        _lblIeeeList = new Label { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(66, 2, 0, 4), Text = "未选择列表文件" };
        _ieeeListRow = VStack(Ui.Row(Ui.Label("列表文件", Theme.Muted), _txtIeeeList, btnList, btnListReload, btnListOpen), _lblIeeeList);

        _chkKeepExistingIeee = Ui.Check("芯片已有次地址时保留原地址，不分配新地址（升级场景）");
        var hint = Ui.Hint(
            "Excel 请将地址列设为“文本”格式；自动识别包含地址最多的一列，表头可有可无。\n" +
            "已用地址记录在“列表文件.progress.csv”，重启后不会重复分配；每次烧录结果追加到程序目录 burn_log.csv。", 720);

        _ieeeBody = VStack(Ui.Row(_rbIeeeManual, _rbIeeeList), _ieeeManualRow, _ieeeListRow, _chkKeepExistingIeee, hint);

        void Refresh()
        {
            _ieeeBody.Enabled = _chkAssignIeee.Checked;
            _ieeeManualRow.Visible = _rbIeeeManual.Checked;
            _ieeeListRow.Visible = _rbIeeeList.Checked;
            _numIeeeStep.Enabled = _chkIeeeInc.Checked;
            UpdateNextIeeeLabel();
        }
        _chkAssignIeee.CheckedChanged += (_, _) => Refresh();
        _rbIeeeManual.CheckedChanged += (_, _) => Refresh();
        _rbIeeeList.CheckedChanged += (_, _) => Refresh();
        _chkIeeeInc.CheckedChanged += (_, _) => Refresh();
        _txtAssignIeee.TextChanged += (_, _) => UpdateNextIeeeLabel();
        _chkKeepExistingIeee.CheckedChanged += (_, _) => UpdateNextIeeeLabel();
        _ieeeRefresh = Refresh;

        btnList.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "地址列表 (*.xlsx;*.csv;*.txt)|*.xlsx;*.xlsm;*.csv;*.txt|所有文件|*.*", Title = "选择 IEEE 地址列表" };
            if (dlg.ShowDialog(this) == DialogResult.OK) LoadIeeeList(dlg.FileName);
        };
        btnListReload.Click += (_, _) => LoadIeeeList(_txtIeeeList.Text);
        btnListOpen.Click += (_, _) =>
        {
            var path = _ieeeList?.ProgressPath;
            if (path != null && File.Exists(path))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            else Toast("还没有使用记录。");
        };
        btnFromChip.Click += async (_, _) =>
        {
            if (await RunDeviceOp("读取次 IEEE 地址", ctx => _session.ReadInfo(ctx), refreshInfo: true) &&
                _session.Info?.SecondaryIeee is { } cur)
            {
                _txtAssignIeee.Text = Mac.IsUnset(cur) ? Mac.Format(_session.Info.PrimaryIeee) : Mac.Format(cur);
                Log(LogLevel.Info, Mac.IsUnset(cur) ? "芯片未设置次地址，已填入主地址。" : $"芯片当前次 IEEE：{Mac.Format(cur)}");
            }
        };

        var section = VStack(new SectionLabel("IEEE 次地址（量产）"), _chkAssignIeee, _ieeeBody);
        // 点击底部“本次 IEEE”跳转到此处
        _lblNextIeee.Cursor = Cursors.Hand;
        new ToolTip().SetToolTip(_lblNextIeee, "点击修改 IEEE 地址设置");
        _lblNextIeee.Click += (_, _) =>
        {
            if (section.Parent?.Parent is ScrollableControl sc) sc.ScrollControlIntoView(section);
            if (!_chkAssignIeee.Checked) _chkAssignIeee.Focus();
            else if (_rbIeeeManual.Checked) { _txtAssignIeee.Focus(); _txtAssignIeee.SelectAll(); }
        };
        return section;
    }

    private Action? _ieeeRefresh;

    private void LoadIeeeSettings()
    {
        var s = _settings;
        _chkAssignIeee.Checked = s.AssignIeee;
        (s.IeeeFromList ? _rbIeeeList : _rbIeeeManual).Checked = true;
        _txtAssignIeee.Text = s.NextIeee;
        _chkIeeeInc.Checked = s.IeeeAutoIncrement;
        _numIeeeStep.Value = Math.Clamp(s.IeeeStep, 1, 65535);
        _chkKeepExistingIeee.Checked = s.KeepExistingIeee;
        if (!string.IsNullOrEmpty(s.IeeeListPath) && File.Exists(s.IeeeListPath)) LoadIeeeList(s.IeeeListPath, quiet: true);
        else _txtIeeeList.Text = s.IeeeListPath ?? "";
        _ieeeRefresh?.Invoke();
    }

    private void ApplyIeeeSettings()
    {
        var s = _settings;
        s.AssignIeee = _chkAssignIeee.Checked;
        s.IeeeFromList = _rbIeeeList.Checked;
        s.NextIeee = _txtAssignIeee.Text.Trim();
        s.IeeeAutoIncrement = _chkIeeeInc.Checked;
        s.IeeeStep = (int)_numIeeeStep.Value;
        s.KeepExistingIeee = _chkKeepExistingIeee.Checked;
        s.IeeeListPath = _txtIeeeList.Text.Trim();
    }

    private bool LoadIeeeList(string path, bool quiet = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        _txtIeeeList.Text = path;
        try
        {
            _ieeeList = AddressList.Load(path, 8);
            UpdateIeeeListLabel();
            if (!quiet)
                Log(LogLevel.Info, $"已载入地址列表 {Path.GetFileName(path)}：{_ieeeList.Addresses.Count} 个地址（第 {ColumnName(_ieeeList.Column)} 列）" +
                                   $"，已用 {_ieeeList.UsedCount}" + (_ieeeList.DuplicateCount > 0 ? $"，忽略重复 {_ieeeList.DuplicateCount} 个" : ""));
            return true;
        }
        catch (Exception ex) when (ex is SblException or IOException or UnauthorizedAccessException or System.IO.InvalidDataException or System.Xml.XmlException)
        {
            _ieeeList = null;
            _lblIeeeList.ForeColor = Theme.Danger;
            _lblIeeeList.Text = ex.Message;
            if (!quiet) Log(LogLevel.Error, $"读取地址列表失败：{ex.Message}");
            UpdateNextIeeeLabel();
            return false;
        }
    }

    private static string ColumnName(int col) => col < 26 ? ((char)('A' + col)).ToString() : $"{(char)('A' + col / 26 - 1)}{(char)('A' + col % 26)}";

    private void UpdateIeeeListLabel()
    {
        if (_ieeeList == null) return;
        var next = _ieeeList.NextUnused();
        _lblIeeeList.ForeColor = next == null ? Theme.Danger : Theme.Muted;
        _lblIeeeList.Text = $"共 {_ieeeList.Addresses.Count} 个 · 已用 {_ieeeList.UsedCount} · 剩余 {_ieeeList.RemainingCount}" +
                            (next == null ? " · 地址已用完！" : $" · 下一个 {Mac.Format(next)}");
        UpdateNextIeeeLabel();
    }

    /// <summary>烧录按钮旁显示本次将写入的地址。</summary>
    private void UpdateNextIeeeLabel()
    {
        if (_lblNextIeee == null) return;
        if (!_chkAssignIeee.Checked)
        {
            _lblNextIeee.Text = "未连接时会自动复位进入 BSL 并连接。　IEEE 次地址：不修改";
            _lblNextIeee.ForeColor = Theme.Muted;
            _lblNextIeee.Font = Theme.Small;
            return;
        }
        string? text = null;
        if (_rbIeeeManual.Checked)
            text = Mac.TryParse(_txtAssignIeee.Text, 8, out var m) ? Mac.Format(m) : null;
        else if (_ieeeList?.NextUnused() is { } n)
            text = Mac.Format(n);
        _lblNextIeee.Font = Theme.UiBold;
        if (text == null)
        {
            _lblNextIeee.Text = _rbIeeeManual.Checked ? "⚠ 请输入有效的 IEEE 地址" : "⚠ 地址列表无可用地址";
            _lblNextIeee.ForeColor = Theme.Danger;
        }
        else
        {
            _lblNextIeee.Text = $"本次 IEEE：{text}" + (_chkKeepExistingIeee.Checked ? "（芯片已有则保留）" : "");
            _lblNextIeee.ForeColor = Theme.Accent;
        }
    }

    /// <summary>取本次要分配的地址；返回 false 表示无法继续。</summary>
    private bool TryPlanIeee(out byte[]? planned)
    {
        planned = null;
        if (!_chkAssignIeee.Checked) return true;
        if (_rbIeeeManual.Checked)
        {
            if (!Mac.TryParse(_txtAssignIeee.Text, 8, out var m) || m.All(b => b == 0xFF))
            {
                Toast("请输入有效的 IEEE 地址（8 字节，如 00:12:4B:00:00:00:00:01）。", MessageBoxIcon.Warning);
                return false;
            }
            planned = m;
            return true;
        }
        // 每次重新读取列表与使用记录（文件可能被修改，或其他工位共用）
        if (!LoadIeeeList(_txtIeeeList.Text, quiet: true) || _ieeeList == null)
        {
            Toast("请先选择有效的 IEEE 地址列表文件。", MessageBoxIcon.Warning);
            return false;
        }
        planned = _ieeeList.NextUnused();
        if (planned == null)
        {
            Toast("地址列表中的地址已全部使用。", MessageBoxIcon.Warning);
            return false;
        }
        return true;
    }

    /// <summary>烧录成功后：递增或标记已用。</summary>
    private void CommitIeee(byte[] used, string firmware)
    {
        if (_rbIeeeManual.Checked)
        {
            if (_chkIeeeInc.Checked)
            {
                _txtAssignIeee.Text = Mac.Format(Mac.Increment(used, (int)_numIeeeStep.Value));
                Log(LogLevel.Info, $"下一个 IEEE 地址：{_txtAssignIeee.Text}");
            }
        }
        else if (_ieeeList != null)
        {
            var i = _session.Info;
            string chip = i == null ? "" : $"{i.PartName} 主IEEE {Mac.Format(i.PrimaryIeee)}";
            _ieeeList.MarkUsed(used, chip, firmware);
            UpdateIeeeListLabel();
        }
        SaveSettings();
    }
}
