using System.Text;
using CC1352Flasher.Core;
using CC1352Flasher.UI;

namespace CC1352Flasher;

internal sealed partial class MainForm
{
    private FirmwareImage? _image;

    /// <summary>未连接时用于预检查的 Flash 大小（CC1352P：352 KB）。</summary>
    private uint KnownFlashSize => _session.Info?.FlashSize ?? 0x58000;

    // ================================================================ 固件

    private void BrowseImage()
    {
        using var dlg = new OpenFileDialog
        {
            Filter = "固件文件 (*.hex;*.bin)|*.hex;*.bin;*.ihex|Intel HEX (*.hex)|*.hex|二进制 (*.bin)|*.bin|所有文件|*.*",
            Title = "选择固件",
        };
        if (File.Exists(_txtFile.Text)) dlg.InitialDirectory = Path.GetDirectoryName(_txtFile.Text);
        if (dlg.ShowDialog(this) == DialogResult.OK) LoadImageFile(dlg.FileName);
    }

    private bool LoadImageFile(string path, bool quiet = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        _txtFile.Text = path;
        try
        {
            if (!File.Exists(path)) throw new SblException($"文件不存在：{path}");
            if (!Fmt.TryParseUInt(_txtBinBase.Text, out uint baseAddr)) throw new SblException("BIN 起始地址格式错误");
            _image = FirmwareImage.Load(path, baseAddr);
            ShowImageInfo(_image);
            if (!quiet) Log(LogLevel.Info, $"已载入固件：{Path.GetFileName(path)}（{_image.Format}，{Fmt.Size(_image.ByteCount)}）");
            _settings.LastFile = path;
            return true;
        }
        catch (Exception ex) when (ex is SblException or IOException or UnauthorizedAccessException)
        {
            _image = null;
            _lblImage.ForeColor = Theme.Danger;
            _lblImage.Text = ex.Message;
            if (!quiet) Log(LogLevel.Error, ex.Message);
            return false;
        }
    }

