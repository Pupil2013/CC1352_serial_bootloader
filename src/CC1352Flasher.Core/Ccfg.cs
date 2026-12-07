namespace CC1352Flasher.Core;

/// <summary>CC13x2/CC26x2 CCFG（位于 Flash 最后 0x58 字节）字段定义与解码。</summary>
public static class Ccfg
{
    public const uint Size = 0x58;
    public const int WordCount = (int)(Size / 4);

    // 相对 CCFG 起始地址的偏移
    public const int EXT_LF_CLK = 0x00;
    public const int MODE_CONF_1 = 0x04;
    public const int SIZE_AND_DIS_FLAGS = 0x08;
    public const int MODE_CONF = 0x0C;
    public const int VOLT_LOAD_0 = 0x10;
    public const int VOLT_LOAD_1 = 0x14;
    public const int RTC_OFFSET = 0x18;
    public const int FREQ_OFFSET = 0x1C;
    public const int IEEE_MAC_0 = 0x20;
    public const int IEEE_MAC_1 = 0x24;
    public const int IEEE_BLE_0 = 0x28;
    public const int IEEE_BLE_1 = 0x2C;
    public const int BL_CONFIG = 0x30;
    public const int ERASE_CONF = 0x34;
    public const int TI_OPTIONS = 0x38;
    public const int TAP_DAP_0 = 0x3C;
    public const int TAP_DAP_1 = 0x40;
    public const int IMAGE_VALID_CONF = 0x44;
    public const int PROT_31_0 = 0x48;
    public const int PROT_63_32 = 0x4C;
    public const int PROT_95_64 = 0x50;
    public const int PROT_127_96 = 0x54;

    public sealed record RegDef(string Name, int Offset, string Description);

    public static readonly RegDef[] Registers =
    {
        new("EXT_LF_CLK", EXT_LF_CLK, "外部低频时钟"),
        new("MODE_CONF_1", MODE_CONF_1, "模式配置 1"),
        new("SIZE_AND_DIS_FLAGS", SIZE_AND_DIS_FLAGS, "CCFG 大小与禁用标志"),
        new("MODE_CONF", MODE_CONF, "模式配置（VDDR/晶振等）"),
        new("VOLT_LOAD_0", VOLT_LOAD_0, "电压负载 0"),
        new("VOLT_LOAD_1", VOLT_LOAD_1, "电压负载 1"),
        new("RTC_OFFSET", RTC_OFFSET, "RTC 校准偏移"),
        new("FREQ_OFFSET", FREQ_OFFSET, "频率偏移"),
        new("IEEE_MAC_0", IEEE_MAC_0, "次 IEEE MAC 低 32 位"),
        new("IEEE_MAC_1", IEEE_MAC_1, "次 IEEE MAC 高 32 位"),
        new("IEEE_BLE_0", IEEE_BLE_0, "次 BLE 地址低 32 位"),
        new("IEEE_BLE_1", IEEE_BLE_1, "次 BLE 地址高位"),
        new("BL_CONFIG", BL_CONFIG, "Bootloader 配置"),
        new("ERASE_CONF", ERASE_CONF, "擦除配置"),
        new("CCFG_TI_OPTIONS", TI_OPTIONS, "TI 失效分析"),
        new("CCFG_TAP_DAP_0", TAP_DAP_0, "调试接口 0"),
        new("CCFG_TAP_DAP_1", TAP_DAP_1, "调试接口 1"),
        new("IMAGE_VALID_CONF", IMAGE_VALID_CONF, "应用镜像有效"),
        new("CCFG_PROT_31_0", PROT_31_0, "扇区写/擦保护 0-31"),
        new("CCFG_PROT_63_32", PROT_63_32, "扇区写/擦保护 32-63"),
        new("CCFG_PROT_95_64", PROT_95_64, "扇区写/擦保护 64-95"),
        new("CCFG_PROT_127_96", PROT_127_96, "扇区写/擦保护 96-127"),
    };

    public static string Decode(int offset, uint v, uint flashSize)
    {
        static string En(uint b) => b == 0xC5 ? "允许" : "禁止";
        switch (offset)
        {
            case IEEE_MAC_0:
            case IEEE_MAC_1:
            case IEEE_BLE_0:
            case IEEE_BLE_1:
                return v == 0xFFFFFFFF ? "未设置 (使用主地址)" : "已设置";
            case BL_CONFIG:
                return BlConfig.FromWord(v).ToString();
            case ERASE_CONF:
                return $"整片擦除 {((v & 0x100) != 0 ? "允许" : "禁止")}，Bank 擦除 {((v & 0x1) != 0 ? "允许" : "禁止")}";
            case TI_OPTIONS:
                return $"TI FA {En(v & 0xFF)}";
            case TAP_DAP_0:
                return $"CPU DAP {En((v >> 16) & 0xFF)}，PRCM TAP {En((v >> 8) & 0xFF)}，TEST TAP {En(v & 0xFF)}";
            case TAP_DAP_1:
                return $"PBIST2 {En((v >> 16) & 0xFF)}，PBIST1 {En((v >> 8) & 0xFF)}，AON TAP {En(v & 0xFF)}";
            case IMAGE_VALID_CONF:
                return IsImageValid(v, flashSize) ? $"有效，向量表 @0x{v:X8}" : "无效 → 上电进入 Bootloader";
            case PROT_31_0:
            case PROT_63_32:
            case PROT_95_64:
            case PROT_127_96:
                int locked = 32 - System.Numerics.BitOperations.PopCount(v);
                return locked == 0 ? "无保护" : $"{locked} 个扇区被保护";
            default:
                return "";
        }
    }

    public static bool IsImageValid(uint imageValidConf, uint flashSize) => imageValidConf < flashSize;
}

/// <summary>BL_CONFIG 字段。</summary>
public readonly record struct BlConfig(byte BootloaderEnable, bool LevelHigh, byte Pin, byte BackdoorEnable)
{
    public const byte Enabled = 0xC5;

    /// <summary>ROM Bootloader 是否可用（为 false 时芯片将无法再进入串口 BSL）。</summary>
    public bool BootloaderAvailable => BootloaderEnable == Enabled;

    /// <summary>引脚后门是否启用。</summary>
    public bool BackdoorActive => BootloaderAvailable && BackdoorEnable == Enabled;

    public static BlConfig FromWord(uint v) =>
        new((byte)(v >> 24), ((v >> 16) & 1) != 0, (byte)(v >> 8), (byte)v);

    public uint ToWord() =>
        ((uint)BootloaderEnable << 24) | 0x00FE0000u | (LevelHigh ? 1u << 16 : 0) | ((uint)Pin << 8) | BackdoorEnable;

    public static BlConfig Create(byte pin, bool levelHigh, bool backdoor = true) =>
        new(Enabled, levelHigh, pin, backdoor ? Enabled : (byte)0xFF);

    public bool Matches(byte pin, bool levelHigh) => BackdoorActive && Pin == pin && LevelHigh == levelHigh;

    public override string ToString()
    {
        if (!BootloaderAvailable) return "Bootloader 已禁用";
        if (BackdoorEnable != Enabled) return "Bootloader 可用，引脚后门未启用";
        return $"后门 DIO{Pin}，{(LevelHigh ? "高" : "低")}电平有效";
    }
}
