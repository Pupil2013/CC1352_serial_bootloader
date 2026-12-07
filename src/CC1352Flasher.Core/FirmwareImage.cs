using System.Globalization;
using System.Text;

namespace CC1352Flasher.Core;

public readonly record struct ImageSegment(uint Address, byte[] Data)
{
    public uint End => Address + (uint)Data.Length;
}

/// <summary>稀疏固件镜像（按 256 字节行存储，记录哪些字节有效）。支持 Intel HEX 与 BIN。</summary>
public sealed class FirmwareImage
{
    private const int LineSize = 256;

    private sealed class Line
    {
        public readonly byte[] Data = new byte[LineSize];
        public readonly bool[] Used = new bool[LineSize];

        public Line Clone()
        {
            var l = new Line();
            Data.CopyTo(l.Data, 0);
            Used.CopyTo(l.Used, 0);
            return l;
        }
    }

    private readonly SortedDictionary<uint, Line> _lines = new();

    public string? FilePath { get; private set; }
    public string Format { get; private set; } = "";

    public bool IsEmpty => _lines.Count == 0;

    public FirmwareImage Clone()
    {
        var img = new FirmwareImage { FilePath = FilePath, Format = Format };
        foreach (var (k, v) in _lines) img._lines[k] = v.Clone();
        return img;
    }

