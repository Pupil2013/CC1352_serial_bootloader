using System.Diagnostics;
using CC1352Flasher.Core;

// CC1352 串口 Bootloader 命令行工具
//   cc1352cli info    -p COM12 [-b 115200]
//   cc1352cli program -p COM12 firmware.hex [--erase image|all|bank|none] [--base 0x0] [--no-verify] [--fix-bl] [--retain 41-42] [--no-reset]
//   cc1352cli erase   -p COM12 [--bank]
//   cc1352cli read    -p COM12 <addr> <len> <file.bin|file.hex>
//   cc1352cli mac     -p COM12 [--ieee 00:12:4B:..] [--ble ..]
//   cc1352cli reset   -p COM12
// 通用选项：--no-entry（不用 DTR/RTS 进入 BSL）  --trace（打印收发数据）  --stay（结束后不复位）

Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args.Length == 0 || args[0] is "-h" or "--help")
{
    PrintUsage();
    return 0;
}

var cmd = args[0].ToLowerInvariant();
var opts = new Dictionary<string, string?>();
var pos = new List<string>();
for (int i = 1; i < args.Length; i++)
{
    var a = args[i];
    if (a.StartsWith('-'))
    {
        bool hasValue = a is "-p" or "-b" or "--erase" or "--base" or "--retain" or "--ieee" or "--ble" or "--timeout" or "--set-ieee" or "--bl-pin";
        opts[a] = hasValue && i + 1 < args.Length ? args[++i] : null;
    }
    else pos.Add(a);
}

string port = opts.GetValueOrDefault("-p") ?? "COM12";
int baud = int.Parse(opts.GetValueOrDefault("-b") ?? "115200");
bool trace = opts.ContainsKey("--trace");

using var session = new DeviceSession();
session.Settings.TraceIo = trace;
if (opts.GetValueOrDefault("--timeout") is { } to) session.Settings.AckTimeoutMs = int.Parse(to);
if (opts.GetValueOrDefault("--bl-pin") is { } bp) session.Settings.BlPin = byte.Parse(bp);
if (opts.ContainsKey("--bl-high")) session.Settings.BlLevelHigh = true;
session.Log = (l, m) => Print(l, m);
var ctx = new OpContext(CancellationToken.None, ReportProgress, Print);

var total = Stopwatch.StartNew();
try
{
    if (cmd == "reset")
    {
        session.OpenPort(port, baud);
        session.ResetToApplication(closePort: true);
        Print(LogLevel.Success, "已复位，应用程序运行中。");
        return 0;
    }

    var info = session.Connect(port, baud, hardwareEntry: !opts.ContainsKey("--no-entry"), ctx);
    EndProgress();
    PrintInfo(info);
    var bsl = session.RequireBsl();

    switch (cmd)
    {
        case "info":
            break;

        case "read":
            {
                if (pos.Count < 3) throw new SblException("用法：read <addr> <len> <file>");
                Fmt.TryParseUInt(pos[0], out uint addr);
                Fmt.TryParseUInt(pos[1], out uint len);
                var data = bsl.ReadMemory8(addr, (int)len, ctx, "读取");
                EndProgress();
                FirmwareImage.SaveFile(pos[2], addr, data);
                Print(LogLevel.Success, $"已读取 {Fmt.Size(len)} → {pos[2]}  CRC32=0x{Crc32.Compute(data):X8}");
                break;
            }

        case "erase":
            if (opts.ContainsKey("--bank")) bsl.BankErase();
            else FlashOps.Erase(bsl, null, new ProgramOptions { EraseMode = EraseMode.AllPages }, ctx);
            EndProgress();
            Print(LogLevel.Success, "擦除完成");
            break;

        case "program":
            {
                if (pos.Count < 1) throw new SblException("请指定固件文件");
                Fmt.TryParseUInt(opts.GetValueOrDefault("--base") ?? "0", out uint baseAddr);
                var img = FirmwareImage.Load(pos[0], baseAddr);
                var o = new ProgramOptions
                {
                    EraseMode = (opts.GetValueOrDefault("--erase") ?? "image") switch
                    {
                        "all" => EraseMode.AllPages,
                        "bank" => EraseMode.Bank,
                        "none" => EraseMode.None,
                        _ => EraseMode.ImagePages,
                    },
                    RetainedPages = FlashOps.ParsePageList(opts.GetValueOrDefault("--retain"), Cc13x2Bsl.PageSize, bsl.FlashSize),
                    FixBootloaderConfig = opts.ContainsKey("--fix-bl"),
                    BlPin = session.Settings.BlPin,
                    BlLevelHigh = session.Settings.BlLevelHigh,
                    Verify = !opts.ContainsKey("--no-verify"),
                };
                if (opts.GetValueOrDefault("--set-ieee") is { } setIeee)
                {
                    if (!Mac.TryParse(setIeee, 8, out var m)) throw new SblException("--set-ieee 地址格式错误（8 字节）");
                    o.SecondaryIeee = m;
                }
                Print(LogLevel.Info, $"镜像：{img.Format}，{img.GetSegments().Count} 段，{Fmt.Size(img.ByteCount)}");
                if (FlashOps.ImageBlConfig(img, bsl.FlashSize) is { } bl)
                    Print(bl.Matches(o.BlPin, o.BlLevelHigh) ? LogLevel.Info : LogLevel.Warning, $"镜像 BL_CONFIG：{bl}");
                FlashOps.Program(bsl, img, o, ctx);
                EndProgress();
                Print(LogLevel.Success, "烧录完成");
                break;
            }

        case "mac":
            {
                var changes = new Dictionary<int, uint>();
                if (opts.GetValueOrDefault("--ieee") is { } ieee)
                {
                    if (!Mac.TryParse(ieee, 8, out var m)) throw new SblException("IEEE 地址格式错误（8 字节）");
                    var (lo, hi) = Mac.ToWords(m);
                    changes[Ccfg.IEEE_MAC_0] = lo;
                    changes[Ccfg.IEEE_MAC_1] = hi;
                }
                if (opts.GetValueOrDefault("--ble") is { } ble)
                {
                    if (!Mac.TryParse(ble, 6, out var m)) throw new SblException("BLE 地址格式错误（6 字节）");
                    var (lo, hi) = Mac.ToWords(m);
                    changes[Ccfg.IEEE_BLE_0] = lo;
                    changes[Ccfg.IEEE_BLE_1] = hi;
                }
                if (changes.Count > 0)
                {
                    FlashOps.WriteCcfgWords(bsl, changes, ctx);
                    EndProgress();
                    session.RefreshCcfg();
                    PrintInfo(session.Info!);
                }
                break;
            }

        default:
            throw new SblException($"未知命令：{cmd}");
    }

    if (!opts.ContainsKey("--stay"))
    {
        session.ResetToApplication(closePort: true);
        Print(LogLevel.Info, "已复位运行应用。");
    }
    Print(LogLevel.Success, $"完成，用时 {total.Elapsed.TotalSeconds:F1} s");
    return 0;
}
catch (Exception ex) when (ex is SblException or IOException or UnauthorizedAccessException)
{
    EndProgress();
    Print(LogLevel.Error, ex.Message);
    return 1;
}

