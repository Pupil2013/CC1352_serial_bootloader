using System.Drawing.Drawing2D;

namespace CC1352Flasher.UI;

internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(241, 244, 249);
    public static readonly Color Card = Color.White;
    public static readonly Color Border = Color.FromArgb(225, 230, 238);
    public static readonly Color Divider = Color.FromArgb(236, 239, 244);
    public static readonly Color Text = Color.FromArgb(30, 41, 59);
    public static readonly Color Muted = Color.FromArgb(100, 116, 139);
    public static readonly Color Subtle = Color.FromArgb(148, 163, 184);

    public static readonly Color Accent = Color.FromArgb(37, 99, 235);
    public static readonly Color AccentHover = Color.FromArgb(29, 78, 216);
    public static readonly Color AccentPressed = Color.FromArgb(30, 64, 175);
    public static readonly Color AccentSoft = Color.FromArgb(232, 240, 254);

    public static readonly Color Success = Color.FromArgb(22, 163, 74);
    public static readonly Color SuccessSoft = Color.FromArgb(220, 252, 231);
    public static readonly Color Warning = Color.FromArgb(217, 119, 6);
    public static readonly Color WarningSoft = Color.FromArgb(254, 243, 199);
    public static readonly Color Danger = Color.FromArgb(220, 38, 38);
    public static readonly Color DangerHover = Color.FromArgb(185, 28, 28);
    public static readonly Color DangerSoft = Color.FromArgb(254, 226, 226);

    public static readonly Color HeaderBg = Color.FromArgb(15, 23, 42);
    public static readonly Color HeaderBg2 = Color.FromArgb(30, 41, 82);
    public static readonly Color HeaderText = Color.White;
    public static readonly Color HeaderSub = Color.FromArgb(148, 163, 184);

    public static readonly Color LogBg = Color.FromArgb(17, 24, 39);
    public static readonly Color LogText = Color.FromArgb(226, 232, 240);
    public static readonly Color LogTime = Color.FromArgb(100, 116, 139);
    public static readonly Color LogTrace = Color.FromArgb(100, 116, 139);
    public static readonly Color LogSuccess = Color.FromArgb(74, 222, 128);
    public static readonly Color LogWarning = Color.FromArgb(251, 191, 36);
    public static readonly Color LogError = Color.FromArgb(248, 113, 113);

    private const string UiFamily = "Microsoft YaHei UI";

    public static readonly Font Ui = new(UiFamily, 9F);
    public static readonly Font UiBold = new(UiFamily, 9F, FontStyle.Bold);
    public static readonly Font Small = new(UiFamily, 8.25F);
    public static readonly Font Section = new(UiFamily, 10F, FontStyle.Bold);
    public static readonly Font CardTitle = new(UiFamily, 10.5F, FontStyle.Bold);
    public static readonly Font Title = new(UiFamily, 14F, FontStyle.Bold);
    public static readonly Font ButtonBig = new(UiFamily, 10.5F, FontStyle.Bold);
    public static readonly Font Mono = new("Consolas", 9.75F);
    public static readonly Font MonoBold = new("Consolas", 9.75F, FontStyle.Bold);
    public static readonly Font MonoBig = new("Consolas", 11F);

    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>程序图标：优先使用内嵌的 app.ico（与 exe 图标一致），找不到时动态绘制。</summary>
    public static Icon LoadAppIcon()
    {
        using var s = typeof(Theme).Assembly.GetManifestResourceStream("app.ico");
        return s != null ? new Icon(s) : CreateAppIcon();
    }

    public static Icon CreateAppIcon()
    {
        using var bmp = new Bitmap(64, 64);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var bg = new LinearGradientBrush(new Rectangle(0, 0, 64, 64), Accent, Color.FromArgb(14, 165, 233), 45f);
            using var path = RoundRect(new RectangleF(2, 2, 60, 60), 14);
            g.FillPath(bg, path);
            // 芯片
            using var pen = new Pen(Color.White, 3f);
            g.DrawRectangle(pen, 18, 18, 28, 28);
            for (int i = 0; i < 3; i++)
            {
                int o = 24 + i * 8;
                g.DrawLine(pen, o, 9, o, 17);
                g.DrawLine(pen, o, 47, o, 55);
                g.DrawLine(pen, 9, o, 17, o);
                g.DrawLine(pen, 47, o, 55, o);
            }
            using var arrow = new SolidBrush(Color.White);
            g.FillPolygon(arrow, new[] { new Point(32, 39), new Point(25, 30), new Point(29, 30), new Point(29, 23), new Point(35, 23), new Point(35, 30), new Point(39, 30) });
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