    public void Set(uint address, ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            uint a = address + (uint)i;
            uint key = a & ~(uint)(LineSize - 1);
            if (!_lines.TryGetValue(key, out var line))
                _lines[key] = line = new Line();
            int o = (int)(a - key);
            line.Data[o] = data[i];
            line.Used[o] = true;
        }
    }

    public void SetWord(uint address, uint value) => Set(address, BitConverter.GetBytes(value));

    public bool TryGet(uint address, out byte value)
    {
        uint key = address & ~(uint)(LineSize - 1);
        if (_lines.TryGetValue(key, out var line) && line.Used[address - key])
        {
            value = line.Data[address - key];
            return true;
        }
        value = 0xFF;
        return false;
    }

    /// <summary>读取 4 字节小端字（4 字节都存在才返回）。</summary>
    public uint? GetWord(uint address)
    {
        var b = new byte[4];
        for (int i = 0; i < 4; i++)
            if (!TryGet(address + (uint)i, out b[i])) return null;
        return BitConverter.ToUInt32(b);
    }

    public bool ContainsAny(uint start, uint endExclusive)
    {
        foreach (var seg in GetSegments())
            if (seg.Address < endExclusive && seg.End > start) return true;
        return false;
    }

    /// <summary>读取区域，缺失字节填 0xFF。</summary>
    public byte[] Read(uint address, int length)
    {
        var r = new byte[length];
        for (int i = 0; i < length; i++)
        {
            TryGet(address + (uint)i, out r[i]);
        }
        return r;
    }

    /// <summary>按地址排序的连续段。</summary>
    public List<ImageSegment> GetSegments()
    {
        var result = new List<ImageSegment>();
        var buf = new MemoryStream();
        uint segStart = 0;
        uint expected = 0;
        bool open = false;

        foreach (var (key, line) in _lines)
        {
            for (int i = 0; i < LineSize; i++)
            {
                if (!line.Used[i]) continue;
                uint a = key + (uint)i;
                if (open && a != expected)
                {
                    result.Add(new ImageSegment(segStart, buf.ToArray()));
                    buf.SetLength(0);
                    open = false;
                }
                if (!open)
                {
                    segStart = a;
                    open = true;
                }
                buf.WriteByte(line.Data[i]);
                expected = a + 1;
            }
        }
        if (open) result.Add(new ImageSegment(segStart, buf.ToArray()));
        return result;
    }

    public long ByteCount => _lines.Values.Sum(l => (long)l.Used.Count(u => u));

    public uint MinAddress => GetSegments().FirstOrDefault().Address;
    public uint EndAddress => GetSegments().LastOrDefault().End;

    public uint ComputeCrc()
    {
        // 仅用于界面显示：所有段内容依次计算
        var all = new MemoryStream();
        foreach (var s in GetSegments()) all.Write(s.Data);
        return Crc32.Compute(all.ToArray());
    }

    // ---------------------------------------------------------------- 加载

    public static FirmwareImage Load(string path, uint binBaseAddress)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".hex" or ".ihex" or ".ihx" or ".h86"
            ? LoadHex(path)
            : LoadBin(path, binBaseAddress);
    }

    public static FirmwareImage LoadBin(string path, uint baseAddress)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length == 0) throw new SblException("BIN 文件为空");
        var img = new FirmwareImage { FilePath = path, Format = "BIN" };
        img.Set(baseAddress, data);
        return img;
    }

    public static FirmwareImage LoadHex(string path)
    {
        var img = new FirmwareImage { FilePath = path, Format = "Intel HEX" };
        uint upper = 0;
        int lineNo = 0;
        bool eof = false;
        foreach (var raw in File.ReadLines(path))
        {
            lineNo++;
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line[0] != ':') throw new SblException($"HEX 第 {lineNo} 行格式错误（缺少 ':'）");
            byte[] rec;
            try { rec = Convert.FromHexString(line.AsSpan(1)); }
            catch (FormatException) { throw new SblException($"HEX 第 {lineNo} 行包含非法字符"); }
            if (rec.Length < 5 || rec.Length != rec[0] + 5)
                throw new SblException($"HEX 第 {lineNo} 行长度错误");
            byte sum = 0;
            foreach (var b in rec) sum += b;
            if (sum != 0) throw new SblException($"HEX 第 {lineNo} 行校验和错误");

            int count = rec[0];
            uint offset = (uint)((rec[1] << 8) | rec[2]);
            byte type = rec[3];
            var data = rec.AsSpan(4, count);
            switch (type)
            {
                case 0x00:
                    img.Set(upper + offset, data);
                    break;
                case 0x01:
                    eof = true;
                    break;
                case 0x02:
                    upper = (uint)((data[0] << 8) | data[1]) << 4;
                    break;
                case 0x04:
                    upper = (uint)((data[0] << 8) | data[1]) << 16;
                    break;
                case 0x03:
                case 0x05:
                    break; // 起始地址，忽略
                default:
                    throw new SblException($"HEX 第 {lineNo} 行包含未知记录类型 0x{type:X2}");
            }
            if (eof) break;
        }
        if (img.IsEmpty) throw new SblException("HEX 文件中没有数据");
        return img;
    }

    // ---------------------------------------------------------------- 导出

    public static void SaveHex(string path, uint address, byte[] data)
    {
        var sb = new StringBuilder();
        uint upper = 0xFFFFFFFF;
        for (int i = 0; i < data.Length; i += 16)
        {
            uint a = address + (uint)i;
            if ((a >> 16) != upper)
            {
                upper = a >> 16;
                sb.AppendLine(Record(0, 0x04, new[] { (byte)(upper >> 8), (byte)upper }));
            }
            int n = Math.Min(16, data.Length - i);
            sb.AppendLine(Record((ushort)a, 0x00, data.AsSpan(i, n).ToArray()));
        }
        sb.AppendLine(":00000001FF");
        File.WriteAllText(path, sb.ToString());

        static string Record(ushort offset, byte type, byte[] payload)
        {
            var rec = new byte[payload.Length + 5];
            rec[0] = (byte)payload.Length;
            rec[1] = (byte)(offset >> 8);
            rec[2] = (byte)offset;
            rec[3] = type;
            payload.CopyTo(rec, 4);
            byte sum = 0;
            for (int i = 0; i < rec.Length - 1; i++) sum += rec[i];
            rec[^1] = (byte)(0x100 - sum);
            return ":" + Convert.ToHexString(rec);
        }
    }

    public static void SaveFile(string path, uint address, byte[] data)
    {
        if (Path.GetExtension(path).Equals(".hex", StringComparison.OrdinalIgnoreCase))
            SaveHex(path, address, data);
        else
            File.WriteAllBytes(path, data);
    }

    public static string HexDump(uint address, byte[] data)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < data.Length; i += 16)
        {
            sb.Append($"{address + (uint)i:X8}  ");
            for (int j = 0; j < 16; j++)
            {
                sb.Append(i + j < data.Length ? data[i + j].ToString("X2", CultureInfo.InvariantCulture) + " " : "   ");
                if (j == 7) sb.Append(' ');
            }
            sb.Append(" |");
            for (int j = 0; j < 16 && i + j < data.Length; j++)
            {
                byte b = data[i + j];
                sb.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
            }
            sb.AppendLine("|");
        }
        return sb.ToString();
    }
}
