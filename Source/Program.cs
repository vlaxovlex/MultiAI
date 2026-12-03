using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace MultiAI
{
    internal static class Program
    {
        internal static CoreWebView2EnvironmentOptions RuntimeOptions() =>
            new CoreWebView2EnvironmentOptions { ReleaseChannels = CoreWebView2ReleaseChannels.Stable };

        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var instance = new Mutex(true, @"Local\MultiAI.Desk.Native", out var ownsInstance))
            {
                if (!ownsInstance)
                {
                    Show("Multi AI Desk уже открыт. Закройте его перед повторным запуском или установкой.");
                    return;
                }
                try
                {
                    if (args.Length == 1 && args[0] == "--install")
                        Install();
                    else
                    {
                        CoreWebView2Environment.GetAvailableBrowserVersionString(null, RuntimeOptions());
                        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                        Application.ThreadException += (_, e) => Show(e.Exception.Message);
                        using (var window = new DeskWindow(Provider.Read(), new HistoryStore(Workspace.DirectoryPath),
                            new DeskSessionStore(Workspace.DirectoryPath)))
                            Application.Run(window);
                    }
                }
                catch (WebView2RuntimeNotFoundException)
                {
                    Show("Установите Microsoft Edge WebView2 Runtime (Evergreen x64) и снова откройте ярлык.");
                }
                catch (Exception e) { Show(e.Message); }
            }
        }

        private static void Show(string message) => MessageBox.Show(message, "Multi AI Desk",
            MessageBoxButtons.OK, MessageBoxIcon.Information);

        private static void Install()
        {
            var source = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            var install = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Multi AI Desk");
            var executable = Path.Combine(install, "MultiAI.exe");
            Directory.CreateDirectory(install);
            if (!string.Equals(source, install, StringComparison.OrdinalIgnoreCase))
            {
                var files = new[] {"MultiAI.exe", "MultiAI.exe.config", "Microsoft.Web.WebView2.Core.dll",
                    "Microsoft.Web.WebView2.WinForms.dll", "WebView2Loader.dll"};
                foreach (var file in files)
                    if (!File.Exists(Path.Combine(source, file)))
                        throw new FileNotFoundException("Распакуйте весь архив в одну папку и повторите установку.", file);
                foreach (var file in files)
                    File.Copy(Path.Combine(source, file), Path.Combine(install, file), true);
            }

            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var shortcut = Path.Combine(desktop, "Multi AI Desk.lnk");
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            dynamic link = shell.CreateShortcut(shortcut);
            if (!string.IsNullOrEmpty((string)link.TargetPath) &&
                !string.Equals((string)link.TargetPath, executable, StringComparison.OrdinalIgnoreCase))
            {
                shortcut = Path.Combine(desktop, "Multi AI Desk (Windows).lnk");
                link = shell.CreateShortcut(shortcut);
                if (!string.IsNullOrEmpty((string)link.TargetPath) &&
                    !string.Equals((string)link.TargetPath, executable, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("На рабочем столе уже есть другой ярлык с именем Multi AI Desk.");
            }
            link.TargetPath = executable;
            link.WorkingDirectory = install;
            link.IconLocation = executable + ",0";
            link.Description = "Новая сессия ChatGPT, Gemini и Claude";
            link.Save();
            Show("Готово. Откройте ярлык Multi AI Desk на рабочем столе.");
        }
    }
}
