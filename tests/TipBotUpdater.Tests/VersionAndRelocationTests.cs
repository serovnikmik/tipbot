using System;

namespace TipBotUpdater.Tests
{
    internal static class VersionTests
    {
        internal static void StrictStable()
        {
            string[] valid = { "0.0.0", "1.2.3", "10.20.30", "2147483647.0.1" };
            foreach (string value in valid)
            {
                StableVersion version = StableVersion.Parse(value);
                Assert.Equal(value, version.Canonical);
            }
            string[] invalid = { "", " ", "v1.2.3", "1.2", "1.2.3.4", "01.2.3", "1.02.3", "1.2.03",
                "1.2.3-beta", "1.2.3+build", "1.2.-3", "1. 2.3", "1.2.3 ", "2147483648.0.0" };
            foreach (string value in invalid)
            {
                StableVersion ignored;
                Assert.True(!StableVersion.TryParse(value, out ignored), "Invalid version accepted: " + value);
            }
        }

        internal static void NamesAndTags()
        {
            StableVersion version = StableVersion.Parse("1.2.3");
            Assert.Equal("TipBot-v1.2.3-friend-release.zip", version.PackageFileName);
            Assert.Equal("TipBot-v1.2.3-friend-release.zip.sha256", version.ChecksumFileName);
            Assert.True(version.MatchesReleaseTag("v1.2.3"), "Canonical v tag rejected.");
            Assert.True(version.MatchesReleaseTag("1.2.3"), "Canonical tag rejected.");
            Assert.True(!version.MatchesReleaseTag("V1.2.3"), "Non-exact tag accepted.");
            Assert.True(!version.MatchesReleaseTag("v1.2.4"), "Wrong tag accepted.");
        }
    }

    internal static class RelocationTests
    {
        internal static void Plan()
        {
            using (DisposableDirectory temp = new DisposableDirectory())
            {
                string installRoot = System.IO.Path.Combine(temp.Path, "TipStreamers.bot");
                RelocationPlan first = SelfRelocator.CreatePlan("1.2.3", installRoot);
                RelocationPlan second = SelfRelocator.CreatePlan("1.2.3", installRoot);
                Assert.Equal(System.IO.Path.Combine(installRoot, "updates"), System.IO.Path.GetDirectoryName(first.WorkRoot));
                Assert.True(first.WorkRoot != second.WorkRoot, "Relocation work directory is not unique.");
                Assert.Equal(first.RunnerPath, System.IO.Path.Combine(first.WorkRoot, "runner", "TipBotUpdater.exe"));
                Assert.True(first.RunnerArguments.StartsWith("--runner \"", StringComparison.Ordinal), "Runner arguments are not quoted.");
                Assert.True(first.RunnerArguments.EndsWith(" 1.2.3", StringComparison.Ordinal), "Expected version argument missing.");
                Guid id;
                Assert.True(Guid.TryParseExact(System.IO.Path.GetFileName(first.WorkRoot), "D", out id), "Work directory is not a GUID.");
            }
        }

        internal static void Quoting()
        {
            Assert.Equal("simple", SelfRelocator.QuoteArgument("simple"));
            Assert.Equal("\"a b\"", SelfRelocator.QuoteArgument("a b"));
            Assert.Equal("\"a\\\"b\"", SelfRelocator.QuoteArgument("a\"b"));
            Assert.Equal("\"a b\\\\\"", SelfRelocator.QuoteArgument("a b\\"));
            Assert.Equal("\"\"", SelfRelocator.QuoteArgument(""));
        }
    }
}
