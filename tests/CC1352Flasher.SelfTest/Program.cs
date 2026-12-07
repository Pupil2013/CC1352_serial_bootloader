// 核心逻辑自检（无需硬件），CI 中运行：失败时返回非 0。
using System.IO.Compression;
using CC1352Flasher.Core;

int fail = 0;
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
    if (!ok) fail++;
}

const uint Flash = 0x58000, Page = 8192;
var tmp = Directory.CreateTempSubdirectory("cc1352test").FullName;

// 构造一个带空洞的 352 KB 镜像：前 20 KB 随机数据，中间 0xFF，末页含 CCFG
var rnd = new Random(1);
var raw = Enumerable.Repeat((byte)0xFF, (int)Flash).ToArray();
rnd.NextBytes(raw.AsSpan(0, 20 * 1024));
rnd.NextBytes(raw.AsSpan(0x30000, 3000));
uint ccfg = Flash - Ccfg.Size;
BitConverter.GetBytes(BlConfig.Create(15, false).ToWord()).CopyTo(raw, (int)(ccfg + Ccfg.BL_CONFIG));
BitConverter.GetBytes(0u).CopyTo(raw, (int)(ccfg + Ccfg.IMAGE_VALID_CONF));
var binPath = Path.Combine(tmp, "fw.bin");
File.WriteAllBytes(binPath, raw);

var img = FirmwareImage.Load(binPath, 0);
var blocks = FlashOps.BuildBlocks(img, new HashSet<uint>(), Page);
Check(blocks.Count == 1 && blocks[0].Data.Length == Flash, "BuildBlocks: BIN → 1 block");
var writes = blocks.SelectMany(b => FlashOps.SkipErased(b)).ToList();
var rebuilt = Enumerable.Repeat((byte)0xFF, (int)Flash).ToArray();
foreach (var w in writes) Array.Copy(w.Data, 0, rebuilt, w.Address, w.Data.Length);
Check(writes.All(w => w.Address % 4 == 0 && w.Data.Length % 4 == 0), "SkipErased: 4-byte aligned");
Check(rebuilt.SequenceEqual(raw), $"SkipErased: reconstructs image ({writes.Count} writes, {writes.Sum(w => w.Data.Length)} bytes)");
Check(writes.Sum(w => w.Data.Length) < 30 * 1024, "SkipErased: skips erased regions");

var retained = FlashOps.ParsePageList("41-42, 0x2000-0x3FFF", Page, Flash);
Check(retained.SetEquals(new uint[] { 1, 41, 42 }), "ParsePageList pages + address range");
var b2 = FlashOps.BuildBlocks(img, retained, Page);
Check(b2.All(b => !retained.Any(p => b.Address < (p + 1) * Page && b.End > p * Page)), "BuildBlocks excludes retained pages");
Check(FlashOps.PagesToErase(img, EraseMode.ImagePages, retained, Flash).Count == 44 - 3, "PagesToErase minus retained");

Check(BlConfig.Create(15, false).ToWord() == 0xC5FE0FC5, "BL_CONFIG DIO15 low = 0xC5FE0FC5");
Check(FlashOps.ImageBlConfig(img, Flash)!.Value.Matches(15, false), "Image BL_CONFIG detection");
Check(!BlConfig.FromWord(0xFFFFFFFF).BootloaderAvailable, "Blank BL_CONFIG = bootloader disabled");

var mac = new byte[] { 0x00, 0x12, 0x4B, 0x00, 0x11, 0x22, 0x33, 0x44 };
var (lo, hi) = Mac.ToWords(mac);
Check(lo == 0x11223344 && hi == 0x00124B00, "IEEE word layout (TI order)");
Check(Mac.FromWords(lo, hi, 8).SequenceEqual(mac), "IEEE roundtrip");
var ble = new byte[] { 0x80, 0x6F, 0xB0, 0x11, 0x22, 0x33 };
var (blo, bhi) = Mac.ToWords(ble);
Check(Mac.FromWords(blo, bhi, 6).SequenceEqual(ble) && bhi >> 16 == 0xFFFF, "BLE roundtrip");
Check(Mac.Format(Mac.Increment(new byte[] { 0, 0, 0, 0, 0, 0xFF })) == "00:00:00:00:01:00", "MAC increment carry");
Check(Mac.TryParse("00124B0011223344", 8, out _) && Mac.TryParse("00-12-4B-00-11-22-33-44", 8, out _) && !Mac.TryParse("00:12", 8, out _), "MAC parse formats");
Check(Crc32.Compute("123456789"u8) == 0xCBF43926, "CRC32 check value");

var hexPath = Path.Combine(tmp, "page.hex");
FirmwareImage.SaveHex(hexPath, 0x56000, raw[0x56000..]);
Check(FirmwareImage.LoadHex(hexPath).Read(0x56000, 0x2000).SequenceEqual(raw[0x56000..]), "HEX save/load roundtrip");

// 地址列表：CSV + 最小 xlsx + 使用记录
var csv = Path.Combine(tmp, "list.csv");
File.WriteAllText(csv, "name,mac\nA,00124B00BB000001\nB,00-12-4B-00-BB-00-00-02\nC,00124B00BB000001\n");
var list = AddressList.Load(csv);
Check(list.Addresses.Count == 2 && list.DuplicateCount == 1, "AddressList CSV (dedupe)");
list.MarkUsed(list.NextUnused()!, "chip", "fw");
Check(Mac.Format(AddressList.Load(csv).NextUnused()) == "00:12:4B:00:BB:00:00:02", "AddressList progress persists");

var xlsx = Path.Combine(tmp, "list.xlsx");
using (var z = ZipFile.Open(xlsx, ZipArchiveMode.Create))
{
    void Put(string name, string text) { using var w = new StreamWriter(z.CreateEntry(name).Open()); w.Write(text); }
    const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    Put("xl/workbook.xml", $"<workbook xmlns=\"{ns}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"S\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
    Put("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
    Put("xl/sharedStrings.xml", $"<sst xmlns=\"{ns}\"><si><t>IEEE</t></si><si><t>00:12:4B:00:AA:00:00:01</t></si></sst>");
    Put("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"{ns}\"><sheetData><row r=\"1\"><c r=\"B1\" t=\"s\"><v>0</v></c></row><row r=\"2\"><c r=\"B2\" t=\"s\"><v>1</v></c></row><row r=\"3\"><c r=\"B3\" t=\"inlineStr\"><is><t>00124B00AA000002</t></is></c></row></sheetData></worksheet>");
}
var xl = AddressList.Load(xlsx);
Check(xl.Addresses.Count == 2 && xl.Column == 1, "AddressList XLSX (shared + inline strings)");

Directory.Delete(tmp, true);
Console.WriteLine(fail == 0 ? "ALL PASS" : $"{fail} FAILED");
return fail == 0 ? 0 : 1;
