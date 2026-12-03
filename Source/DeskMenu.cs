using System;
using System.Drawing;
using System.Windows.Forms;

namespace MultiAI
{
    internal sealed class DeskMenuItem : ToolStripMenuItem
    {
        internal string TrailingMark { get; }
        private Size menuSize;

        internal DeskMenuItem(string text, string trailingMark = "") : base(text)
        {
            TrailingMark = trailingMark;
            AutoSize = false;
            Margin = Padding.Empty;
        }

        internal void SetMenuSize(Size size) => Size = menuSize = size;

        public override Size GetPreferredSize(Size proposedSize) =>
            menuSize.IsEmpty ? base.GetPreferredSize(proposedSize) : menuSize;
    }

    internal sealed class DeskMenu : ContextMenuStrip
    {
        private readonly DeskMenuRenderer painter = new DeskMenuRenderer();
        private readonly int logicalWidth;

        internal DeskMenu(int width)
        {
            logicalWidth = width;
            Renderer = painter;
            ShowImageMargin = ShowCheckMargin = false;
            ShowItemToolTips = true;
            BackColor = DeskColors.Paper;
        }

        internal void Prepare(int dpi, Font font)
        {
            painter.Dpi = dpi;
            painter.LabelFont = font;
            var pad = DeskLayout.Scale(5, dpi);
            Padding = new Padding(pad);
            var itemSize = new Size(DeskLayout.Scale(logicalWidth, dpi), DeskLayout.Scale(32, dpi));
            foreach (DeskMenuItem item in Items) item.SetMenuSize(itemSize);
        }

        private sealed class DeskMenuRenderer : ToolStripProfessionalRenderer
        {
            internal int Dpi = 96;
            internal Font LabelFont;
            private int Px(int size) => DeskLayout.Scale(size, Dpi);

            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                using (var fill = new SolidBrush(DeskColors.Paper)) e.Graphics.FillRectangle(fill, e.AffectedBounds);
            }

            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                using (var border = new Pen(DeskColors.Border))
                    e.Graphics.DrawRectangle(border, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected || !e.Item.Enabled) return;
                DeskColors.Rounded(e.Graphics, new Rectangle(0, 0, e.Item.Width, e.Item.Height),
                    Px(6), DeskColors.AccentLight, Color.Empty);
            }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                if (!(e.Item is DeskMenuItem item))
                {
                    base.OnRenderItemText(e);
                    return;
                }
                const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
                var ink = item.Enabled ? DeskColors.Ink : DeskColors.Disabled;
                var marked = item.Checked ? "✓" : item.TrailingMark;
                var right = marked.Length == 0 ? Px(10) : Px(34);
                TextRenderer.DrawText(e.Graphics, item.Text, LabelFont ?? e.TextFont,
                    new Rectangle(Px(10), 0, item.Width - Px(10) - right, item.Height), ink, flags);
                if (marked.Length > 0)
                    TextRenderer.DrawText(e.Graphics, marked, LabelFont ?? e.TextFont,
                        new Rectangle(item.Width - Px(30), 0, Px(20), item.Height),
                        item.Checked ? DeskColors.Accent : DeskColors.Muted, flags | TextFormatFlags.HorizontalCenter);
            }
        }
    }
}
