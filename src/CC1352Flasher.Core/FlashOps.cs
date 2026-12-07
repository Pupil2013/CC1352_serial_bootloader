using System.Diagnostics;
using System.Text.RegularExpressions;

namespace CC1352Flasher.Core;

public enum EraseMode
{
    /// <summary>仅擦除镜像覆盖的页（推荐）。</summary>
    ImagePages,
    /// <summary>逐页擦除全部 Flash（可保留指定页）。</summary>
    AllPages,
    /// <summary>整片擦除（BANK_ERASE，不支持保留页）。</summary>
    Bank,
    /// <summary>不擦除。</summary>
    None,
}

public sealed class ProgramOptions
{
    public EraseMode EraseMode { get; set; } = EraseMode.ImagePages;

    /// <summary>保留（不擦除、不写入）的页号集合。</summary>
    public HashSet<uint> RetainedPages { get; set; } = new();

    /// <summary>CCFG 页被擦除时保留芯片中已有的次 MAC 地址。</summary>
    public bool KeepSecondaryMac { get; set; } = true;

    /// <summary>将镜像中的 BL_CONFIG 改为下方引脚/电平（防锁死）。</summary>
    public bool FixBootloaderConfig { get; set; }

    public byte BlPin { get; set; } = 15;
    public bool BlLevelHigh { get; set; }

    public bool Verify { get; set; } = true;

    /// <summary>烧录时写入的次 IEEE 地址（MSB 在前，8 字节）；null 表示不修改。</summary>
    public byte[]? SecondaryIeee { get; set; }
}

/// <summary>Flash 读写的组合流程：擦除、保留、编程、校验、CCFG 安全改写。</summary>
public static class FlashOps
{
    public readonly record struct Block(uint Address, byte[] Data)
    {
        public uint End => Address + (uint)Data.Length;
    }

    /// <summary>解析保留区：逗号/分号分隔；"0x52000-0x55FFF" 为地址（含结束地址），纯数字 "41-42" / "43" 为页号。</summary>
    public static HashSet<uint> ParsePageList(string? text, uint pageSize, uint flashSize)
    {
        var pages = new HashSet<uint>();
        if (string.IsNullOrWhiteSpace(text)) return pages;
        uint pageCount = flashSize / pageSize;
        foreach (var raw in Regex.Split(text, @"[,;，；\s]+"))
        {
            var item = raw.Trim();
            if (item.Length == 0) continue;
            var parts = item.Split('-', '~');
            if (parts.Length > 2) throw new SblException($"保留区格式错误：{item}");
            bool isAddr = parts.Any(p => p.Trim().StartsWith("0x", StringComparison.OrdinalIgnoreCase));
            if (!Fmt.TryParseUInt(parts[0], out uint a) || !Fmt.TryParseUInt(parts[^1], out uint b))
                throw new SblException($"保留区格式错误：{item}");
            if (b < a) (a, b) = (b, a);
            uint pa = isAddr ? a / pageSize : a;
            uint pb = isAddr ? b / pageSize : b;
            if (pb >= pageCount) throw new SblException($"保留区 {item} 超出 Flash 范围（共 {pageCount} 页，0~{pageCount - 1}）");
            for (uint p = pa; p <= pb; p++) pages.Add(p);
        }
        return pages;
    }

    /// <summary>把镜像整理为 4 字节对齐的写入块，并剔除保留页。</summary>
    public static List<Block> BuildBlocks(FirmwareImage img, ICollection<uint> retainedPages, uint pageSize)
    {
        // 1. 对齐并合并重叠区间
        var ranges = new List<(uint Start, uint End)>();
        foreach (var s in img.GetSegments())
        {
            uint a = s.Address & ~3u;
            uint e = (s.End + 3) & ~3u;
            if (ranges.Count > 0 && a <= ranges[^1].End)
                ranges[^1] = (ranges[^1].Start, Math.Max(ranges[^1].End, e));
            else
                ranges.Add((a, e));
        }

        // 2. 按保留页切分
        var blocks = new List<Block>();
        foreach (var (start, end) in ranges)
        {
            uint cur = start;
            while (cur < end)
            {
                uint page = cur / pageSize;
                uint pageEnd = Math.Min(end, (page + 1) * pageSize);
                if (retainedPages.Contains(page))
                {
                    cur = pageEnd;
                    continue;
                }
                // 合并连续的非保留页
                uint runEnd = pageEnd;
                while (runEnd < end && !retainedPages.Contains(runEnd / pageSize))
                    runEnd = Math.Min(end, (runEnd / pageSize + 1) * pageSize);
                blocks.Add(new Block(cur, img.Read(cur, (int)(runEnd - cur))));
                cur = runEnd;
            }
        }
        return blocks;
    }

