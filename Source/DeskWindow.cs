using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace MultiAI
{
    internal sealed class DeskWindow : Form, IMessageFilter
    {
        private const int RecentHistoryLimit = 5;
        private readonly Panel toolbar = new Panel { BackColor = DeskColors.Paper };
        private readonly Panel modeGroup = new Panel { BackColor = DeskColors.Track };
        private readonly Panel tabs = new Panel { BackColor = DeskColors.Paper };
        private readonly Panel columns = new Panel { BackColor = DeskColors.Paper };
        private readonly Panel footer = new Panel { BackColor = DeskColors.Surface };
        private readonly Panel editor = new Panel { BackColor = DeskColors.Paper };
        private readonly TextBox prompt = new TextBox();
        private readonly Label placeholder = new Label();
        private readonly Label status = new Label();
        private readonly DeskMenu tabMenu = new DeskMenu(156);
        private readonly DeskMenu historyMenu = new DeskMenu(324);
        private readonly DeskMenu fileMenu = new DeskMenu(300);
        private readonly DeskMenu deliveryMenu = new DeskMenu(300);
        private readonly DeskButton mode1 = new DeskButton("Режим 1", DeskButtonKind.Segment);
        private readonly DeskButton mode2 = new DeskButton("Режим 2", DeskButtonKind.Segment);
        private readonly DeskButton tabMenuButton = new DeskButton("Вкладки", DeskButtonKind.Plain, DeskButtonIcon.Chevron);
        private readonly DeskButton historyButton = new DeskButton("История", DeskButtonKind.Outline, DeskButtonIcon.Chevron);
        private readonly DeskButton moreHistory = new DeskButton("Ещё", DeskButtonKind.Plain, DeskButtonIcon.Chevron);
        private readonly DeskButton[] historyTabs = new DeskButton[RecentHistoryLimit];
        private HistoryEntry[] recentHistory = Array.Empty<HistoryEntry>();
        private bool historyExpanded = true;
        private readonly DeskButton logs = new DeskButton("Логи", DeskButtonKind.Plain);
        private readonly DiagnosticLog diagnostics = new DiagnosticLog();
        private readonly DeskButton fresh = new DeskButton("Новый диалог", DeskButtonKind.Outline, DeskButtonIcon.Plus);
        private readonly DeskButton attach = new DeskButton("", DeskButtonKind.Plain, DeskButtonIcon.Paperclip);
        private readonly DeskButton send = new DeskButton("", DeskButtonKind.Primary, DeskButtonIcon.Send);
        private readonly DeskButton fileSummary = new DeskButton("", DeskButtonKind.Plain, DeskButtonIcon.Chevron);
        private readonly List<string> files = new List<string>();
        private readonly List<DeskButton> fileChips = new List<DeskButton>();
        private int visibleFiles;
        private readonly Dictionary<ModelPane, DeskButton> resultButtons = new Dictionary<ModelPane, DeskButton>();
        private readonly Dictionary<ModelPane, string> messages = new Dictionary<ModelPane, string>();
        private readonly HashSet<ModelPane> dispatchedPanes = new HashSet<ModelPane>();
        private readonly HashSet<ModelPane> retryCurrent = new HashSet<ModelPane>();
        private int draftRevision;
        private string pendingText;
        private string[] pendingFiles = Array.Empty<string>();
        private bool clearingSentText;
        private readonly ModelPane[] panes;
        private readonly HashSet<ModelPane> shown;
        private readonly Dictionary<ModelPane, DeskButton> tabButtons = new Dictionary<ModelPane, DeskButton>();
        private readonly Dictionary<ModelPane, HistoryEntry> pendingLinks = new Dictionary<ModelPane, HistoryEntry>();
        private readonly Dictionary<ModelPane, Preset> panePresets = new Dictionary<ModelPane, Preset>();
        private readonly HistoryStore store;
        private readonly DeskSessionStore sessionStore;
        private readonly ToolTip tips = new ToolTip();
        private Font normalFont;
        private Font strongFont;
        private Font smallFont;
        private ModelPane active;
        private string mode = "1";
        private string lastUsedMode = "1";
        private int chromeDpi;
        private bool chromeReady;
        private bool layingOut;
        private bool busy = true;
        private bool ready;
        private bool capturingSession;
        private bool closePrepared;

        internal DeskWindow(Provider[] services, HistoryStore store, DeskSessionStore sessionStore)
        {
            this.store = store;
            this.sessionStore = sessionStore;
            using (var icon = Assembly.GetExecutingAssembly().GetManifestResourceStream("MultiAI.app.ico"))
                Icon = new Icon(icon);
            Text = "Multi AI Desk";
            AutoScaleMode = AutoScaleMode.None;
            MinimumSize = new Size(460, 380);
            WindowState = FormWindowState.Maximized;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = DeskColors.Paper;
            ForeColor = DeskColors.Ink;

            panes = services.Select(service => new ModelPane(service, diagnostics)).ToArray();
            var session = sessionStore.Read();
            if (session?.mode == "2") mode = lastUsedMode = "2";
            var savedPanes = panes.Where(pane => session?.shown?.Contains(pane.Service.Id) == true).ToArray();
            shown = new HashSet<ModelPane>(savedPanes.Length >= 2 ? savedPanes : panes.Where(pane => pane.Service.Id != "claude"));
            active = panes.First(shown.Contains);
            foreach (var pane in panes)
            {
                if (session?.presets != null && session.presets.TryGetValue(pane.Service.Id, out var preset) &&
                    !string.IsNullOrWhiteSpace(preset?.model)) panePresets.Add(pane, preset);
                pane.RecoveryStatusChanged += ShowRecoveryStatus;
            }
            diagnostics.Add("start");
            BuildUi();
            chromeReady = true;
            DrawTabs();
            DrawHistory();
            SetBusy(true);
            ShowStatus("Открываю вкладки…");
            Shown += async (_, __) => { Application.AddMessageFilter(this); Arrange(); await Initialize(); };
            DpiChanged += (_, __) => BeginInvoke(new Action(Arrange));
            HandleCreated += (_, __) => DeskColors.StyleCaption(Handle);
            FormClosed += (_, __) =>
            {
                chromeReady = false;
                tabMenu.Dispose();
                historyMenu.Dispose();
                fileMenu.Dispose();
                deliveryMenu.Dispose();
                tips.Dispose();
                Application.RemoveMessageFilter(this);
            };
            Disposed += (_, __) => { normalFont?.Dispose(); strongFont?.Dispose(); smallFont?.Dispose(); };
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            if (e.CloseReason == CloseReason.UserClosing && !closePrepared && (capturingSession || ready && !busy))
            {
                e.Cancel = true;
                if (capturingSession) return;
                capturingSession = true;
                SetBusy(true);
                BeginInvoke(new Action(async () => await CaptureSessionAndClose()));
                return;
            }

            try
            {
                sessionStore.Save(new DeskSession
                {
                    mode = mode,
                    shown = panes.Where(shown.Contains).Select(pane => pane.Service.Id).ToArray(),
                    presets = panePresets.ToDictionary(item => item.Key.Service.Id, item => item.Value)
                });
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                diagnostics.Add("session-save-failed", details: new { type = error.GetType().Name });
            }
        }

        private async Task CaptureSessionAndClose()
        {
            var visible = panes.Where(shown.Contains).ToArray();
            var selections = await Task.WhenAll(visible.Select(pane => pane.ReadCurrentSelection(PresetFor(pane))));
            if (IsDisposed || Disposing) return;
            for (var i = 0; i < visible.Length; i++)
                if (selections[i] != null) panePresets[visible[i]] = selections[i];
            closePrepared = true;
            Close();
        }

        private void BuildUi()
        {
            SuspendLayout();
            Controls.AddRange(new Control[] { toolbar, tabs, columns, footer });
            toolbar.Controls.AddRange(new Control[] { modeGroup, tabMenuButton, logs, historyButton });
            for (var i = 0; i < historyTabs.Length; i++)
            {
                var button = new DeskButton("", DeskButtonKind.Outline) { Visible = false, AccessibleRole = AccessibleRole.PageTab };
                button.Click += async (_, __) => await Open((HistoryEntry)button.Tag);
                historyTabs[i] = button;
                toolbar.Controls.Add(button);
            }
            toolbar.Controls.Add(moreHistory);
            modeGroup.Controls.AddRange(new Control[] { mode1, mode2 });
            mode1.Click += async (_, __) => await ChangeMode("1");
            mode2.Click += async (_, __) => await ChangeMode("2");
            tabMenuButton.Click += (_, __) => OpenTabsMenu();
            historyButton.Click += (_, __) =>
            {
                historyExpanded = !historyExpanded;
                DrawHistory();
            };
            moreHistory.Click += (_, __) => OpenHistoryMenu();
            fresh.Click += async (_, __) => await Open(null);
            logs.Click += (_, __) => SaveLogs();
            tips.SetToolTip(logs, "Сохранить отчёт для диагностики");
            tips.SetToolTip(tabMenuButton, "Выбрать две или три модели");
            toolbar.Paint += (_, e) => DrawRule(e.Graphics, toolbar, toolbar.ClientSize.Height - 1);
            footer.Paint += (_, e) => DrawRule(e.Graphics, footer, 0);
            modeGroup.Paint += (_, e) =>
            {
                e.Graphics.Clear(toolbar.BackColor);
                DeskColors.Rounded(e.Graphics, modeGroup.ClientRectangle, DeskLayout.Scale(8, chromeDpi), DeskColors.Track, Color.Empty);
            };

            foreach (var pane in panes)
            {
                var tab = new DeskButton(pane.Service.Name, DeskButtonKind.Tab);
                tab.Click += (_, __) => SetActive(pane, true);
                tabButtons.Add(pane, tab);
                tabs.Controls.Add(tab);
                columns.Controls.Add(pane);
                pane.Activated += (_, __) => SetActive(pane, false);
                pane.PageAddressChanged += (_, __) => CaptureLink(pane);

                var result = new DeskButton(pane.Service.Name, DeskButtonKind.Feedback, DeskButtonIcon.Dot) { Visible = false };
                result.Click += (_, __) => OpenDeliveryDetails(pane, result);
                resultButtons.Add(pane, result);
                footer.Controls.Add(result);
            }

            footer.Controls.AddRange(new Control[] { fresh, editor, fileSummary, status });
            for (var index = 0; index < 4; index++)
            {
                var slot = index;
                var chip = new DeskButton("", DeskButtonKind.Outline, DeskButtonIcon.Close) { Visible = false };
                chip.Click += (_, __) =>
                {
                    if (slot < files.Count) RemoveFile(files[slot]);
                };
                fileChips.Add(chip);
                footer.Controls.Add(chip);
            }
            editor.Controls.AddRange(new Control[] { attach, prompt, placeholder, send });
            editor.Paint += (_, e) =>
            {
                e.Graphics.Clear(footer.BackColor);
                DeskColors.Rounded(e.Graphics, editor.ClientRectangle, DeskLayout.Scale(11, chromeDpi),
                    DeskColors.Paper, prompt.Focused ? DeskColors.Focus : DeskColors.Border);
            };
            prompt.Multiline = true;
            prompt.AcceptsReturn = true;
            prompt.MaxLength = 60000;
            prompt.BorderStyle = BorderStyle.None;
            prompt.BackColor = DeskColors.Paper;
            prompt.ForeColor = DeskColors.Ink;
            prompt.AccessibleName = "Общий запрос";
            prompt.TextChanged += (_, __) => { if (!clearingSentText) DraftChanged(); };
            prompt.GotFocus += (_, __) => UpdatePrompt();
            prompt.LostFocus += (_, __) => UpdatePrompt();

            placeholder.AutoSize = false;
            placeholder.Text = "Общий запрос";
            placeholder.TextAlign = ContentAlignment.MiddleLeft;
            placeholder.ForeColor = DeskColors.Muted;
            placeholder.Click += (_, __) => prompt.Focus();
            placeholder.BringToFront();
            RegisterFileDrop(editor);
            RegisterFileDrop(prompt);
            RegisterFileDrop(placeholder);
            status.AutoEllipsis = true;
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.ForeColor = DeskColors.Muted;
            attach.AccessibleName = "Прикрепить файлы к общему запросу";
            attach.Click += (_, __) => PickFiles();
            fileSummary.Click += (_, __) => OpenFilesMenu();
            send.Click += async (_, __) => await Send();
            tips.SetToolTip(attach, "Прикрепить файлы к общему запросу");
            tips.SetToolTip(moreHistory, "Показать остальные диалоги");
            ResumeLayout(false);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            Arrange();
        }

        private void Arrange()
        {
            if (!chromeReady || layingOut || IsDisposed) return;
            layingOut = true;
            try
            {
                var feedback = status.Text.Length > 0 || messages.Count > 0;
                var historyCount = historyExpanded ? recentHistory.Length : 0;
                var hasOlderHistory = historyCount > 0 && store.Entries.Count > historyCount;
                var layout = new DeskLayout(ClientSize, DeviceDpi, shown.Count, files.Count > 0, feedback, historyCount, hasOlderHistory);
                if (chromeDpi != layout.Dpi) ApplyTypography(layout);
                prompt.Width = layout.Input.Width;
                var inputLines = InputLineCount();
                if (inputLines > 1)
                    layout = new DeskLayout(ClientSize, DeviceDpi, shown.Count, files.Count > 0, feedback, historyCount, hasOlderHistory, inputLines);
                toolbar.Bounds = layout.Toolbar;
                tabs.Bounds = layout.Tabs;
                columns.Bounds = layout.Pages;
                footer.Bounds = layout.Footer;
                modeGroup.Bounds = layout.ModeGroup;
                mode1.Bounds = layout.Mode1;
                mode2.Bounds = layout.Mode2;
                tabMenuButton.Bounds = layout.Views;
                logs.Bounds = layout.Logs;
                historyButton.Bounds = layout.History;
                for (var i = 0; i < historyTabs.Length; i++)
                {
                    historyTabs[i].Visible = i < historyCount;
                    if (i < historyCount) historyTabs[i].Bounds = layout.HistoryItem(i, historyCount, hasOlderHistory);
                }
                moreHistory.Visible = hasOlderHistory;
                if (hasOlderHistory) moreHistory.Bounds = layout.MoreHistory;
                fresh.Bounds = layout.NewChat;
                editor.Bounds = layout.Editor;
                attach.Bounds = layout.Attach;
                placeholder.Bounds = layout.Input;
                prompt.Bounds = DeskLayout.CenterInput(layout.Input, prompt.PreferredHeight, inputLines > 1);
                send.Bounds = layout.Send;
                status.Bounds = layout.Status;
                status.Visible = status.Text.Length > 0;
                visibleFiles = layout.VisibleFiles(files.Count);
                for (var i = 0; i < fileChips.Count; i++)
                {
                    var chip = fileChips[i];
                    chip.Visible = i < visibleFiles;
                    chip.Enabled = ready && !busy;
                    if (i >= visibleFiles) continue;
                    chip.Bounds = layout.FileItem(i);
                    var name = Path.GetFileName(files[i]);
                    if (chip.Text == name) continue;
                    chip.Text = name;
                    chip.AccessibleName = "Убрать " + name;
                    tips.SetToolTip(chip, chip.AccessibleName);
                }
                fileSummary.Bounds = layout.MoreFiles(visibleFiles);
                var hiddenFiles = files.Count - visibleFiles;
                fileSummary.Visible = hiddenFiles > 0;
                fileSummary.Text = "+" + hiddenFiles;
                fileSummary.AccessibleName = "Остальные вложения: " + hiddenFiles;
                var resultIndex = 0;
                foreach (var pane in panes)
                {
                    var button = resultButtons[pane];
                    var visible = status.Text.Length == 0 && shown.Contains(pane) && messages.ContainsKey(pane);
                    button.Visible = visible;
                    if (visible) button.Bounds = layout.StatusItem(resultIndex++);
                }
                LayoutColumns();
            }
            finally { layingOut = false; }
        }

        private int InputLineCount()
        {
            var text = prompt.Text;
            if (text.Length == 0) return 1;
            var lines = 1;
            for (var i = 0; i < text.Length && lines < 4; i++)
                if (text[i] == '\n') lines++;
            if (prompt.IsHandleCreated) lines = Math.Max(lines, 1 + prompt.GetLineFromCharIndex(text.Length));
            return lines;
        }

        private void ApplyTypography(DeskLayout layout)
        {
            chromeDpi = layout.Dpi;
            foreach (var menu in new[] { tabMenu, historyMenu, fileMenu, deliveryMenu })
                if (menu.Visible) menu.Close();
            var oldNormal = normalFont;
            var oldStrong = strongFont;
            var oldSmall = smallFont;
            normalFont = new Font("Segoe UI", layout.Px(14), FontStyle.Regular, GraphicsUnit.Pixel);
            strongFont = new Font("Segoe UI", layout.Px(14), FontStyle.Bold, GraphicsUnit.Pixel);
            smallFont = new Font("Segoe UI", layout.Px(12), FontStyle.Regular, GraphicsUnit.Pixel);
            foreach (var button in new[] { mode1, mode2, tabMenuButton, logs, historyButton, moreHistory, fresh, attach, send, fileSummary }
                .Concat(historyTabs).Concat(tabButtons.Values).Concat(resultButtons.Values).Concat(fileChips))
            {
                button.LayoutDpi = chromeDpi;
                button.Font = strongFont;
                button.DetailFont = smallFont;
            }
            prompt.Font = placeholder.Font = normalFont;
            status.Font = fileSummary.Font = smallFont;
            foreach (var button in resultButtons.Values.Concat(fileChips)) button.Font = smallFont;
            MinimumSize = new Size(layout.Px(460), layout.Px(380));
            oldNormal?.Dispose();
            oldStrong?.Dispose();
            oldSmall?.Dispose();
        }

        private void UpdatePrompt()
        {
            if (!chromeReady || Disposing || IsDisposed) return;
            placeholder.Visible = string.IsNullOrEmpty(prompt.Text) && !prompt.Focused;
            send.Enabled = ready && !busy && HasDraft && shown.Any(pane => !dispatchedPanes.Contains(pane));
            send.AccessibleName = pendingText == null ? "Отправить во все открытые вкладки" : "Повторить отправку в оставшиеся вкладки";
            var fileHint = pendingFiles.Length == 0 ? "" : " (файлов: " + pendingFiles.Length + ")";
            tips.SetToolTip(send, send.AccessibleName + fileHint + " · Enter");
            editor.Invalidate();
            Arrange();
        }

        public bool PreFilterMessage(ref Message message)
        {
            const int KeyDown = 0x100;
            if (message.Msg != KeyDown || !prompt.Focused || message.HWnd != prompt.Handle ||
                (Keys)message.WParam.ToInt32() != Keys.Enter) return false;

            var modifiers = ModifierKeys;
            if (modifiers == Keys.Control)
            {
                if (prompt.TextLength - prompt.SelectionLength + Environment.NewLine.Length <= prompt.MaxLength)
                    prompt.SelectedText = Environment.NewLine;
                return true;
            }
            if (modifiers != Keys.None) return false;

            var repeated = (message.LParam.ToInt64() & (1L << 30)) != 0;
            if (send.Enabled && !repeated)
            {
                diagnostics.Add("composer-enter");
                BeginInvoke(new Action(() => { if (prompt.Focused) _ = Send(); }));
            }
            return true;
        }

        private static void DrawRule(Graphics g, Control parent, int y)
        {
            using (var pen = new Pen(DeskColors.Border)) g.DrawLine(pen, 0, y, parent.ClientSize.Width, y);
        }

        private async Task Initialize()
        {
            try
            {
                var profile = System.IO.Path.Combine(Workspace.DirectoryPath, "webview");
                var environment = await CoreWebView2Environment.CreateAsync(null, profile, Program.RuntimeOptions());
                diagnostics.Add("webview-ready", details: new { version = environment.BrowserVersionString });
                await Task.WhenAll(panes.Select(pane => pane.Initialize(environment, pane.Service.Home, shown.Contains(pane))));
                if (IsDisposed) return;
                ready = true;
                await Apply(null);
            }
            catch (Exception e)
            {
                diagnostics.Add("startup-failed", details: new { type = e.GetType().Name });
                if (!IsDisposed) ShowStatus("Ошибка запуска: " + e.Message);
            }
        }

        private void LayoutColumns()
        {
            var ordered = panes.Where(shown.Contains).ToArray();
            for (var i = 0; i < ordered.Length; i++)
            {
                var pane = ordered[i];
                tabButtons[pane].Bounds = Workspace.Column(tabs.ClientSize.Width, tabs.ClientSize.Height, i, ordered.Length);
                pane.Bounds = Workspace.Column(columns.ClientSize.Width, columns.ClientSize.Height, i, ordered.Length);
            }
        }

        private void DrawTabs()
        {
            foreach (var pane in panes)
            {
                var visible = shown.Contains(pane);
                var tab = tabButtons[pane];
                pane.Visible = tab.Visible = visible;
                var preset = PresetFor(pane);
                tab.Detail = preset.label ?? preset.model;
                tab.Selected = pane == active;
                tab.AccessibleName = pane.Service.Name + " · " + tab.Detail;
                tips.SetToolTip(tab, tab.AccessibleName);
            }
            mode1.Selected = mode == "1";
            mode2.Selected = mode == "2";
            Arrange();
        }

        private Preset PresetFor(ModelPane pane)
        {
            var service = pane.Service;
            if (!panePresets.TryGetValue(pane, out var saved)) return service.Modes[mode];
            if (service.Id == "claude" && string.Equals(saved.model, "Opus 5.5", StringComparison.OrdinalIgnoreCase))
                return service.Modes.Values.FirstOrDefault(preset => preset.level == saved.level) ?? service.Modes[mode];
            if (service.Id != "chatgpt") return saved;

            var current = service.Modes.Values.FirstOrDefault(preset =>
                string.Equals(preset.model, saved.model, StringComparison.OrdinalIgnoreCase));
            if (current != null) return current;
            if (string.Equals(saved.model, "GPT-6.2 Astra", StringComparison.OrdinalIgnoreCase)) return service.Modes["2"];
            return service.Modes[mode];
        }

        private void SetActive(ModelPane pane, bool focus)
        {
            if (active != pane)
            {
                active = pane;
                DrawTabs();
            }
            if (focus) pane.FocusContent();
        }

        private void OpenTabsMenu()
        {
            ClearMenu(tabMenu);
            foreach (var pane in panes)
            {
                var item = new DeskMenuItem(pane.Service.Name) { Checked = shown.Contains(pane) };
                item.Click += async (_, __) =>
                {
                    if (shown.Contains(pane) && shown.Count == 2)
                    {
                        ShowStatus("Чтобы сменить пару, включите третий сервис и скройте один из текущих.");
                        return;
                    }
                    var opened = !shown.Remove(pane);
                    if (opened) shown.Add(pane);
                    if (!shown.Contains(active)) active = panes.First(shown.Contains);
                    DrawTabs();
                    UpdatePrompt();
                    if (opened) await Apply(null, pane);
                };
                tabMenu.Items.Add(item);
            }
            ShowMenu(tabMenu, tabMenuButton, ToolStripDropDownDirection.BelowRight);
        }

        private void DrawHistory()
        {
            recentHistory = store.Entries.Take(RecentHistoryLimit).ToArray();
            if (store.Current != null && recentHistory.Length == RecentHistoryLimit && !recentHistory.Contains(store.Current))
                recentHistory[recentHistory.Length - 1] = store.Current;
            for (var i = 0; i < recentHistory.Length; i++)
            {
                var entry = recentHistory[i];
                var button = historyTabs[i];
                var title = string.IsNullOrWhiteSpace(entry.title) ? "Диалог" : entry.title;
                button.Tag = entry;
                button.Text = title;
                button.AccessibleName = title;
                button.Selected = entry == store.Current;
                tips.SetToolTip(button, title);
            }
            historyButton.Selected = historyExpanded;
            historyButton.AccessibleName = historyExpanded ? "Свернуть недавние диалоги" : "Показать недавние диалоги";
            tips.SetToolTip(historyButton, historyButton.AccessibleName);
            historyButton.Enabled = recentHistory.Length > 0;
            Arrange();
        }

        private void OpenHistoryMenu()
        {
            ClearMenu(historyMenu);
            foreach (var entry in store.Entries.Except(recentHistory))
            {
                var title = string.IsNullOrWhiteSpace(entry.title) ? "Диалог" : entry.title;
                var display = title.Length > 56 ? title.Substring(0, 55).TrimEnd() + "…" : title;
                var item = new DeskMenuItem(display)
                {
                    Checked = entry == store.Current,
                    ToolTipText = title,
                    AccessibleName = title
                };
                item.Click += async (_, __) => await Open(entry);
                historyMenu.Items.Add(item);
            }
            if (historyMenu.Items.Count > 0)
                ShowMenu(historyMenu, moreHistory, ToolStripDropDownDirection.BelowLeft);
        }

        private void ShowMenu(DeskMenu menu, Control anchor, ToolStripDropDownDirection direction)
        {
            menu.Prepare(chromeDpi, normalFont);
            var left = direction == ToolStripDropDownDirection.BelowLeft ? anchor.Width : 0;
            var top = direction == ToolStripDropDownDirection.AboveRight
                ? -DeskLayout.Scale(4, chromeDpi) : anchor.Height + DeskLayout.Scale(4, chromeDpi);
            menu.Show(anchor, new Point(left, top), direction);
        }

        private void SaveLogs()
        {
            using (var dialog = new SaveFileDialog
            {
                Title = "Сохранить логи Multi AI Desk", Filter = "Отчёт JSON (*.json)|*.json",
                FileName = "multiai-logs-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json",
                RestoreDirectory = true
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    diagnostics.Save(dialog.FileName);
                    tips.Show("Логи сохранены", logs, 0, logs.Height, 3500);
                }
                catch (Exception e)
                {
                    tips.Show("Не удалось сохранить логи: " + e.Message, logs, 0, logs.Height, 6000);
                }
            }
        }

        private void PickFiles()
        {
            if (!ready || busy) return;
            diagnostics.Add("file-picker-opened");
            try
            {
                using (var picker = new OpenFileDialog
                {
                    Multiselect = true, CheckFileExists = true, RestoreDirectory = true,
                    Title = "Файлы для открытых моделей", Filter = "Все файлы (*.*)|*.*"
                })
                {
                    if (picker.ShowDialog(this) == DialogResult.OK && !IsDisposed)
                        AddFiles(picker.FileNames, "picker");
                    else diagnostics.Add("file-picker-cancelled");
                }
            }
            catch (Exception e)
            {
                diagnostics.Add("file-picker-failed", details: new { type = e.GetType().Name });
                ShowStatus("Не удалось открыть выбор файлов. Перетащите файлы в общее поле.", true);
            }
        }

        private void RegisterFileDrop(Control control)
        {
            control.AllowDrop = true;
            control.DragEnter += (_, e) => e.Effect = ready && !busy && e.Data.GetDataPresent(DataFormats.FileDrop)
                ? DragDropEffects.Copy : DragDropEffects.None;
            control.DragDrop += (_, e) =>
            {
                if (ready && !busy && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
                    AddFiles(paths, "drop");
            };
        }

        private void AddFiles(string[] paths, string source)
        {
            var before = files.Count;
            foreach (var path in paths)
                if (File.Exists(path) && !files.Contains(path, StringComparer.OrdinalIgnoreCase)) files.Add(path);
            diagnostics.Add("files-selected", details: new { source, selected = paths.Length, added = files.Count - before, count = files.Count });
            if (files.Count == 0)
            {
                ShowStatus("В черновике нет доступных файлов.", true);
                return;
            }
            if (files.Count != before) DraftChanged();
            prompt.Focus();
        }

        private void OpenFilesMenu()
        {
            ClearMenu(fileMenu);
            foreach (var path in files.Skip(visibleFiles))
            {
                var name = Path.GetFileName(path);
                var item = new DeskMenuItem(name, "×")
                {
                    AccessibleName = "Убрать " + name, ToolTipText = "Убрать " + name
                };
                item.Click += (_, __) => RemoveFile(path);
                fileMenu.Items.Add(item);
            }
            if (fileMenu.Items.Count > 0) ShowMenu(fileMenu, fileSummary, ToolStripDropDownDirection.AboveRight);
        }

        private void RemoveFile(string path)
        {
            if (busy || !files.Remove(path)) return;
            diagnostics.Add("file-removed", details: new { remaining = files.Count });
            DraftChanged();
        }

        private void DraftChanged()
        {
            draftRevision++;
            pendingText = null;
            pendingFiles = Array.Empty<string>();
            dispatchedPanes.Clear();
            retryCurrent.Clear();
            if (!busy) ShowStatus("");
            UpdatePrompt();
        }

        private static void ClearMenu(ContextMenuStrip menu)
        {
            while (menu.Items.Count > 0)
            {
                var old = menu.Items[0];
                menu.Items.RemoveAt(0);
                old.Dispose();
            }
        }

        private void SetBusy(bool value)
        {
            busy = value;
            foreach (var control in new Control[] { mode1, mode2, moreHistory, fresh, tabMenuButton, attach, fileSummary }.Concat(historyTabs))
                control.Enabled = ready && !busy;
            UpdatePrompt();
        }

        private void OpenDeliveryDetails(ModelPane pane, Control anchor)
        {
            if (!messages.TryGetValue(pane, out var message)) return;
            if (!busy && HasDraft && retryCurrent.Contains(pane) && !dispatchedPanes.Contains(pane))
            {
                ClearMenu(deliveryMenu);
                var action = new DeskMenuItem("Отправить текущей моделью");
                action.AccessibleName = "Отправить только в " + pane.Service.Name + " текущей моделью";
                action.ToolTipText = message;
                action.Click += async (_, __) =>
                {
                    if (!busy && ready && shown.Contains(pane) && HasDraft && retryCurrent.Contains(pane))
                        await Apply(pendingText ?? prompt.Text, pane, true);
                };
                deliveryMenu.Items.Add(action);
                ShowMenu(deliveryMenu, anchor, ToolStripDropDownDirection.AboveRight);
            }
            else
                tips.Show(message, anchor, 0, -DeskLayout.Scale(34, chromeDpi), 7000);
        }

        private void ShowStatus(string message, bool keepResults = false)
        {
            if (!keepResults)
            {
                messages.Clear();
                retryCurrent.Clear();
            }
            status.Text = message ?? "";
            tips.SetToolTip(status, message);
            Arrange();
        }

        private async Task Open(HistoryEntry entry)
        {
            if (busy || !ready) return;
            if (entry != null && entry == store.Current) return;
            pendingLinks.Clear();
            pendingText = null;
            pendingFiles = Array.Empty<string>();
            dispatchedPanes.Clear();
            draftRevision++;
            store.Open(entry);
            var savedMode = entry?.LastMode();
            mode = entry == null ? lastUsedMode : savedMode ?? "1";
            if (savedMode != null) lastUsedMode = savedMode;
            panePresets.Clear();
            if (entry != null)
            {
                foreach (var pane in panes)
                {
                    var selection = entry.LastSelection(pane.Service);
                    if (selection != null) panePresets.Add(pane, selection);
                }
            }
            SetBusy(true);
            ShowStatus("Открываю диалог…");
            DrawTabs();
            DrawHistory();
            try
            {
                await Task.WhenAll(panes.Select(pane =>
                {
                    string url = null;
                    entry?.urls?.TryGetValue(pane.Service.Id, out url);
                    var target = pane.Service.Chat(url) ?? pane.Service.Home;
                    if (shown.Contains(pane)) return pane.NavigateAndWait(target);
                    pane.Navigate(target);
                    return Task.CompletedTask;
                }));
                if (IsDisposed || Disposing) return;
                await Apply(null);
                if (entry == null) prompt.Focus();
            }
            catch (Exception error)
            {
                if (!IsDisposed) ShowStatus("Не удалось открыть диалог: " + error.Message);
            }
            finally { if (!IsDisposed) SetBusy(false); }
        }

        private void CaptureLink(ModelPane pane)
        {
            if (!pendingLinks.TryGetValue(pane, out var entry)) return;
            var address = pane.Service.Chat(pane.Address);
            if (address == null) return;
            entry.urls[pane.Service.Id] = address;
            pendingLinks.Remove(pane);
            try { store.Save(); }
            catch (Exception e) { ShowStatus("Ошибка сохранения истории: " + e.Message); }
        }

        private async Task ChangeMode(string next)
        {
            if (busy || !ready) return;
            mode = lastUsedMode = next;
            panePresets.Clear();
            DrawTabs();
            await Apply(null);
        }

        private bool HasDraft => pendingText != null || files.Count > 0 || !string.IsNullOrWhiteSpace(prompt.Text);

        private async Task Send()
        {
            if (!send.Enabled) return;
            await Apply(pendingText ?? prompt.Text);
        }

        private void ClearSentDraft(string text, string[] attachments)
        {
            var allDispatched = shown.All(dispatchedPanes.Contains);
            pendingText = allDispatched ? null : text;
            pendingFiles = allDispatched ? Array.Empty<string>() : attachments;
            files.Clear();
            if (allDispatched) dispatchedPanes.Clear();
            clearingSentText = true;
            try { prompt.Clear(); }
            finally { clearingSentText = false; }
        }

        private async Task Apply(string text, ModelPane onlyPane = null, bool useCurrent = false)
        {
            var selected = panes.Where(pane => shown.Contains(pane) &&
                (text == null || !dispatchedPanes.Contains(pane)) && (onlyPane == null || pane == onlyPane)).ToArray();
            if (selected.Length == 0) return;
            var revision = draftRevision;
            SetBusy(true);
            ShowStatus(text == null ? "Применяю режим…" : "Отправляю запрос…", text != null);
            try
            {
                var attachments = text == null ? Array.Empty<string>() : pendingText == null ? files.ToArray() : pendingFiles;
                if (attachments.Any(path => !File.Exists(path)))
                    throw new IOException("Один из выбранных файлов недоступен. Уберите его и выберите заново.");
                var original = selected.Select(pane => pane.Service.Chat(pane.Address)).ToArray();
                var results = await Task.WhenAll(selected.Select(pane => pane.Run(mode, text, attachments, useCurrent, PresetFor(pane))));
                if (IsDisposed || Disposing) return;
                for (var i = 0; i < selected.Length; i++)
                    if (results[i].ok && results[i].selection != null) panePresets[selected[i]] = results[i].selection;
                DrawTabs();
                if (text != null)
                {
                    var anyConfirmed = results.Any(result => result.ok);
                    if (revision == draftRevision)
                    {
                        for (var i = 0; i < selected.Length; i++)
                            if (results[i].ok || results[i].dispatched) dispatchedPanes.Add(selected[i]);
                        if (anyConfirmed || pendingText != null)
                            ClearSentDraft(text, attachments);
                    }
                    else if (anyConfirmed)
                    {
                        // Only text can change while the file picker and file chips are disabled.
                        files.Clear();
                    }
                    if (anyConfirmed && !useCurrent) lastUsedMode = mode;
                    SaveDeliveries(text, attachments, selected, original, results, useCurrent ? null : mode);
                }
                status.Text = "";
                for (var i = 0; i < selected.Length; i++)
                {
                    var pane = selected[i];
                    var outcome = results[i];
                    if (text != null && revision == draftRevision && outcome.canSendCurrent) retryCurrent.Add(pane);
                    else retryCurrent.Remove(pane);
                    var confirmation = text == null ? "режим применён" :
                        useCurrent ? "отправлено текущей моделью" : "отправлено";
                    var reason = outcome.ok ? confirmation : outcome.error ?? "нет подтверждения";
                    ShowDelivery(pane, reason, outcome.ok);
                }
                Arrange();
            }
            catch (Exception e) { if (!IsDisposed) ShowStatus(e.Message, text != null); }
            finally
            {
                if (chromeReady && !IsDisposed && !Disposing && !capturingSession && !closePrepared)
                {
                    SetBusy(false);
                    if (text != null) ActiveControl = prompt;
                }
            }
        }

        private void ShowDelivery(ModelPane pane, string reason, bool success)
        {
            var message = pane.Service.Name + " · " + reason;
            messages[pane] = message;
            var button = resultButtons[pane];
            button.Succeeded = success;
            button.AccessibleName = message;
            var hint = retryCurrent.Contains(pane) ? message + "\nНажмите для отправки текущей моделью." : message;
            tips.SetToolTip(button, hint);
            button.Invalidate();
        }

        private void ShowRecoveryStatus(ModelPane pane, string message, bool success)
        {
            if (IsDisposed || Disposing || !shown.Contains(pane)) return;
            ShowDelivery(pane, message, success);
            Arrange();
        }

        private void SaveDeliveries(string text, string[] attachments, ModelPane[] selected, string[] original, AgentResult[] results, string appliedMode)
        {
            var accepted = selected.Where((pane, index) => results[index].ok).Select(pane => pane.Service.Id).ToArray();
            if (accepted.Length == 0) return;
            var selections = selected.Select((pane, index) => new { pane.Service.Id, result = results[index] })
                .Where(item => item.result.ok && item.result.selection != null)
                .ToDictionary(item => item.Id, item => item.result.selection);
            var entry = store.Record(text, appliedMode, accepted, attachments.Select(Path.GetFileName).ToArray(), selections);
            DrawHistory();
            for (var i = 0; i < selected.Length; i++)
            {
                if (!results[i].ok) continue;
                var pane = selected[i];
                var address = original[i] ?? pane.Service.Chat(pane.Address);
                if (address != null) entry.urls[pane.Service.Id] = address;
                else pendingLinks[pane] = entry;
            }
            store.Save();
        }
    }
}
