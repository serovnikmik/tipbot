using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace TipBotInstaller.Tests
{
    internal static class ProtocolTests
    {
        internal static void ObsAuthenticationVector()
        {
            Assert.Equal("zTM5ki6L2vVvBQiTG9ckH1Lh64AbnCf6XZ226UmnkIA=",
                ObsAuthentication.Compute("password", "salt", "challenge"));
        }

        internal static void TwitchAccounts()
        {
            var response = new Dictionary<string, object>
            {
                { "broadcaster", new Dictionary<string, object>
                {
                    { "twitch", new Dictionary<string, object> { { "id", "1" }, { "login", "channel" }, { "connected", true } } }
                } },
                { "bot", new Dictionary<string, object>
                {
                    { "twitch", new Dictionary<string, object> { { "id", "2" }, { "login", "chatbot" }, { "isBot", true } } }
                } }
            };
            TipBotInstaller.TwitchAccounts accounts = TipBotInstaller.TwitchAccounts.Parse(response);
            Assert.True(accounts.BroadcasterConnected && accounts.BotConnected, "Twitch accounts were not detected.");
            Assert.Equal("1", accounts.BroadcasterId);
            Assert.Equal("2", accounts.BotId);
            Assert.True(!accounts.UsesSameAccount, "Distinct Twitch accounts were misclassified.");
            var official = new Dictionary<string, object>
            {
                { "platforms", new Dictionary<string, object>
                {
                    { "twitch", new Dictionary<string, object>
                    {
                        { "broadcastUser", "same" }, { "broadcastUserName", "Same" }, { "broadcastUserId", "1" },
                        { "botUser", "same" }, { "botUserName", "Same" }, { "botUserId", "1" }
                    } }
                } },
                { "connected", new object[] { "twitch" } }, { "disconnected", new object[0] }
            };
            TipBotInstaller.TwitchAccounts same = TipBotInstaller.TwitchAccounts.Parse(official);
            Assert.True(same.BroadcasterConnected && same.BotConnected, "Official GetBroadcaster fields were not detected.");
            Assert.True(same.UsesSameAccount, "Single-account test mode was not accepted.");
            Assert.Equal("1", same.BroadcasterId);
            Assert.Equal("1", same.BotId);
        }

        internal static void ZipTraversal()
        {
            using (var temporary = new DisposableDirectory())
            {
                string archive = Path.Combine(temporary.Path, "bad.zip");
                using (ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Create))
                using (var writer = new StreamWriter(zip.CreateEntry("../escape.txt").Open())) writer.Write("bad");
                Assert.Throws(() => SafeZip.Extract(archive, Path.Combine(temporary.Path, "out"), 10, 1024));
                Assert.True(!File.Exists(Path.Combine(temporary.Path, "escape.txt")), "ZIP traversal wrote outside the fixture.");
            }
        }

        internal static void HostReleasePin()
        {
            Assert.Equal("1.0.7", HostDownloader.Version);
            Assert.Equal(28304542, HostDownloader.ExpectedBytes);
            Assert.Equal("47a4e56f7a8a3e5f09ec16a5ba14c50e034dd98d67d2dc1ec89a671994c1f5c5", HostDownloader.ExpectedSha256);
            Assert.Throws(() => SetupValidation.ChannelName(" \t "));
            Assert.Equal("test_channel", SetupValidation.ChannelName("  test_channel  "));
            InstallPaths custom = InstallPaths.ForDriveRoot(@"D:\");
            Assert.Equal(@"D:\TipStreamers.bot\app", custom.AppRoot);
            Assert.Equal(@"D:\TipStreamers.bot\app\Streamer.bot.exe", custom.HostExe);
            Assert.Throws(() => InstallPaths.ForDriveRoot(@"D:\Apps\Streaming"));
            const string donationUrl = "https://www.donationalerts.com/widget/alerts?group_id=1&token=abc_DEF-123";
            Assert.Equal(donationUrl, SetupValidation.DonationAlertsUrl(donationUrl));
            Assert.Equal(donationUrl, SetupValidation.DonationAlertsUrl("\u200B" + donationUrl + "\uFEFF"));
            Assert.Equal("", SetupValidation.DonationAlertsUrl("  "));
            Assert.Throws(() => SetupValidation.DonationAlertsUrl("https://www.donationalerts.com/widget/alerts?group_id=1&token=bad token"));
            Assert.Throws(() => SetupValidation.DonationAlertsUrl("not-a-url"));
            var daReady = new Dictionary<string, object>
            {
                { "status", "ok" },
                { "variables", new Dictionary<string, object>
                {
                    { "da.donation.reconciliation.baseline.v1", new Dictionary<string, object>
                    {
                        { "name", "da.donation.reconciliation.baseline.v1" }, { "value", "1" }, { "lastWrite", "test" }
                    } }
                } }
            };
            Assert.True(StreamerBotClient.IsDonationAlertsReadyResponse(daReady), "DA baseline readiness was not detected.");
            var daNotReady = new Dictionary<string, object> { { "status", "error" } };
            Assert.True(!StreamerBotClient.IsDonationAlertsReadyResponse(daNotReady), "Missing DA baseline must remain pending.");
            string archive = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TipStreamersSetup.payload.zip");
            Assert.True(new FileInfo(archive).Length > 1000000, "Real test payload is missing.");
        }
    }
}