    /// <summary>跳过块中较长的 0xFF 区（擦除后本就是 0xFF），减少传输量。</summary>
    public static IEnumerable<Block> SkipErased(Block b, int minRun = 256)
    {
        var d = b.Data;
        int n = d.Length & ~3; // 块长度已 4 字节对齐
        bool IsErasedWord(int k) => d[k] == 0xFF && d[k + 1] == 0xFF && d[k + 2] == 0xFF && d[k + 3] == 0xFF;

        int chunk = 0; // 待输出数据的起点
        int i = 0;
        while (i < n)
        {
            if (!IsErasedWord(i))
            {
                i += 4;
                continue;
            }
            int j = i;
            while (j < n && IsErasedWord(j)) j += 4;
            // 足够长的 0xFF 区，或位于块首/块尾的 0xFF 区，均可跳过
            if (j - i >= minRun || i == 0 || j == n)
            {
                if (i > chunk) yield return new Block(b.Address + (uint)chunk, d[chunk..i]);
                chunk = j;
            }
            i = j;
        }
        if (chunk < n) yield return new Block(b.Address + (uint)chunk, d[chunk..n]);
    }

    /// <summary>镜像中 BL_CONFIG 的检查结果（用于烧录前提示）。</summary>
    public static BlConfig? ImageBlConfig(FirmwareImage img, uint flashSize) =>
        img.GetWord(flashSize - Ccfg.Size + Ccfg.BL_CONFIG) is uint w ? BlConfig.FromWord(w) : null;

    public static void ValidateRange(FirmwareImage img, uint flashSize)
    {
        foreach (var s in img.GetSegments())
            if (s.End > flashSize)
                throw new SblException($"镜像数据 0x{s.Address:X8}–0x{s.End - 1:X8} 超出 Flash 范围（{Fmt.Size(flashSize)}）。BIN 文件请检查起始地址。");
    }

    // ---------------------------------------------------------------- 擦除

    public static HashSet<uint> PagesToErase(FirmwareImage? img, EraseMode mode, ICollection<uint> retained, uint flashSize)
    {
        var pages = new HashSet<uint>();
        uint pageCount = flashSize / Cc13x2Bsl.PageSize;
        switch (mode)
        {
            case EraseMode.ImagePages when img != null:
                foreach (var b in BuildBlocks(img, retained, Cc13x2Bsl.PageSize))
                    for (uint p = b.Address / Cc13x2Bsl.PageSize; p <= (b.End - 1) / Cc13x2Bsl.PageSize; p++)
                        pages.Add(p);
                break;
            case EraseMode.AllPages:
            case EraseMode.Bank:
                for (uint p = 0; p < pageCount; p++)
                    if (!retained.Contains(p)) pages.Add(p);
                break;
        }
        return pages;
    }

    public static void ErasePages(Cc13x2Bsl bsl, IEnumerable<uint> pages, IOpContext ctx)
    {
        var list = pages.OrderBy(p => p).ToList();
        for (int i = 0; i < list.Count; i++)
        {
            ctx.Token.ThrowIfCancellationRequested();
            uint addr = list[i] * Cc13x2Bsl.PageSize;
            ctx.Report($"擦除页 {list[i]} (0x{addr:X5})", (double)i / list.Count);
            bsl.SectorErase(addr);
        }
        ctx.Report("擦除", 1);
    }

