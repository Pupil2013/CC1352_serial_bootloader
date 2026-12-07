using CC1352Flasher.Core;
using CC1352Flasher.UI;

namespace CC1352Flasher;

/// <summary>在线更新（GitHub Releases）。</summary>
internal sealed partial class MainForm
{
    private readonly StatusPill _updatePill = new() { Visible = false, Cursor = Cursors.Hand };
    private CheckBox _chkAutoUpdate = null!;
    private TextBox _txtUpdateRepo = null!;
    private Label _lblUpdateStatus = null!;
    private ReleaseInfo? _pendingRelease;

    private Control BuildUpdateSection()
    {
        _chkAutoUpdate = Ui.Check("启动时自动检查更新", _settings.AutoCheckUpdate);
        _txtUpdateRepo = Ui.TextBox(_settings.UpdateRepository ?? "", 260, mono: true);
        _txtUpdateRepo.PlaceholderText = UpdateService.BuiltInRepository ?? "owner/repo";
        var btnCheck = Busy(new FlatButton("检查更新", ButtonKind.Primary));
        var btnPage = new FlatButton("打开发布页", ButtonKind.Ghost);
        _lblUpdateStatus = new Label { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 4, 0, 4) };

        string build = UpdateService.BuiltInRepository == null
            ? "本地构建"
            : $"GitHub 构建 · {UpdateService.BuiltInRepository} · {(UpdateService.Flavor == "sc" ? "独立版" : "标准版")}";
        var version = new Label
        {
            Text = $"当前版本 {UpdateService.CurrentVersionText}　（{build}）",
            AutoSize = true,
            Font = Theme.UiBold,
            ForeColor = Theme.Text,
            Margin = new Padding(0, 4, 0, 6),
        };

        btnCheck.Click += async (_, _) => await CheckForUpdates(silent: false);
        btnPage.Click += (_, _) =>
        {
            var repo = UpdateService.ResolveRepository(_txtUpdateRepo.Text);
            if (repo == null) { Toast("请先填写 GitHub 仓库（owner/repo）。"); return; }
            OpenUrl($"https://github.com/{repo}/releases");
        };

