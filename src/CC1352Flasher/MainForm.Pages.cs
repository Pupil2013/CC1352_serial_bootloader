using CC1352Flasher.Core;
using CC1352Flasher.UI;

namespace CC1352Flasher;

internal sealed partial class MainForm
{
    // 程序烧录
    private TextBox _txtFile = null!;
    private TextBox _txtBinBase = null!;
    private Label _lblImage = null!;
    private RadioButton _rbEraseImage = null!, _rbEraseAll = null!, _rbEraseBank = null!, _rbEraseNone = null!;
    private CheckBox _chkRetain = null!, _chkKeepMac = null!, _chkFixBl = null!, _chkVerify = null!, _chkResetAfter = null!;
    private TextBox _txtRetain = null!;

    // MAC
    private TextBox _txtPriIeee = null!, _txtPriBle = null!, _txtSecIeee = null!, _txtSecBle = null!;
    private CheckBox _chkMacInc = null!;

    // CCFG
    private ListView _lvCcfg = null!;
    private CheckBox _chkBlBackdoor = null!;
    private NumericUpDown _numBlPin = null!;
    private ComboBox _cboBlLevel = null!;

    // 存储器
    private TextBox _txtReadAddr = null!, _txtReadLen = null!, _txtHex = null!;
    private NumericUpDown _numPageFrom = null!, _numPageTo = null!;

    // 设置
    private ComboBox _cboResetLine = null!, _cboBootLine = null!, _cboSetLevel = null!;
    private CheckBox _chkResetInv = null!, _chkBootInv = null!, _chkTrace = null!, _chkReleaseBoot = null!;
    private NumericUpDown _numSetPin = null!, _numPulse = null!, _numHold = null!, _numAck = null!;

    private static Panel NewPage(Control content)
    {
        var page = new Panel { AutoScroll = true, BackColor = Theme.Card, Padding = new Padding(18, 6, 18, 12) };
        content.Dock = DockStyle.Top;
        page.Controls.Add(content);
        return page;
    }

