namespace CC1352Flasher.Core;

/// <summary>连接后读取到的器件信息。</summary>
public sealed class DeviceInfo
{
    public const uint FCFG1_USER_ID = 0x50001294;
    public const uint FCFG1_ICEPICK_DEVICE_ID = 0x50001318;
    public const uint FCFG1_MAC_BLE_0 = 0x500012E8; // BLE_0, BLE_1, 15_4_0, 15_4_1 连续 4 个字

    public uint ChipId { get; set; }
    public uint FlashSize { get; set; }
    public uint RamSize { get; set; }
    public uint? UserId { get; set; }
    public uint? IcepickId { get; set; }
    public byte[]? PrimaryIeee { get; set; }
    public byte[]? PrimaryBle { get; set; }
    public uint[]? CcfgWords { get; set; }

    public uint CcfgBase => FlashSize - Ccfg.Size;

    public uint? CcfgWord(int offset) => CcfgWords is { } w ? w[offset / 4] : null;

    public byte[]? SecondaryIeee =>
        CcfgWords is null ? null : Mac.FromWords(CcfgWords[Ccfg.IEEE_MAC_0 / 4], CcfgWords[Ccfg.IEEE_MAC_1 / 4], 8);

    public byte[]? SecondaryBle =>
        CcfgWords is null ? null : Mac.FromWords(CcfgWords[Ccfg.IEEE_BLE_0 / 4], CcfgWords[Ccfg.IEEE_BLE_1 / 4], 6);

    public BlConfig? BlConfig => CcfgWord(Ccfg.BL_CONFIG) is uint v ? Core.BlConfig.FromWord(v) : null;

    public bool? ImageValid => CcfgWord(Ccfg.IMAGE_VALID_CONF) is uint v ? Ccfg.IsImageValid(v, FlashSize) : null;

    /// <summary>芯片家族（根据 ICEPICK / ChipId 中的 Wafer ID）。</summary>
    public string Family
    {
        get
        {
            uint id = IcepickId ?? ChipId;
            uint wafer = (id >> 12) & 0xFFFF;
            return wafer switch
            {
                0xBB41 => "CC13x2 / CC26x2",
                0xBB77 or 0xBB7A => "CC13x2x7 / CC26x2x7",
                0xBB78 => "CC13x1 / CC26x1",
                0xBB20 => "CC13x0 / CC26x0",
                _ => $"未知 (Wafer 0x{wafer:X4})",
            };
        }
    }

    /// <summary>根据 FCFG1.USER_ID 推断具体型号。</summary>
    public string PartName
    {
        get
        {
            if (UserId is not uint u) return Family;
            bool cc13 = (u & (1u << 23)) != 0;
            bool pa = (u & (1u << 25)) != 0;
            uint protocol = (u >> 12) & 0xF;
            string suffix = FlashSize >= 704 * 1024 ? "7" : "";
            string name = cc13
                ? pa ? "CC1352P" : protocol == 0x8 ? "CC1312R" : "CC1352R"
                : pa ? "CC2652P" : (protocol & 0x4) == 0 ? "CC2642R" : "CC2652R";
            return name + suffix;
        }
    }

    public string Package => UserId is uint u
        ? ((u >> 16) & 0x7) switch
        {
            0 => "QFN 4x4 mm",
            1 => "QFN 5x5 mm",
            2 => "QFN 7x7 mm",
            3 => "Wafer",
            4 => "WCSP",
            5 => "QFN 7x7 mm (Q1)",
            var x => $"未知 ({x})",
        }
        : "—";

    public string Protocols
    {
        get
        {
            if (UserId is not uint u) return "—";
            uint p = (u >> 12) & 0xF;
            var list = new List<string>();
            if ((p & 1) != 0) list.Add("BLE");
            if ((p & 2) != 0) list.Add("RF4CE");
            if ((p & 4) != 0) list.Add("Zigbee/15.4");
            if ((p & 8) != 0) list.Add("Sub-1G 专有");
            return list.Count == 0 ? "—" : string.Join(" · ", list);
        }
    }

    public string Revision
    {
        get
        {
            uint id = IcepickId ?? ChipId;
            string s = $"ICEPICK v{id >> 28}";
            if (UserId is uint u) s += $"，PG_REV {u >> 28}，VER {(u >> 26) & 3}";
            return s;
        }
    }
}

/// <summary>MAC 地址工具：内存中低字节在前，显示时高字节在前（如 00:12:4B:...）。</summary>
public static class Mac
{
    public static byte[] FromWords(uint lo, uint hi, int length)
    {
        var mem = new byte[8];
        BitConverter.GetBytes(lo).CopyTo(mem, 0);
        BitConverter.GetBytes(hi).CopyTo(mem, 4);
        var r = new byte[length];
        for (int i = 0; i < length; i++) r[i] = mem[length - 1 - i];
        return r;
    }

    /// <summary>MSB 在前的地址 → (低字, 高字)。BLE 的高字高 16 位保持 0xFFFF。</summary>
    public static (uint Lo, uint Hi) ToWords(byte[] msbFirst)
    {
        int len = msbFirst.Length;
        var mem = new byte[8];
        Array.Fill(mem, (byte)0xFF);
        for (int i = 0; i < len; i++) mem[i] = msbFirst[len - 1 - i];
        return (BitConverter.ToUInt32(mem, 0), BitConverter.ToUInt32(mem, 4));
    }

    public static string Format(byte[]? mac) => mac == null ? "—" : string.Join(":", mac.Select(b => b.ToString("X2")));

    public static bool IsUnset(byte[]? mac) => mac == null || mac.All(b => b == 0xFF);

    public static bool TryParse(string text, int length, out byte[] mac)
    {
        mac = Array.Empty<byte>();
        var hex = new string(text.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != length * 2) return false;
        if (text.Any(c => !Uri.IsHexDigit(c) && c is not (':' or '-' or ' ' or '.'))) return false;
        mac = Convert.FromHexString(hex);
        return true;
    }

    public static byte[] Increment(byte[] mac, int step = 1)
    {
        var r = (byte[])mac.Clone();
        int carry = step;
        for (int i = r.Length - 1; i >= 0 && carry != 0; i--)
        {
            int v = r[i] + carry;
            r[i] = (byte)v;
            carry = v >> 8;
        }
        return r;
    }
}