static void PrintInfo(DeviceInfo i)
{
    Console.WriteLine();
    Row("Chip ID", $"0x{i.ChipId:X8}");
    Row("型号", $"{i.PartName}（{i.Family}）");
    Row("版本", i.Revision);
    Row("封装", i.Package);
    Row("协议", i.Protocols);
    Row("Flash / RAM", $"{Fmt.Size(i.FlashSize)} / {Fmt.Size(i.RamSize)}");
    Row("主 IEEE", Mac.Format(i.PrimaryIeee));
    Row("主 BLE", Mac.Format(i.PrimaryBle));
    Row("次 IEEE", Mac.IsUnset(i.SecondaryIeee) ? "未设置" : Mac.Format(i.SecondaryIeee));
    Row("次 BLE", Mac.IsUnset(i.SecondaryBle) ? "未设置" : Mac.Format(i.SecondaryBle));
    Row("BL_CONFIG", $"0x{i.CcfgWord(Ccfg.BL_CONFIG):X8}  {i.BlConfig}");
    Row("IMAGE_VALID", $"0x{i.CcfgWord(Ccfg.IMAGE_VALID_CONF):X8}  {(i.ImageValid == true ? "有效" : "无效")}");
    Console.WriteLine();

    static void Row(string k, string v) => Console.WriteLine($"  {k,-12} {v}");
}

static void Print(LogLevel l, string m)
{
    EndProgress();
    var c = Console.ForegroundColor;
    Console.ForegroundColor = l switch
    {
        LogLevel.Trace => ConsoleColor.DarkGray,
        LogLevel.Success => ConsoleColor.Green,
        LogLevel.Warning => ConsoleColor.Yellow,
        LogLevel.Error => ConsoleColor.Red,
        _ => c,
    };
    Console.WriteLine(m);
    Console.ForegroundColor = c;
}

static void ReportProgress(string stage, double f)
{
    if (Console.IsOutputRedirected) return;
    Console.Write($"\r  {stage,-28} {f * 100,5:F1}%   ");
    _progressShown = true;
}

static void EndProgress()
{
    if (_progressShown) Console.WriteLine();
    _progressShown = false;
}

static void PrintUsage()
{
    Console.WriteLine("""
        CC1352 串口 Bootloader 命令行工具

          info    -p COM12 [-b 115200]                  读取器件信息
          program -p COM12 <fw.hex|fw.bin> [选项]        烧录
                  --erase image|all|bank|none  --base 0x0  --retain 41-42
                  --fix-bl  --no-verify  --set-ieee 00:12:4B:..（同时写次 IEEE）
          erase   -p COM12 [--bank]                     擦除全部
          read    -p COM12 <addr> <len> <out.bin|hex>   读取存储器
          mac     -p COM12 [--ieee XX:..] [--ble XX:..]  写次 MAC（CCFG）
          reset   -p COM12                              复位运行应用

        通用：--no-entry 不用 DTR/RTS 进入 BSL；--stay 结束后不复位；--trace 打印收发数据
              --bl-pin 15 后门引脚 DIO（默认 15）；--bl-high 后门高电平有效（默认低电平），--fix-bl 按此修正
        """);
}

partial class Program
{
    private static bool _progressShown;
}
