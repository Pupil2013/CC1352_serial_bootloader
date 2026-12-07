namespace CC1352Flasher.Core;

/// <summary>引脚映射与时序配置。</summary>
public sealed class SessionSettings
{
    /// <summary>接 CC1352 nRESET 的 CH340 引脚。</summary>
    public PinLine ResetLine { get; set; } = PinLine.RTS;
    /// <summary>RESET 线路中间有反相器（三极管）。</summary>
    public bool ResetInvert { get; set; }

    /// <summary>接 BOOT（BL 后门 DIO）的 CH340 引脚。</summary>
    public PinLine BootLine { get; set; } = PinLine.DTR;
    public bool BootInvert { get; set; }

    /// <summary>BL 后门引脚号（CCFG BL_PIN_NUMBER）。</summary>
    public byte BlPin { get; set; } = 15;
    /// <summary>BL 后门有效电平：false = 低电平有效。</summary>
    public bool BlLevelHigh { get; set; }

    public int ResetPulseMs { get; set; } = 20;
    public int BootHoldMs { get; set; } = 100;
    public int AckTimeoutMs { get; set; } = 1000;
    public bool ReleaseBootAfterSync { get; set; } = true;
    public bool TraceIo { get; set; }
}

/// <summary>
/// 一次设备连接：串口、DTR/RTS 时序、BSL 同步及器件信息读取。
/// CH340 的 DTR#/RTS# 为低有效输出：Enable = true 时引脚为低电平。
/// </summary>
public sealed class DeviceSession : IDisposable
{
    public SessionSettings Settings { get; set; } = new();
    public SblTransport Transport { get; } = new();
    public Cc13x2Bsl? Bsl { get; private set; }
    public DeviceInfo? Info { get; private set; }

    public bool IsPortOpen => Transport.IsOpen;
    public bool IsConnected => Bsl != null && Transport.IsOpen;

    public Action<LogLevel, string>? Log
    {
        get => Transport.Log;
        set => Transport.Log = value;
    }

    public Cc13x2Bsl RequireBsl() => IsConnected ? Bsl! : throw new SblException("设备未连接");

    // ---------------------------------------------------------------- 引脚

    /// <summary>指定引脚输出电平 → 对应串口控制线的 Enable 值。</summary>
    private static bool LineValue(bool pinHigh, bool invert) => !pinHigh ^ invert;

    private bool ResetLineValue(bool asserted) => LineValue(pinHigh: !asserted, Settings.ResetInvert);

    private bool BootLineValue(bool asserted) =>
        LineValue(pinHigh: asserted ? Settings.BlLevelHigh : !Settings.BlLevelHigh, Settings.BootInvert);

    public void AssertReset(bool asserted) => Transport.SetLine(Settings.ResetLine, ResetLineValue(asserted));

    public void AssertBoot(bool asserted) => Transport.SetLine(Settings.BootLine, BootLineValue(asserted));

    /// <summary>打开串口（RESET、BOOT 均为释放状态）。</summary>
    public void OpenPort(string portName, int baudRate)
    {
        if (Settings.ResetLine == Settings.BootLine)
            throw new SblException("RESET 与 BOOT 不能使用同一个控制引脚");
        if (Transport.IsOpen && Transport.PortName == portName && Transport.BaudRate == baudRate)
            return;
        Bsl = null;
        bool resetVal = ResetLineValue(false);
        bool bootVal = BootLineValue(false);
        bool dtr = Settings.ResetLine == PinLine.DTR ? resetVal : bootVal;
        bool rts = Settings.ResetLine == PinLine.RTS ? resetVal : bootVal;
        Transport.Open(portName, baudRate, dtr, rts);
    }

    public void ClosePort()
    {
        Bsl = null;
        Transport.Close();
    }

    /// <summary>BOOT 拉到有效电平 → 复位脉冲 → 保持 BOOT 一段时间让 ROM 采样。</summary>
    public void PulseIntoBootloader()
    {
        AssertReset(false);
        AssertBoot(false);
        Thread.Sleep(5);
        AssertBoot(true);
        Thread.Sleep(5);
        AssertReset(true);
        Thread.Sleep(Math.Max(1, Settings.ResetPulseMs));
        AssertReset(false);
        Thread.Sleep(Math.Max(10, Settings.BootHoldMs));
        Transport.DiscardInput();
    }

    /// <summary>释放 BOOT 并复位，芯片运行应用程序。</summary>
    public void PulseReset()
    {
        AssertBoot(false);
        Thread.Sleep(5);
        AssertReset(true);
        Thread.Sleep(Math.Max(1, Settings.ResetPulseMs));
        AssertReset(false);
        Bsl = null;
    }

