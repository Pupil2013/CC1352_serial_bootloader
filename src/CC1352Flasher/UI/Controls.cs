using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace CC1352Flasher.UI;

internal enum ButtonKind { Primary, Secondary, Danger, Success, Ghost }

/// <summary>扁平圆角按钮。</summary>
internal sealed class FlatButton : Button
{
    private bool _hover, _pressed;

    public FlatButton(string text, ButtonKind kind = ButtonKind.Secondary)
    {
        Text = text;
        Kind = kind;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        Font = Theme.Ui;
        Height = 32;
        MinimumSize = new Size(72, 32);
        Padding = new Padding(10, 0, 10, 0);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowOnly;
        Margin = new Padding(0, 0, 8, 0);
        UseVisualStyleBackColor = false;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ButtonKind Kind { get; set; }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var sz = TextRenderer.MeasureText(Text, Font);
        return new Size(Math.Max(MinimumSize.Width, sz.Width + Padding.Horizontal + 12), Math.Max(MinimumSize.Height, Height));
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        Color fill, text, border;
        switch (Kind)
        {
            case ButtonKind.Primary:
                fill = _pressed ? Theme.AccentPressed : _hover ? Theme.AccentHover : Theme.Accent;
                text = Color.White; border = fill;
                break;
            case ButtonKind.Success:
                fill = _pressed ? Color.FromArgb(21, 128, 61) : _hover ? Color.FromArgb(21, 145, 66) : Theme.Success;
                text = Color.White; border = fill;
                break;
            case ButtonKind.Danger:
                fill = _pressed ? Theme.DangerHover : _hover ? Theme.DangerSoft : Color.White;
                text = _pressed ? Color.White : Theme.Danger; border = Color.FromArgb(252, 165, 165);
                break;
            case ButtonKind.Ghost:
                fill = _pressed ? Theme.Border : _hover ? Theme.Divider : Parent?.BackColor ?? Theme.Card;
                text = Theme.Accent; border = fill;
                break;
            default:
                fill = _pressed ? Theme.Divider : _hover ? Color.FromArgb(246, 248, 251) : Color.White;
                text = Theme.Text; border = _hover ? Color.FromArgb(203, 213, 225) : Theme.Border;
                break;
        }
        if (!Enabled)
        {
            fill = Kind is ButtonKind.Primary or ButtonKind.Success ? Color.FromArgb(203, 213, 225) : Color.FromArgb(248, 250, 252);
            text = Kind is ButtonKind.Primary or ButtonKind.Success ? Color.White : Theme.Subtle;
            border = Kind is ButtonKind.Primary or ButtonKind.Success ? fill : Theme.Divider;
        }

        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.RoundRect(r, 6))
        {
            using var b = new SolidBrush(fill);
            g.FillPath(b, path);
            using var p = new Pen(border);
            g.DrawPath(p, path);
        }
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues)
        {
            using var fp = new Pen(Color.FromArgb(120, Theme.Accent)) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(fp, 3, 3, Width - 7, Height - 7);
        }
    }
}

/// <summary>带标题的白色圆角卡片。子控件放入 <see cref="Body"/>。</summary>
internal sealed class Card : Panel
{
    private readonly string? _title;
    public Panel Body { get; }
    public FlowLayoutPanel HeaderTools { get; }

    public Card(string? title)
    {
        _title = title;
        DoubleBuffered = true;
        BackColor = Theme.Bg;
        Padding = new Padding(1, title == null ? 1 : 44, 1, 1);
        Margin = new Padding(0);
        HeaderTools = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Card,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Padding = new Padding(0),
        };
        if (title != null) Controls.Add(HeaderTools);
        Body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card, Padding = new Padding(14, 0, 14, 12) };
        Controls.Add(Body);
        Resize += (_, _) => PositionTools();
        HeaderTools.SizeChanged += (_, _) => PositionTools();
    }

    private void PositionTools()
    {
        HeaderTools.Location = new Point(Width - HeaderTools.Width - 12, (44 - HeaderTools.Height) / 2 + 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        using var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 10);
        using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, path);
        using (var p = new Pen(Theme.Border)) g.DrawPath(p, path);
        if (_title != null)
        {
            using var accent = new SolidBrush(Theme.Accent);
            g.FillRectangle(accent, 16, 15, 3, 16);
            TextRenderer.DrawText(g, _title, Theme.CardTitle, new Point(25, 12), Theme.Text);
            using var dp = new Pen(Theme.Divider);
            g.DrawLine(dp, 1, 43, Width - 2, 43);
        }
    }
}

