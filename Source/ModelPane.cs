using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MultiAI
{
    internal sealed class AgentResult
    {
        public bool ok { get; set; }
        public string error { get; set; }
        public string errorCode { get; set; }
        public bool named { get; set; }
        public int chips { get; set; }
        public double x { get; set; }
        public double y { get; set; }
        public bool canSendCurrent { get; set; }
        public bool dispatched { get; set; }
        public bool nativeClick { get; set; }
        public Preset selection { get; set; }
        public int geminiTurn { get; set; }
        public GeminiResponseStatus geminiStatus { get; set; }
        public Dictionary<string, object> facts { get; set; }
    }

    internal sealed partial class ModelPane : Panel
    {
        private static readonly string Agent = Workspace.Resource("page-agent.js").Trim();
        private readonly WebView2 main = NewView();
        private WebView2 popup;
        private CoreWebView2Environment environment;
        private readonly Button back;
        private readonly DiagnosticLog diagnostics;
        private bool requestInProgress;

        internal Provider Service { get; }
        internal event EventHandler Activated;
        internal event EventHandler PageAddressChanged;
        internal bool Ready => main.CoreWebView2 != null;
        internal string Address => main.CoreWebView2?.Source;

        internal ModelPane(Provider service, DiagnosticLog diagnostics)
        {
            Service = service;
            this.diagnostics = diagnostics;
            Margin = Padding = Padding.Empty;
            BackColor = DeskColors.Paper;
            Controls.Add(main);
            main.Enter += (_, __) => Activated?.Invoke(this, EventArgs.Empty);

            back = new Button { Text = "← К чату", Dock = DockStyle.Top, Height = 34, Visible = false,
                BackColor = DeskColors.Surface, ForeColor = DeskColors.Ink, FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderColor = DeskColors.Border }, UseVisualStyleBackColor = false };
            back.Click += (_, __) => ClosePopup();
            Controls.Add(back);
        }

        internal async Task Initialize(CoreWebView2Environment shared, string address, bool waitForNavigation = false)
        {
            environment = shared;
            await main.EnsureCoreWebView2Async(shared);
            SetUp(main.CoreWebView2);
            main.CoreWebView2.SourceChanged += (_, __) => PageAddressChanged?.Invoke(this, EventArgs.Empty);
            if (waitForNavigation) await NavigateAndWait(address);
            else Navigate(address);
        }

        private static WebView2 NewView() =>
            new WebView2 { Dock = DockStyle.Fill, Margin = Padding.Empty, DefaultBackgroundColor = DeskColors.Paper };

        internal void FocusContent() => (popup ?? main).Focus();

        internal async Task<Preset> ReadCurrentSelection(Preset preset)
        {
            try
            {
                if (!Ready || requestInProgress || popup != null || !Service.IsService(Address)) return null;
                var timeout = Task.Delay(TimeSpan.FromSeconds(2));
                var reading = ReadPage();
                if (await Task.WhenAny(reading, timeout) != reading) return null;
                var selection = Evaluate(await reading, preset, "current-preset", "");
                return await Task.WhenAny(selection, timeout) == selection ? (await selection).value.selection : null;
            }
            catch (Exception) { return null; }
        }

        internal void Navigate(string address)
        {
            geminiWatchVersion++;
            ClosePopup();
            main.CoreWebView2.Navigate(address);
        }

        internal Task<bool> NavigateAndWait(string address) =>
            WaitForNavigation(() => Navigate(address), TimeSpan.FromSeconds(12));

        private async Task<bool> WaitForNavigation(Action start, TimeSpan timeout)
        {
            var core = main.CoreWebView2;
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ulong? navigation = null;
            EventHandler<CoreWebView2NavigationStartingEventArgs> starting = (_, e) => navigation = navigation ?? e.NavigationId;
            EventHandler<CoreWebView2NavigationCompletedEventArgs> completed = (_, e) =>
            {
                if (e.NavigationId == navigation) completion.TrySetResult(e.IsSuccess);
            };
            core.NavigationStarting += starting;
            core.NavigationCompleted += completed;
            try
            {
                start();
                return await Task.WhenAny(completion.Task, Task.Delay(timeout)) == completion.Task && await completion.Task;
            }
            finally
            {
                core.NavigationStarting -= starting;
                core.NavigationCompleted -= completed;
            }
        }

        private void SetUp(CoreWebView2 core)
        {
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = true;
            core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
            core.NewWindowRequested += OpenPopup;
            core.NavigationStarting += (_, e) =>
            {
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var address) && address.IsFile) e.Cancel = true;
            };
        }

        private async void OpenPopup(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            e.Handled = true;
            if (popup != null || !Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && e.Uri != "about:blank")) return;

            var deferral = e.GetDeferral();
            var view = NewView();
            popup = view;
            view.Visible = false;
            Controls.Add(view);
            try
            {
                await view.EnsureCoreWebView2Async(environment);
                if (IsDisposed || popup != view) return;
                SetUp(view.CoreWebView2);
                view.CoreWebView2.WindowCloseRequested += (_, __) => ClosePopup();
                e.NewWindow = view.CoreWebView2;
                view.BringToFront();
                back.BringToFront();
                back.Visible = true;
                main.Visible = false;
                view.Visible = true;
                FocusContent();
            }
            catch (Exception)
            {
                if (!IsDisposed && popup == view) ClosePopup();
            }
            finally { deferral.Complete(); }
        }

        private void ClosePopup()
        {
            if (popup == null) return;
            var view = popup;
            popup = null;
            Controls.Remove(view);
            view.Dispose();
            back.Visible = false;
            main.Visible = true;
        }

        internal async Task<AgentResult> Run(string mode, string prompt, string[] attachments, bool useCurrent = false, Preset requested = null)
        {
            if (requestInProgress)
                return new AgentResult { error = "Подождите завершения отправки в этой вкладке." };
            requestInProgress = true;
            var version = geminiWatchVersion;
            AgentResult result;
            var preset = requested ?? Service.Modes[mode];
            try { result = await RunOnce(preset, prompt, attachments, useCurrent); }
            finally { requestInProgress = false; }
            if (result.geminiTurn > 0 && version == geminiWatchVersion && Service.IsService(Address))
                _ = WatchGemini(++geminiWatchVersion, Address, result.selection ?? preset, prompt, attachments, useCurrent, result.geminiTurn);
            return result;
        }

        private async Task<AgentResult> RunOnce(Preset preset, string prompt, string[] attachments, bool useCurrent,
            int retryTurn = 0, Func<bool> sameChat = null)
        {
            if (!Ready || !Service.IsService(Address) || popup != null)
            {
                Trace("page-unavailable", new { ready = Ready, servicePage = Service.IsService(Address), popup = popup != null });
                return new AgentResult { error = "Откройте чат и завершите вход." };
            }
            var elapsed = Stopwatch.StartNew();
            var stage = "preset";
            Trace("attempt", new { send = prompt != null, files = attachments.Length, useCurrent });
            PageContext page = null;
            var tokens = new List<string>();
            var mayHaveSent = false;
            Preset selection = null;
            try
            {
                if (sameChat?.Invoke() == false)
                    return new AgentResult { error = "Чат Gemini изменился перед повтором." };
                if (!useCurrent)
                {
                    var result = await ApplyPreset(preset);
                    Trace("preset-result", new { result.ok, result.canSendCurrent, ms = elapsed.ElapsedMilliseconds });
                    if (!result.ok)
                    {
                        await TracePage(preset);
                        return result;
                    }
                    selection = result.selection ?? preset;
                    result.selection = selection;
                    if (prompt == null) return result;
                }
                stage = "attachment";
                page = await ReadPage();
                if (useCurrent)
                    selection = (await Evaluate(page, preset, "current-preset", "")).value.selection;
                var receipts = new List<AgentResult>();
                foreach (var path in attachments)
                {
                    if (sameChat?.Invoke() == false)
                        return new AgentResult { error = "Чат Gemini изменился перед повтором." };
                    var token = Guid.NewGuid().ToString("N");
                    tokens.Add(token);
                    receipts.Add(await AttachFile(page, preset, path, token));
                }
                var proof = receipts.Count == 0 && retryTurn == 0 ? null : new
                {
                    names = attachments.Where((_, index) => receipts[index].named).Select(Path.GetFileName).ToArray(),
                    minimumRemovable = receipts.Any(receipt => !receipt.named) ? receipts.Max(receipt => receipt.chips) : 0,
                    retryTurn
                };
                stage = "send";
                if (sameChat?.Invoke() == false)
                    return new AgentResult { error = "Чат Gemini изменился перед повтором." };
                mayHaveSent = true;
                var sent = (await Evaluate(page, preset, "send", prompt, proof)).value;
                if (sent.nativeClick)
                {
                    mayHaveSent = false;
                    if (Address != page.Frame.url || sameChat?.Invoke() == false)
                        return new AgentResult { error = "Чат Gemini изменился перед отправкой." };
                    Trace("gemini-first-send", new { route = "native-mouse" });
                    await DevTools("Input.dispatchMouseEvent", new { type = "mouseMoved", sent.x, sent.y });
                    mayHaveSent = true;
                    await DevTools("Input.dispatchMouseEvent", new { type = "mousePressed", sent.x, sent.y, button = "left", buttons = 1, clickCount = 1 });
                    await DevTools("Input.dispatchMouseEvent", new { type = "mouseReleased", sent.x, sent.y, button = "left", buttons = 0, clickCount = 1 });
                    // Gemini can replace the send button with another control at the same position.
                    try { await DevTools("Input.dispatchMouseEvent", new { type = "mouseMoved", x = -1, y = -1, buttons = 0 }); }
                    catch (Exception) { /* Moving the pointer is independent of send confirmation. */ }
                    sent = await ConfirmGeminiNativeSend(page, preset, prompt, sent.geminiTurn);
                }
                mayHaveSent = sent.dispatched || sent.ok;
                if (sent.ok) sent.selection = selection;
                Trace("send-result", new { sent.ok, sent.dispatched, sent.errorCode, ms = elapsed.ElapsedMilliseconds });
                if (!sent.ok) await TracePage(preset);
                return sent;
            }
            catch (Exception ex)
            {
                Trace("attempt-failed", new { stage, type = ex.GetType().Name, dispatched = mayHaveSent, ms = elapsed.ElapsedMilliseconds });
                await TracePage(preset);
                return new AgentResult { error = ex.Message, dispatched = mayHaveSent };
            }
            finally
            {
                if (page != null && tokens.Count != 0 && Service.IsService(Address))
                {
                    try { await Evaluate(page, preset, "file-finalize", "", new { tokens, remove = !mayHaveSent }); }
                    catch (Exception) { /* The original document may have closed. */ }
                }
            }
        }

        private void Trace(string stage, object details = null) => diagnostics.Add(stage, Service.Id, details);

        private async Task TracePage(Preset preset)
        {
            try
            {
                var running = ReadPage();
                if (await Task.WhenAny(running, Task.Delay(TimeoutForDiagnostics)) != running) return;
                var result = (await Evaluate(await running, preset, "inspect", "")).value;
                if (result.facts != null) Trace("page-controls", result.facts);
            }
            catch (Exception ex) { Trace("inspection-unavailable", new { type = ex.GetType().Name }); }
        }

        private static readonly TimeSpan TimeoutForDiagnostics = TimeSpan.FromSeconds(3);

        private async Task<AgentResult> ApplyPreset(Preset preset)
        {
            var page = await ReadPage();
            try { return (await Evaluate(page, preset, "preset", "")).value; }
            catch (Exception) when (Service.IsService(Address) && Address != page.Frame.url)
            {
                // Switching to Work can replace the document before its model menu exists.
                return (await Evaluate(await ReadPage(), preset, "preset", "")).value;
            }
        }

        private async Task<AgentResult> ConfirmGeminiNativeSend(PageContext page, Preset preset, string prompt, int turn)
        {
            try { return (await Evaluate(page, preset, "gemini-native-confirm", prompt, new { turn })).value; }
            catch (Exception) when (Service.IsService(Address))
            {
                return (await Evaluate(await ReadPage(), preset, "gemini-native-confirm", prompt, new { turn })).value;
            }
        }

        private async Task<AgentResult> AttachFile(PageContext page, Preset preset, string path, string token)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Выбранный файл больше недоступен.");
            var name = Path.GetFileName(path);
            var before = (await Evaluate(page, preset, "file-state", "", new { name, token })).value;
            if (!before.ok)
            {
                Trace("attachment-blocked", new { before.errorCode });
                throw new InvalidOperationException(before.error);
            }
            if (before.named)
                throw new InvalidOperationException("«" + name + "» уже в поле сообщения. Уберите его в панели перед повтором.");

            var input = await Evaluate(page, preset, "file-input", "", new { name }, false);
            if (input.subtype == "node")
            {
                Trace("attachment-route", new { route = "native-input" });
                await SetFile(path, input.objectId);
            }
            else if (!await PickFileInPage(page, preset, name, path))
            {
                Trace("attachment-route", new { route = "drop" });
                await DropFile(page, preset, path);
            }

            var confirmed = (await Evaluate(page, preset, "file-confirm", "", new { name, before.chips, token })).value;
            Trace("attachment-result", new { confirmed.ok, confirmed.named, confirmed.chips, confirmed.errorCode });
            if (!confirmed.ok) throw new InvalidOperationException(confirmed.error);
            return confirmed;
        }

        private async Task DropFile(PageContext page, Preset preset, string path)
        {
            var point = (await Evaluate(page, preset, "file-drop-point", "")).value;
            if (!point.ok) throw new InvalidOperationException(point.error);
            if (!Service.IsService(Address) || Address != page.Frame.url)
                throw new InvalidOperationException("Вкладка сменила страницу перед загрузкой файла.");
            var data = new { items = Array.Empty<object>(), files = new[] { path }, dragOperationsMask = 1 };
            foreach (var type in new[] { "dragEnter", "dragOver", "drop" })
                await DevTools("Input.dispatchDragEvent", new { type, point.x, point.y, data });
        }

        private async Task<bool> PickFileInPage(PageContext page, Preset preset, string name, string path)
        {
            var signal = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var receiver = main.CoreWebView2.GetDevToolsProtocolEventReceiver("Page.fileChooserOpened");
            EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> onOpened = (_, e) =>
            {
                var choice = Workspace.Json.Deserialize<FileChooser>(e.ParameterObjectAsJson);
                if (choice.frameId == page.Frame.id && choice.backendNodeId > 0)
                    signal.TrySetResult(choice.backendNodeId);
            };
            receiver.DevToolsProtocolEventReceived += onOpened;
            try
            {
                await DevTools("Page.enable", new { });
                await DevTools("Page.setInterceptFileChooserDialog", new { enabled = true });
                var picker = await Evaluate(page, preset, "file-picker", "", new { name }, false);
                if (picker.subtype == "node")
                {
                    Trace("attachment-route", new { route = "menu-input" });
                    await SetFile(path, picker.objectId);
                    return true;
                }
                if (await Task.WhenAny(signal.Task, Task.Delay(1000)) != signal.Task) return false;
                // Resolve the chooser in the same document before passing it a local file.
                var resolved = Workspace.Json.Deserialize<ResolvedNode>(await DevTools("DOM.resolveNode",
                    new { backendNodeId = await signal.Task, executionContextId = page.World }));
                if (resolved.@object.subtype != "node") return false;
                Trace("attachment-route", new { route = "file-chooser" });
                await SetFile(path, resolved.@object.objectId);
                return true;
            }
            finally
            {
                receiver.DevToolsProtocolEventReceived -= onOpened;
                try { await DevTools("Page.setInterceptFileChooserDialog", new { enabled = false }); }
                catch (Exception) { /* The original document or window may have closed. */ }
            }
        }

        private async Task SetFile(string path, string objectId)
        {
            if (!Service.IsService(Address) || string.IsNullOrEmpty(objectId))
                throw new InvalidOperationException("Вкладка сменила страницу перед загрузкой файла.");
            try { await DevTools("DOM.setFileInputFiles", new { files = new[] { path }, objectId }); }
            finally
            {
                try { await DevTools("Runtime.releaseObject", new { objectId }); }
                catch (Exception) { /* A removed input or closing document can discard the handle. */ }
            }
        }

        private Task<string> DevTools(string method, object arguments) =>
            main.CoreWebView2.CallDevToolsProtocolMethodAsync(method, Workspace.Json.Serialize(arguments));

        private async Task<PageContext> ReadPage()
        {
            var tree = Workspace.Json.Deserialize<FrameTreeResult>(await DevTools("Page.getFrameTree", new { }));
            var frame = tree.frameTree.frame;
            if (!Service.IsService(frame.url)) throw new InvalidOperationException("Откройте чат сервиса.");
            var world = Workspace.Json.Deserialize<IsolatedWorld>(await DevTools("Page.createIsolatedWorld",
                new { frameId = frame.id, worldName = "MultiAI" }));
            return new PageContext { Frame = frame, World = world.executionContextId };
        }

        private async Task<EvaluationResult> Evaluate(PageContext page, Preset preset, string action, string prompt,
            object attachment = null, bool returnByValue = true)
        {
            var url = page.Frame.url;
            var inChat = Service.Chat(url) != null ||
                (Service.Id == "chatgpt" && new Uri(url).AbsolutePath.StartsWith("/c/local-", StringComparison.OrdinalIgnoreCase));
            var arguments = string.Join(",", Workspace.Json.Serialize(preset), Workspace.Json.Serialize(action),
                Workspace.Json.Serialize(prompt), Workspace.Json.Serialize(inChat), Workspace.Json.Serialize(attachment));
            var code = "location.origin === " + Workspace.Json.Serialize(Service.Origin) +
                " ? (" + Agent + ")(" + Service.Selectors + "," + arguments + ") : null";
            var running = DevTools("Runtime.evaluate",
                new { expression = code, contextId = page.World, awaitPromise = true, returnByValue, userGesture = true });
            var timeout = action == "inspect" || action == "gemini-status" || action == "current-preset"
                ? TimeoutForDiagnostics : TimeSpan.FromSeconds(85);
            if (await Task.WhenAny(running, Task.Delay(timeout)) != running)
                throw new TimeoutException("Сервис не подтвердил действие. Проверьте вкладку перед повтором.");
            var response = Workspace.Json.Deserialize<Evaluation>(await running);
            if (response.exceptionDetails != null || response.result == null || (returnByValue && response.result.value == null))
                throw new InvalidOperationException("Страница изменилась. Проверьте вкладку перед повтором.");
            return response.result;
        }

        private sealed class PageContext
        {
            internal Frame Frame;
            internal int World;
        }

        private sealed class FileChooser
        {
            public string frameId { get; set; }
            public int backendNodeId { get; set; }
        }

        private sealed class ResolvedNode
        {
            public EvaluationResult @object { get; set; }
        }

        private sealed class FrameTreeResult
        {
            public FrameTree frameTree { get; set; }
        }

        private sealed class FrameTree
        {
            public Frame frame { get; set; }
        }

        private sealed class Frame
        {
            public string id { get; set; }
            public string url { get; set; }
        }

        private sealed class IsolatedWorld
        {
            public int executionContextId { get; set; }
        }

        private sealed class Evaluation
        {
            public EvaluationResult result { get; set; }
            public Dictionary<string, object> exceptionDetails { get; set; }
        }

        private sealed class EvaluationResult
        {
            public AgentResult value { get; set; }
            public string subtype { get; set; }
            public string objectId { get; set; }
        }
    }
}