    /// <summary>按选项擦除（不写入）。</summary>
    public static void Erase(Cc13x2Bsl bsl, FirmwareImage? img, ProgramOptions o, IOpContext ctx)
    {
        var mode = o.EraseMode;
        if (mode == EraseMode.Bank && o.RetainedPages.Count > 0)
        {
            ctx.Log(LogLevel.Warning, "整片擦除不支持保留页，改为逐页擦除。");
            mode = EraseMode.AllPages;
        }
        if (mode == EraseMode.Bank)
        {
            ctx.Report("整片擦除…", 0.3);
            ctx.Log(LogLevel.Info, "执行整片擦除 (BANK_ERASE)…");
            bsl.BankErase();
            ctx.Report("整片擦除", 1);
            ctx.Log(LogLevel.Info, "整片擦除完成");
            return;
        }
        var pages = PagesToErase(img, mode, o.RetainedPages, bsl.FlashSize);
        if (pages.Count == 0)
        {
            ctx.Log(LogLevel.Info, "没有需要擦除的页");
            return;
        }
        ctx.Log(LogLevel.Info, $"擦除 {pages.Count} 页：{DescribePages(pages)}");
        ErasePages(bsl, pages, ctx);
    }

    public static string DescribePages(IEnumerable<uint> pages)
    {
        var list = pages.OrderBy(p => p).ToList();
        var parts = new List<string>();
        for (int i = 0; i < list.Count;)
        {
            int j = i;
            while (j + 1 < list.Count && list[j + 1] == list[j] + 1) j++;
            parts.Add(i == j ? $"{list[i]}" : $"{list[i]}-{list[j]}");
            i = j + 1;
        }
        return string.Join(", ", parts);
    }

    // ---------------------------------------------------------------- 编程

