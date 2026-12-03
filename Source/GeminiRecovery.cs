using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace MultiAI
{
    internal sealed class GeminiResponseStatus
    {
        public string phase { get; set; }
        public bool generating { get; set; }
        public bool draft { get; set; }
        public string progress { get; set; }
    }

    internal sealed partial class ModelPane
    {
        private static readonly TimeSpan GeminiStallInterval = TimeSpan.FromSeconds(120);
        private static readonly TimeSpan GeminiPollInterval = TimeSpan.FromSeconds(4);
        private static readonly TimeSpan GeminiReloadTimeout = TimeSpan.FromSeconds(20);
        private int geminiWatchVersion;

        internal event Action<ModelPane, string, bool> RecoveryStatusChanged;

        private bool CanWatchGemini(int version) =>
            version == geminiWatchVersion && !IsDisposed && !Disposing && Visible && popup == null && Service.IsService(Address);

        private bool SameGeminiPage(string address) =>
            Address == address || Service.Chat(address) is string chat && chat == Service.Chat(Address);

        private async Task WatchGemini(int version, string address, Preset preset, string prompt, string[] attachments, bool useCurrent, int turn)
        {
            var lastProgress = Stopwatch.StartNew();
            var observed = false;
            string progress = null;
            try
            {
                while (CanWatchGemini(version))
                {
                    await Task.Delay(GeminiPollInterval);
                    if (!CanWatchGemini(version)) return;
                    if (requestInProgress) continue;
                    var state = await ReadGeminiStatus(preset, prompt, turn);
                    if (!CanWatchGemini(version)) return;
                    if (!SameGeminiPage(address))
                    {
                        // A new chat receives its URL after its first question is submitted.
                        if (Service.Chat(address) != null || Service.Chat(Address) == null || state?.phase != "waiting") return;
                        address = Address;
                    }
                    if (state?.phase == "complete")
                    {
                        Trace("gemini-response-ready");
                        return;
                    }
                    if (state?.phase == "changed" || state?.draft == true) return;
                    observed |= state?.phase == "waiting" || state?.phase == "missing";
                    if (state?.progress != null && state.progress != progress)
                    {
                        progress = state.progress;
                        lastProgress.Restart();
                    }
                    if (lastProgress.Elapsed < GeminiStallInterval) continue;
                    if (!observed || requestInProgress) return;

                    requestInProgress = true;
                    try { await RecoverGemini(version, address, preset, prompt, attachments, useCurrent, turn); }
                    finally { requestInProgress = false; }
                    return;
                }
            }
            catch (Exception error)
            {
                Trace("gemini-recovery-failed", new { type = error.GetType().Name });
                if (CanWatchGemini(version) && SameGeminiPage(address))
                    ReportGeminiRecovery("не удалось восстановить ответ", false);
            }
        }

        private async Task<GeminiResponseStatus> ReadGeminiStatus(Preset preset, string prompt, int turn)
        {
            try
            {
                var reading = ReadPage();
                if (await Task.WhenAny(reading, Task.Delay(TimeoutForDiagnostics)) != reading) return null;
                return (await Evaluate(await reading, preset, "gemini-status", prompt, new { turn })).value.geminiStatus;
            }
            catch (Exception) { return null; }
        }

        private async Task RecoverGemini(int version, string address, Preset preset, string prompt, string[] attachments, bool useCurrent, int turn)
        {
            Trace("gemini-reload");
            ReportGeminiRecovery("ответ завис, обновляю вкладку…", false);
            if (!await WaitForNavigation(() => main.CoreWebView2.Reload(), GeminiReloadTimeout))
            {
                if (CanWatchGemini(version) && SameGeminiPage(address))
                    ReportGeminiRecovery("не удалось обновить вкладку", false);
                return;
            }

            var reloaded = Stopwatch.StartNew();
            GeminiResponseStatus state = null;
            while (CanWatchGemini(version) && SameGeminiPage(address) && reloaded.Elapsed < GeminiReloadTimeout)
            {
                await Task.Delay(GeminiPollInterval);
                state = await ReadGeminiStatus(preset, prompt, turn);
                if (!CanWatchGemini(version) || !SameGeminiPage(address)) return;
                if (state?.phase == "changed" || state?.draft == true)
                {
                    ReportGeminiRecovery("чат изменился, автоповтор остановлен", false);
                    return;
                }
                if (state?.phase == "complete")
                {
                    Trace("gemini-response-restored");
                    ReportGeminiRecovery("ответ появился после обновления", true);
                    return;
                }
                var minimumWait = state?.phase == "missing" ? TimeSpan.FromSeconds(12) : TimeSpan.FromSeconds(8);
                if (reloaded.Elapsed >= minimumWait && CanRetryGemini(state)) break;
            }
            if (!CanWatchGemini(version) || !SameGeminiPage(address)) return;
            if (!CanRetryGemini(state))
            {
                ReportGeminiRecovery(state?.generating == true ? "ответ продолжается после обновления" : "чат не готов к повтору", state?.generating == true);
                return;
            }

            var page = await ReadPage();
            if (!CanWatchGemini(version) || !SameGeminiPage(address)) return;
            var nativeRetry = (await Evaluate(page, preset, "gemini-retry", prompt, new { turn })).value;
            if (!CanWatchGemini(version) || !SameGeminiPage(address)) return;
            var result = nativeRetry.ok ? nativeRetry : await RunOnce(preset, prompt, attachments, useCurrent, turn,
                () => CanWatchGemini(version) && SameGeminiPage(address));
            Trace("gemini-retry-result", new { result.ok, result.dispatched, result.errorCode, native = nativeRetry.ok });
            if (CanWatchGemini(version) && (SameGeminiPage(address) || Service.Chat(address) == null && result.ok))
                ReportGeminiRecovery(result.ok ? "запрос повторён после обновления" : result.error ?? "повтор не подтверждён", result.ok);
        }

        private static bool CanRetryGemini(GeminiResponseStatus state) =>
            state != null && !state.generating && !state.draft && (state.phase == "missing" || state.phase == "waiting");

        private void ReportGeminiRecovery(string message, bool success) => RecoveryStatusChanged?.Invoke(this, message, success);
    }
}
