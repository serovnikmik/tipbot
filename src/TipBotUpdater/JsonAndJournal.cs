using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace TipBotUpdater
{
    internal static class JsonUtility
    {
        internal static Dictionary<string, object> ReadObject(string json, string label)
        {
            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = 8 * 1024 * 1024;
                Dictionary<string, object> value = serializer.Deserialize<Dictionary<string, object>>(json);
                if (value == null) throw new UpdateException(label + " must contain a JSON object.");
                return value;
            }
            catch (UpdateException) { throw; }
            catch (Exception ex)
            {
                throw new UpdateException(label + " is not valid JSON.", ex);
            }
        }

        internal static Dictionary<string, object> ReadObjectFile(string path, string label, int maximumBytes)
        {
            FileInfo info = new FileInfo(path);
            if (!info.Exists || info.Length > maximumBytes)
                throw new UpdateException(label + " is missing or too large.");
            return ReadObject(File.ReadAllText(path, Encoding.UTF8), label);
        }

        internal static string GetRequiredString(Dictionary<string, object> value, string key, string label)
        {
            object item;
            if (!value.TryGetValue(key, out item) || !(item is string) || string.IsNullOrEmpty((string)item))
                throw new UpdateException(label + " is missing required field " + key + ".");
            return (string)item;
        }
    }

    internal sealed class UpdateJournal
    {
        private readonly string _journalPath;
        private readonly string _statusPath;
        private readonly string _logJournalPath;
        private readonly string _logStatusPath;
        private readonly JavaScriptSerializer _serializer = new JavaScriptSerializer();

        internal UpdateJournal(InstallPaths paths, string workRoot)
        {
            _journalPath = Path.Combine(workRoot, "journal.log");
            _statusPath = Path.Combine(workRoot, "status.json");
            string id = Path.GetFileName(workRoot.TrimEnd(Path.DirectorySeparatorChar));
            Directory.CreateDirectory(paths.LogsRoot);
            _logJournalPath = Path.Combine(paths.LogsRoot, "TipBotUpdater-" + id + ".journal.log");
            _logStatusPath = Path.Combine(paths.LogsRoot, "TipBotUpdater-" + id + ".status.json");
        }

        internal void Write(string state, string expectedVersion, string detail)
        {
            string clean = Sanitize(detail);
            string line = DateTime.UtcNow.ToString("O") + " " + Sanitize(state) + " " + clean + Environment.NewLine;
            File.AppendAllText(_journalPath, line, new UTF8Encoding(false));
            File.AppendAllText(_logJournalPath, line, new UTF8Encoding(false));
            Dictionary<string, object> status = new Dictionary<string, object>
            {
                { "state", Sanitize(state) },
                { "expectedVersion", expectedVersion },
                { "updatedUtc", DateTime.UtcNow.ToString("O") },
                { "detail", clean }
            };
            string json = _serializer.Serialize(status);
            WriteAtomic(_statusPath, json);
            WriteAtomic(_logStatusPath, json);
        }

        private static string Sanitize(string value)
        {
            if (string.IsNullOrEmpty(value)) return "none";
            StringBuilder result = new StringBuilder(Math.Min(value.Length, 240));
            foreach (char c in value)
            {
                if (result.Length == 240) break;
                result.Append(char.IsControl(c) || c == '\r' || c == '\n' ? ' ' : c);
            }
            return result.ToString().Trim();
        }

        private static void WriteAtomic(string path, string content)
        {
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, content, new UTF8Encoding(false));
            if (File.Exists(path))
            {
                string backup = path + ".previous";
                File.Replace(temporary, path, backup);
                File.Delete(backup);
            }
            else File.Move(temporary, path);
        }
    }
}
