namespace CC1352Flasher.Core;

public enum LogLevel { Trace, Info, Success, Warning, Error }

public class SblException : Exception
{
    public SblException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>设备在规定时间内没有应答。</summary>
public sealed class SblTimeoutException : SblException
{
    public SblTimeoutException(string message) : base(message) { }
}

/// <summary>设备返回 NAK。</summary>
public sealed class SblNakException : SblException
{
    public SblNakException(string message) : base(message) { }
}

/// <summary>长操作的上下文：取消、进度与日志。</summary>
public interface IOpContext
{
    CancellationToken Token { get; }
    void Report(string stage, double fraction);
    void Log(LogLevel level, string message);
}

public sealed class OpContext : IOpContext
{
    private readonly Action<string, double>? _report;
    private readonly Action<LogLevel, string>? _log;

    public OpContext(CancellationToken token, Action<string, double>? report, Action<LogLevel, string>? log)
    {
        Token = token;
        _report = report;
        _log = log;
    }

    public static OpContext None { get; } = new(CancellationToken.None, null, null);

    public CancellationToken Token { get; }
    public void Report(string stage, double fraction) => _report?.Invoke(stage, Math.Clamp(fraction, 0, 1));
    public void Log(LogLevel level, string message) => _log?.Invoke(level, message);
}

/// <summary>大端（MSB 在前）读写，BSL 协议的多字节参数均为大端。</summary>
public static class BigEndian
{
    public static void Write(Span<byte> dst, uint value)
    {
        dst[0] = (byte)(value >> 24);
        dst[1] = (byte)(value >> 16);
        dst[2] = (byte)(value >> 8);
        dst[3] = (byte)value;
    }

    public static uint Read(ReadOnlySpan<byte> src) =>
        ((uint)src[0] << 24) | ((uint)src[1] << 16) | ((uint)src[2] << 8) | src[3];
}

/// <summary>标准 CRC-32（IEEE 802.3），与 ROM Bootloader CMD_CRC32 一致。</summary>
public static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }
}

public static class Fmt
{
    public static string Size(long bytes) =>
        bytes >= 1024 && bytes % 1024 == 0 ? $"{bytes / 1024} KB" :
        bytes >= 1024 ? $"{bytes / 1024.0:F1} KB" : $"{bytes} B";

    public static string Hex(uint v) => $"0x{v:X8}";

    /// <summary>解析 "0x1234" / "1234h" / 十进制。</summary>
    public static bool TryParseUInt(string? text, out uint value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().Replace("_", "");
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(s.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out value);
        if (s.EndsWith("h", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(s.AsSpan(0, s.Length - 1), System.Globalization.NumberStyles.HexNumber, null, out value);
        return uint.TryParse(s, out value);
    }
}
