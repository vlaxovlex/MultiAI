using System;
using System.Drawing;

namespace MultiAI
{
    internal sealed class DeskLayout
    {
        internal Rectangle Toolbar { get; }
        internal Rectangle Tabs { get; }
        internal Rectangle Pages { get; }
        internal Rectangle Footer { get; }
        internal Rectangle ModeGroup { get; }
        internal Rectangle Mode1 { get; }
        internal Rectangle Mode2 { get; }
        internal Rectangle Views { get; }
        internal Rectangle Logs { get; }
        internal Rectangle History { get; }
        internal Rectangle HistoryTabs { get; }
        internal Rectangle NewChat { get; }
        internal Rectangle Editor { get; }
        internal Rectangle Attach { get; }
        internal Rectangle Input { get; }
        internal Rectangle Send { get; }
        internal Rectangle Files { get; }
        internal Rectangle Status { get; }
        internal int Dpi { get; }

        internal DeskLayout(Size size, int dpi, int panes, bool showFiles, bool showFeedback,
            int historyItems, bool hasOlderHistory, int inputLines = 1)
        {
            Dpi = Math.Max(96, dpi);
            var width = size.Width;
            var side = Px(16);
            var buttonY = Px(9);
            var buttonHeight = Px(34);
            var compact = width < Px(520);
            var modeWidth = Px(compact ? 76 : 82);
            var inset = Px(3);
            ModeGroup = new Rectangle(side, buttonY, 2 * modeWidth + 2 * inset, buttonHeight);
            Mode1 = new Rectangle(inset, inset, modeWidth, buttonHeight - 2 * inset);
            Mode2 = new Rectangle(inset + modeWidth, inset, modeWidth, Mode1.Height);
            Views = new Rectangle(ModeGroup.Right + Px(12), buttonY, Px(compact ? 90 : 106), buttonHeight);
            Logs = new Rectangle(Views.Right + Px(7), buttonY, Px(compact ? 45 : 66), buttonHeight);
            var historyWidth = Px(compact ? 94 : 112);
            History = new Rectangle(width - side - historyWidth, buttonY, historyWidth, buttonHeight);

            var toolbarHeight = History.Bottom + Px(9);
            if (historyItems > 0)
            {
                var inlineLeft = Logs.Right + Px(10);
                var inlineWidth = History.Left - Px(10) - inlineLeft;
                var preferredWidth = historyItems * Px(112) + (hasOlderHistory ? Px(64) : 0);
                var secondRow = inlineWidth < preferredWidth;
                var rowWidth = secondRow ? width - 2 * side : inlineWidth;
                HistoryTabs = new Rectangle(secondRow ? side : inlineLeft,
                    secondRow ? History.Bottom + Px(5) : buttonY,
                    Math.Min(rowWidth, historyItems * Px(172) + (hasOlderHistory ? Px(64) : 0)), buttonHeight);
                toolbarHeight = HistoryTabs.Bottom + Px(9);
            }
            var tabsHeight = Px(width / panes < Px(205) ? 54 : 43);
            var cardHeight = Px(46 + 21 * (Math.Min(4, Math.Max(1, inputLines)) - 1));
            var footerPad = Px(9);
            var footerHeight = cardHeight + 2 * footerPad + (showFiles ? Px(26) : 0) + (showFeedback ? Px(26) : 0);
            var footerTop = Math.Max(toolbarHeight + tabsHeight, size.Height - footerHeight);
            Toolbar = new Rectangle(0, 0, width, toolbarHeight);
            Tabs = new Rectangle(0, toolbarHeight, width, tabsHeight);
            Pages = new Rectangle(0, Tabs.Bottom, width, footerTop - Tabs.Bottom);
            Footer = new Rectangle(0, footerTop, width, footerHeight);

            var newChatWidth = Px(compact ? 130 : 150);
            var composerWidth = Math.Min(Px(820) + newChatWidth + Px(10), width - 2 * side);
            var composerLeft = (width - composerWidth) / 2;
            NewChat = new Rectangle(composerLeft, footerPad + (cardHeight - buttonHeight) / 2, newChatWidth, buttonHeight);
            var editorLeft = NewChat.Right + Px(10);
            var cardWidth = composerLeft + composerWidth - editorLeft;
            Editor = new Rectangle(editorLeft, footerPad, cardWidth, cardHeight);
            var sendSize = Px(34);
            Send = new Rectangle(Math.Max(0, cardWidth - sendSize - Px(6)), (cardHeight - sendSize) / 2, sendSize, sendSize);
            Attach = new Rectangle(Px(6), Send.Top, sendSize, sendSize);
            var inputLeft = Attach.Right + Px(6);
            Input = new Rectangle(inputLeft, Px(6), Math.Max(0, Send.Left - inputLeft - Px(6)), cardHeight - 2 * Px(6));
            Files = new Rectangle(composerLeft, Editor.Bottom + Px(5), composerWidth, showFiles ? Px(23) : 0);
            Status = new Rectangle(composerLeft, Files.Top + (showFiles ? Px(26) : 0), composerWidth, showFeedback ? Px(23) : 0);
        }

        internal Rectangle HistoryItem(int index, int count, bool hasOlderHistory)
        {
            var available = HistoryTabs.Width - (hasOlderHistory ? Px(64) : 0);
            var left = available * index / count;
            var width = available * (index + 1) / count - left;
            return new Rectangle(HistoryTabs.Left + left, HistoryTabs.Top, width - Px(5), HistoryTabs.Height);
        }

        internal Rectangle MoreHistory => new Rectangle(HistoryTabs.Right - Px(64), HistoryTabs.Top, Px(64), HistoryTabs.Height);

        internal Rectangle StatusItem(int index)
        {
            var width = Px(96);
            var gap = Px(5);
            return new Rectangle(Status.Left + index * (width + gap), Status.Top, width, Status.Height);
        }

        internal static Rectangle CenterInput(Rectangle area, int lineHeight, bool multipleLines)
        {
            if (multipleLines || lineHeight >= area.Height) return area;
            return new Rectangle(area.Left, area.Top + (area.Height - lineHeight) / 2, area.Width, lineHeight);
        }

        internal int VisibleFiles(int count)
        {
            var slots = Math.Min(4, Files.Width / Px(152));
            return count <= slots ? count : Math.Max(0, Math.Min(slots, (Files.Width - Px(72)) / Px(152)));
        }

        internal Rectangle FileItem(int index) =>
            new Rectangle(Files.Left + index * Px(152), Files.Top, Px(146), Files.Height);

        internal Rectangle MoreFiles(int index) =>
            new Rectangle(Files.Left + index * Px(152), Files.Top, Px(72), Files.Height);

        internal int Px(int value) => Scale(value, Dpi);
        internal static int Scale(int value, int dpi) => (value * Math.Max(96, dpi) + 48) / 96;
    }
}
