using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace TipBotInstaller
{
    internal static class SbImport
    {
        internal static Dictionary<string, object> Decode(string path)
        {
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists || info.Length > 16 * 1024 * 1024)
                    throw new InstallerException("Streamer.bot import is missing or too large: " + Path.GetFileName(path));
                string encoded = File.ReadAllText(path, Encoding.ASCII);
                byte[] packed = Convert.FromBase64String(encoded);
                if (packed.Length < 5 || !string.Equals(encoded, Convert.ToBase64String(packed), StringComparison.Ordinal)
                    || packed[0] != (byte)'S' || packed[1] != (byte)'B' || packed[2] != (byte)'A' || packed[3] != (byte)'E')
                    throw new InstallerException("Invalid Streamer.bot SBAE envelope: " + Path.GetFileName(path));
                using (var input = new MemoryStream(packed, 4, packed.Length - 4, false))
                using (var gzip = new GZipStream(input, CompressionMode.Decompress))
                using (var output = new MemoryStream())
                {
                    byte[] buffer = new byte[81920];
                    int read;
                    while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (output.Length > 32 * 1024 * 1024 - read) throw new InstallerException("Streamer.bot import JSON is too large.");
                        output.Write(buffer, 0, read);
                    }
                    string text = Encoding.UTF8.GetString(output.ToArray()).TrimStart('\uFEFF');
                    return Json.ParseObject(text);
                }
            }
            catch (InstallerException) { throw; }
            catch (Exception ex) { throw new InstallerException("Cannot decode Streamer.bot import: " + Path.GetFileName(path), ex); }
        }

        internal static Dictionary<string, object> Data(Dictionary<string, object> document, string expectedVersion)
        {
            if (Json.Int32(document, "version") != 24
                || !string.Equals(Json.String(document, "exportedFrom"), "1.0.7", StringComparison.Ordinal))
                throw new InstallerException("Unsupported Streamer.bot import schema.");
            Dictionary<string, object> meta = Json.RequiredObject(document, "meta");
            if (!string.Equals(Json.String(meta, "version"), expectedVersion, StringComparison.Ordinal))
                throw new InstallerException("Streamer.bot import version differs from the installer payload.");
            return Json.RequiredObject(document, "data");
        }
    }
}
