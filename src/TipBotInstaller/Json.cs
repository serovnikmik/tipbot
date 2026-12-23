using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace TipBotInstaller
{
    internal static class Json
    {
        private static readonly UTF8Encoding Utf8Bom = new UTF8Encoding(true);
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        internal static Dictionary<string, object> ReadObject(string path)
        {
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists || info.Length > 64 * 1024 * 1024)
                    throw new InstallerException("Configuration file is missing or too large: " + Path.GetFileName(path));
                string text = File.ReadAllText(path, Encoding.UTF8);
                return ParseObject(text);
            }
            catch (InstallerException) { throw; }
            catch (Exception ex) { throw new InstallerException("Cannot read configuration JSON: " + Path.GetFileName(path), ex); }
        }

        internal static Dictionary<string, object> ParseObject(string text)
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
            Dictionary<string, object> result = serializer.Deserialize<Dictionary<string, object>>(text);
            if (result == null) throw new InstallerException("Configuration JSON must contain an object.");
            return result;
        }

        internal static string Serialize(Dictionary<string, object> value)
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
            return serializer.Serialize(value);
        }

        internal static void WriteAtomic(string path, Dictionary<string, object> value, bool includeBom = true)
        {
            string temporary = path + ".installer-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, Serialize(value), includeBom ? Utf8Bom : Utf8NoBom);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal static Dictionary<string, object> Object(object value, string label)
        {
            Dictionary<string, object> result = value as Dictionary<string, object>;
            if (result == null) throw new InstallerException(label + " must be a JSON object.");
            return result;
        }

        internal static IList Array(object value, string label)
        {
            IList result = value as IList;
            if (result == null) throw new InstallerException(label + " must be a JSON array.");
            return result;
        }

        internal static Dictionary<string, object> RequiredObject(Dictionary<string, object> owner, string key)
        {
            object value;
            if (!owner.TryGetValue(key, out value)) throw new InstallerException("Missing JSON object: " + key);
            return Object(value, key);
        }

        internal static IList RequiredArray(Dictionary<string, object> owner, string key)
        {
            object value;
            if (!owner.TryGetValue(key, out value)) throw new InstallerException("Missing JSON array: " + key);
            return Array(value, key);
        }

        internal static string String(Dictionary<string, object> owner, string key)
        {
            object value;
            return owner.TryGetValue(key, out value) ? value as string : null;
        }

        internal static int Int32(Dictionary<string, object> owner, string key)
        {
            object value;
            if (!owner.TryGetValue(key, out value) || !(value is int)) throw new InstallerException("Missing integer JSON field: " + key);
            return (int)value;
        }
    }
}
