using System.Diagnostics;
using System.IO.Ports;
using System.Text;

namespace CC1352Flasher.Core;

public enum PinLine { DTR, RTS }

/// <summary>
/// 串口层：打开/关闭、DTR/RTS 控制，以及 ROM Bootloader 的帧格式收发。
/// 帧：[len][checksum][cmd][data...]，len = data + 3；应答 00 CC (ACK) / 00 33 (NAK)。
/// </summary>
public sealed class SblTransport : IDisposable
{
    public const byte Ack = 0xCC;
    public const byte Nak = 0x33;

    private SerialPort? _port;

    public Action<LogLevel, string>? Log { get; set; }
    public bool TraceEnabled { get; set; }

    public bool IsOpen => _port?.IsOpen == true;
    public string? PortName => _port?.PortName;
    public int BaudRate => _port?.BaudRate ?? 0;

    private SerialPort Port => _port is { IsOpen: true } p ? p : throw new SblException("串口未打开");

    /// <summary>打开串口。dtr/rts 为打开瞬间的初始电平，避免打开时误复位。</summary>
    public void Open(string portName, int baudRate, bool dtr, bool rts)
    {
        Close();
        var p = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            DtrEnable = dtr,
            RtsEnable = rts,
            ReadTimeout = 500,
            WriteTimeout = 3000,
            ReadBufferSize = 64 * 1024,
            WriteBufferSize = 16 * 1024,
        };
        try
        {
            p.Open();
        }
        catch (Exception ex)
        {
            p.Dispose();
            throw new SblException($"无法打开串口 {portName}：{ex.Message}", ex);
        }
        _port = p;
        p.DiscardInBuffer();
        p.DiscardOutBuffer();
    }

    public void Close()
    {
        var p = _port;
        _port = null;
        if (p == null) return;
        try { if (p.IsOpen) p.Close(); } catch { /* 拔出设备时关闭会抛异常，忽略 */ }
        p.Dispose();
    }

    public void Dispose() => Close();

    public void SetLine(PinLine line, bool enable)
    {
        if (line == PinLine.DTR) Port.DtrEnable = enable;
        else Port.RtsEnable = enable;
    }

    public bool GetLine(PinLine line) => line == PinLine.DTR ? Port.DtrEnable : Port.RtsEnable;

    public void DiscardInput()
    {
        var p = Port;
        if (p.BytesToRead > 0 && TraceEnabled)
        {
            var junk = new byte[p.BytesToRead];
            int n = p.Read(junk, 0, junk.Length);
            Trace($"丢弃 {n} 字节: {ToHex(junk.AsSpan(0, n))}");
        }
        p.DiscardInBuffer();
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        if (TraceEnabled) Trace($"TX {ToHex(data)}");
        try
        {
            Port.BaseStream.Write(data);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            throw new SblException($"串口写入失败：{ex.Message}", ex);
        }
    }

    /// <summary>读取一个字节，超时返回 -1。</summary>
    public int ReadByte(int timeoutMs)
    {
        var p = Port;
        p.ReadTimeout = Math.Max(1, timeoutMs);
        try { return p.ReadByte(); }
        catch (TimeoutException) { return -1; }
        catch (IOException ex) { throw new SblException($"串口读取失败：{ex.Message}", ex); }
    }

    public bool ReadExact(byte[] buffer, int offset, int count, int timeoutMs)
    {
        var p = Port;
        var sw = Stopwatch.StartNew();
        int got = 0;
        while (got < count)
        {
            int remain = timeoutMs - (int)sw.ElapsedMilliseconds;
            if (remain <= 0) return false;
            p.ReadTimeout = remain;
            try { got += p.Read(buffer, offset + got, count - got); }
            catch (TimeoutException) { return false; }
            catch (IOException ex) { throw new SblException($"串口读取失败：{ex.Message}", ex); }
        }
        return true;
    }

    public void SendPacket(byte cmd, ReadOnlySpan<byte> payload)
    {
        int len = payload.Length + 3;
        if (len > 255) throw new ArgumentException("数据包过长");
        var pkt = new byte[len];
        pkt[0] = (byte)len;
        pkt[2] = cmd;
        byte sum = cmd;
        for (int i = 0; i < payload.Length; i++)
        {
            pkt[3 + i] = payload[i];
            sum += payload[i];
        }
        pkt[1] = sum;
        Write(pkt);
    }

    /// <summary>等待 ACK/NAK。返回 true=ACK，false=NAK；超时抛 SblTimeoutException。</summary>
    public bool WaitAck(int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        int prev = -1;
        StringBuilder? rx = TraceEnabled ? new StringBuilder() : null;
        while (true)
        {
            int remain = timeoutMs - (int)sw.ElapsedMilliseconds;
            int b = remain > 0 ? ReadByte(remain) : -1;
            if (b < 0)
            {
                if (rx != null) Trace($"RX {rx}(超时)");
                throw new SblTimeoutException("等待应答超时，设备无响应");
            }
            rx?.Append($"{b:X2} ");
            if (prev == 0x00 && (b == Ack || b == Nak))
            {
                if (rx != null) Trace($"RX {rx}{(b == Ack ? "ACK" : "NAK")}");
                return b == Ack;
            }
            prev = b;
        }
    }

    public void SendAck(bool ack) => Write(new byte[] { 0x00, ack ? Ack : Nak });

    /// <summary>接收设备数据包 [len][chk][data]，校验后回 ACK。</summary>
    public byte[] ReceivePacket(int timeoutMs)
    {
        var hdr = new byte[2];
        if (!ReadExact(hdr, 0, 2, timeoutMs))
            throw new SblTimeoutException("等待数据包超时");

        // 设备偶尔在包前补 0x00，跳过
        int skip = 0;
        while (hdr[0] == 0x00 && skip++ < 16)
        {
            hdr[0] = hdr[1];
            if (!ReadExact(hdr, 1, 1, timeoutMs))
                throw new SblTimeoutException("等待数据包超时");
        }

        int len = hdr[0];
        if (len < 2) throw new SblException($"数据包长度非法 ({len})");
        var data = new byte[len - 2];
        if (!ReadExact(data, 0, data.Length, timeoutMs))
            throw new SblTimeoutException("接收数据包内容超时");

        byte sum = 0;
        foreach (var b in data) sum += b;
        if (TraceEnabled) Trace($"RX [{len:X2} {hdr[1]:X2}] {ToHex(data)}");
        if (sum != hdr[1])
        {
            SendAck(false);
            throw new SblException($"数据包校验错误 (期望 0x{hdr[1]:X2}, 实际 0x{sum:X2})");
        }
        SendAck(true);
        return data;
    }

    private void Trace(string msg) => Log?.Invoke(LogLevel.Trace, msg);

    public static string ToHex(ReadOnlySpan<byte> data, int max = 64)
    {
        var sb = new StringBuilder();
        int n = Math.Min(data.Length, max);
        for (int i = 0; i < n; i++) sb.Append(data[i].ToString("X2")).Append(' ');
        if (data.Length > max) sb.Append($"… (+{data.Length - max})");
        return sb.ToString().TrimEnd();
    }
}