        return VStack(
            new SectionLabel("软件更新"),
            version,
            Ui.Row(Ui.Label("GitHub 仓库", Theme.Muted), _txtUpdateRepo, btnCheck, btnPage),
            Ui.Hint("留空则使用构建时写入的仓库。仓库需为公开（Public），否则无法匿名获取 Release。", 680),
            _chkAutoUpdate,
            _lblUpdateStatus);
    }

    private void InitUpdatePill(Panel header)
    {
        _updatePill.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        header.Controls.Add(_updatePill);
        void Place() => _updatePill.Location = new Point(_pill.Left - _updatePill.Width - 10, 17);
        _pill.LocationChanged += (_, _) => Place();
        _updatePill.SizeChanged += (_, _) => Place();
        header.Resize += (_, _) => Place();
        _updatePill.Click += (_, _) =>
        {
            if (_pendingRelease != null) ShowUpdateDialog(_pendingRelease);
        };
        Shown += async (_, _) =>
        {
            if (_settings.AutoCheckUpdate &&
                (_settings.LastUpdateCheck == null || DateTime.Now - _settings.LastUpdateCheck.Value > TimeSpan.FromHours(6)))
                await CheckForUpdates(silent: true);
        };
    }

    private void ApplyUpdateSettings()
    {
        _settings.AutoCheckUpdate = _chkAutoUpdate.Checked;
        _settings.UpdateRepository = _txtUpdateRepo.Text.Trim();
    }

    private async Task CheckForUpdates(bool silent)
    {
        ApplyUpdateSettings();
        var repo = UpdateService.ResolveRepository(_settings.UpdateRepository);
        if (repo == null)
        {
            _lblUpdateStatus.Text = "未配置 GitHub 仓库（本地构建）。";
            if (!silent) Toast("这是本地构建的版本，未配置 GitHub 仓库。\n请在“设置 → 软件更新”中填写仓库（owner/repo）。");
            return;
        }

        _lblUpdateStatus.Text = "正在检查更新…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var r = await UpdateService.GetLatestAsync(repo, cts.Token);
            _settings.LastUpdateCheck = DateTime.Now;
            if (r == null)
            {
                _lblUpdateStatus.Text = $"{repo} 还没有发布版本（或仓库不是公开的）。";
                if (!silent) Toast(_lblUpdateStatus.Text);
                return;
            }
            if (!UpdateService.IsNewer(r))
            {
                _lblUpdateStatus.Text = $"已是最新版本（最新发布 {r.Tag}，{DateTime.Now:HH:mm} 检查）。";
                if (!silent) Toast($"当前已是最新版本 {UpdateService.CurrentVersionText}。");
                return;
            }

            _pendingRelease = r;
            _updatePill.Set(PillState.Ok, $"发现新版本 {r.Tag}");
            _updatePill.Visible = true;
            _lblUpdateStatus.Text = $"发现新版本 {r.Tag}。";
            Log(LogLevel.Info, $"发现新版本 {r.Tag}（当前 {UpdateService.CurrentVersionText}），点击标题栏提示查看。");
            if (!silent || _settings.SkippedVersion != r.Tag) ShowUpdateDialog(r);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or SblException or System.Text.Json.JsonException)
        {
            _lblUpdateStatus.Text = $"检查更新失败：{ex.Message}";
            if (!silent) Toast(_lblUpdateStatus.Text, MessageBoxIcon.Warning);
        }
    }

    private void ShowUpdateDialog(ReleaseInfo r)
    {
        var btnUpdate = new TaskDialogCommandLinkButton("立即更新", r.AssetUrl == null
            ? "该版本没有适用的安装包，请到发布页下载"
            : $"下载 {r.AssetName}（{Fmt.Size(r.AssetSize)}），完成后自动重启")
        { Enabled = r.AssetUrl != null };
        var btnPage = new TaskDialogCommandLinkButton("打开发布页", "在浏览器中查看并手动下载");
        var btnLater = new TaskDialogCommandLinkButton("稍后提醒");
        var skip = new TaskDialogVerificationCheckBox("跳过此版本，启动时不再提示");
        var page = new TaskDialogPage
        {
            Caption = Text,
            Heading = $"发现新版本 {r.Tag}",
            Text = $"当前版本 {UpdateService.CurrentVersionText}，最新版本 {r.Tag}。",
            Icon = TaskDialogIcon.Information,
            Buttons = { btnUpdate, btnPage, btnLater },
            Verification = skip,
            Expander = new TaskDialogExpander(string.IsNullOrWhiteSpace(r.Notes) ? "（无更新说明）" : r.Notes.Trim())
            {
                CollapsedButtonText = "查看更新说明",
                ExpandedButtonText = "收起更新说明",
                Expanded = true,
            },
            AllowCancel = true,
        };

        var result = TaskDialog.ShowDialog(this, page);
        _settings.SkippedVersion = skip.Checked ? r.Tag : null;
        _settings.Save();
        if (result == btnPage) OpenUrl(r.PageUrl);
        else if (result == btnUpdate) _ = InstallUpdate(r);
    }

    private async Task InstallUpdate(ReleaseInfo r)
    {
        if (_busy)
        {
            Toast("请等待当前操作完成后再更新。");
            return;
        }
        if (!UpdateService.AppDirectoryWritable())
        {
            Toast($"程序目录没有写入权限：\n{UpdateService.AppDirectory}\n\n请以管理员身份运行，或到发布页手动下载。", MessageBoxIcon.Warning);
            OpenUrl(r.PageUrl);
            return;
        }

        string? dir = null;
        if (!await RunOp("下载更新", ctx => { dir = UpdateService.Download(r, ctx); }) || dir == null) return;

        _session.ClosePort();
        SaveSettings();
        Log(LogLevel.Info, "正在安装更新，程序即将重启…");
        UpdateService.LaunchInstaller(dir);
        Application.Exit();
    }

    private static void OpenUrl(string url) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
}
