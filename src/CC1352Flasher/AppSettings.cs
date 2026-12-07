using System.IO.Ports;
using System.Text.Json;
using CC1352Flasher.Core;
using Microsoft.Win32;

namespace CC1352Flasher;

/// <summary>界面设置，保存为 exe 同目录（或 %LOCALAPPDATA%）下的 settings.json。</summary>
internal sealed class AppSettings
{
    public SessionSettings Session { get; set; } = new();

    public string Port { get; set; } = "COM12";
    public int Baud { get; set; } = 115200;
    public bool AutoEnterBsl { get; set; } = true;

    public string? LastFile { get; set; }
    public string BinBase { get; set; } = "0x00000000";
    public EraseMode EraseMode { get; set; } = EraseMode.ImagePages;
    public bool RetainEnabled { get; set; }
    public string RetainText { get; set; } = "";
    public bool KeepMac { get; set; } = true;
    public bool AutoFixBl { get; set; } = true;
    public bool Verify { get; set; } = true;
    public bool ResetAfter { get; set; } = true;
    public bool MacAutoIncrement { get; set; }

    // 量产 IEEE 次地址
    public bool AssignIeee { get; set; }
    public bool IeeeFromList { get; set; }
    public string NextIeee { get; set; } = "";
    public bool IeeeAutoIncrement { get; set; } = true;
    public int IeeeStep { get; set; } = 1;
    public string? IeeeListPath { get; set; }
    public bool KeepExistingIeee { get; set; }

    // 在线更新
    public bool AutoCheckUpdate { get; set; } = true;
    public string? UpdateRepository { get; set; }
    public DateTime? LastUpdateCheck { get; set; }
    public string? SkippedVersion { get; set; }

    public string ReadAddress { get; set; } = "0x00000000";
    public string ReadLength { get; set; } = "0x58000";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static string PrimaryPath => Path.Combine(AppContext.BaseDirectory, "settings.json");
    private static string FallbackPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CC1352Flasher", "settings.json");

    public static AppSettings Load()
    {
        foreach (var p in new[] { PrimaryPath, FallbackPath })
        {
            try
            {
                if (File.Exists(p))
                    return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(p), Json) ?? new AppSettings();
            }
            catch
            {
                // 配置损坏时使用默认值
            }
        }
        return new AppSettings();
    }

    public void Save()
    {
        var text = JsonSerializer.Serialize(this, Json);
        try
        {
            File.WriteAllText(PrimaryPath, text);
        }
        catch
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FallbackPath)!);
                File.WriteAllText(FallbackPath, text);
            }
            catch
            {
                // 无法保存设置不影响使用
            }
        }
    }
}

internal sealed record PortItem(string Name, string Description, bool IsCh340)
{
    public override string ToString() => string.IsNullOrEmpty(Description) ? Name : $"{Name}  ·  {Description}";
}

internal static class PortEnumerator
{
    /// <summary>列出串口，并从注册表读取 USB 设备友好名（如 USB-SERIAL CH340）。</summary>
    public static List<PortItem> List()
    {
        var names = new Dictionary<string, (string Desc, bool Ch340)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            if (usb != null)
            {
                foreach (var vidPid in usb.GetSubKeyNames())
                {
                    using var dev = usb.OpenSubKey(vidPid);
                    if (dev == null) continue;
                    foreach (var inst in dev.GetSubKeyNames())
                    {
                        using var k = dev.OpenSubKey(inst);
                        using var dp = k?.OpenSubKey("Device Parameters");
                        if (dp?.GetValue("PortName") is not string port) continue;
                        var friendly = k!.GetValue("FriendlyName") as string ?? k.GetValue("DeviceDesc") as string ?? "";
                        friendly = StripPort(friendly);
                        bool ch340 = vidPid.Contains("VID_1A86", StringComparison.OrdinalIgnoreCase);
                        names[port] = (friendly, ch340);
                    }
                }
            }
        }
        catch
        {
            // 无权限读取注册表时仅显示端口名
        }

        return SerialPort.GetPortNames()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Select(p => names.TryGetValue(p, out var d) ? new PortItem(p, d.Desc, d.Ch340) : new PortItem(p, "", false))
            .ToList();
    }

    private static string StripPort(string s)
    {
        // "@oem36.inf,%ch341sermodel%;USB-SERIAL CH340" → "USB-SERIAL CH340"
        int semi = s.LastIndexOf(';');
        if (semi >= 0) s = s[(semi + 1)..];
        int paren = s.LastIndexOf(" (COM", StringComparison.OrdinalIgnoreCase);
        if (paren > 0) s = s[..paren];
        return s.Trim();
    }
}
