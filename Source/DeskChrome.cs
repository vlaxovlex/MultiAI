using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MultiAI
{
    internal static class DeskColors
    {
        internal static readonly Color Paper = Color.FromArgb(255, 255, 255);
        internal static readonly Color Surface = Color.FromArgb(247, 248, 251);
        internal static readonly Color Track = Color.FromArgb(236, 239, 245);
        internal static readonly Color Border = Color.FromArgb(218, 224, 234);
        internal static readonly Color Ink = Color.FromArgb(28, 38, 57);
        internal static readonly Color Muted = Color.FromArgb(74, 88, 111);
        internal static readonly Color Disabled = Color.FromArgb(99, 111, 130);
        internal static readonly Color Accent = Color.FromArgb(33, 69, 182);
        internal static readonly Color AccentHover = Color.FromArgb(24, 53, 148);
        internal static readonly Color AccentLight = Color.FromArgb(234, 240, 255);
        internal static readonly Color Focus = Color.FromArgb(87, 118, 222);
        internal static readonly Color Good = Color.FromArgb(32, 106, 78);
        internal static readonly Color GoodLight = Color.FromArgb(228, 243, 236);
        internal static readonly Color Notice = Color.FromArgb(138, 67, 34);
        internal static readonly Color NoticeLight = Color.FromArgb(251, 238, 227);

        internal static void Rounded(Graphics graphics, Rectangle rect, int radius, Color fill, Color line)
        {
            if (rect.Width < 2 || rect.Height < 2) return;
            var diameter = Math.Min(Math.Min(rect.Width - 1, rect.Height - 1), 2 * radius);
            var right = rect.Right - 1;
            var bottom = rect.Bottom - 1;
            using (var path = new GraphicsPath())
            {
                path.AddArc(rect.Left, rect.Top, diameter, diameter, 180, 90);
                path.AddArc(right - diameter, rect.Top, diameter, diameter, 270, 90);
                path.AddArc(right - diameter, bottom - diameter, diameter, diameter, 0, 90);
                path.AddArc(rect.Left, bottom - diameter, diameter, diameter, 90, 90);
                path.CloseFigure();
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(fill)) graphics.FillPath(brush, path);
                if (!line.IsEmpty)
                    using (var pen = new Pen(line)) graphics.DrawPath(pen, path);
                graphics.SmoothingMode = SmoothingMode.None;
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        internal static void StyleCaption(IntPtr window)
        {
            const int CaptionColorAttribute = 35;
            const int TextColorAttribute = 36;
            if (SystemInformation.HighContrast) return;
            var caption = ColorTranslator.ToWin32(Surface);
            var text = ColorTranslator.ToWin32(Ink);
            // Windows versions without these attributes keep their native title bar.
            DwmSetWindowAttribute(window, CaptionColorAttribute, ref caption, sizeof(int));
            DwmSetWindowAttribute(window, TextColorAttribute, ref text, sizeof(int));
        }
    }

    internal enum DeskButtonKind { Segment, Plain, Outline, Primary, Tab, Feedback }
    internal enum DeskButtonIcon { None, Chevron, Plus, Send, Paperclip, Dot, Close }

    internal sealed class DeskButton : Button
    {
        private bool hovered;
        private bool selected;
        private string detail = "";

        internal DeskButtonKind Kind { get; }
        internal DeskButtonIcon Glyph { get; }
        internal int LayoutDpi { get; set; } = 96;
        internal Font DetailFont { get; set; }
        internal bool Succeeded { get; set; }
        internal bool Selected
        {
            get => selected;
            set { if (selected != value) { selected = value; Invalidate(); } }
        }
        internal string Detail
        {
            get => detail;
            set { if (detail != value) { detail = value; Invalidate(); } }
        }

        internal DeskButton(string text, DeskButtonKind kind, DeskButtonIcon icon = DeskButtonIcon.None)
        {
            Text = text;
            Kind = kind;
            Glyph = icon;
            AccessibleRole = kind == DeskButtonKind.Tab ? AccessibleRole.PageTab : AccessibleRole.PushButton;
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            Margin = Padding.Empty;
            Padding = Padding.Empty;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        private int Px(int x) => DeskLayout.Scale(x, LayoutDpi);
        private const TextFormatFlags TextFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (Kind == DeskButtonKind.Tab)
            {
                PaintTab(g);
                return;
            }

            g.Clear(Kind == DeskButtonKind.Segment ? DeskColors.Track : BackColor);
            var fill = BackColor;
            var ink = DeskColors.Ink;
            var line = Color.Empty;
            switch (Kind)
            {
                case DeskButtonKind.Segment:
                    fill = Selected ? DeskColors.Paper : DeskColors.Track;
                    ink = Selected ? DeskColors.Accent : DeskColors.Muted;
                    if (Selected) line = DeskColors.Border;
                    break;
                case DeskButtonKind.Outline:
                    fill = Selected ? DeskColors.AccentLight : hovered && Enabled ? DeskColors.Surface : DeskColors.Paper;
                    ink = Selected ? DeskColors.Accent : DeskColors.Ink;
                    line = Selected ? DeskColors.Focus : DeskColors.Border;
                    break;
                case DeskButtonKind.Plain:
                    if (hovered && Enabled) fill = DeskColors.Track;
                    break;
                case DeskButtonKind.Primary:
                    fill = Enabled ? (hovered ? DeskColors.AccentHover : DeskColors.Accent) : DeskColors.Track;
                    ink = DeskColors.Paper;
                    break;
                case DeskButtonKind.Feedback:
                    fill = Succeeded ? DeskColors.GoodLight : DeskColors.NoticeLight;
                    ink = Succeeded ? DeskColors.Good : DeskColors.Notice;
                    if (hovered) line = ink;
                    break;
            }
            if (!Enabled) ink = DeskColors.Disabled;
            if (Focused && ShowFocusCues) line = DeskColors.Focus;
            var face = Rectangle.Inflate(ClientRectangle, -1, -1);
            DeskColors.Rounded(g, face, Px(7), fill, line);

            var inset = Px(Kind == DeskButtonKind.Feedback ? 5 : 8);
            var iconWidth = Glyph == DeskButtonIcon.None ? 0 : Px(Glyph == DeskButtonIcon.Dot ? 9 : 16);
            var gap = iconWidth == 0 || Text.Length == 0 ? 0 : Px(5);
            var available = Math.Max(0, Width - 2 * inset);
            var textWidth = Math.Min(Math.Max(0, available - iconWidth - gap),
                Text.Length == 0 ? 0 : TextRenderer.MeasureText(g, Text, Font, new Size(int.MaxValue, int.MaxValue), TextFlags).Width + Px(2));
            var left = (Width - iconWidth - gap - textWidth) / 2;
            if (Glyph == DeskButtonIcon.Chevron || Glyph == DeskButtonIcon.Close)
            {
                TextRenderer.DrawText(g, Text, Font, new Rectangle(left, 0, textWidth, Height), ink, TextFlags);
                PaintGlyph(g, left + textWidth + gap, iconWidth, ink);
            }
            else
            {
                if (iconWidth > 0) PaintGlyph(g, left, iconWidth, ink);
                if (textWidth > 0)
                    TextRenderer.DrawText(g, Text, Font, new Rectangle(left + iconWidth + gap, 0, textWidth, Height), ink, TextFlags);
            }
        }

        private void PaintTab(Graphics graphics)
        {
            graphics.Clear(Selected ? DeskColors.AccentLight : hovered ? DeskColors.Surface : DeskColors.Paper);
            using (var border = new Pen(DeskColors.Border))
            {
                graphics.DrawLine(border, 0, Height - 1, Width, Height - 1);
                graphics.DrawLine(border, Width - 1, 0, Width - 1, Height - 2);
            }

            var left = Px(16);
            var gap = Px(10);
            var available = Math.Max(0, Width - 2 * left);
            var color = Selected ? DeskColors.Accent : DeskColors.Ink;
            if (Height >= Px(54))
            {
                TextRenderer.DrawText(graphics, Text, Font, new Rectangle(left, Px(5), available, Px(24)), color, TextFlags);
                TextRenderer.DrawText(graphics, Detail, DetailFont ?? Font,
                    new Rectangle(left, Px(27), available, Px(19)), DeskColors.Muted, TextFlags);
            }
            else
            {
                var nameWidth = Math.Min(available,
                    TextRenderer.MeasureText(graphics, Text, Font, new Size(int.MaxValue, int.MaxValue), TextFlags).Width + Px(2));
                TextRenderer.DrawText(graphics, Text, Font, new Rectangle(left, 0, nameWidth, Height - Px(2)), color, TextFlags);
                var detailWidth = Math.Max(0, available - nameWidth - gap);
                if (detailWidth != 0)
                    TextRenderer.DrawText(graphics, Detail, DetailFont ?? Font,
                        new Rectangle(left + nameWidth + gap, 0, detailWidth, Height - Px(2)), DeskColors.Muted, TextFlags);
            }
            if (Selected)
                using (var accent = new SolidBrush(DeskColors.Accent))
                    graphics.FillRectangle(accent, 0, Height - Px(3), Width, Px(3));
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(graphics, Rectangle.Inflate(ClientRectangle, -Px(3), -Px(3)));
        }

        private void PaintGlyph(Graphics g, int left, int width, Color color)
        {
            var x = left + width / 2;
            var y = Height / 2;
            using (var pen = new Pen(color, Math.Max(1, Px(2) * 0.8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                switch (Glyph)
                {
                    case DeskButtonIcon.Chevron:
                        var direction = Selected ? -Px(2) : Px(2);
                        g.DrawLines(pen, new[] { new Point(x - Px(4), y - direction), new Point(x, y + direction), new Point(x + Px(4), y - direction) });
                        break;
                    case DeskButtonIcon.Plus:
                        g.DrawLine(pen, x, y - Px(5), x, y + Px(5));
                        g.DrawLine(pen, x - Px(5), y, x + Px(5), y);
                        break;
                    case DeskButtonIcon.Close:
                        g.DrawLine(pen, x - Px(3), y - Px(3), x + Px(3), y + Px(3));
                        g.DrawLine(pen, x - Px(3), y + Px(3), x + Px(3), y - Px(3));
                        break;
                    case DeskButtonIcon.Send:
                        g.DrawLine(pen, x, y + Px(5), x, y - Px(5));
                        g.DrawLines(pen, new[] { new Point(x - Px(4), y - Px(1)), new Point(x, y - Px(5)), new Point(x + Px(4), y - Px(1)) });
                        break;
                    case DeskButtonIcon.Paperclip:
                        using (var path = new GraphicsPath())
                        {
                            path.AddLine(-1, 4, -1, -4);
                            path.AddBezier(-1, -4, -1, -7, 3, -7, 3, -4);
                            path.AddLine(3, -4, 3, 4);
                            path.AddBezier(3, 4, 3, 9, -4, 9, -4, 4);
                            path.AddLine(-4, 4, -4, -4);
                            var saved = g.Save();
                            g.TranslateTransform(x, y - Px(1));
                            g.RotateTransform(38);
                            g.ScaleTransform(LayoutDpi / 96f, LayoutDpi / 96f);
                            using (var thin = new Pen(color, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                                g.DrawPath(thin, path);
                            g.Restore(saved);
                        }
                        break;
                    case DeskButtonIcon.Dot:
                        using (var brush = new SolidBrush(color))
                            g.FillEllipse(brush, x - Px(3), y - Px(3), Px(6), Px(6));
                        break;
                }
                g.SmoothingMode = SmoothingMode.None;
            }
        }
    }
}
