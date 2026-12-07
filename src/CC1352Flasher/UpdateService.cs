using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using CC1352Flasher.Core;

namespace CC1352Flasher;

internal sealed record ReleaseInfo(Version Version, string Tag, string Name, string Notes, string PageUrl, string? AssetName, string? AssetUrl, long AssetSize);

/// <summary>
/// 通过 GitHub Releases 检查与安装更新。
/// 仓库名与发布形式由 CI 构建时写入程序集元数据（UpdateRepository / PublishFlavor）。
/// </summary>
internal static class UpdateService
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("CC1352Flasher", CurrentVersion.ToString(3)));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    public static Version CurrentVersion => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    public static string CurrentVersionText => "v" + CurrentVersion.ToString(3);

    private static string? Metadata(string key) =>
        Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value is { Length: > 0 } v ? v : null;

    /// <summary>构建时写入的仓库（owner/repo）；本地构建为 null。</summary>
    public static string? BuiltInRepository => Metadata("UpdateRepository");

    /// <summary>fd = 需要 .NET 运行时；sc = 自带运行时。</summary>
    public static string Flavor => Metadata("PublishFlavor") ?? "fd";

    public static string? ResolveRepository(string? overrideRepo)
    {
        var r = string.IsNullOrWhiteSpace(overrideRepo) ? BuiltInRepository : overrideRepo.Trim();
        if (r == null) return null;
        // 允许填写完整网址
        r = r.Replace("https://github.com/", "", StringComparison.OrdinalIgnoreCase).Trim('/');
        if (r.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) r = r[..^4];
        return r.Count(c => c == '/') == 1 ? r : null;
    }

    public static async Task<ReleaseInfo?> GetLatestAsync(string repo, CancellationToken ct)
    {
        using var resp = await Http.GetAsync($"https://api.github.com/repos/{repo}/releases/latest", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // 尚无 Release，或仓库为私有
        if ((int)resp.StatusCode == 403)
            throw new SblException("GitHub API 访问受限（每小时 60 次），请稍后再试。");
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!TryParseVersion(tag, out var ver)) return null;

        string suffix = Flavor == "sc" ? "-standalone.zip" : "-win-x64.zip";
        string? assetName = null, assetUrl = null;
        long size = 0;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            string name = a.GetProperty("name").GetString() ?? "";
            if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            assetName = name;
            assetUrl = a.GetProperty("browser_download_url").GetString();
            size = a.GetProperty("size").GetInt64();
            break;
        }
        return new ReleaseInfo(ver, tag,
            root.TryGetProperty("name", out var n) ? n.GetString() ?? tag : tag,
            root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "",
            root.GetProperty("html_url").GetString() ?? $"https://github.com/{repo}/releases",
            assetName, assetUrl, size);
    }

    public static bool TryParseVersion(string tag, out Version version)
    {
        var s = tag.Trim().TrimStart('v', 'V');
        int dash = s.IndexOfAny(new[] { '-', '+' });
        if (dash >= 0) s = s[..dash];
        if (Version.TryParse(s, out var v))
        {
            version = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            return true;
        }
        version = new Version(0, 0, 0);
        return false;
    }

    public static bool IsNewer(ReleaseInfo r) =>
        r.Version > new Version(CurrentVersion.Major, CurrentVersion.Minor, Math.Max(0, CurrentVersion.Build));

    public static string AppDirectory => Path.GetDirectoryName(Environment.ProcessPath ?? Application.ExecutablePath)!;

    public static bool AppDirectoryWritable()
    {
        try
        {
            var probe = Path.Combine(AppDirectory, $".write_test_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>下载并解压更新包，返回解压目录。</summary>
    public static string Download(ReleaseInfo r, IOpContext ctx)
    {
        if (r.AssetUrl == null) throw new SblException("该版本没有适用的安装包。");
        string work = Path.Combine(Path.GetTempPath(), "CC1352Flasher_update");
        if (Directory.Exists(work)) Directory.Delete(work, true);
        Directory.CreateDirectory(work);
        string zipPath = Path.Combine(work, r.AssetName!);

        using (var resp = Http.GetAsync(r.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ctx.Token).GetAwaiter().GetResult())
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? r.AssetSize;
            using var src = resp.Content.ReadAsStream(ctx.Token);
            using var dst = File.Create(zipPath);
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                ctx.Token.ThrowIfCancellationRequested();
                dst.Write(buf, 0, n);
                done += n;
                if (total > 0) ctx.Report($"下载 {r.AssetName}（{Fmt.Size(done)} / {Fmt.Size(total)}）", (double)done / total);
            }
        }

        string extract = Path.Combine(work, "files");
        ZipFile.ExtractToDirectory(zipPath, extract);
        if (!File.Exists(Path.Combine(extract, "CC1352Flasher.exe")))
            throw new SblException("更新包内容不完整（缺少 CC1352Flasher.exe）。");
        ctx.Log(LogLevel.Info, $"已下载并解压 {r.AssetName}");
        return extract;
    }

    /// <summary>启动外部脚本：等待本程序退出 → 覆盖文件 → 重新启动。调用后应立即退出程序。</summary>
    public static void LaunchInstaller(string extractedDir)
    {
        string exe = Environment.ProcessPath ?? Application.ExecutablePath;
        string script = Path.Combine(Path.GetTempPath(), "cc1352flasher_update.cmd");
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        sb.AppendLine($"set \"SRC={extractedDir}\"");
        sb.AppendLine($"set \"DST={AppDirectory}\"");
        sb.AppendLine($"set \"EXE={exe}\"");
        sb.AppendLine($":wait");
        sb.AppendLine($"tasklist /FI \"PID eq {Environment.ProcessId}\" 2>nul | find \"{Environment.ProcessId}\" >nul");
        sb.AppendLine("if not errorlevel 1 ( ping -n 2 127.0.0.1 >nul & goto wait )");
        sb.AppendLine("xcopy /y /e /q /r \"%SRC%\\*\" \"%DST%\\\" >nul");
        sb.AppendLine("if errorlevel 1 ( start \"\" \"%SRC%\" & exit /b 1 )");
        sb.AppendLine("start \"\" \"%EXE%\"");
        sb.AppendLine("rmdir /s /q \"%SRC%\\..\" >nul 2>&1");
        sb.AppendLine("(goto) 2>nul & del \"%~f0\"");
        File.WriteAllText(script, sb.ToString(), new UTF8Encoding(false));

        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"\"{script}\"\"")
        {
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            UseShellExecute = false,
        });
    }
}