    private static TableLayoutPanel Columns(int leftPercent, Control left, Control right)
    {
        var t = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1, BackColor = Theme.Card };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, leftPercent));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100 - leftPercent));
        left.Margin = new Padding(0, 0, 24, 0);
        t.Controls.Add(left, 0, 0);
        t.Controls.Add(right, 1, 0);
        return t;
    }

    private static TableLayoutPanel VStack(params Control[] items)
    {
        var t = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, BackColor = Theme.Card };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.SuspendLayout();
        foreach (var i in items) t.Controls.Add(i);
        t.ResumeLayout(false);
        return t;
    }

    private static Control Divider() => new Panel { Height = 1, Dock = DockStyle.Top, BackColor = Theme.Divider, Margin = new Padding(0, 14, 0, 12), Width = 2000 };

    private T Busy<T>(T c) where T : Control
    {
        _busyDisabled.Add(c);
        return c;
    }

    // ================================================================ 程序烧录

    private Control BuildProgramPage()
    {
        _txtFile = Ui.TextBox("", 400);
        _txtFile.Font = Theme.Ui;
        var browse = Busy(new FlatButton("浏览…"));
        var reload = Busy(new FlatButton("重新载入", ButtonKind.Ghost));
        _txtBinBase = Ui.TextBox("0x00000000", 110, mono: true);
        _lblImage = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(520, 0),
            MinimumSize = new Size(520, 0),
            BackColor = Color.FromArgb(248, 250, 252),
            ForeColor = Theme.Muted,
            Padding = new Padding(12, 10, 12, 10),
            Margin = new Padding(0, 8, 0, 4),
            Text = "尚未选择固件。支持 Intel HEX (.hex) 与 BIN (.bin)，也可直接拖放文件到窗口。",
        };

        _rbEraseImage = Ui.Radio("仅擦除镜像所在页（推荐）", true);
        _rbEraseAll = Ui.Radio("擦除全部 Flash（逐页，可保留指定页）");
        _rbEraseBank = Ui.Radio("整片擦除 Bank Erase（最快，不支持保留页）");
        _rbEraseNone = Ui.Radio("不擦除（仅写入）");
        var eraseGroup = VStack(_rbEraseImage, _rbEraseAll, _rbEraseBank, _rbEraseNone);

        var binHint = Ui.Hint("仅 .bin 有效");
        binHint.Margin = new Padding(0, 8, 0, 0);
        var left = VStack(
            new SectionLabel("固件文件"),
            Ui.Row(_txtFile, browse, reload),
            Ui.Row(Ui.Label("BIN 起始地址", Theme.Muted), _txtBinBase, binHint),
            _lblImage,
            new SectionLabel("擦除方式"),
            eraseGroup);

        _chkRetain = Ui.Check("保留以下 Flash 页（不擦除、不写入）");
        _txtRetain = Ui.TextBox("", 300, mono: true);
        _txtRetain.Margin = new Padding(22, 0, 0, 0);
        var retainHint = Ui.Hint("页号如 41-42，或地址如 0x52000-0x55FFF，逗号分隔。\nCC1352P 共 44 页（0–43），第 43 页含 CCFG。", 320);
        retainHint.Margin = new Padding(22, 4, 0, 8);
        _chkKeepMac = Ui.Check("擦除 CCFG 时保留芯片中的次 MAC 地址", true);
        _chkFixBl = Ui.Check("自动修正 BL 配置（防锁死）", true);
        var fixHint = Ui.Hint("镜像 CCFG 的后门引脚与“设置”页不一致时，自动改为设置值。", 320);
        fixHint.Margin = new Padding(22, 0, 0, 6);
        _chkVerify = Ui.Check("写入后 CRC32 校验", true);
        _chkResetAfter = Ui.Check("完成后复位运行应用", true);

        var right = VStack(
            new SectionLabel("保留与保护"),
            _chkRetain, _txtRetain, retainHint,
            _chkKeepMac, _chkFixBl, fixHint,
            new SectionLabel("完成后"),
            _chkVerify, _chkResetAfter);

        var btnProgram = Busy(new FlatButton("▶  开始烧录", ButtonKind.Primary) { Font = Theme.ButtonBig, MinimumSize = new Size(156, 42), Height = 42 });
        var btnErase = Busy(new FlatButton("仅擦除", ButtonKind.Danger) { MinimumSize = new Size(96, 42), Height = 42 });
        var btnVerify = Busy(new FlatButton("仅校验") { MinimumSize = new Size(96, 42), Height = 42 });
        _lblNextIeee = new Label { AutoSize = true, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(8, 13, 0, 0), Text = "未连接时会自动复位进入 BSL 并连接。" };
        var actions = Ui.Row(btnProgram, btnErase, btnVerify, _lblNextIeee);

        browse.Click += (_, _) => BrowseImage();
        reload.Click += (_, _) => LoadImageFile(_txtFile.Text.Trim());
        _txtFile.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) LoadImageFile(_txtFile.Text.Trim());
        };
        _txtBinBase.Leave += (_, _) =>
        {
            if (_txtFile.Text.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) LoadImageFile(_txtFile.Text.Trim(), quiet: true);
        };
        _chkRetain.CheckedChanged += (_, _) => _txtRetain.Enabled = _chkRetain.Checked;
        btnProgram.Click += async (_, _) => await ProgramImage();
        btnErase.Click += async (_, _) => await EraseOnly();
        btnVerify.Click += async (_, _) => await VerifyOnly();

        // 操作按钮固定在页面底部，内容区单独滚动
        var host = new Panel { BackColor = Theme.Card };
        var bar = new Panel { Dock = DockStyle.Bottom, Height = 66, BackColor = Theme.Card, Padding = new Padding(18, 12, 18, 0) };
        bar.Paint += (_, e) =>
        {
            using var p = new Pen(Theme.Divider);
            e.Graphics.DrawLine(p, 18, 0, bar.Width - 18, 0);
        };
        actions.Location = new Point(18, 12);
        bar.Controls.Add(actions);
        var content = NewPage(VStack(Columns(60, left, right), Divider(), BuildIeeeSection()));
        content.Dock = DockStyle.Fill;
        host.Controls.Add(content);
        host.Controls.Add(bar);
        content.BringToFront();
        return host;
    }

    // ================================================================ MAC

    private Control BuildMacPage()
    {
        TextBox MacBox(bool readOnly)
        {
            var t = Ui.TextBox("", 270, mono: true);
            t.Font = Theme.MonoBig;
            t.ReadOnly = readOnly;
            if (readOnly) t.BackColor = Color.FromArgb(248, 250, 252);
            return t;
        }
        _txtPriIeee = MacBox(true);
        _txtPriBle = MacBox(true);
        _txtSecIeee = MacBox(false);
        _txtSecBle = MacBox(false);

        FlatButton Copy(TextBox t)
        {
            var b = new FlatButton("复制", ButtonKind.Ghost) { MinimumSize = new Size(56, 30), Height = 30 };
            b.Click += (_, _) =>
            {
                if (t.Text.Length > 0) { Clipboard.SetText(t.Text); Log(LogLevel.Info, $"已复制：{t.Text}"); }
            };
            return b;
        }

        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, BackColor = Theme.Card };
        void Row(string label, Control box, Control button)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 9, 16, 0) });
            grid.Controls.Add(box);
            grid.Controls.Add(button);
        }
        Row("IEEE 802.15.4（8 字节）", _txtPriIeee, Copy(_txtPriIeee));
        Row("BLE（6 字节）", _txtPriBle, Copy(_txtPriBle));

        var grid2 = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, BackColor = Theme.Card };
        var btnWriteIeee = Busy(new FlatButton("写入 IEEE", ButtonKind.Primary));
        var btnWriteBle = Busy(new FlatButton("写入 BLE", ButtonKind.Primary));
        foreach (var (label, box, btn) in new[] { ("IEEE 802.15.4（8 字节）", _txtSecIeee, btnWriteIeee), ("BLE（6 字节）", _txtSecBle, btnWriteBle) })
        {
            grid2.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 9, 16, 0) });
            grid2.Controls.Add(box);
            grid2.Controls.Add(btn);
        }

        var btnRead = Busy(new FlatButton("读取"));
        var btnUsePrimary = Busy(new FlatButton("填入主地址", ButtonKind.Ghost));
        var btnClear = Busy(new FlatButton("清除次地址", ButtonKind.Danger));
        _chkMacInc = Ui.Check("写入成功后地址自动加 1（批量生产）");
        _chkMacInc.Margin = new Padding(8, 8, 0, 0);

        var note = Ui.Callout(
            "• 主地址由 TI 出厂烧录在 FCFG1 中，不可修改。\n" +
            "• 次地址位于 CCFG；不为全 FF 时，TI 协议栈（BLE / 15.4 / Zigbee）优先使用次地址。\n" +
            "• 目标字为空白（FF）时直接编程；否则自动备份 CCFG 所在的最后一页 → 擦除 → 回写 → 校验（约 2–4 秒）。",
            Theme.AccentSoft, Color.FromArgb(30, 64, 175), 620);

        btnRead.Click += async (_, _) => await RunDeviceOp("读取 MAC", ctx => _session.ReadInfo(ctx), refreshInfo: true);
        btnUsePrimary.Click += (_, _) =>
        {
            _txtSecIeee.Text = _txtPriIeee.Text;
            _txtSecBle.Text = _txtPriBle.Text;
        };
        btnWriteIeee.Click += async (_, _) => await WriteMac(ieee: true);
        btnWriteBle.Click += async (_, _) => await WriteMac(ieee: false);
        btnClear.Click += async (_, _) => await ClearSecondaryMac();

        return NewPage(VStack(
            new SectionLabel("主地址（出厂，只读）"),
            grid,
            Divider(),
            new SectionLabel("次地址（CCFG，可写）"),
            grid2,
            Ui.Row(btnRead, btnUsePrimary, btnClear, _chkMacInc),
            note));
    }

    private void UpdateMacPage()
    {
        var i = _session.Info;
        _txtPriIeee.Text = i?.PrimaryIeee is { } a ? Mac.Format(a) : "";
        _txtPriBle.Text = i?.PrimaryBle is { } b ? Mac.Format(b) : "";
        // 次地址框为可编辑输入，只在读取到有效值时覆盖
        if (i?.SecondaryIeee is { } c && !Mac.IsUnset(c)) _txtSecIeee.Text = Mac.Format(c);
        if (i?.SecondaryBle is { } d && !Mac.IsUnset(d)) _txtSecBle.Text = Mac.Format(d);
        _txtSecIeee.PlaceholderText = "未设置，如 00:12:4B:00:11:22:33:44";
        _txtSecBle.PlaceholderText = "未设置，如 80:6F:B0:11:22:33";
    }

    // ================================================================ CCFG

    private Control BuildCcfgPage()
    {
        var btnRead = Busy(new FlatButton("读取 CCFG"));
        var btnExport = Busy(new FlatButton("导出 CCFG…", ButtonKind.Ghost));
        _lvCcfg = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            BorderStyle = BorderStyle.FixedSingle,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Font = Theme.Ui,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 8, 0, 8),
        };
        _lvCcfg.Columns.Add("字段", 170);
        _lvCcfg.Columns.Add("地址", 92);
        _lvCcfg.Columns.Add("值", 100);
        _lvCcfg.Columns.Add("解码", 360);

        _chkBlBackdoor = Ui.Check("启用引脚后门", true);
        _chkBlBackdoor.Margin = new Padding(0, 7, 16, 0);
        _numBlPin = Ui.Number(0, 47, 15, 64);
        _cboBlLevel = Ui.Combo(90, "低电平", "高电平");
        var btnWriteBl = Busy(new FlatButton("写入 BL 配置", ButtonKind.Primary));
        var btnFromSettings = Busy(new FlatButton("使用设置值", ButtonKind.Ghost));

        var top = Ui.Row(btnRead, btnExport);
        var editor = VStack(
            new SectionLabel("Bootloader 后门 (BL_CONFIG)"),
            Ui.Row(_chkBlBackdoor, Ui.Label("引脚 DIO", Theme.Muted), _numBlPin, Ui.Label("有效电平", Theme.Muted), _cboBlLevel, btnFromSettings, btnWriteBl),
            Ui.Hint("BOOTLOADER_ENABLE 始终保持 0xC5，本工具不允许写入会禁用 ROM Bootloader 的配置（防锁死）。", 640));

        var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, BackColor = Theme.Card, Padding = new Padding(18, 10, 18, 12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(top, 0, 0);
        layout.Controls.Add(_lvCcfg, 0, 1);
        layout.Controls.Add(editor, 0, 2);

        btnRead.Click += async (_, _) => await RunDeviceOp("读取 CCFG", ctx => _session.ReadInfo(ctx), refreshInfo: true);
        btnExport.Click += (_, _) => ExportCcfg();
        btnFromSettings.Click += (_, _) =>
        {
            ApplySettingsFromUi();
            _chkBlBackdoor.Checked = true;
            _numBlPin.Value = _settings.Session.BlPin;
            _cboBlLevel.SelectedIndex = _settings.Session.BlLevelHigh ? 1 : 0;
        };
        btnWriteBl.Click += async (_, _) => await WriteBlConfig();
        _lvCcfg.Resize += (_, _) =>
        {
            int w = _lvCcfg.ClientSize.Width - _lvCcfg.Columns[0].Width - _lvCcfg.Columns[1].Width - _lvCcfg.Columns[2].Width;
            if (w > 120) _lvCcfg.Columns[3].Width = w;
        };
        return layout;
    }

    private void UpdateCcfgPage()
    {
        var i = _session.Info;
        _lvCcfg.BeginUpdate();
        _lvCcfg.Items.Clear();
        if (i?.CcfgWords is { } words)
        {
            foreach (var r in Ccfg.Registers)
            {
                uint v = words[r.Offset / 4];
                var item = new ListViewItem(r.Name);
                item.SubItems.Add($"0x{i.CcfgBase + (uint)r.Offset:X8}");
                item.SubItems.Add($"0x{v:X8}");
                string dec = Ccfg.Decode(r.Offset, v, i.FlashSize);
                item.SubItems.Add(string.IsNullOrEmpty(dec) ? r.Description : $"{r.Description} — {dec}");
                if (r.Offset == Ccfg.BL_CONFIG) item.ForeColor = BlConfig.FromWord(v).BackdoorActive ? Theme.Success : Theme.Warning;
                _lvCcfg.Items.Add(item);
            }
            if (i.BlConfig is { } bl && bl.BootloaderAvailable)
            {
                _chkBlBackdoor.Checked = bl.BackdoorEnable == BlConfig.Enabled;
                _numBlPin.Value = Math.Min(bl.Pin, (byte)47);
                _cboBlLevel.SelectedIndex = bl.LevelHigh ? 1 : 0;
            }
        }
        _lvCcfg.EndUpdate();
    }

    // ================================================================ 存储器

    private Control BuildMemoryPage()
    {
        _txtReadAddr = Ui.TextBox("0x00000000", 120, mono: true);
        _txtReadLen = Ui.TextBox("0x58000", 120, mono: true);
        var btnAll = new FlatButton("整个 Flash", ButtonKind.Ghost);
        var btnCcfgPage = new FlatButton("CCFG 页", ButtonKind.Ghost);
        var btnFcfg = new FlatButton("FCFG1", ButtonKind.Ghost);
        var btnToFile = Busy(new FlatButton("读取到文件…", ButtonKind.Primary));
        var btnView = Busy(new FlatButton("十六进制查看"));
        var btnCrc = Busy(new FlatButton("计算 CRC32"));
        _numPageFrom = Ui.Number(0, 255, 0, 64);
        _numPageTo = Ui.Number(0, 255, 0, 64);
        var btnErasePages = Busy(new FlatButton("擦除页", ButtonKind.Danger));
        var btnBank = Busy(new FlatButton("整片擦除 (Bank Erase)", ButtonKind.Danger));

        _txtHex = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Font = Theme.Mono,
            BackColor = Color.FromArgb(248, 250, 252),
            BorderStyle = BorderStyle.FixedSingle,
            Dock = DockStyle.Fill,
            Text = "“十六进制查看”最多显示 64 KB。",
        };

        var left = VStack(
            new SectionLabel("读取存储器"),
            Ui.Row(Ui.Label("起始地址", Theme.Muted), _txtReadAddr),
            Ui.Row(Ui.Label("长度　　", Theme.Muted), _txtReadLen),
            Ui.Row(btnAll, btnCcfgPage, btnFcfg),
            Ui.Row(btnToFile, btnView),
            Ui.Row(btnCrc),
            Ui.Hint("地址/长度支持 0x 十六进制或十进制。文件扩展名 .hex 保存为 Intel HEX，其余为二进制。", 380),
            Divider(),
            new SectionLabel("擦除"),
            Ui.Row(Ui.Label("页", Theme.Muted), _numPageFrom, Ui.Label("到", Theme.Muted), _numPageTo, btnErasePages),
            Ui.Row(btnBank),
            Ui.Hint("擦除包含 CCFG 的最后一页后，芯片上电将停留在 Bootloader。", 380));

        var layout = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, BackColor = Theme.Card, Padding = new Padding(18, 6, 18, 12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 420));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        left.Dock = DockStyle.Top;
        var leftHost = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Card };
        leftHost.Controls.Add(left);
        layout.Controls.Add(leftHost, 0, 0);
        var hexHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 12, 0, 0), BackColor = Theme.Card };
        hexHost.Controls.Add(_txtHex);
        layout.Controls.Add(hexHost, 1, 0);

        uint FlashSize() => _session.Info?.FlashSize ?? 0x58000;
        btnAll.Click += (_, _) => { _txtReadAddr.Text = "0x00000000"; _txtReadLen.Text = $"0x{FlashSize():X}"; };
        btnCcfgPage.Click += (_, _) => { _txtReadAddr.Text = $"0x{FlashSize() - Cc13x2Bsl.PageSize:X8}"; _txtReadLen.Text = "0x2000"; };
        btnFcfg.Click += (_, _) => { _txtReadAddr.Text = "0x50001000"; _txtReadLen.Text = "0x400"; };
        btnToFile.Click += async (_, _) => await ReadToFile();
        btnView.Click += async (_, _) => await HexView();
        btnCrc.Click += async (_, _) => await DeviceCrc();
        btnErasePages.Click += async (_, _) => await ErasePageRange();
        btnBank.Click += async (_, _) => await BankErase();
        return layout;
    }

    // ================================================================ 设置

    private Control BuildSettingsPage()
    {
        _cboResetLine = Ui.Combo(90, "RTS", "DTR");
        _cboBootLine = Ui.Combo(90, "DTR", "RTS");
        _chkResetInv = Ui.Check("线路中有反相器（三极管）");
        _chkBootInv = Ui.Check("线路中有反相器（三极管）");
        _numSetPin = Ui.Number(0, 47, 15, 64);
        _cboSetLevel = Ui.Combo(90, "低电平", "高电平");
        _numPulse = Ui.Number(1, 1000, 20, 80);
        _numHold = Ui.Number(10, 2000, 100, 80);
        _numAck = Ui.Number(100, 10000, 1000, 80);
        _numAck.Increment = 100;
        _chkReleaseBoot = Ui.Check("同步成功后释放 BOOT 引脚", true);
        _chkTrace = Ui.Check("在日志中显示串口收发数据（HEX）");

        var pins = new TableLayoutPanel { AutoSize = true, ColumnCount = 4, BackColor = Theme.Card };
        void PinRow(string name, ComboBox line, CheckBox inv, string target)
        {
            pins.Controls.Add(new Label { Text = name, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 8, 16, 0) });
            pins.Controls.Add(line);
            pins.Controls.Add(new Label { Text = "→ " + target, AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 8, 20, 0) });
            pins.Controls.Add(inv);
            inv.Margin = new Padding(0, 6, 0, 0);
        }
        PinRow("RESET 控制线", _cboResetLine, _chkResetInv, "CC1352 nRESET");
        PinRow("BOOT 控制线", _cboBootLine, _chkBootInv, "CC1352 BL 后门 DIO");

        var timing = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, BackColor = Theme.Card };
        void TRow(string name, Control c, string hint)
        {
            timing.Controls.Add(new Label { Text = name, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 8, 16, 0) });
            timing.Controls.Add(c);
            timing.Controls.Add(new Label { Text = hint, AutoSize = true, ForeColor = Theme.Subtle, Font = Theme.Small, Margin = new Padding(0, 9, 0, 0) });
        }
        TRow("后门引脚", Ui.Row(Ui.Label("DIO", Theme.Muted), _numSetPin, _cboSetLevel), "与固件 ccfg.c 中 BL_PIN_NUMBER / BL_LEVEL 一致");
        TRow("复位脉宽 (ms)", _numPulse, "RESET 拉低的时间");
        TRow("BOOT 保持 (ms)", _numHold, "释放 RESET 后保持后门电平的时间");
        TRow("应答超时 (ms)", _numAck, "通信不稳定时可适当加大");

        var btnRstLow = Busy(new FlatButton("RESET 拉低"));
        var btnRstHigh = Busy(new FlatButton("RESET 释放"));
        var btnBootOn = Busy(new FlatButton("BOOT 有效"));
        var btnBootOff = Busy(new FlatButton("BOOT 释放"));
        var btnPulse = Busy(new FlatButton("复位进入 BSL", ButtonKind.Primary));
        var btnClose = Busy(new FlatButton("关闭串口", ButtonKind.Ghost));

        var btnSave = Busy(new FlatButton("保存设置", ButtonKind.Primary));
        var btnDefaults = Busy(new FlatButton("恢复默认"));

        var warn = Ui.Callout(
            "CH340X 第 6 脚默认是 TNOW（RS-485 收发方向控制），只有在该脚外接约 4.7 kΩ 下拉电阻到 GND 时才工作在 DTR# 模式。" +
            "若 RESET 正常而始终无法进入 BSL，请首先检查此电阻；另外确认固件 ccfg.c 已启用与上方“后门引脚”一致的 Bootloader 后门（空片无需）。",
            Theme.WarningSoft, Color.FromArgb(146, 64, 14), 680);

        // 后门引脚/电平修改后立即生效（烧录页的“自动修正 BL 配置”随之更新），无需先点保存
        _numSetPin.ValueChanged += (_, _) => OnBlTargetChanged();
        _cboSetLevel.SelectedIndexChanged += (_, _) => OnBlTargetChanged();

        btnRstLow.Click += (_, _) => ManualPin(() => _session.AssertReset(true), "RESET 拉低");
        btnRstHigh.Click += (_, _) => ManualPin(() => _session.AssertReset(false), "RESET 释放");
        btnBootOn.Click += (_, _) => ManualPin(() => _session.AssertBoot(true), $"BOOT 有效（DIO{_settings.Session.BlPin} {(_settings.Session.BlLevelHigh ? "高" : "低")}）");
        btnBootOff.Click += (_, _) => ManualPin(() => _session.AssertBoot(false), "BOOT 释放");
        btnPulse.Click += async (_, _) => await Connect();
        btnClose.Click += (_, _) => Disconnect();
        btnSave.Click += (_, _) =>
        {
            ApplySettingsFromUi();
            SaveSettings();
            UpdateDeviceInfo();
            Log(LogLevel.Success, "设置已保存。");
        };
        btnDefaults.Click += (_, _) =>
        {
            _settings.Session = new SessionSettings();
            _session.Settings = _settings.Session;
            LoadSessionSettingsToUi();
            var d = _settings.Session;
            Log(LogLevel.Info, $"已恢复默认设置：{d.ResetLine}→RESET，{d.BootLine}→{BlTargetText(d)}。");
        };

        return NewPage(VStack(
            new SectionLabel("引脚映射（CH340X → CC1352P）"),
            pins,
            Ui.Hint("CH340 的 DTR#/RTS# 为低有效输出：控制线“有效”时引脚输出低电平。直连时无需勾选反相。", 680),
            Divider(),
            new SectionLabel("后门与时序"),
            timing,
            _chkReleaseBoot,
            _chkTrace,
            Divider(),
            new SectionLabel("手动引脚测试"),
            Ui.Row(btnRstLow, btnRstHigh, btnBootOn, btnBootOff, btnPulse, btnClose),
            Ui.Hint("未打开串口时会先打开所选串口。可用万用表测量 CC1352 引脚电平以确认接线。", 680),
            warn,
            Divider(),
            BuildUpdateSection(),
            Divider(),
            Ui.Row(btnSave, btnDefaults)));
    }

    private void ManualPin(Action action, string what)
    {
        ApplySettingsFromUi();
        try
        {
            if (!_session.IsPortOpen)
            {
                if (!TryGetPort(out var port, out var baud)) return;
                _session.OpenPort(port, baud);
            }
            action();
            Log(LogLevel.Info, $"{what}（DTR={_session.Transport.GetLine(PinLine.DTR)}, RTS={_session.Transport.GetLine(PinLine.RTS)}）");
        }
        catch (SblException ex)
        {
            Log(LogLevel.Error, ex.Message);
        }
        UpdateState();
    }

    // ================================================================ 设置同步

    private void LoadPageSettings()
    {
        var s = _settings;
        _txtFile.Text = s.LastFile ?? "";
        _txtBinBase.Text = s.BinBase;
        (s.EraseMode switch
        {
            EraseMode.AllPages => _rbEraseAll,
            EraseMode.Bank => _rbEraseBank,
            EraseMode.None => _rbEraseNone,
            _ => _rbEraseImage,
        }).Checked = true;
        _chkRetain.Checked = s.RetainEnabled;
        _txtRetain.Text = s.RetainText;
        _txtRetain.Enabled = s.RetainEnabled;
        _chkKeepMac.Checked = s.KeepMac;
        _chkFixBl.Checked = s.AutoFixBl;
        _chkVerify.Checked = s.Verify;
        _chkResetAfter.Checked = s.ResetAfter;
        _chkMacInc.Checked = s.MacAutoIncrement;
        _txtReadAddr.Text = s.ReadAddress;
        _txtReadLen.Text = s.ReadLength;
        LoadIeeeSettings();
        LoadSessionSettingsToUi();
        if (!string.IsNullOrEmpty(s.LastFile) && File.Exists(s.LastFile)) LoadImageFile(s.LastFile, quiet: true);
    }

    private void LoadSessionSettingsToUi()
    {
        var ss = _settings.Session;
        _loadingSessionUi = true;
        _cboResetLine.SelectedItem = ss.ResetLine.ToString();
        _cboBootLine.SelectedItem = ss.BootLine.ToString();
        _chkResetInv.Checked = ss.ResetInvert;
        _chkBootInv.Checked = ss.BootInvert;
        _numSetPin.Value = ss.BlPin;
        _cboSetLevel.SelectedIndex = ss.BlLevelHigh ? 1 : 0;
        _numPulse.Value = Math.Clamp(ss.ResetPulseMs, (int)_numPulse.Minimum, (int)_numPulse.Maximum);
        _numHold.Value = Math.Clamp(ss.BootHoldMs, (int)_numHold.Minimum, (int)_numHold.Maximum);
        _numAck.Value = Math.Clamp(ss.AckTimeoutMs, (int)_numAck.Minimum, (int)_numAck.Maximum);
        _chkReleaseBoot.Checked = ss.ReleaseBootAfterSync;
        _chkTrace.Checked = ss.TraceIo;
        _loadingSessionUi = false;
        UpdateFixBlText();
        if (_image != null) ShowImageInfo(_image);
    }

    private void ApplySettingsFromUi()
    {
        var ss = _settings.Session;
        ss.ResetLine = _cboResetLine.Text == "DTR" ? PinLine.DTR : PinLine.RTS;
        ss.BootLine = _cboBootLine.Text == "RTS" ? PinLine.RTS : PinLine.DTR;
        ss.ResetInvert = _chkResetInv.Checked;
        ss.BootInvert = _chkBootInv.Checked;
        ss.BlPin = (byte)_numSetPin.Value;
        ss.BlLevelHigh = _cboSetLevel.SelectedIndex == 1;
        ss.ResetPulseMs = (int)_numPulse.Value;
        ss.BootHoldMs = (int)_numHold.Value;
        ss.AckTimeoutMs = (int)_numAck.Value;
        ss.ReleaseBootAfterSync = _chkReleaseBoot.Checked;
        ss.TraceIo = _chkTrace.Checked;
        _session.Transport.TraceEnabled = ss.TraceIo;
        if (_session.Bsl != null) _session.Bsl.AckTimeoutMs = ss.AckTimeoutMs;

        _settings.Port = SelectedPort ?? _settings.Port;
        if (int.TryParse(_cboBaud.Text, out int baud)) _settings.Baud = baud;
        _settings.AutoEnterBsl = _chkAutoBsl.Checked;
        _settings.LastFile = _txtFile.Text.Trim();
        _settings.BinBase = _txtBinBase.Text.Trim();
        _settings.EraseMode = CurrentEraseMode;
        _settings.RetainEnabled = _chkRetain.Checked;
        _settings.RetainText = _txtRetain.Text.Trim();
        _settings.KeepMac = _chkKeepMac.Checked;
        _settings.AutoFixBl = _chkFixBl.Checked;
        _settings.Verify = _chkVerify.Checked;
        _settings.ResetAfter = _chkResetAfter.Checked;
        _settings.MacAutoIncrement = _chkMacInc.Checked;
        _settings.ReadAddress = _txtReadAddr.Text.Trim();
        _settings.ReadLength = _txtReadLen.Text.Trim();
        ApplyIeeeSettings();
        ApplyUpdateSettings();
        UpdateFixBlText();
    }

    private void SaveSettings()
    {
        ApplySettingsFromUi();
        _settings.Save();
    }

    private static string BlTargetText(SessionSettings ss) => $"DIO{ss.BlPin} {(ss.BlLevelHigh ? "高" : "低")}电平有效";

    private void UpdateFixBlText()
    {
        _chkFixBl.Text = $"自动修正 BL 配置为 {BlTargetText(_settings.Session)}（防锁死）";
    }

    private bool _loadingSessionUi;

    private void OnBlTargetChanged()
    {
        if (_loadingSessionUi) return;
        var ss = _settings.Session;
        byte pin = (byte)_numSetPin.Value;
        bool high = _cboSetLevel.SelectedIndex == 1;
        if (ss.BlPin == pin && ss.BlLevelHigh == high) return;
        ss.BlPin = pin;
        ss.BlLevelHigh = high;
        UpdateFixBlText();
        if (_image != null) ShowImageInfo(_image);   // 镜像 BL 与设置是否一致的提示
        UpdateDeviceInfo();    // 设备卡片中 BL 状态颜色
    }

    private EraseMode CurrentEraseMode =>
        _rbEraseAll.Checked ? EraseMode.AllPages :
        _rbEraseBank.Checked ? EraseMode.Bank :
        _rbEraseNone.Checked ? EraseMode.None : EraseMode.ImagePages;

    private void UpdatePageState()
    {
        // 预留：根据连接状态调整页面控件
    }
}
