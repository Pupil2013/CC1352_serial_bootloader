using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace CC1352Flasher.Core;

/// <summary>
/// 量产地址列表：从 Excel (.xlsx) / CSV / TXT 读取 IEEE 地址，
/// 使用进度记录在同目录 “&lt;文件名&gt;.progress.csv”，保证跨会话不重复分配。
/// </summary>
public sealed class AddressList
{
    private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);

    public string FilePath { get; }
    public int AddressLength { get; }
    public IReadOnlyList<byte[]> Addresses { get; }
    public string ProgressPath => FilePath + ".progress.csv";

    private AddressList(string path, int length, List<byte[]> addresses)
    {
        FilePath = path;
        AddressLength = length;
        Addresses = addresses;
        LoadProgress();
    }

    public int UsedCount => Addresses.Count(a => _used.Contains(Mac.Format(a)));
    public int RemainingCount => Addresses.Count - UsedCount;

    public byte[]? NextUnused() => Addresses.FirstOrDefault(a => !_used.Contains(Mac.Format(a)));

    public bool IsUsed(byte[] mac) => _used.Contains(Mac.Format(mac));

    /// <summary>记录一个地址已被使用（追加到 progress 文件）。</summary>
    public void MarkUsed(byte[] mac, string chipInfo, string firmware)
    {
        string key = Mac.Format(mac);
        bool newFile = !File.Exists(ProgressPath);
        using (var w = new StreamWriter(ProgressPath, append: true, new UTF8Encoding(newFile)))
        {
            if (newFile) w.WriteLine("时间,地址,芯片,固件");
            w.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss},{key},{Csv(chipInfo)},{Csv(firmware)}");
        }
        _used.Add(key);
    }

    private void LoadProgress()
    {
        if (!File.Exists(ProgressPath)) return;
        foreach (var line in ReadAllLinesShared(ProgressPath).Skip(1))
        {
            var parts = line.Split(',');
            if (parts.Length > 1 && Mac.TryParse(parts[1], AddressLength, out var m)) _used.Add(Mac.Format(m));
        }
    }

    private static string Csv(string s) => s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    // ---------------------------------------------------------------- 加载

    public static AddressList Load(string path, int addressLength = 8)
    {
        if (!File.Exists(path)) throw new SblException($"地址列表文件不存在：{path}");
        var rows = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".xlsx" or ".xlsm" => XlsxReader.ReadFirstSheet(path),
            ".xls" => throw new SblException("不支持旧版 .xls，请在 Excel 中另存为 .xlsx 或 .csv"),
            _ => ReadAllLinesShared(path).Select(l => l.Split(',', ';', '\t').ToList()).ToList(),
        };

        // 找出能解析为地址的单元格最多的一列
        var counts = new Dictionary<int, int>();
        foreach (var row in rows)
            for (int c = 0; c < row.Count; c++)
                if (Mac.TryParse(row[c].Trim().Trim('"'), addressLength, out _))
                    counts[c] = counts.GetValueOrDefault(c) + 1;
        if (counts.Count == 0)
            throw new SblException($"文件中没有找到 {addressLength} 字节的地址（如 00:12:4B:00:11:22:33:44 或 00124B0011223344）。\n" +
                                   "提示：Excel 中请将地址列设置为“文本”格式，避免被转换为数字。");
        int col = counts.MaxBy(kv => kv.Value).Key;

        var list = new List<byte[]>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int dup = 0;
        foreach (var row in rows)
        {
            if (col >= row.Count || !Mac.TryParse(row[col].Trim().Trim('"'), addressLength, out var m)) continue;
            if (!seen.Add(Mac.Format(m))) { dup++; continue; }
            list.Add(m);
        }
        if (dup > 0 && list.Count == 0) throw new SblException("地址列表全部重复");
        return new AddressList(path, addressLength, list) { DuplicateCount = dup, Column = col };
    }

    public int DuplicateCount { get; private init; }
    public int Column { get; private init; }

    internal static List<string> ReadAllLinesShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var lines = new List<string>();
        while (r.ReadLine() is { } l) lines.Add(l);
        return lines;
    }
}