/// <summary>细进度条。</summary>
internal sealed class ThinProgressBar : Control
{
    private double _value;
    private Color _color = Theme.Accent;

    public ThinProgressBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 8;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double Value
    {
        get => _value;
        set { _value = Math.Clamp(value, 0, 1); Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BarColor
    {
        get => _color;
        set { _color = value; Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        float h = Height - 1;
        using (var track = Theme.RoundRect(new RectangleF(0, 0, Width - 1, h), h / 2))
        using (var b = new SolidBrush(Theme.Divider))
            g.FillPath(b, track);
        float w = (float)((Width - 1) * _value);
        if (w >= 1)
        {
            using var bar = Theme.RoundRect(new RectangleF(0, 0, Math.Max(w, h), h), h / 2);
            using var b = new SolidBrush(_color);
            g.FillPath(b, bar);
        }
    }
}

/// <summary>顶部标签导航条。</summary>
internal sealed class NavBar : Control
{
    private readonly List<string> _items = new();
    private readonly List<Rectangle> _rects = new();
    private int _selected, _hover = -1;

    public event EventHandler? SelectedIndexChanged;

    public NavBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 46;
        Font = new Font(Theme.Ui.FontFamily, 10F);
        Cursor = Cursors.Hand;
        BackColor = Theme.Card;
    }

    public void AddItem(string text) { _items.Add(text); Invalidate(); }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => _selected;
        set
        {
            if (value == _selected) return;
            _selected = value;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ComputeRects()
    {
        _rects.Clear();
        int x = 8;
        using var bold = new Font(Font, FontStyle.Bold);
        foreach (var t in _items)
        {
            int w = TextRenderer.MeasureText(t, bold).Width + 28;
            _rects.Add(new Rectangle(x, 0, w, Height - 1));
            x += w + 2;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = _rects.FindIndex(r => r.Contains(e.Location));
        if (h != _hover) { _hover = h; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        int i = _rects.FindIndex(r => r.Contains(e.Location));
        if (i >= 0) SelectedIndex = i;
        base.OnMouseClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        ComputeRects();
        var g = e.Graphics;
        g.Clear(BackColor);
        using var bold = new Font(Font, FontStyle.Bold);
        using (var p = new Pen(Theme.Divider)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
        for (int i = 0; i < _items.Count; i++)
        {
            var r = _rects[i];
            bool sel = i == _selected;
            if (i == _hover && !sel)
            {
                using var hb = new SolidBrush(Color.FromArgb(246, 248, 251));
                g.FillRectangle(hb, r.X, r.Y + 6, r.Width, r.Height - 12);
            }
            TextRenderer.DrawText(g, _items[i], sel ? bold : Font, r, sel ? Theme.Accent : i == _hover ? Theme.Text : Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (sel)
            {
                using var b = new SolidBrush(Theme.Accent);
                g.FillRectangle(b, r.X + 10, Height - 3, r.Width - 20, 3);
            }
        }
    }
}

internal enum PillState { Idle, Busy, Ok, Error }

/// <summary>标题栏中的连接状态胶囊。</summary>
internal sealed class StatusPill : Control
{
    private PillState _state;

    public StatusPill()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        Font = Theme.UiBold;
        Size = new Size(160, 30);
    }

    public void Set(PillState state, string text)
    {
        _state = state;
        Text = text;
        Width = TextRenderer.MeasureText(text, Font).Width + 40;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.HeaderBg);
        var dot = _state switch
        {
            PillState.Ok => Color.FromArgb(74, 222, 128),
            PillState.Busy => Color.FromArgb(251, 191, 36),
            PillState.Error => Color.FromArgb(248, 113, 113),
            _ => Color.FromArgb(148, 163, 184),
        };
        using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), (Height - 1) / 2f))
        using (var b = new SolidBrush(Color.FromArgb(40, 255, 255, 255)))
        using (var p = new Pen(Color.FromArgb(60, 255, 255, 255)))
        {
            g.FillPath(b, path);
            g.DrawPath(p, path);
        }
        using (var db = new SolidBrush(dot)) g.FillEllipse(db, 13, Height / 2 - 4, 8, 8);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(27, 0, Width - 30, Height), Color.White,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
    }
}

/// <summary>页面内的小节标题。</summary>
internal sealed class SectionLabel : Label
{
    public SectionLabel(string text)
    {
        Text = text;
        Font = Theme.Section;
        ForeColor = Theme.Text;
        AutoSize = true;
        Margin = new Padding(0, 10, 0, 6);
    }
}

internal static class Ui
{
    public static Label Label(string text, Color? color = null, Font? font = null) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = color ?? Theme.Text,
        Font = font ?? Theme.Ui,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 0, 8, 0),
    };