    private void ShowImageInfo(FirmwareImage img)
    {
        uint flash = KnownFlashSize;
        var segs = img.GetSegments();
        var sb = new StringBuilder();
        var fi = new FileInfo(img.FilePath!);
        sb.AppendLine($"{fi.Name}    {fi.LastWriteTime:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"格式 {img.Format}  ·  {segs.Count} 段  ·  有效数据 {img.ByteCount:N0} 字节");
        sb.AppendLine($"地址范围 0x{img.MinAddress:X8} – 0x{img.EndAddress - 1:X8}  ·  CRC32 0x{img.ComputeCrc():X8}");
        var pages = FlashOps.PagesToErase(img, EraseMode.ImagePages, Array.Empty<uint>(), Math.Max(flash, img.EndAddress + Cc13x2Bsl.PageSize));
        sb.AppendLine($"占用 Flash 页：{FlashOps.DescribePages(pages)}");

        Color color = Theme.Text;
        if (img.EndAddress > flash)
        {
            sb.Append($"⚠ 数据超出 Flash 范围（{Fmt.Size(flash)}）");
            color = Theme.Danger;
        }
        else if (FlashOps.ImageBlConfig(img, flash) is { } bl)
        {
            var s = _settings.Session;
            if (!bl.BootloaderAvailable) { sb.Append("⚠ CCFG：会禁用 ROM Bootloader！"); color = Theme.Danger; }
            else if (!bl.Matches(s.BlPin, s.BlLevelHigh)) { sb.Append($"⚠ CCFG：{bl}（与设置 DIO{s.BlPin} 不一致）"); color = Theme.Warning; }
            else sb.Append($"✔ CCFG：{bl}");
        }
        else
        {
            sb.Append("镜像不含 CCFG");
        }
        _lblImage.ForeColor = color;
        _lblImage.Text = sb.ToString();
    }

    private ProgramOptions? BuildOptions()
    {
        var o = new ProgramOptions
        {
            EraseMode = CurrentEraseMode,
            KeepSecondaryMac = _chkKeepMac.Checked,
            BlPin = _settings.Session.BlPin,
            BlLevelHigh = _settings.Session.BlLevelHigh,
            Verify = _chkVerify.Checked,
        };
        if (_chkRetain.Checked)
        {
            try
            {
                o.RetainedPages = FlashOps.ParsePageList(_txtRetain.Text, Cc13x2Bsl.PageSize, KnownFlashSize);
            }
            catch (SblException ex)
            {
                Toast(ex.Message, MessageBoxIcon.Warning);
                return null;
            }
        }
        return o;
    }

    /// <summary>烧录前检查镜像 BL 配置，决定是否修正。返回 false 表示取消。</summary>
    private bool DecideBlFix(FirmwareImage img, ProgramOptions o)
    {
        if (FlashOps.ImageBlConfig(img, KnownFlashSize) is not { } bl) return true;
        var s = _settings.Session;
        if (bl.Matches(s.BlPin, s.BlLevelHigh)) return true;

        string target = $"DIO{s.BlPin} {(s.BlLevelHigh ? "高" : "低")}电平有效";
        if (_chkFixBl.Checked)
        {
            o.FixBootloaderConfig = true;
            return true;
        }
        if (!bl.BootloaderAvailable)
        {
            var r = MessageBox.Show(this,
                $"镜像的 CCFG 会完全禁用 ROM Bootloader，烧录后将无法再通过串口下载。\n\n是否自动修正为 {target}？",
                "防锁死", MessageBoxButtons.YesNo, MessageBoxIcon.Error);
            if (r != DialogResult.Yes) return false;
            o.FixBootloaderConfig = true;
            return true;
        }
        var res = MessageBox.Show(this,
            $"镜像 CCFG 中的 Bootloader 后门为：{bl}\n与当前硬件设置（{target}）不一致，烧录后将无法通过 DTR/RTS 自动进入下载模式。\n\n" +
            $"是：修正为 {target}（推荐）\n否：按镜像原样烧录\n取消：不烧录",
            "BL 配置不一致", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (res == DialogResult.Cancel) return false;
        o.FixBootloaderConfig = res == DialogResult.Yes;
        return true;
    }

    private async Task ProgramImage()
    {
        ApplySettingsFromUi();
        // 每次烧录都重新读取文件，方便“编译 → 烧录”循环
        if (!LoadImageFile(_txtFile.Text.Trim(), quiet: true) || _image == null)
        {
            Toast(_txtFile.Text.Length == 0 ? "请先选择固件文件。" : _lblImage.Text, MessageBoxIcon.Warning);
            return;
        }
        var img = _image;
        var o = BuildOptions();
        if (o == null || !DecideBlFix(img, o)) return;
        if (o.EraseMode == EraseMode.Bank && !Confirm("整片擦除会清除芯片上的全部程序与数据（包括 CCFG / NV 区），确定继续？")) return;

        if (!TryPlanIeee(out var plannedIeee)) return;
        bool keepExisting = _chkKeepExistingIeee.Checked;
        bool reset = _chkResetAfter.Checked;
        string fw = Path.GetFileName(img.FilePath) ?? "";
        byte[]? assigned = null;
        string? error = null;

        Log(LogLevel.Info, $"开始烧录 {fw}，擦除方式：{EraseModeText(o.EraseMode)}" +
                           (o.RetainedPages.Count > 0 ? $"，保留页 {FlashOps.DescribePages(o.RetainedPages)}" : ""));
        bool ok = await RunDeviceOp("烧录", ctx =>
        {
            try
            {
                if (plannedIeee != null)
                {
                    var existing = _session.Info?.SecondaryIeee;
                    if (keepExisting && existing != null && !Mac.IsUnset(existing))
                    {
                        ctx.Log(LogLevel.Info, $"芯片已有次 IEEE {Mac.Format(existing)}，保留原地址，不分配新地址。");
                        o.KeepSecondaryMac = true;
                    }
                    else
                    {
                        o.SecondaryIeee = plannedIeee;
                        assigned = plannedIeee;
                    }
                }
                FlashOps.Program(_session.RequireBsl(), img, o, ctx);
                _session.RefreshCcfg();
                BeginInvokeSafe(UpdateDeviceInfo);
                if (reset)
                {
                    _session.ResetToApplication(closePort: true);
                    ctx.Log(LogLevel.Info, "已复位运行应用（串口已释放）。");
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                throw;
            }
        });

        var finalIeee = assigned != null ? Mac.Format(assigned) : _session.Info?.SecondaryIeee is { } si && !Mac.IsUnset(si) ? Mac.Format(si) + "(原有)" : null;
        BurnLog.Append(BurnLogPath, _session.Info, fw, finalIeee, ok, ok ? "" : error ?? "失败或已取消（见日志）");
        if (ok)
        {
            if (assigned != null) CommitIeee(assigned, fw);
            SystemSounds();
        }
    }

    private static string EraseModeText(EraseMode m) => m switch
    {
        EraseMode.AllPages => "全部页",
        EraseMode.Bank => "整片",
        EraseMode.None => "不擦除",
        _ => "仅镜像页",
    };

    private static void SystemSounds() => System.Media.SystemSounds.Asterisk.Play();

    private async Task EraseOnly()
    {
        ApplySettingsFromUi();
        var o = BuildOptions();
        if (o == null) return;
        FirmwareImage? img = null;
        if (o.EraseMode == EraseMode.ImagePages)
        {
            if (!LoadImageFile(_txtFile.Text.Trim(), quiet: true) || _image == null)
            {
                Toast("“仅擦除镜像所在页”需要先选择固件文件。", MessageBoxIcon.Warning);
                return;
            }
            img = _image;
        }
        if (o.EraseMode == EraseMode.None)
        {
            Toast("当前擦除方式为“不擦除”。", MessageBoxIcon.Information);
            return;
        }
        if (!Confirm($"确定按“{EraseModeText(o.EraseMode)}”方式擦除 Flash？")) return;
        await RunDeviceOp("擦除", ctx =>
        {
            FlashOps.Erase(_session.RequireBsl(), img, o, ctx);
            _session.RefreshCcfg();
        }, refreshInfo: true);
    }

    private async Task VerifyOnly()
    {
        ApplySettingsFromUi();
        if (!LoadImageFile(_txtFile.Text.Trim(), quiet: true) || _image == null)
        {
            Toast("请先选择固件文件。", MessageBoxIcon.Warning);
            return;
        }
        var img = _image;
        var o = BuildOptions();
        if (o == null) return;
        await RunDeviceOp("校验", ctx => FlashOps.Verify(_session.RequireBsl(), img, o, ctx));
    }

    // ================================================================ MAC

    private async Task WriteMac(bool ieee)
    {
        var box = ieee ? _txtSecIeee : _txtSecBle;
        int len = ieee ? 8 : 6;
        string name = ieee ? "IEEE 802.15.4" : "BLE";
        if (!Mac.TryParse(box.Text, len, out var mac))
        {
            Toast($"{name} 地址格式错误，应为 {len} 字节，如 {(ieee ? "00:12:4B:00:11:22:33:44" : "80:6F:B0:11:22:33")}", MessageBoxIcon.Warning);
            return;
        }
        if (mac.All(b => b == 0xFF))
        {
            Toast("全 FF 表示“未设置”，请使用“清除次地址”。", MessageBoxIcon.Information);
            return;
        }
        var (lo, hi) = Mac.ToWords(mac);
        var changes = ieee
            ? new Dictionary<int, uint> { [Ccfg.IEEE_MAC_0] = lo, [Ccfg.IEEE_MAC_1] = hi }
            : new Dictionary<int, uint> { [Ccfg.IEEE_BLE_0] = lo, [Ccfg.IEEE_BLE_1] = hi };
        Log(LogLevel.Info, $"写入次 {name} 地址 {Mac.Format(mac)}");
        bool ok = await RunDeviceOp($"写入 {name} 地址", ctx =>
        {
            FlashOps.WriteCcfgWords(_session.RequireBsl(), changes, ctx);
            _session.RefreshCcfg();
        }, refreshInfo: true);
        if (ok && _chkMacInc.Checked)
        {
            box.Text = Mac.Format(Mac.Increment(mac));
            Log(LogLevel.Info, $"下一个 {name} 地址：{box.Text}");
        }
    }

    private async Task ClearSecondaryMac()
    {
        if (!Confirm("清除 CCFG 中的次 IEEE / BLE 地址（恢复为全 FF，协议栈改用主地址）？\n需要重写 CCFG 所在页。")) return;
        var changes = new Dictionary<int, uint>
        {
            [Ccfg.IEEE_MAC_0] = 0xFFFFFFFF,
            [Ccfg.IEEE_MAC_1] = 0xFFFFFFFF,
            [Ccfg.IEEE_BLE_0] = 0xFFFFFFFF,
            [Ccfg.IEEE_BLE_1] = 0xFFFFFFFF,
        };
        bool ok = await RunDeviceOp("清除次地址", ctx =>
        {
            FlashOps.WriteCcfgWords(_session.RequireBsl(), changes, ctx);
            _session.RefreshCcfg();
        }, refreshInfo: true);
        if (ok)
        {
            _txtSecIeee.Text = "";
            _txtSecBle.Text = "";
        }
    }

    // ================================================================ CCFG

    private async Task WriteBlConfig()
    {
        var bl = BlConfig.Create((byte)_numBlPin.Value, _cboBlLevel.SelectedIndex == 1, _chkBlBackdoor.Checked);
        string msg = $"将 BL_CONFIG 写为 0x{bl.ToWord():X8}（{bl}）？";
        var s = _settings.Session;
        if (!bl.Matches(s.BlPin, s.BlLevelHigh))
            msg += $"\n\n⚠ 与当前硬件设置（DIO{s.BlPin} {(s.BlLevelHigh ? "高" : "低")}）不一致，之后将无法通过 DTR/RTS 自动进入 BSL！";
        if (!Confirm(msg, "写入 BL 配置")) return;
        await RunDeviceOp("写入 BL 配置", ctx =>
        {
            FlashOps.WriteCcfgWords(_session.RequireBsl(), new Dictionary<int, uint> { [Ccfg.BL_CONFIG] = bl.ToWord() }, ctx);
            _session.RefreshCcfg();
        }, refreshInfo: true);
    }

    private void ExportCcfg()
    {
        var i = _session.Info;
        if (i?.CcfgWords == null)
        {
            Toast("请先连接并读取 CCFG。");
            return;
        }
        using var dlg = new SaveFileDialog { Filter = "文本 (*.txt)|*.txt|CSV (*.csv)|*.csv", FileName = "ccfg.txt" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        bool csv = dlg.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        if (csv) sb.AppendLine("Field,Address,Value,Decode");
        foreach (var r in Ccfg.Registers)
        {
            uint v = i.CcfgWords[r.Offset / 4];
            string dec = Ccfg.Decode(r.Offset, v, i.FlashSize);
            sb.AppendLine(csv
                ? $"{r.Name},0x{i.CcfgBase + (uint)r.Offset:X8},0x{v:X8},\"{dec}\""
                : $"{r.Name,-20} 0x{i.CcfgBase + (uint)r.Offset:X8}  0x{v:X8}  {r.Description} {dec}");
        }
        File.WriteAllText(dlg.FileName, sb.ToString(), Encoding.UTF8);
        Log(LogLevel.Info, $"CCFG 已导出到 {dlg.FileName}");
    }

    // ================================================================ 存储器

    private bool TryGetRange(out uint addr, out uint len)
    {
        len = 0;
        if (!Fmt.TryParseUInt(_txtReadAddr.Text, out addr) || !Fmt.TryParseUInt(_txtReadLen.Text, out len) || len == 0)
        {
            Toast("地址或长度格式错误。", MessageBoxIcon.Warning);
            return false;
        }
        return true;
    }

    private async Task ReadToFile()
    {
        if (!TryGetRange(out uint addr, out uint len)) return;
        using var dlg = new SaveFileDialog
        {
            Filter = "二进制 (*.bin)|*.bin|Intel HEX (*.hex)|*.hex",
            FileName = $"cc1352_{addr:X8}_{len:X}.bin",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string path = dlg.FileName;
        await RunDeviceOp("读取存储器", ctx =>
        {
            var data = _session.RequireBsl().ReadMemory8(addr, (int)len, ctx, $"读取 0x{addr:X8}");
            FirmwareImage.SaveFile(path, addr, data);
            ctx.Log(LogLevel.Info, $"已保存 {Fmt.Size(len)} → {path}（CRC32 0x{Crc32.Compute(data):X8}）");
        });
    }

    private async Task HexView()
    {
        if (!TryGetRange(out uint addr, out uint len)) return;
        if (len > 0x10000)
        {
            len = 0x10000;
            Log(LogLevel.Warning, "十六进制查看最多显示 64 KB，已截断。");
        }
        string? dump = null;
        bool ok = await RunDeviceOp("读取存储器", ctx =>
        {
            var data = _session.RequireBsl().ReadMemory8(addr, (int)len, ctx, $"读取 0x{addr:X8}");
            dump = FirmwareImage.HexDump(addr, data);
        });
        if (ok && dump != null) _txtHex.Text = dump;
    }

    private async Task DeviceCrc()
    {
        if (!TryGetRange(out uint addr, out uint len)) return;
        await RunDeviceOp("计算 CRC32", ctx =>
        {
            uint crc = _session.RequireBsl().Crc32(addr, len);
            ctx.Log(LogLevel.Info, $"CRC32(0x{addr:X8}, {len} 字节) = 0x{crc:X8}");
        });
    }

    private async Task ErasePageRange()
    {
        uint from = (uint)_numPageFrom.Value, to = (uint)_numPageTo.Value;
        if (to < from) (from, to) = (to, from);
        uint count = KnownFlashSize / Cc13x2Bsl.PageSize;
        if (to >= count)
        {
            Toast($"页号超出范围（0–{count - 1}）。", MessageBoxIcon.Warning);
            return;
        }
        string extra = to == count - 1 ? "\n\n注意：最后一页包含 CCFG，擦除后芯片上电将停留在 Bootloader。" : "";
        if (!Confirm($"擦除第 {from}–{to} 页（0x{from * Cc13x2Bsl.PageSize:X5} – 0x{(to + 1) * Cc13x2Bsl.PageSize - 1:X5}）？{extra}")) return;
        var pages = Enumerable.Range((int)from, (int)(to - from + 1)).Select(p => (uint)p).ToList();
        await RunDeviceOp("擦除页", ctx =>
        {
            FlashOps.ErasePages(_session.RequireBsl(), pages, ctx);
            _session.RefreshCcfg();
        }, refreshInfo: true);
    }

    private async Task BankErase()
    {
        if (!Confirm("整片擦除会清除全部 Flash（包括应用、NV 数据与 CCFG）。\n擦除后芯片上电将停留在 Bootloader。确定继续？", "整片擦除")) return;
        await RunDeviceOp("整片擦除", ctx =>
        {
            _session.RequireBsl().BankErase();
            _session.RefreshCcfg();
        }, refreshInfo: true);
    }
}
