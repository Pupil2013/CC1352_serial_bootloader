namespace CC1352Flasher.Core;

/// <summary>
/// CC13x2 / CC26x2 ROM 串口 Bootloader 命令实现（移植自 TI SblDeviceCC2650 / SblDeviceCC2652）。
/// </summary>
public sealed class Cc13x2Bsl
{
    public const uint PageSize = 8192;
    public const uint RamBase = 0x20000000;
    public const int MaxTransfer = 252;
    public const int MaxReadBytes = 253;
    public const int MaxReadWords = 63;

    public const uint FlashSizeReg = 0x4003002C;
    public const uint RamSizeReg = 0x40082250;

    public const byte CMD_PING = 0x20;
    public const byte CMD_DOWNLOAD = 0x21;
    public const byte CMD_GET_STATUS = 0x23;
    public const byte CMD_SEND_DATA = 0x24;
    public const byte CMD_RESET = 0x25;
    public const byte CMD_SECTOR_ERASE = 0x26;
    public const byte CMD_CRC32 = 0x27;
    public const byte CMD_GET_CHIP_ID = 0x28;
    public const byte CMD_MEMORY_READ = 0x2A;
    public const byte CMD_MEMORY_WRITE = 0x2B;
    public const byte CMD_BANK_ERASE = 0x2C;
    public const byte CMD_SET_CCFG = 0x2D;
    public const byte CMD_DOWNLOAD_CRC = 0x2F;

    public const byte RET_SUCCESS = 0x40;

    private readonly SblTransport _t;

    public Cc13x2Bsl(SblTransport transport) => _t = transport;

    public int AckTimeoutMs { get; set; } = 1000;
    public uint FlashSize { get; private set; }
    public uint RamSize { get; private set; }
    public uint PageCount => FlashSize / PageSize;
    public uint CcfgBase => FlashSize - Ccfg.Size;
    public uint LastPageAddress => FlashSize - PageSize;

    public static string CommandName(byte cmd) => cmd switch
    {
        CMD_PING => "PING",
        CMD_DOWNLOAD => "DOWNLOAD",
        CMD_GET_STATUS => "GET_STATUS",
        CMD_SEND_DATA => "SEND_DATA",
        CMD_RESET => "RESET",
        CMD_SECTOR_ERASE => "SECTOR_ERASE",
        CMD_CRC32 => "CRC32",
        CMD_GET_CHIP_ID => "GET_CHIP_ID",
        CMD_MEMORY_READ => "MEMORY_READ",
        CMD_MEMORY_WRITE => "MEMORY_WRITE",
        CMD_BANK_ERASE => "BANK_ERASE",
        CMD_SET_CCFG => "SET_CCFG",
        CMD_DOWNLOAD_CRC => "DOWNLOAD_CRC",
        _ => $"CMD_0x{cmd:X2}",
    };

    public static string StatusName(byte s) => s switch
    {
        0x40 => "SUCCESS",
        0x41 => "UNKNOWN_CMD",
        0x42 => "INVALID_CMD",
        0x43 => "INVALID_ADR",
        0x44 => "FLASH_FAIL",
        _ => $"0x{s:X2}",
    };

    // ---------------------------------------------------------------- 基础

    private void Command(byte cmd, ReadOnlySpan<byte> payload, int timeoutMs = 0)
    {
        _t.SendPacket(cmd, payload);
        bool ack;
        try
        {
            ack = _t.WaitAck(timeoutMs > 0 ? timeoutMs : AckTimeoutMs);
        }
        catch (SblTimeoutException)
        {
            throw new SblTimeoutException($"{CommandName(cmd)}：等待应答超时");
        }
        if (!ack) throw new SblNakException($"{CommandName(cmd)}：设备返回 NAK");
    }

    private byte[] Query(byte cmd, ReadOnlySpan<byte> payload, int timeoutMs = 0)
    {
        Command(cmd, payload, timeoutMs);
        return _t.ReceivePacket(timeoutMs > 0 ? timeoutMs : AckTimeoutMs);
    }

    /// <summary>发送 0x55 0x55 进行自动波特率同步。</summary>
    public void AutoBaud()
    {
        _t.DiscardInput();
        _t.Write(new byte[] { 0x55, 0x55 });
        bool ack;
        try
        {
            ack = _t.WaitAck(AckTimeoutMs);
        }
        catch (SblTimeoutException)
        {
            throw new SblTimeoutException("自动波特率同步无响应，设备可能未进入 Bootloader。");
        }
        if (!ack) throw new SblNakException("自动波特率同步被拒绝 (NAK)");
    }

    /// <summary>发送空命令，判断设备是否已在当前波特率下同步过。</summary>
    public bool ProbeSynced()
    {
        _t.DiscardInput();
        _t.SendPacket(0x00, ReadOnlySpan<byte>.Empty);
        try
        {
            _t.WaitAck(300);
            return true;
        }
        catch (SblTimeoutException)
        {
            return false;
        }
    }

    /// <param name="freshReset">刚刚硬件复位过：直接自动波特率；否则先探测是否已同步（参考实现的做法）。</param>
    public void Synchronize(bool freshReset)
    {
        if (!freshReset && ProbeSynced()) return;
        AutoBaud();
    }

    public void Ping() => Command(CMD_PING, ReadOnlySpan<byte>.Empty);

    public byte GetStatus()
    {
        var d = Query(CMD_GET_STATUS, ReadOnlySpan<byte>.Empty);
        if (d.Length < 1) throw new SblException("GET_STATUS 返回数据为空");
        return d[0];
    }

    private void CheckStatus(string what)
    {
        byte s = GetStatus();
        if (s != RET_SUCCESS)
            throw new SblException($"{what}失败，设备状态 {StatusName(s)}");
    }

