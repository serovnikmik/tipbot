using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;

namespace TipBotUpdater
{
    internal sealed class ReleaseDownload
    {
        internal string ZipUrl;
        internal string ChecksumUrl;
    }

    internal static class ReleaseClient
    {
        private const string LatestReleaseUrl = "https://api.github.com/repos/serovnikmik/tipbot/releases/latest";

        internal static ReleaseDownload ResolveLatest(DownloadClient client, StableVersion expected)
        {
            string json = client.DownloadString(LatestReleaseUrl, 4 * 1024 * 1024, "application/vnd.github+json");
            Dictionary<string, object> release = JsonUtility.ReadObject(json, "GitHub release");
            string tag = JsonUtility.GetRequiredString(release, "tag_name", "GitHub release");
            if (!expected.MatchesReleaseTag(tag)) throw new UpdateException("Latest GitHub release does not match the expected version.");
            if (IsTrue(release, "draft") || IsTrue(release, "prerelease"))
                throw new UpdateException("Latest GitHub release is not stable.");
            object assetsValue;
            IEnumerable assets = release.TryGetValue("assets", out assetsValue) ? assetsValue as IEnumerable : null;
            if (assets == null || assetsValue is string) throw new UpdateException("GitHub release assets are missing.");
            string zipUrl = FindExactAsset(assets, expected.PackageFileName);
            string checksumUrl = FindExactAsset(assets, expected.ChecksumFileName);
            return new ReleaseDownload { ZipUrl = zipUrl, ChecksumUrl = checksumUrl };
        }

        private static bool IsTrue(Dictionary<string, object> value, string key)
        {
            object item;
            return value.TryGetValue(key, out item) && item is bool && (bool)item;
        }

        private static string FindExactAsset(IEnumerable assets, string name)
        {
            string result = null;
            foreach (object item in assets)
            {
                Dictionary<string, object> asset = item as Dictionary<string, object>;
                if (asset == null) throw new UpdateException("GitHub release contains an invalid asset entry.");
                object assetName;
                if (!asset.TryGetValue("name", out assetName) || !(assetName is string)) continue;
                if (!string.Equals((string)assetName, name, StringComparison.Ordinal)) continue;
                if (result != null) throw new UpdateException("GitHub release contains duplicate required assets.");
                result = JsonUtility.GetRequiredString(asset, "browser_download_url", "GitHub asset");
            }
            if (result == null) throw new UpdateException("GitHub release is missing an exact required asset.");
            return result;
        }
    }
}