    /// <summary>完整烧录流程：擦除 → 编程 → 校验。</summary>
    public static void Program(Cc13x2Bsl bsl, FirmwareImage image, ProgramOptions o, IOpContext ctx)
    {
        uint flash = bsl.FlashSize;
        uint page = Cc13x2Bsl.PageSize;
        uint lastPage = flash / page - 1;
        uint ccfg = flash - Ccfg.Size;
        ValidateRange(image, flash);

        var img = image.Clone();
        var mode = o.EraseMode;
        if (mode == EraseMode.Bank && o.RetainedPages.Count > 0)
        {
            ctx.Log(LogLevel.Warning, "整片擦除不支持保留页，改为逐页擦除。");
            mode = EraseMode.AllPages;
        }

        var erasePages = PagesToErase(img, mode, o.RetainedPages, flash);
        bool ccfgErased = erasePages.Contains(lastPage);

        if (o.RetainedPages.Count > 0)
        {
            var skipped = o.RetainedPages.Where(p => img.ContainsAny(p * page, (p + 1) * page)).ToList();
            if (skipped.Count > 0)
                ctx.Log(LogLevel.Warning, $"镜像中位于保留页 {DescribePages(skipped)} 的数据不会写入。");
        }

        // 保留次 MAC
        if (ccfgErased && o.KeepSecondaryMac)
        {
            var cur = bsl.ReadMemory32(ccfg + Ccfg.IEEE_MAC_0, 4);
            bool kept = false;
            for (int i = 0; i < 4; i++)
            {
                if (cur[i] == 0xFFFFFFFF) continue;
                img.SetWord(ccfg + Ccfg.IEEE_MAC_0 + (uint)i * 4, cur[i]);
                kept = true;
            }
            if (kept) ctx.Log(LogLevel.Info, "已保留芯片中的次 MAC 地址（IEEE/BLE）。");
        }

        // 写入指定的次 IEEE 地址：CCFG 页会被重写时直接合入镜像，否则烧录后单独改写
        bool writeIeeeAfter = false;
        if (o.SecondaryIeee is { Length: 8 } ieee)
        {
            var (lo, hi) = Mac.ToWords(ieee);
            if (ccfgErased && !o.RetainedPages.Contains(lastPage))
            {
                img.SetWord(ccfg + Ccfg.IEEE_MAC_0, lo);
                img.SetWord(ccfg + Ccfg.IEEE_MAC_1, hi);
            }
            else writeIeeeAfter = true;
            ctx.Log(LogLevel.Info, $"本次写入次 IEEE 地址：{Mac.Format(ieee)}");
        }

        // BL 配置
        uint blAddr = ccfg + Ccfg.BL_CONFIG;
        if (o.FixBootloaderConfig && img.GetWord(blAddr) is uint oldBl)
        {
            var fixedBl = BlConfig.Create(o.BlPin, o.BlLevelHigh);
            if (oldBl != fixedBl.ToWord())
            {
                img.SetWord(blAddr, fixedBl.ToWord());
                ctx.Log(LogLevel.Warning, $"BL_CONFIG 已修正：0x{oldBl:X8} → 0x{fixedBl.ToWord():X8}（{fixedBl}）");
            }
        }
        if (img.GetWord(blAddr) is uint bl && !BlConfig.FromWord(bl).BootloaderAvailable && !o.RetainedPages.Contains(lastPage))
            throw new SblException("镜像的 CCFG 会禁用 ROM Bootloader，烧录后将无法再通过串口下载，已阻止（防锁死）。请勾选“自动修正 BL 配置”或修改固件 ccfg.c。");

        if (ccfgErased && img.GetWord(ccfg + Ccfg.IMAGE_VALID_CONF) == null)
            ctx.Log(LogLevel.Warning, "镜像不包含 CCFG，而 CCFG 所在页将被擦除：复位后芯片将停留在 Bootloader，应用不会运行。");

        // 擦除
        var sw = Stopwatch.StartNew();
        if (mode == EraseMode.Bank)
        {
            ctx.Log(LogLevel.Info, "执行整片擦除 (BANK_ERASE)…");
            ctx.Report("整片擦除…", 0.3);
            bsl.BankErase();
        }
        else if (erasePages.Count > 0)
        {
            ctx.Log(LogLevel.Info, $"擦除 {erasePages.Count} 页：{DescribePages(erasePages)}");
            ErasePages(bsl, erasePages, ctx);
        }
        ctx.Log(LogLevel.Info, $"擦除完成 ({sw.Elapsed.TotalSeconds:F1} s)");

        // 写入
        var blocks = BuildBlocks(img, o.RetainedPages, page);
        var writes = blocks.SelectMany(b => SkipErased(b)).ToList();
        long total = writes.Sum(w => (long)w.Data.Length);
        long written = 0;
        sw.Restart();
        ctx.Log(LogLevel.Info, $"写入 {writes.Count} 段，共 {Fmt.Size(total)}（已跳过 0xFF 区域）");
        foreach (var w in writes)
        {
            bsl.WriteFlash(w.Address, w.Data, 0, w.Data.Length, n =>
            {
                written += n;
                ctx.Report($"写入 0x{w.Address:X5}", total == 0 ? 1 : (double)written / total);
            }, ctx.Token);
        }
        double secs = Math.Max(0.001, sw.Elapsed.TotalSeconds);
        ctx.Log(LogLevel.Info, $"写入完成 ({secs:F1} s, {total / 1024.0 / secs:F1} KB/s)");

        if (o.Verify) VerifyBlocks(bsl, blocks, ctx);

        if (writeIeeeAfter)
        {
            var (lo, hi) = Mac.ToWords(o.SecondaryIeee!);
            WriteCcfgWords(bsl, new Dictionary<int, uint> { [Ccfg.IEEE_MAC_0] = lo, [Ccfg.IEEE_MAC_1] = hi }, ctx);
        }
        else if (o.SecondaryIeee != null)
        {
            // 合入镜像的情况：读回确认
            var w = bsl.ReadMemory32(ccfg + Ccfg.IEEE_MAC_0, 2);
            if (!Mac.FromWords(w[0], w[1], 8).SequenceEqual(o.SecondaryIeee))
                throw new SblException($"次 IEEE 地址读回不一致：{Mac.Format(Mac.FromWords(w[0], w[1], 8))}");
        }
    }

    public static void Verify(Cc13x2Bsl bsl, FirmwareImage image, ProgramOptions o, IOpContext ctx)
    {
        ValidateRange(image, bsl.FlashSize);
        VerifyBlocks(bsl, BuildBlocks(image, o.RetainedPages, Cc13x2Bsl.PageSize), ctx);
    }

