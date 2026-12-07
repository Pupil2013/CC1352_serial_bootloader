using System.Diagnostics;
using System.Drawing.Drawing2D;
using CC1352Flasher.Core;
using CC1352Flasher.UI;

namespace CC1352Flasher;

internal sealed partial class MainForm : Form
{
    private readonly AppSettings _settings;
    private readonly DeviceSession _session = new();
    private CancellationTokenSource? _cts;
    private bool _busy;

    // 外壳控件
    private readonly StatusPill _pill = new();
    private readonly ComboBox _cboPort;
    private readonly ComboBox _cboBaud;
    private readonly CheckBox _chkAutoBsl;
    private readonly FlatButton _btnConnect = new("连接", ButtonKind.Primary) { MinimumSize = new Size(88, 32) };
    private readonly FlatButton _btnDisconnect = new("断开");
    private readonly FlatButton _btnReset = new("复位运行");
    private readonly FlatButton _btnRefreshPorts = new("刷新", ButtonKind.Ghost) { MinimumSize = new Size(52, 32) };
    private readonly RichTextBox _log = new();
    private readonly ThinProgressBar _progress = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right, Height = 8, Margin = new Padding(0, 0, 12, 0) };
    private readonly Label _lblStage = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Muted, Text = "就绪", AutoEllipsis = true };
    private readonly Label _lblPct = new() { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, ForeColor = Theme.Text, Font = Theme.MonoBold, Text = "" };
    private readonly FlatButton _btnCancel = new("取消", ButtonKind.Danger) { Enabled = false, Margin = new Padding(0, 4, 0, 0) };
    private readonly NavBar _nav = new() { Dock = DockStyle.Top };
    private readonly Panel _pageHost = new() { Dock = DockStyle.Fill, BackColor = Theme.Card };
    private readonly List<Control> _pages = new();
    private readonly Dictionary<string, Label> _info = new();
    private readonly List<Control> _busyDisabled = new();

    public MainForm()
    {
        _settings = AppSettings.Load();
        _session.Settings = _settings.Session;
        _session.Log = (l, m) => Log(l, m);

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"CC1352 串口烧录工具 {UpdateService.CurrentVersionText}";
        Icon = Theme.LoadAppIcon();
        Font = Theme.Ui;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1300, 880);
        MinimumSize = new Size(1140, 780);
        AllowDrop = true;

        _cboPort = Ui.Combo(300);
        _cboPort.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboBaud = new ComboBox
        {
            Width = 100,
            DropDownStyle = ComboBoxStyle.DropDown,
            Font = Theme.Ui,
            Margin = new Padding(0, 5, 8, 3),
        };
        _cboBaud.Items.AddRange(new object[] { "115200", "230400", "460800", "921600", "1000000" });
        _cboBaud.Text = _settings.Baud.ToString();
        _chkAutoBsl = Ui.Check("自动复位进入 BSL", _settings.AutoEnterBsl);
        _chkAutoBsl.Margin = new Padding(8, 7, 16, 0);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(14, 12, 14, 8),
            BackColor = Theme.Bg,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 170));
        root.Controls.Add(BuildConnectionBar(), 0, 0);
        root.Controls.Add(BuildMain(), 0, 1);
        root.Controls.Add(BuildLogCard(), 0, 2);

        Controls.Add(root);
        Controls.Add(BuildStatusBar());
        Controls.Add(BuildHeader());
        root.BringToFront();
        _startupSuspended = SuspendTree(this);   // 在 SetVisibleCore 中恢复
        ShowPage(0);
        ResumeLayout(false);

        WireShell();
        LoadPageSettings();
        RefreshPorts(_settings.Port);
        UpdateDeviceInfo();
        UpdateState();
        Log(LogLevel.Info, $"CC1352 串口烧录工具已启动。引脚：{_settings.Session.ResetLine}→RESET，{_settings.Session.BootLine}→{BlTargetText(_settings.Session)}，可在“设置”中修改。");
    }

    // ================================================================ 布局

    private Control BuildHeader()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = Theme.HeaderBg2 };
        header.Paint += (_, e) =>
        {
            using var b = new LinearGradientBrush(header.ClientRectangle, Theme.HeaderBg, Theme.HeaderBg2, 0f);
            e.Graphics.FillRectangle(b, header.ClientRectangle);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var icon = new Icon(Icon!, 32, 32)) e.Graphics.DrawIcon(icon, new Rectangle(20, 16, 32, 32));
            TextRenderer.DrawText(e.Graphics, "CC1352 串口 Bootloader 烧录工具", Theme.Title, new Point(62, 10), Theme.HeaderText);
            TextRenderer.DrawText(e.Graphics, $"{UpdateService.CurrentVersionText}  ·  CH340X 自动复位 · ROM BSL · CC13x2 / CC26x2", Theme.Small, new Point(64, 38), Theme.HeaderSub);
        };
        header.Resize += (_, _) => header.Invalidate();
        _pill.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        header.Controls.Add(_pill);
        header.Resize += (_, _) => _pill.Location = new Point(header.Width - _pill.Width - 20, 17);
        _pill.SizeChanged += (_, _) => _pill.Location = new Point(header.Width - _pill.Width - 20, 17);
        InitUpdatePill(header);
        return header;
    }

    private Control BuildConnectionBar()
    {
        var card = new Card(null) { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 10) };
        card.Body.Padding = new Padding(16, 13, 16, 8);
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Card };
        Label L(string t) => new() { Text = t, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 8, 8, 0) };
        var sep = new Panel { Width = 1, Height = 28, BackColor = Theme.Divider, Margin = new Padding(8, 2, 16, 0) };
        flow.Controls.AddRange(new Control[]
        {
            L("串口"), _cboPort, _btnRefreshPorts, sep,
            L("波特率"), _cboBaud, _chkAutoBsl,
            _btnConnect, _btnDisconnect, _btnReset,
        });
        card.Body.Controls.Add(flow);
        return card;
    }

    private Control BuildMain()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 10), BackColor = Theme.Bg };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.Controls.Add(BuildDeviceCard(), 0, 0);

        var right = new Card(null) { Dock = DockStyle.Fill, Margin = new Padding(12, 0, 0, 0) };
        right.Body.Padding = new Padding(8, 4, 8, 8);
        right.Body.Controls.Add(_pageHost);
        right.Body.Controls.Add(_nav);

        AddPage("程序烧录", BuildProgramPage());        AddPage("MAC 地址", BuildMacPage());        AddPage("CCFG 配置", BuildCcfgPage());        AddPage("存储器", BuildMemoryPage());        AddPage("设置", BuildSettingsPage());        _nav.SelectedIndexChanged += (_, _) => ShowPage(_nav.SelectedIndex);

        grid.Controls.Add(right, 1, 0);
        return grid;
    }

    private void AddPage(string title, Control page)
    {
        _nav.AddItem(title);
        page.Dock = DockStyle.Fill;
        page.Visible = false;
        _pages.Add(page);
        _pageHost.Controls.Add(page);
    }

    // 界面含大量 AutoSize 控件：控件显示/创建句柄时，每个控件都会触发一次整页重排（约 30 ms/次），
    // 几十个控件累加就是几百毫秒。批量操作期间挂起整棵控件树的布局，最后统一排一次。
    private static List<Control> SuspendTree(Control root)
    {
        var list = new List<Control>();
        void Walk(Control c)
        {
            if (c.Controls.Count == 0) return;
            c.SuspendLayout();
            list.Add(c);
            foreach (Control ch in c.Controls) Walk(ch);
        }
        Walk(root);
        return list;
    }

    /// <summary>由内向外恢复，只在最外层执行一次实际布局。</summary>
    private static void ResumeTree(List<Control> list)
    {
        for (int i = list.Count - 1; i >= 1; i--) list[i].ResumeLayout(false);
        if (list.Count > 0) list[0].ResumeLayout(true);
    }

    private List<Control>? _startupSuspended;

    /// <summary>
    /// 构造结束时整棵树保持挂起，直到窗口变为可见（此时句柄已全部创建、尚未首次绘制）才统一排一次，
    /// 避免句柄创建和显示过程中逐个控件触发整窗重排（启动从约 2.9 s 降到约 0.6 s）。
    /// </summary>
    protected override void SetVisibleCore(bool value)
    {
        base.SetVisibleCore(value);
        if (value && _startupSuspended != null)
        {
            ResumeTree(_startupSuspended);
            _startupSuspended = null;
        }
    }


    private void ShowPage(int index)
    {
        if (_startupSuspended != null)
        {
            // 启动阶段：整棵树已挂起，只切换可见性
            for (int i = 0; i < _pages.Count; i++) _pages[i].Visible = i == index;
            return;
        }
        var target = _pages[index];
        _pageHost.SuspendLayout();
        var suspended = SuspendTree(target);
        for (int i = 0; i < _pages.Count; i++)
            if (i != index) _pages[i].Visible = false;
        target.Visible = true;
        ResumeTree(suspended);
        _pageHost.ResumeLayout(true);
    }

    private Control BuildDeviceCard()
    {
        var card = new Card("器件信息") { Dock = DockStyle.Fill };
        var btnRefresh = new FlatButton("刷新", ButtonKind.Ghost) { MinimumSize = new Size(52, 28), Height = 28, Margin = new Padding(0) };
        btnRefresh.Click += async (_, _) => await RunDeviceOp("读取器件信息", ctx => _session.ReadInfo(ctx), refreshInfo: true);
        _busyDisabled.Add(btnRefresh);
        card.HeaderTools.Controls.Add(btnRefresh);

        var t = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            AutoScroll = true,
            BackColor = Theme.Card,
            Padding = new Padding(0, 6, 0, 0),
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        void Group(string title)
        {
            var l = new Label { Text = title, AutoSize = true, Font = Theme.UiBold, ForeColor = Theme.Accent, Margin = new Padding(0, 8, 0, 2) };
            t.Controls.Add(l);
            t.SetColumnSpan(l, 2);
        }
        void Row(string key, string label, bool mono = false)
        {
            var k = new Label { Text = label, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 3, 0, 3) };
            var v = new Label
            {
                Text = "—",
                AutoSize = false,
                Dock = DockStyle.Fill,
                Height = 21,
                AutoEllipsis = true,
                ForeColor = Theme.Text,
                Font = mono ? Theme.Mono : Theme.Ui,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0, 1, 0, 1),
                Cursor = Cursors.Hand,
            };
            v.DoubleClick += (_, _) =>
            {
                if (v.Text is "—" or "") return;
                Clipboard.SetText(v.Text);
                Log(LogLevel.Info, $"已复制 {label}：{v.Text}");
            };
            new ToolTip().SetToolTip(v, "双击复制");
            _info[key] = v;
            t.Controls.Add(k);
            t.Controls.Add(v);
        }

        Group("芯片");
        Row("state", "状态");
        Row("part", "型号");
        Row("chipid", "Chip ID", true);
        Row("rev", "版本");
        Row("pkg", "封装");
        Row("proto", "协议");
        Row("flash", "Flash");
        Row("ram", "RAM");
        Group("地址");
        Row("pieee", "主 IEEE", true);
        Row("pble", "主 BLE", true);
        Row("sieee", "次 IEEE", true);
        Row("sble", "次 BLE", true);
        Group("CCFG");
        Row("bl", "BL 后门");
        Row("img", "应用镜像");
        Row("tap", "JTAG");
        card.Body.Controls.Add(t);
        return card;
    }

    private Control BuildLogCard()
    {
        var card = new Card("运行日志") { Dock = DockStyle.Fill };
        var clear = new FlatButton("清空", ButtonKind.Ghost) { MinimumSize = new Size(52, 28), Height = 28, Margin = new Padding(0) };
        var save = new FlatButton("保存…", ButtonKind.Ghost) { MinimumSize = new Size(60, 28), Height = 28, Margin = new Padding(0) };
        clear.Click += (_, _) => _log.Clear();
        save.Click += (_, _) =>
        {
            using var dlg = new SaveFileDialog { Filter = "文本文件|*.txt", FileName = $"cc1352_log_{DateTime.Now:yyyyMMdd_HHmmss}.txt" };
            if (dlg.ShowDialog(this) == DialogResult.OK) File.WriteAllText(dlg.FileName, _log.Text);
        };
        card.HeaderTools.Controls.Add(clear);
        card.HeaderTools.Controls.Add(save);

        _log.Dock = DockStyle.Fill;
        _log.ReadOnly = true;
        _log.BorderStyle = BorderStyle.None;
        _log.BackColor = Theme.LogBg;
        _log.ForeColor = Theme.LogText;
        _log.Font = Theme.Mono;
        _log.DetectUrls = false;
        _log.HideSelection = false;
        _log.WordWrap = true;
        var holder = new Panel { Dock = DockStyle.Fill, BackColor = Theme.LogBg, Padding = new Padding(10, 6, 4, 6) };
        holder.Controls.Add(_log);
        card.Body.Padding = new Padding(12, 0, 12, 12);
        card.Body.Controls.Add(holder);
        return card;
    }

    private Control BuildStatusBar()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 44,
            ColumnCount = 4,
            BackColor = Theme.Card,
            Padding = new Padding(16, 0, 16, 0),
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bar.Paint += (_, e) =>
        {
            using var p = new Pen(Theme.Border);
            e.Graphics.DrawLine(p, 0, 0, bar.Width, 0);
        };
        _lblPct.Margin = new Padding(0, 0, 12, 0);
        _btnCancel.Anchor = AnchorStyles.Right;
        bar.Controls.Add(_lblStage, 0, 0);
        bar.Controls.Add(_progress, 1, 0);
        bar.Controls.Add(_lblPct, 2, 0);
        bar.Controls.Add(_btnCancel, 3, 0);
        return bar;
    }

    // ================================================================ 外壳逻辑

    private void WireShell()
    {
        _btnRefreshPorts.Click += (_, _) => RefreshPorts(SelectedPort);
        _btnConnect.Click += async (_, _) => await Connect();
        _btnDisconnect.Click += (_, _) => Disconnect();
        _btnReset.Click += async (_, _) => await ResetRun();
        _btnCancel.Click += (_, _) =>
        {
            _cts?.Cancel();
            _lblStage.Text = "正在取消…";
        };
        _cboPort.DropDown += (_, _) =>
        {
            var cur = SelectedPort;
            var items = PortEnumerator.List();
            if (items.Count != _cboPort.Items.Count) RefreshPorts(cur);
        };

        DragEnter += (_, e) =>
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
        };
        DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            {
                _nav.SelectedIndex = 0;
                LoadImageFile(files[0]);
            }
        };

        FormClosing += (_, e) =>
        {
            if (_busy)
            {
                if (MessageBox.Show(this, "操作正在进行，确定要退出吗？中途退出可能导致 Flash 内容不完整。", "确认退出",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                _cts?.Cancel();
            }
            SaveSettings();
            _session.Dispose();
        };

        _busyDisabled.AddRange(new Control[] { _cboPort, _cboBaud, _chkAutoBsl, _btnRefreshPorts, _btnConnect, _btnDisconnect, _btnReset });
    }

    private string? SelectedPort => (_cboPort.SelectedItem as PortItem)?.Name;

    private void RefreshPorts(string? select)
    {
        var items = PortEnumerator.List();
        _cboPort.BeginUpdate();
        _cboPort.Items.Clear();
        foreach (var i in items) _cboPort.Items.Add(i);
        _cboPort.EndUpdate();
        int idx = items.FindIndex(i => string.Equals(i.Name, select, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) idx = items.FindIndex(i => i.IsCh340);
        if (idx < 0 && items.Count > 0) idx = 0;
        _cboPort.SelectedIndex = idx;
        if (items.Count == 0) Log(LogLevel.Warning, "未发现串口，请检查 CH340 驱动与 USB 连接。");
    }

    private bool TryGetPort(out string port, out int baud)
    {
        port = SelectedPort ?? "";
        baud = 0;
        if (port.Length == 0)
        {
            Toast("请先选择串口。", MessageBoxIcon.Warning);
            return false;
        }
        if (!int.TryParse(_cboBaud.Text.Trim(), out baud) || baud < 1200 || baud > 3000000)
        {
            Toast("波特率无效。", MessageBoxIcon.Warning);
            return false;
        }
        return true;
    }

    private async Task Connect()
    {
        ApplySettingsFromUi();
        if (!TryGetPort(out var port, out var baud)) return;
        bool auto = _chkAutoBsl.Checked;
        bool ok = await RunOp("连接", ctx => { _session.Connect(port, baud, auto, ctx); }, refreshInfo: true);
        if (!ok) _session.ClosePort();
        UpdateState();
    }

    private void Disconnect()
    {
        _session.ClosePort();
        Log(LogLevel.Info, "已断开，串口已释放。");
        UpdateState();
        UpdateDeviceInfo();
    }

    private async Task ResetRun()
    {
        ApplySettingsFromUi();
        if (!TryGetPort(out var port, out var baud)) return;
        if (await RunOp("复位运行", _ =>
            {
                _session.OpenPort(port, baud);
                _session.ResetToApplication(closePort: true);
            }))
            Log(LogLevel.Info, "芯片已复位，应用程序运行中（串口已释放）。");
        UpdateState();
        UpdateDeviceInfo();
    }

    // ================================================================ 操作执行

    /// <summary>在后台执行操作，统一处理进度、取消、异常与界面状态。</summary>
    private async Task<bool> RunOp(string title, Action<IOpContext> work, bool refreshInfo = false)
    {
        if (_busy) return false;
        _busy = true;
        _cts = new CancellationTokenSource();
        UpdateState();
        SetProgress(title + "…", 0, Theme.Accent);

        var ctx = new OpContext(_cts.Token,
            (stage, f) => BeginInvokeSafe(() => SetProgress(stage, f, Theme.Accent)),
            (l, m) => Log(l, m));
        var sw = Stopwatch.StartNew();
        bool ok = false;
        try
        {
            await Task.Run(() => work(ctx));
            ok = true;
            Log(LogLevel.Success, $"{title}成功（{sw.Elapsed.TotalSeconds:F1} s）");
            SetProgress($"{title}成功", 1, Theme.Success);
        }
        catch (OperationCanceledException)
        {
            Log(LogLevel.Warning, $"{title}已取消");
            SetProgress($"{title}已取消", _progress.Value, Theme.Warning);
            DropConnectionAfterFailure();
        }
        catch (Exception ex) when (ex is SblException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Log(LogLevel.Error, $"{title}失败：{ex.Message}");
            SetProgress($"{title}失败", _progress.Value, Theme.Danger);
            if (ex is SblTimeoutException or IOException or UnauthorizedAccessException) DropConnectionAfterFailure();
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _busy = false;
            if (refreshInfo || !_session.IsConnected) UpdateDeviceInfo();
            UpdateState();
        }
        return ok;
    }

    /// <summary>需要设备连接的操作：未连接时自动连接（按当前设置自动进入 BSL）。</summary>
    private async Task<bool> RunDeviceOp(string title, Action<IOpContext> work, bool refreshInfo = false)
    {
        ApplySettingsFromUi();
        string port = "";
        int baud = 0;
        bool needConnect = !_session.IsConnected;
        if (needConnect && !TryGetPort(out port, out baud)) return false;
        bool auto = _chkAutoBsl.Checked;
        return await RunOp(title, ctx =>
        {
            if (needConnect)
            {
                _session.Connect(port, baud, auto, ctx);
                BeginInvokeSafe(UpdateDeviceInfo);
            }
            work(ctx);
        }, refreshInfo);
    }

    /// <summary>通信超时/取消后协议状态未知，断开以便下次重新同步。</summary>
    private void DropConnectionAfterFailure()
    {
        if (_session.IsPortOpen) _session.ClosePort();
    }

    private void SetProgress(string stage, double f, Color color)
    {
        _lblStage.Text = stage;
        _progress.BarColor = color;
        _progress.Value = f;
        _lblPct.Text = $"{f * 100:F0}%";
    }

    private void UpdateState()
    {
        foreach (var c in _busyDisabled) c.Enabled = !_busy;
        _btnCancel.Enabled = _busy;
        _btnConnect.Enabled = !_busy && !_session.IsConnected;
        _btnDisconnect.Enabled = !_busy && _session.IsPortOpen;
        _cboPort.Enabled = _cboBaud.Enabled = !_busy && !_session.IsPortOpen;
        _btnRefreshPorts.Enabled = !_busy && !_session.IsPortOpen;

        if (_busy) _pill.Set(PillState.Busy, "处理中…");
        else if (_session.IsConnected) _pill.Set(PillState.Ok, $"已连接 · {_session.Transport.PortName} @ {_session.Transport.BaudRate}");
        else if (_session.IsPortOpen) _pill.Set(PillState.Idle, $"串口已打开 · {_session.Transport.PortName}");
        else _pill.Set(PillState.Idle, "未连接");
        UpdatePageState();
    }

    // ================================================================ 器件信息

    private void UpdateDeviceInfo()
    {
        var i = _session.Info;
        void Set(string k, string v, Color? c = null)
        {
            _info[k].Text = v;
            _info[k].ForeColor = c ?? Theme.Text;
        }

        Set("state", _session.IsConnected ? "Bootloader 已连接" : i == null ? "未连接" : "未连接（显示上次读取）",
            _session.IsConnected ? Theme.Success : Theme.Muted);
        if (i == null)
        {
            foreach (var k in _info.Keys.Where(k => k != "state")) Set(k, "—", Theme.Subtle);
            UpdateMacPage();
            UpdateCcfgPage();
            return;
        }

        Set("part", i.PartName);
        Set("chipid", $"0x{i.ChipId:X8}");
        Set("rev", i.Revision);
        Set("pkg", i.Package);
        Set("proto", i.Protocols);
        Set("flash", $"{Fmt.Size(i.FlashSize)}（{i.FlashSize / Cc13x2Bsl.PageSize} 页）");
        Set("ram", Fmt.Size(i.RamSize));
        Set("pieee", Mac.Format(i.PrimaryIeee));
        Set("pble", Mac.Format(i.PrimaryBle));
        Set("sieee", Mac.IsUnset(i.SecondaryIeee) ? "未设置" : Mac.Format(i.SecondaryIeee), Mac.IsUnset(i.SecondaryIeee) ? Theme.Subtle : null);
        Set("sble", Mac.IsUnset(i.SecondaryBle) ? "未设置" : Mac.Format(i.SecondaryBle), Mac.IsUnset(i.SecondaryBle) ? Theme.Subtle : null);
        if (i.BlConfig is { } bl)
        {
            var s = _settings.Session;
            Set("bl", bl.ToString(), bl.Matches(s.BlPin, s.BlLevelHigh) ? Theme.Success : bl.BootloaderAvailable ? Theme.Warning : Theme.Danger);
        }
        Set("img", i.ImageValid == true ? "有效（上电运行应用）" : "无效（上电进入 BSL）", i.ImageValid == true ? Theme.Success : Theme.Warning);
        if (i.CcfgWord(Ccfg.TAP_DAP_0) is uint tap)
            Set("tap", ((tap >> 16) & 0xFF) == 0xC5 ? "CPU DAP 允许" : "CPU DAP 已锁定", ((tap >> 16) & 0xFF) == 0xC5 ? null : Theme.Warning);
        UpdateMacPage();
        UpdateCcfgPage();
    }

    // ================================================================ 日志

    public void Log(LogLevel level, string message)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvokeSafe(() => Log(level, message));
            return;
        }
        if (level == LogLevel.Trace && !_settings.Session.TraceIo) return;

        if (_log.TextLength > 400_000)
        {
            _log.Select(0, 100_000);
            _log.SelectedText = "";
        }
        var color = level switch
        {
            LogLevel.Trace => Theme.LogTrace,
            LogLevel.Success => Theme.LogSuccess,
            LogLevel.Warning => Theme.LogWarning,
            LogLevel.Error => Theme.LogError,
            _ => Theme.LogText,
        };
        string tag = level switch
        {
            LogLevel.Success => "✔ ",
            LogLevel.Warning => "⚠ ",
            LogLevel.Error => "✖ ",
            _ => "",
        };
        _log.SelectionStart = _log.TextLength;
        _log.SelectionLength = 0;
        _log.SelectionColor = Theme.LogTime;
        _log.AppendText($"{DateTime.Now:HH:mm:ss.fff}  ");
        _log.SelectionColor = color;
        _log.AppendText(tag + message.Replace("\n", "\n              ") + "\n");
        _log.SelectionStart = _log.TextLength;
        _log.ScrollToCaret();
    }

    private void BeginInvokeSafe(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); } catch (InvalidOperationException) { }
    }

    private void Toast(string text, MessageBoxIcon icon = MessageBoxIcon.Information) =>
        MessageBox.Show(this, text, Text, MessageBoxButtons.OK, icon);

    private bool Confirm(string text, string title = "确认") =>
        MessageBox.Show(this, text, title, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;
}
