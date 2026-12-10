using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace TipBotUpdater.Tests
{
    internal static class ReleaseClientTests
    {
        internal static void GitHubArrayListAssets()
        {
            const string url = "https://github.com/serovnikmik/tipbot/releases/download/v2.0.2/package.zip";
            var asset = new Dictionary<string, object>
            {
                { "name", "package.zip" },
                { "browser_download_url", url }
            };
            var assets = new ArrayList { asset };
            MethodInfo method = typeof(ReleaseClient).GetMethod(
                "FindExactAsset", BindingFlags.NonPublic | BindingFlags.Static);
            string actual = (string)method.Invoke(null, new object[] { assets, "package.zip" });
            Assert.Equal(url, actual);
        }
    }
}