    public uint GetChipId()
    {
        var d = Query(CMD_GET_CHIP_ID, ReadOnlySpan<byte>.Empty);
        if (d.Length != 4) throw new SblException($"GET_CHIP_ID 返回 {d.Length} 字节，期望 4 字节");
        return BigEndian.Read(d);
    }

    public void ReadSizes()
    {
        uint f = ReadMemory32(FlashSizeReg, 1)[0];
        FlashSize = (f & 0xFF) * PageSize;
        if (FlashSize == 0) throw new SblException($"读取到的 Flash 大小无效 (0x{f:X8})");

        uint r = ReadMemory32(RamSizeReg, 1)[0] & 0x3;
        RamSize = r switch { 0 => 32u * 1024, 1 => 48u * 1024, 2 => 64u * 1024, _ => 80u * 1024 };
    }

    /// <summary>按 32 位字读取（地址需 4 字节对齐），返回小端字。</summary>
    public uint[] ReadMemory32(uint address, int words)
    {
        if ((address & 3) != 0) throw new ArgumentException($"地址 0x{address:X8} 必须 4 字节对齐");
        var result = new uint[words];
        var p = new byte[6];
        int done = 0;
        while (done < words)
        {
            int n = Math.Min(MaxReadWords, words - done);
            BigEndian.Write(p, address + (uint)done * 4);
            p[4] = 1; // 32 位访问
            p[5] = (byte)n;
            var d = Query(CMD_MEMORY_READ, p);
            if (d.Length != n * 4)
                throw new SblException($"MEMORY_READ 返回 {d.Length} 字节，期望 {n * 4}");
            for (int i = 0; i < n; i++)
                result[done + i] = BitConverter.ToUInt32(d, i * 4);
            done += n;
        }
        return result;
    }

    /// <summary>按字节读取任意区域。</summary>
    public byte[] ReadMemory8(uint address, int count, IOpContext? ctx = null, string stage = "读取")
    {
        var result = new byte[count];
        var p = new byte[6];
        int done = 0;
        while (done < count)
        {
            ctx?.Token.ThrowIfCancellationRequested();
            int n = Math.Min(MaxReadBytes, count - done);
            BigEndian.Write(p, address + (uint)done);
            p[4] = 0; // 8 位访问
            p[5] = (byte)n;
            var d = Query(CMD_MEMORY_READ, p);
            if (d.Length != n)
                throw new SblException($"MEMORY_READ 返回 {d.Length} 字节，期望 {n}");
            Buffer.BlockCopy(d, 0, result, done, n);
            done += n;
            ctx?.Report(stage, (double)done / count);
        }
        return result;
    }

    public void SectorErase(uint address)
    {
        var p = new byte[4];
        BigEndian.Write(p, address);
        Command(CMD_SECTOR_ERASE, p, Math.Max(AckTimeoutMs, 3000));
        CheckStatus($"擦除页 0x{address:X5} ");
    }

    public void BankErase()
    {
        Command(CMD_BANK_ERASE, ReadOnlySpan<byte>.Empty, 20000);
        CheckStatus("整片擦除");
    }

    public uint Crc32(uint address, uint length)
    {
        var p = new byte[12];
        BigEndian.Write(p.AsSpan(0), address);
        BigEndian.Write(p.AsSpan(4), length);
        // p[8..11] = 读取重复次数 0
        var d = Query(CMD_CRC32, p, Math.Max(AckTimeoutMs, 10000));
        if (d.Length != 4) throw new SblException($"CRC32 返回 {d.Length} 字节");
        return BigEndian.Read(d);
    }

    /// <summary>编程一段 Flash（地址、长度均需 4 字节对齐；目标区域应已擦除）。</summary>
    public void WriteFlash(uint address, byte[] data, int offset, int count, Action<int>? onWritten, CancellationToken ct)
    {
        if ((address & 3) != 0 || (count & 3) != 0)
            throw new ArgumentException("写入地址和长度必须 4 字节对齐");
        if (count == 0) return;
        if (address + (uint)count > FlashSize)
            throw new SblException($"写入范围 0x{address:X5}+{count} 超出 Flash ({Fmt.Size(FlashSize)})");

        var p = new byte[8];
        BigEndian.Write(p.AsSpan(0), address);
        BigEndian.Write(p.AsSpan(4), (uint)count);
        Command(CMD_DOWNLOAD, p);
        CheckStatus($"DOWNLOAD (0x{address:X5}, {count} 字节) ");

        int done = 0;
        bool retried = false;
        while (done < count)
        {
            ct.ThrowIfCancellationRequested();
            int n = Math.Min(MaxTransfer, count - done);
            Command(CMD_SEND_DATA, data.AsSpan(offset + done, n), AckTimeoutMs * 3);
            byte s = GetStatus();
            if (s != RET_SUCCESS)
            {
                if (retried)
                    throw new SblException($"写入 0x{address + (uint)done:X5} 失败，设备状态 {StatusName(s)}（该页可能被保护或未擦除）");
                retried = true; // 与参考实现一致：重发一次
                continue;
            }
            retried = false;
            done += n;
            onWritten?.Invoke(n);
        }
    }

    public void SetCcfg(uint fieldId, uint value)
    {
        var p = new byte[8];
        BigEndian.Write(p.AsSpan(0), fieldId);
        BigEndian.Write(p.AsSpan(4), value);
        Command(CMD_SET_CCFG, p);
    }

    /// <summary>发送 CMD_RESET（系统复位，芯片将按 CCFG 启动）。</summary>
    public void Reset()
    {
        try { Command(CMD_RESET, ReadOnlySpan<byte>.Empty, 500); }
        catch (SblTimeoutException) { /* 复位后可能来不及应答 */ }
    }
}
