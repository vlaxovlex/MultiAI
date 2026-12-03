using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace MultiAI
{
    internal sealed class DiagnosticLog
    {
        private const int Capacity = 250;
        private readonly Queue<object> events = new Queue<object>();

        internal void Add(string stage, string service = null, object details = null)
        {
            if (events.Count >= Capacity) events.Dequeue();
            events.Enqueue(new { at = DateTimeOffset.UtcNow.ToString("o"), stage, service, details });
        }

        internal void Save(string path)
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
            var header = Workspace.Json.Serialize(new { version, os = Environment.OSVersion.Version.ToString() });
            var rows = string.Join(",\n    ", events.Select(row => Workspace.Json.Serialize(row)));
            File.WriteAllText(path, header.Substring(0, header.Length - 1) + ",\n  \"events\": [\n    " + rows + "\n  ]\n}\n");
        }
    }
}