    public static Label Hint(string text, int maxWidth = 0) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = Theme.Muted,
        Font = Theme.Small,
        MaximumSize = new Size(maxWidth, 0),
        Margin = new Padding(0, 2, 0, 6),
    };

    public static TextBox TextBox(string text = "", int width = 160, bool mono = false) => new()
    {
        Text = text,
        Width = width,
        Font = mono ? Theme.Mono : Theme.Ui,
        BorderStyle = BorderStyle.FixedSingle,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 3, 8, 3),
    };

    public static ComboBox Combo(int width, params string[] items)
    {
        var c = new ComboBox
        {
            Width = width,
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.System,
            Font = Theme.Ui,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 3, 8, 3),
        };
        c.Items.AddRange(items);
        if (items.Length > 0) c.SelectedIndex = 0;
        return c;
    }

    public static CheckBox Check(string text, bool value = false) => new()
    {
        Text = text,
        Checked = value,
        AutoSize = true,
        Font = Theme.Ui,
        ForeColor = Theme.Text,
        Margin = new Padding(0, 4, 12, 4),
        Cursor = Cursors.Hand,
    };

    public static RadioButton Radio(string text, bool value = false) => new()
    {
        Text = text,
        Checked = value,
        AutoSize = true,
        Font = Theme.Ui,
        ForeColor = Theme.Text,
        Margin = new Padding(0, 4, 12, 4),
        Cursor = Cursors.Hand,
    };

    public static NumericUpDown Number(int min, int max, int value, int width = 80) => new()
    {
        Minimum = min,
        Maximum = max,
        Value = Math.Clamp(value, min, max),
        Width = width,
        Font = Theme.Ui,
        BorderStyle = BorderStyle.FixedSingle,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 3, 8, 3),
    };

    public static FlowLayoutPanel Row(params Control[] controls)
    {
        var f = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Padding(0, 2, 0, 2),
            Padding = new Padding(0),
        };
        foreach (var c in controls)
        {
            if (c is Label l && l.Anchor == AnchorStyles.Left) l.Margin = new Padding(0, 7, 8, 0);
            f.Controls.Add(c);
        }
        return f;
    }

    /// <summary>垂直堆叠容器（自动高度）。</summary>
    public static FlowLayoutPanel Stack(params Control[] controls)
    {
        var f = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.TopDown,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        f.Controls.AddRange(controls);
        return f;
    }

    /// <summary>浅色提示框。</summary>
    public static Panel Callout(string text, Color back, Color fore, int width)
    {
        var lbl = new Label
        {
            Text = text,
            AutoSize = true,
            MaximumSize = new Size(width - 24, 0),
            ForeColor = fore,
            BackColor = back,
            Font = Theme.Small,
            Location = new Point(12, 8),
        };
        var p = new Panel { BackColor = back, Width = width, Margin = new Padding(0, 6, 0, 6), Padding = new Padding(12, 8, 12, 8) };
        p.Controls.Add(lbl);
        lbl.SizeChanged += (_, _) => p.Height = lbl.Height + 16;
        p.Height = lbl.PreferredHeight + 16;
        return p;
    }
}
