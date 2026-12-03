using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace MultiAI
{
    internal static class Workspace
    {
        internal static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        internal static readonly string DirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MultiAI Desk");

        internal static string Resource(string name)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MultiAI." + name))
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd();
        }

        internal static Rectangle Column(int width, int height, int index, int count)
        {
            var left = width * index / count;
            return new Rectangle(left, 0, width * (index + 1) / count - left, height);
        }
        internal static void SaveJson(string path, object data)
        {
            var staging = path + ".tmp";
            File.WriteAllText(staging, Json.Serialize(data));
            if (File.Exists(path)) File.Replace(staging, path, null);
            else File.Move(staging, path);
        }
    }

    internal sealed class Provider
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Home { get; set; }
        public string Conversation { get; set; }
        public string Selectors { get; set; }
        public Dictionary<string, Preset> Modes { get; set; }
        internal string Origin => new Uri(Home).GetLeftPart(UriPartial.Authority);

        internal bool IsService(string address) =>
            Uri.TryCreate(address, UriKind.Absolute, out var url) &&
            url.GetLeftPart(UriPartial.Authority) == Origin;

        internal string Chat(string address)
        {
            if (!IsService(address)) return null;
            var url = new Uri(address);
            return Regex.IsMatch(url.AbsolutePath, Conversation, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                ? Origin + url.AbsolutePath.TrimEnd('/') : null;
        }

        internal static Provider[] Read() => Workspace.Json.Deserialize<Provider[]>(Workspace.Resource("providers.json"));
    }

    internal sealed class Preset
    {
        public string model { get; set; }
        public string level { get; set; }
        public string label { get; set; }
    }

    internal sealed class DeskSession
    {
        public string mode { get; set; }
        public string[] shown { get; set; }
        public Dictionary<string, Preset> presets { get; set; }
    }

    internal sealed class DeskSessionStore
    {
        private readonly string path;

        internal DeskSessionStore(string directory) => path = Path.Combine(directory, "desktop-session.json");

        internal DeskSession Read()
        {
            try { return File.Exists(path) ? Workspace.Json.Deserialize<DeskSession>(File.ReadAllText(path)) : null; }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                error is ArgumentException || error is InvalidOperationException) { return null; }
        }

        internal void Save(DeskSession session) => Workspace.SaveJson(path, session);
    }

    internal sealed class HistoryEntry
    {
        public string id { get; set; } = Guid.NewGuid().ToString("D");
        public string title { get; set; }
        public string updated { get; set; }
        public Dictionary<string, string> urls { get; set; } = new Dictionary<string, string>();
        public List<PromptRecord> prompts { get; set; } = new List<PromptRecord>();
        internal string LastMode() => prompts?.LastOrDefault(record => record?.preset == "1" || record?.preset == "2")?.preset;

        internal Preset LastSelection(Provider provider)
        {
            if (prompts == null) return null;
            for (var i = prompts.Count - 1; i >= 0; i--)
            {
                var record = prompts[i];
                if (record?.sentTo?.Contains(provider.Id) != true) continue;
                if (record.selections != null && record.selections.TryGetValue(provider.Id, out var selection) &&
                    !string.IsNullOrWhiteSpace(selection?.model)) return selection;
                if (record.preset != null && provider.Modes.TryGetValue(record.preset, out var preset)) return preset;
            }
            return null;
        }

        public override string ToString() => title;
    }

    internal sealed class PromptRecord
    {
        public string text { get; set; }
        public string at { get; set; }
        public string preset { get; set; }
        public string[] sentTo { get; set; }
        public string[] attachments { get; set; }
        public Dictionary<string, Preset> selections { get; set; }
    }

    internal sealed class HistoryData
    {
        public List<HistoryEntry> history { get; set; } = new List<HistoryEntry>();
    }

    internal sealed class HistoryStore
    {
        private readonly string path;
        internal List<HistoryEntry> Entries { get; }
        internal HistoryEntry Current { get; private set; }

        internal HistoryStore(string directory)
        {
            System.IO.Directory.CreateDirectory(directory);
            path = Path.Combine(directory, "desktop-history.json");
            var source = File.Exists(path) ? path : Path.Combine(directory, "workspace.json");
            Entries = File.Exists(source)
                ? Workspace.Json.Deserialize<HistoryData>(File.ReadAllText(source))?.history
                : new List<HistoryEntry>();
            if (Entries == null)
                throw new InvalidDataException("Не удалось прочитать историю диалогов.");
        }

        internal void Open(HistoryEntry entry) => Current = entry;

        internal HistoryEntry Record(string text, string mode, string[] providers, string[] attachments = null,
            Dictionary<string, Preset> selections = null)
        {
            if (providers.Length == 0) return Current;
            var title = Regex.Replace(text.Trim(), @"\s+", " ");
            if (title.Length == 0) title = attachments?.FirstOrDefault() ?? "Диалог";
            var entry = Current ?? new HistoryEntry { title = title.Substring(0, Math.Min(title.Length, 120)) };
            entry.updated = DateTime.UtcNow.ToString("o");
            entry.prompts.Add(new PromptRecord
                { text = text, at = entry.updated, preset = mode, sentTo = providers, attachments = attachments, selections = selections });
            Entries.Remove(entry);
            Entries.Insert(0, entry);
            Current = entry;
            return entry;
        }

        internal void Save() => Workspace.SaveJson(path, new HistoryData { history = Entries });
    }
}