/// <summary>极简 .xlsx 读取器（只读第一个工作表的单元格文本），无需第三方库。</summary>
internal static class XlsxReader
{
    private static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    public static List<List<string>> ReadFirstSheet(string path)
    {
        // Excel 打开文件时仍可共享读取
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

        var shared = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is { } ss)
        {
            using var s = ss.Open();
            foreach (var si in XDocument.Load(s).Root!.Elements(Ns + "si"))
                shared.Add(string.Concat(si.Descendants(Ns + "t").Select(t => t.Value)));
        }

        string sheetPath = "xl/worksheets/sheet1.xml";
        try
        {
            using var wbs = zip.GetEntry("xl/workbook.xml")!.Open();
            var firstSheet = XDocument.Load(wbs).Root!.Element(Ns + "sheets")!.Elements(Ns + "sheet").First();
            string rid = firstSheet.Attribute(RelNs + "id")!.Value;
            using var rels = zip.GetEntry("xl/_rels/workbook.xml.rels")!.Open();
            var target = XDocument.Load(rels).Root!.Elements(PkgRelNs + "Relationship")
                .First(r => r.Attribute("Id")!.Value == rid).Attribute("Target")!.Value;
            sheetPath = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
        }
        catch (Exception ex) when (ex is NullReferenceException or InvalidOperationException)
        {
            // 结构不标准时退回 sheet1.xml
        }

        var entry = zip.GetEntry(sheetPath) ?? throw new SblException("Excel 文件中找不到工作表");
        using var sheet = entry.Open();
        var rows = new List<List<string>>();
        foreach (var row in XDocument.Load(sheet).Descendants(Ns + "row"))
        {
            var cells = new List<string>();
            foreach (var c in row.Elements(Ns + "c"))
            {
                int col = ColumnIndex(c.Attribute("r")?.Value) ?? cells.Count;
                while (cells.Count < col) cells.Add("");
                string type = c.Attribute("t")?.Value ?? "";
                string v = c.Element(Ns + "v")?.Value ?? "";
                string text = type switch
                {
                    "s" when int.TryParse(v, out int i) && i < shared.Count => shared[i],
                    "inlineStr" => string.Concat(c.Descendants(Ns + "t").Select(t => t.Value)),
                    _ => v,
                };
                cells.Add(text);
            }
            rows.Add(cells);
        }
        return rows;
    }

    private static int? ColumnIndex(string? cellRef)
    {
        if (string.IsNullOrEmpty(cellRef)) return null;
        int col = 0, i = 0;
        while (i < cellRef.Length && char.IsLetter(cellRef[i]))
        {
            col = col * 26 + (char.ToUpper(cellRef[i], CultureInfo.InvariantCulture) - 'A' + 1);
            i++;
        }
        return col == 0 ? null : col - 1;
    }
}

/// <summary>烧录记录（程序目录 burn_log.csv），用于量产追溯。</summary>
public static class BurnLog
{
    public static void Append(string path, DeviceInfo? info, string firmware, string? assignedIeee, bool success, string message)
    {
        try
        {
            bool newFile = !File.Exists(path);
            using var w = new StreamWriter(path, append: true, new UTF8Encoding(newFile));
            if (newFile) w.WriteLine("时间,结果,型号,ChipID,主IEEE,次IEEE(本次),固件,信息");
            string F(string? s) => s == null ? "" : s.Contains(',') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
            w.WriteLine(string.Join(",",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                success ? "成功" : "失败",
                F(info?.PartName),
                info == null ? "" : $"0x{info.ChipId:X8}",
                F(Mac.Format(info?.PrimaryIeee)),
                F(assignedIeee),
                F(firmware),
                F(message.Replace('\n', ' '))));
        }
        catch (IOException)
        {
            // 记录失败不影响烧录
        }
    }
}
