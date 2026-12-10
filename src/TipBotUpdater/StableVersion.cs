using System;
using System.Globalization;

namespace TipBotUpdater
{
    public sealed class StableVersion : IEquatable<StableVersion>
    {
        private StableVersion(int major, int minor, int patch)
        {
            Major = major;
            Minor = minor;
            Patch = patch;
            Canonical = string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}", major, minor, patch);
        }

        public int Major { get; private set; }
        public int Minor { get; private set; }
        public int Patch { get; private set; }
        public string Canonical { get; private set; }
        public string PackageFileName { get { return "TipBot-v" + Canonical + "-friend-release.zip"; } }
        public string ChecksumFileName { get { return PackageFileName + ".sha256"; } }

        public static StableVersion Parse(string value)
        {
            StableVersion result;
            if (!TryParse(value, out result))
                throw new UpdateException("Expected version must be a strict stable three-part numeric version.");
            return result;
        }

        public static bool TryParse(string value, out StableVersion version)
        {
            version = null;
            if (string.IsNullOrEmpty(value)) return false;
            string[] parts = value.Split('.');
            if (parts.Length != 3) return false;
            int[] numbers = new int[3];
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.Length == 0 || (part.Length > 1 && part[0] == '0')) return false;
                for (int j = 0; j < part.Length; j++)
                    if (part[j] < '0' || part[j] > '9') return false;
                if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])) return false;
            }
            version = new StableVersion(numbers[0], numbers[1], numbers[2]);
            return true;
        }

        public bool MatchesReleaseTag(string tag)
        {
            return string.Equals(tag, Canonical, StringComparison.Ordinal) ||
                   string.Equals(tag, "v" + Canonical, StringComparison.Ordinal);
        }

        public bool Equals(StableVersion other)
        {
            return other != null && string.Equals(Canonical, other.Canonical, StringComparison.Ordinal);
        }

        public override bool Equals(object obj) { return Equals(obj as StableVersion); }
        public override int GetHashCode() { return StringComparer.Ordinal.GetHashCode(Canonical); }
        public override string ToString() { return Canonical; }
    }
}