    private static void VerifyBlocks(Cc13x2Bsl bsl, List<Block> blocks, IOpContext ctx)
    {
        long total = blocks.Sum(b => (long)b.Data.Length);
        long done = 0;
        foreach (var b in blocks)
        {
            ctx.Token.ThrowIfCancellationRequested();
            ctx.Report($"校验 0x{b.Address:X5}", (double)done / total);
            uint local = Crc32.Compute(b.Data);
            uint remote = bsl.Crc32(b.Address, (uint)b.Data.Length);
            if (local != remote)
                throw new SblException($"校验失败：0x{b.Address:X5}–0x{b.End - 1:X5} 本地 CRC 0x{local:X8}，芯片 0x{remote:X8}");
            done += b.Data.Length;
        }
        ctx.Report("校验", 1);
        ctx.Log(LogLevel.Info, $"CRC32 校验通过（{blocks.Count} 段，{Fmt.Size(total)}）");
    }

    // ---------------------------------------------------------------- CCFG

    /// <summary>
    /// 修改 CCFG 中的若干字。目标字均为 0xFFFFFFFF 时直接编程；
    /// 否则备份整页 → 擦除 → 回写 → 校验。
    /// </summary>
    public static void WriteCcfgWords(Cc13x2Bsl bsl, IReadOnlyDictionary<int, uint> changes, IOpContext ctx, bool allowDisableBootloader = false)
    {
        uint ccfg = bsl.CcfgBase;
        uint pageAddr = bsl.LastPageAddress;
        var cur = bsl.ReadMemory32(ccfg, Ccfg.WordCount);
        var next = (uint[])cur.Clone();
        foreach (var (off, val) in changes) next[off / 4] = val;

        if (!allowDisableBootloader && !BlConfig.FromWord(next[Ccfg.BL_CONFIG / 4]).BootloaderAvailable)
            throw new SblException("该修改会禁用 ROM Bootloader，已阻止（防锁死）。");

        var changed = Enumerable.Range(0, Ccfg.WordCount).Where(i => next[i] != cur[i]).ToList();
        if (changed.Count == 0)
        {
            ctx.Log(LogLevel.Info, "CCFG 内容无变化。");
            return;
        }

        if (changed.All(i => cur[i] == 0xFFFFFFFF))
        {
            ctx.Log(LogLevel.Info, "目标字为空白，直接编程（无需擦除）。");
            foreach (int i in changed)
                bsl.WriteFlash(ccfg + (uint)i * 4, BitConverter.GetBytes(next[i]), 0, 4, null, ctx.Token);
        }
        else
        {
            ctx.Log(LogLevel.Info, $"备份 CCFG 所在页 0x{pageAddr:X5}（8 KB）…");
            var data = bsl.ReadMemory8(pageAddr, (int)Cc13x2Bsl.PageSize, ctx, "备份 CCFG 页");
            uint ccfgOffset = ccfg - pageAddr;
            for (int i = 0; i < Ccfg.WordCount; i++)
                BitConverter.GetBytes(next[i]).CopyTo(data, (int)ccfgOffset + i * 4);

            ctx.Token.ThrowIfCancellationRequested();
            ctx.Report("擦除 CCFG 页", 0.5);
            bsl.SectorErase(pageAddr);

            var writes = SkipErased(new Block(pageAddr, data)).ToList();
            long total = writes.Sum(w => (long)w.Data.Length), done = 0;
            foreach (var w in writes)
                bsl.WriteFlash(w.Address, w.Data, 0, w.Data.Length, n =>
                {
                    done += n;
                    ctx.Report("回写 CCFG 页", (double)done / Math.Max(1, total));
                }, CancellationToken.None); // 擦除后不允许中途取消

            uint local = Crc32.Compute(data);
            uint remote = bsl.Crc32(pageAddr, Cc13x2Bsl.PageSize);
            if (local != remote)
                throw new SblException($"CCFG 页回写校验失败 (本地 0x{local:X8}, 芯片 0x{remote:X8})");
        }

        var after = bsl.ReadMemory32(ccfg, Ccfg.WordCount);
        foreach (int i in changed)
            if (after[i] != next[i])
                throw new SblException($"CCFG 写入校验失败：偏移 0x{i * 4:X2} 期望 0x{next[i]:X8}，读回 0x{after[i]:X8}");
        ctx.Log(LogLevel.Info, $"CCFG 已更新 {changed.Count} 个字。");
    }
}