    // ---------------------------------------------------------------- 连接

    /// <param name="hardwareEntry">通过 DTR/RTS 自动复位并进入 Bootloader。</param>
    public DeviceInfo Connect(string portName, int baudRate, bool hardwareEntry, IOpContext ctx)
    {
        OpenPort(portName, baudRate);
        Transport.TraceEnabled = Settings.TraceIo;
        Bsl = null;

        var bsl = new Cc13x2Bsl(Transport) { AckTimeoutMs = Settings.AckTimeoutMs };
        int attempts = hardwareEntry ? 3 : 1;
        for (int attempt = 1; ; attempt++)
        {
            ctx.Token.ThrowIfCancellationRequested();
            try
            {
                if (hardwareEntry)
                {
                    ctx.Report("复位并进入 Bootloader", 0.1);
                    ctx.Log(LogLevel.Info, $"复位进入 Bootloader：{Settings.BootLine}→DIO{Settings.BlPin} {(Settings.BlLevelHigh ? "高" : "低")}，{Settings.ResetLine}→RESET 脉冲 {Settings.ResetPulseMs} ms");
                    PulseIntoBootloader();
                }
                ctx.Report("同步波特率", 0.3);
                bsl.Synchronize(freshReset: hardwareEntry);
                bsl.Ping();
                break;
            }
            catch (SblException ex) when (attempt < attempts)
            {
                ctx.Log(LogLevel.Warning, $"第 {attempt} 次连接失败：{ex.Message}，重试…");
            }
            catch (SblException ex)
            {
                if (hardwareEntry) AssertBoot(false);
                throw new SblException(ex.Message + Hint(hardwareEntry), ex);
            }
        }
        if (hardwareEntry && Settings.ReleaseBootAfterSync) AssertBoot(false);

        Bsl = bsl;
        ctx.Log(LogLevel.Success, $"Bootloader 已同步（{portName} @ {baudRate}）");
        return ReadInfo(ctx);
    }

    private string Hint(bool hardwareEntry) => hardwareEntry
        ? $"\n请检查：① TX/RX 是否交叉连接（CH340 TXD→CC1352 RX DIO12，RXD←TX DIO13）；" +
          $"② 固件 CCFG 是否启用后门 DIO{Settings.BlPin}/{(Settings.BlLevelHigh ? "高" : "低")}电平（空片无需）；" +
          $"③ {Settings.ResetLine}→RESET、{Settings.BootLine}→DIO{Settings.BlPin} 接线及“设置”页中的引脚映射。"
        : "\n设备未处于 Bootloader 模式，可勾选“自动进入 BSL”。";

    public DeviceInfo ReadInfo(IOpContext ctx)
    {
        var bsl = RequireBsl();
        ctx.Report("读取器件信息", 0.5);
        var info = new DeviceInfo { ChipId = bsl.GetChipId() };
        bsl.ReadSizes();
        info.FlashSize = bsl.FlashSize;
        info.RamSize = bsl.RamSize;

        try
        {
            info.UserId = bsl.ReadMemory32(DeviceInfo.FCFG1_USER_ID, 1)[0];
            info.IcepickId = bsl.ReadMemory32(DeviceInfo.FCFG1_ICEPICK_DEVICE_ID, 1)[0];
        }
        catch (SblException ex)
        {
            ctx.Log(LogLevel.Warning, $"读取 FCFG1 型号信息失败：{ex.Message}");
        }

        try
        {
            var m = bsl.ReadMemory32(DeviceInfo.FCFG1_MAC_BLE_0, 4);
            info.PrimaryBle = Mac.FromWords(m[0], m[1], 6);
            info.PrimaryIeee = Mac.FromWords(m[2], m[3], 8);
        }
        catch (SblException ex)
        {
            ctx.Log(LogLevel.Warning, $"读取主 MAC 失败：{ex.Message}");
        }

        ctx.Report("读取 CCFG", 0.8);
        info.CcfgWords = bsl.ReadMemory32(info.CcfgBase, Ccfg.WordCount);
        Info = info;
        ctx.Report("完成", 1);
        return info;
    }

    public void RefreshCcfg()
    {
        var bsl = RequireBsl();
        if (Info != null) Info.CcfgWords = bsl.ReadMemory32(Info.CcfgBase, Ccfg.WordCount);
    }

    /// <summary>复位运行应用。closePort = true 时随后关闭串口（释放给其他软件使用）。</summary>
    public void ResetToApplication(bool closePort)
    {
        if (!Transport.IsOpen) throw new SblException("串口未打开");
        PulseReset();
        if (closePort) ClosePort();
    }

    public void Dispose() => Transport.Dispose();
}
