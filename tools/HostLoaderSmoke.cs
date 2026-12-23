using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

[Serializable]
public sealed class SmokeReport
{
    public int ChildDomainId;
    public int MessageCount;
    public int AlertCount;
    public int BackupCount;
    public long DatabaseBytes;
    public string ExternalId;
    public string BalanceResponse;
    public string TipBotLocation;
    public string SqliteLocation;
}

public sealed class RemoteSmokeRunner : MarshalByRefObject
{
    public SmokeReport Run(string appRoot, int defaultDomainId)
    {
        if (AppDomain.CurrentDomain.Id == defaultDomainId)
            throw new InvalidOperationException("Central adapter did not execute in a separate AppDomain.");
        string tipBotRoot = Path.Combine(appRoot, "TipBot");
        string database = Path.Combine(tipBotRoot, "data", "tipbot.db");
        CPHHost.Reset();
        CPHInline_TipBotAdapterSmoke adapter = new CPHInline_TipBotAdapterSmoke();
        if (adapter.Execute()) throw new InvalidOperationException("Standalone central Execute must return false.");
        Require(adapter.Startup(), "Startup");
        if (ExtensionBridgeState(adapter) != null)
            throw new InvalidOperationException("Missing extension.local.json did not leave the bridge disabled.");
        if (!CPHHost.Logs.Contains("INFO: TipBot Twitch diagnostic: bot-ready=true; login=smoke_bot"))
            throw new InvalidOperationException("Startup did not log the sanitized ready bot identity.");
        File.WriteAllText(Path.Combine(tipBotRoot, "config", "extension.local.json"),
            "{\"enabled\":false}", new UTF8Encoding(false));
        CPHHost.Bot = null;
        Require(adapter.Startup(), "Startup with unavailable bot");
        if (ExtensionBridgeState(adapter) != null)
            throw new InvalidOperationException("Disabled extension.local.json started a bridge.");
        if (!CPHHost.Logs.Contains("WARN: TipBot Twitch diagnostic: bot-ready=false; bot-only sends exit before Helix"))
            throw new InvalidOperationException("Startup did not log the unavailable bot diagnostic.");
        File.WriteAllText(Path.Combine(tipBotRoot, "config", "extension.local.json"),
            "{\"enabled\":true,\"ebsUrl\":\"ws://example.invalid/ws/tipbot\","
            + "\"channelId\":\"123456\",\"channelToken\":\"not-a-real-token\"}", new UTF8Encoding(false));
        CPHHost.BotError = new InvalidOperationException("sensitive diagnostic detail");
        Require(adapter.Startup(), "Startup with bot diagnostic exception and invalid extension config");
        if (ExtensionBridgeState(adapter) != null
            || !CPHHost.Logs.Any(line => line.StartsWith(
                "ERROR: TipBot extension bridge startup; existing recovery remains available failed (", StringComparison.Ordinal)))
            throw new InvalidOperationException("Invalid enabled extension configuration was not parsed/rejected without breaking startup recovery.");
        if (!CPHHost.Logs.Contains("WARN: TipBot Twitch diagnostic failed (InvalidOperationException).")
            || CPHHost.Logs.Any(line => line.Contains("sensitive diagnostic detail")))
            throw new InvalidOperationException("Bot diagnostic exception logging was not sanitized by type only.");
        CPHHost.BotError = null;
        CPHHost.Bot = new TwitchUserInfo { UserLogin = "smoke_bot" };
        if (!File.Exists(database) || new FileInfo(database).Length == 0)
            throw new InvalidOperationException("Startup did not initialize a real temporary SQLite database.");

        Assembly tipBot = LoadedAssembly("TipBot");
        Assembly sqlite = LoadedAssembly("System.Data.SQLite");
        string expectedTipBot = Path.GetFullPath(Path.Combine(tipBotRoot, "bin", "TipBot.dll"));
        string expectedSqlite = Path.GetFullPath(Path.Combine(tipBotRoot, "bin", "System.Data.SQLite.dll"));
        if (!string.Equals(Path.GetFullPath(tipBot.Location), expectedTipBot, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFullPath(sqlite.Location), expectedSqlite, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Managed assemblies were not loaded from deployed-style bin.");

        CPHHost.SetIdentity("smoke-chat-0001");
        Require(adapter.ProcessChatMessage(), "ProcessChatMessage");
        CPHHost.SetIdentity("smoke-tip-0001");
        Require(adapter.TipCommand(), "TipCommand");
        object tipResponse;
        if (CPHHost.Messages.Count != 0 || !CPHHost.Args.TryGetValue("tipBotResponse", out tipResponse)
            || !string.Equals(tipResponse as string, "", StringComparison.Ordinal))
            throw new InvalidOperationException("Successful tip must leave an explicitly empty native response without chat garbage.");
        object overlay = OverlayService(adapter);
        string markerCache, markerContentType;
        byte[] markerBytes = RequestBytes((string)Property(overlay, "BaseUrl") + "extension/marker",
            out markerCache, out markerContentType);
        string marker = Encoding.UTF8.GetString(markerBytes);
        if (markerCache != "no-store" || !markerContentType.StartsWith("text/html", StringComparison.Ordinal)
            || !marker.Contains("opacity:.85") || !marker.Contains("100% 100%")
            || marker.Contains("<script") || marker.Contains("fetch(") || marker.Contains("Twitch.ext"))
            throw new InvalidOperationException("Extension marker route violated its exact transparent/no-script contract.");
        string pngCache, pngContentType;
        byte[] servedPng = RequestBytes((string)Property(overlay, "BaseUrl")
            + "assets/tip-button-inactive-112x50.png", out pngCache, out pngContentType);
        byte[] runtimePng = File.ReadAllBytes(Path.Combine(tipBotRoot, "assets", "tip-button-inactive-112x50.png"));
        if (pngContentType != "image/png" || !servedPng.SequenceEqual(runtimePng))
            throw new InvalidOperationException("Extension marker PNG was not served byte-identically.");
        CPHHost.ObsConnected = true;
        CPHHost.ObsRawHandler = (requestType, data) => "{\"baseWidth\":1920,\"baseHeight\":1080}";
        Require(adapter.RetryOutbox(), "OBS overlay refresh");
        Require(adapter.RetryOutbox(), "OBS overlay refresh only once");
        MethodInfo obsConnectedMethod = typeof(CPHInline_TipBotAdapterSmoke).GetMethod(
            "IsObsConnected", BindingFlags.Instance | BindingFlags.NonPublic);
        MethodInfo obsRawMethod = typeof(CPHInline_TipBotAdapterSmoke).GetMethod(
            "SendObsRaw", BindingFlags.Instance | BindingFlags.NonPublic);
        if (!(bool)obsConnectedMethod.Invoke(adapter, new object[0])
            || (string)obsRawMethod.Invoke(adapter, new object[] { "GetVideoSettings", "{}" })
                != "{\"baseWidth\":1920,\"baseHeight\":1080}"
            || !CPHHost.ObsRawCalls.SequenceEqual(new[] {
                "PressInputPropertiesButton|{\"inputName\":\"Типы\",\"propertyName\":\"refreshnocache\"}",
                "GetVideoSettings|{}" }))
            throw new InvalidOperationException("Adapter did not use the existing OBS connection-0 raw delegates.");
        CPHHost.ObsConnected = false;
        CPHHost.ObsRawHandler = null;
        if (CPHHost.AlertExternalIds.Count != 0 || CPHHost.ExecutedMethods.Count != 0)
            throw new InvalidOperationException("Production tip still called DonationAlerts Custom Alerts.");
        object snapshot = Invoke(overlay, "GetQueueSnapshot");
        if (Count(snapshot, "Active") != 1 || Count(snapshot, "Pending") != 0)
            throw new InvalidOperationException("Tip did not enqueue exactly one active local-overlay item.");
        string expectedExternalId = StableExternalId("smoke-tip-0001");
        object firstAlert = Item(snapshot, "Active", 0);
        string firstOutboxId = (string)Property(firstAlert, "Id");
        if ((string)Property(firstAlert, "DisplayName") != "Smoke_User"
            || (string)Property(firstAlert, "BroadcasterName") != "RAKIYANA")
            throw new InvalidOperationException("Local overlay alert names changed.");

        CPHHost.Args.Clear();
        CPHHost.Args["daId"] = "smoke-donation-0001";
        CPHHost.Args["daCreatedAt"] = "2026-12-07T00:00:00Z";
        CPHHost.Args["daUsername"] = "Smoke_User";
        CPHHost.Args["daType"] = "text";
        CPHHost.Args["daAmount"] = "149.99";
        CPHHost.Args["daCurrency"] = "RUB";
        CPHHost.Args["daAmountConverted"] = "149.99";
        CPHHost.Args["daMessage"] = "тип smoke";
        Require(adapter.ProcessDonation(), "ProcessDonation");
        Require(adapter.ProcessDonation(), "duplicate ProcessDonation");

        CPHHost.SetIdentity("smoke-balance-0001");
        Require(adapter.BalanceCommand(), "BalanceCommand");
        if (!CPHHost.Logs.Contains("INFO: TipBot response diagnostic: bot-ready=true; login=smoke_bot"))
            throw new InvalidOperationException("Response did not log the exact ready bot guard state.");
        if (!CPHHost.Logs.Contains("INFO: TipBot response diagnostic: broadcaster-ready=true; login=smoke_broadcaster"))
            throw new InvalidOperationException("Response did not log the exact ready broadcaster guard state.");
        string balance = CPHHost.Messages[CPHHost.Messages.Count - 1];
        if (balance != "@Smoke_User: 2/3, дополнительных: 9")
            throw new InvalidOperationException("Balance response or donation credit changed: " + balance);
        CPHHost.SetIdentity("smoke-tip-0002");
        CPHHost.Args["color"] = "#a1B2c3";
        Require(adapter.TipCommand(), "TipCommand with local overlay color");
        snapshot = Invoke(overlay, "GetQueueSnapshot");
        if (Count(snapshot, "Active") != 2 || CPHHost.ExecutedMethods.Count != 0)
            throw new InvalidOperationException("Second local-overlay enqueue or DonationAlerts isolation failed.");
        object secondAlert = Item(snapshot, "Active", 1);
        if ((string)Property(secondAlert, "Color") != "#A1B2C3")
            throw new InvalidOperationException("Official Twitch chat color was not validated and normalized.");
        Require(adapter.RetryOutbox(), "RetryOutbox with claimed local-overlay items");
        if (Count(Invoke(overlay, "GetQueueSnapshot"), "Active") != 2)
            throw new InvalidOperationException("Retry duplicated an unexpired local-overlay item.");

        // Pause blocks only new tip activations. Existing queue, donations and admin grants continue.
        object engine = Engine(adapter);
        string smokeUserId = (string)CPHHost.Args["userId"];
        Invoke(engine, "SetTipsPaused", new object[] { true });
        CPHHost.SetIdentity("smoke-tip-paused-0001");
        Require(adapter.TipCommand(), "TipCommand while paused");
        if (CPHHost.Messages[CPHHost.Messages.Count - 1]
            != "@Smoke_User: приём типов приостановлен."
            || Count(Invoke(overlay, "GetQueueSnapshot"), "Active") != 2)
            throw new InvalidOperationException("Paused tip changed the response or the existing overlay queue.");
        string baseUrl = (string)Property(overlay, "BaseUrl");
        string adminHtml = RequestText(baseUrl + "admin", false);
        string adminSnapshot = RequestText(baseUrl + "admin/api/snapshot", false);
        if (!adminHtml.Contains("TipBot") || !adminSnapshot.Contains("\"paused\":true")
            || !adminSnapshot.Contains("\"donationPaidTotal\":\"6\"")
            || !adminSnapshot.Contains("\"paidBalance\":\"9\""))
            throw new InvalidOperationException("Admin snapshot did not expose the expected paused state, donation total and balance: " + adminSnapshot);
        string adjustmentId = Guid.NewGuid().ToString("D");
        string paidUrl = baseUrl + "admin/api/paid?userId=" + smokeUserId + "&delta=1&requestId=" + adjustmentId;
        string adjusted = RequestText(paidUrl, true);
        string duplicateAdjusted = RequestText(paidUrl, true);
        string restoredUrl = baseUrl + "admin/api/paid?userId=" + smokeUserId + "&delta=-1&requestId=" + Guid.NewGuid().ToString("D");
        string restored = RequestText(restoredUrl, true);
        if (!adjusted.Contains("\"paidBalance\":\"10\"") || !duplicateAdjusted.Contains("\"duplicate\":true")
            || !restored.Contains("\"paidBalance\":\"9\""))
            throw new InvalidOperationException("Admin paid adjustment or requestId deduplication failed.");

        // Runtime price changes affect only future donations. Test marking changes only stats.
        string pricing = RequestText(baseUrl + "admin/api/donation-rate?paidTipsPerUnit=2&donationUnitRub=50", true);
        if (!pricing.Contains("\"paidTipsPerUnit\":2") || !pricing.Contains("\"donationUnitRub\":50"))
            throw new InvalidOperationException("Donation pricing update failed.");
        CPHHost.Args.Clear();
        CPHHost.Args["daId"] = "smoke-donation-pricing-0001";
        CPHHost.Args["daCreatedAt"] = "2026-12-09T00:00:00Z";
        CPHHost.Args["daUsername"] = "Smoke_User";
        CPHHost.Args["daType"] = "text";
        CPHHost.Args["daAmount"] = "50.00";
        CPHHost.Args["daCurrency"] = "RUB";
        CPHHost.Args["daAmountConverted"] = "50.00";
        CPHHost.Args["daMessage"] = "тип pricing";
        Require(adapter.ProcessDonation(), "Donation with runtime pricing");
        string pricedSnapshot = RequestText(baseUrl + "admin/api/snapshot", false);
        if (!pricedSnapshot.Contains("\"donationPaidTotal\":\"8\"")
            || !pricedSnapshot.Contains("\"donationRevenueRub\":\"199.99\""))
            throw new InvalidOperationException("Runtime pricing or revenue snapshot failed: " + pricedSnapshot);
        string markedTest = RequestText(baseUrl + "admin/api/donation/test?id=smoke-donation-pricing-0001", true);
        string afterTest = RequestText(baseUrl + "admin/api/snapshot", false);
        if (!markedTest.Contains("\"isTest\":true") || !afterTest.Contains("\"donationPaidTotal\":\"6\"")
            || !afterTest.Contains("\"donationRevenueRub\":\"149.99\""))
            throw new InvalidOperationException("Test donation changed more than donation statistics.");
        RequestText(baseUrl + "admin/api/paid?userId=" + smokeUserId
            + "&delta=-1&requestId=" + Guid.NewGuid().ToString("D"), true);
        string restorePricedBalance = RequestText(baseUrl + "admin/api/paid?userId=" + smokeUserId
            + "&delta=-1&requestId=" + Guid.NewGuid().ToString("D"), true);
        string restorePricing = RequestText(baseUrl + "admin/api/donation-rate?paidTipsPerUnit=3&donationUnitRub=50", true);
        if (!restorePricedBalance.Contains("\"paidBalance\":\"9\"") || !restorePricing.Contains("\"paidTipsPerUnit\":3"))
            throw new InvalidOperationException("Pricing test cleanup failed.");

        CPHHost.SetAdminCommand("smoke-admin-denied", 1, false, "Smoke_User 100");
        if (adapter.AdminGrantCommand())
            throw new InvalidOperationException("Viewer passed the admin role gate.");
        CPHHost.SetAdminCommand("smoke-admin-missing", null, null, "Smoke_User 100");
        if (adapter.AdminGrantCommand())
            throw new InvalidOperationException("Missing authorization arguments passed the admin gate.");

        CPHHost.SetAdminCommand("smoke-admin-bool-broadcaster", null, null, "unknown_lurker 1");
        CPHHost.Args["isBroadcaster"] = true;
        CPHHost.Args["input0"] = "ignored-input0";
        Require(adapter.AdminGrantCommand(), "Boolean isBroadcaster authorization with ignored input0");
        CPHHost.SetAdminCommand("smoke-admin-bool-moderator", null, true, "unknown_lurker 1");
        Require(adapter.AdminGrantCommand(), "Boolean isModerator authorization without role");
        CPHHost.SetAdminCommand("smoke-admin-string-moderator", null, "true", "unknown_lurker 1");
        Require(adapter.AdminGrantCommand(), "String isModerator authorization");
        CPHHost.SetAdminCommand("smoke-admin-role-moderator", "3", null, "unknown_lurker 1");
        Require(adapter.AdminGrantCommand(), "String moderator role authorization");
        CPHHost.SetAdminCommand("smoke-admin-id-broadcaster", null, null, "unknown_lurker 1");
        CPHHost.Args["broadcastUserId"] = CPHHost.Args["userId"];
        Require(adapter.AdminGrantCommand(), "Broadcaster user ID authorization");

        CPHHost.SetAdminCommand("smoke-admin-invalid", 3, true, "Smoke_User 0");
        if (adapter.AdminGrantCommand())
            throw new InvalidOperationException("Zero admin grant was accepted.");
        CPHHost.SetAdminCommand("smoke-admin-raw-full", 3, true, "!датьтипы unknown_lurker 1");
        Require(adapter.AdminGrantCommand(), "full-command rawInput parser");
        if (!CPHHost.Messages[CPHHost.Messages.Count - 1].Contains("не найден"))
            throw new InvalidOperationException("Full-command rawInput was not parsed through to target lookup.");
        CPHHost.SetAdminCommand("smoke-admin-prefix-raw", 3, true, "!датьтипыfake Smoke_User 100");
        if (adapter.AdminGrantCommand())
            throw new InvalidOperationException("Invalid command prefix in rawInput was accepted.");
        CPHHost.SetAdminCommand("smoke-admin-prefix-message", 3, true, "Smoke_User 100",
            "!датьтипыfake Smoke_User 100");
        if (adapter.AdminGrantCommand())
            throw new InvalidOperationException("Invalid full message was bypassed by valid rawInput.");
        CPHHost.SetAdminCommand("smoke-admin-unknown", 3, true, "unknown_lurker 3");
        CPHHost.BotError = new InvalidOperationException("sensitive response diagnostic detail");
        Require(adapter.AdminGrantCommand(), "unknown admin target handling");
        CPHHost.BotError = null;
        if (!CPHHost.Logs.Contains("INFO: TipBot response diagnostic: bot-ready=false; diagnostic=InvalidOperationException")
            || CPHHost.Logs.Any(line => line.Contains("sensitive response diagnostic detail")))
            throw new InvalidOperationException("Response bot diagnostic exception was not sanitized or blocked the response.");
        if (!CPHHost.Messages[CPHHost.Messages.Count - 1].Contains("не найден"))
            throw new InvalidOperationException("Unknown admin target did not receive a clear response.");

        CPHHost.SetAdminCommand("smoke-admin-moderator", "3", "true", "  @SMOKE_USER \t 5  ");
        Require(adapter.AdminGrantCommand(), "moderator AdminGrantCommand");
        if (CPHHost.Messages[CPHHost.Messages.Count - 1]
            != "@Smoke_User: начислено 5 дополнительных типов. теперь 1/3 + 14 типов")
            throw new InvalidOperationException("Admin grant response template changed: " + CPHHost.Messages[CPHHost.Messages.Count - 1]);
        int messageCount = CPHHost.Messages.Count;
        Require(adapter.AdminGrantCommand(), "duplicate moderator AdminGrantCommand");
        if (CPHHost.Messages.Count != messageCount)
            throw new InvalidOperationException("Duplicate admin msgId produced another confirmation.");
        CPHHost.SetAdminCommand("smoke-admin-broadcaster", "4", null, null,
            "!датьтипы   @smoke_user\t2");
        Require(adapter.AdminGrantCommand(), "broadcaster AdminGrantCommand/full-message parser");
        if (CPHHost.Messages[CPHHost.Messages.Count - 1]
            != "@Smoke_User: начислено 2 дополнительных типов. теперь 1/3 + 16 типов")
            throw new InvalidOperationException("Second admin grant response template changed: " + CPHHost.Messages[CPHHost.Messages.Count - 1]);
        if (Count(Invoke(overlay, "GetQueueSnapshot"), "Active") != 2)
            throw new InvalidOperationException("Admin grant created a tip alert/outbox dispatch.");
        CPHHost.SetIdentity("smoke-balance-0002");
        CPHHost.Bot = null;
        CPHHost.Broadcaster = null;
        Require(adapter.BalanceCommand(), "BalanceCommand after admin grants");
        if (!CPHHost.Logs.Contains("INFO: TipBot response diagnostic: bot-ready=false"))
            throw new InvalidOperationException("Response did not log the unavailable bot guard state.");
        if (!CPHHost.Logs.Contains("INFO: TipBot response diagnostic: broadcaster-ready=false"))
            throw new InvalidOperationException("Response did not log the unavailable broadcaster guard state.");
        CPHHost.Bot = new TwitchUserInfo { UserLogin = "smoke_bot" };
        CPHHost.Broadcaster = new TwitchUserInfo { UserLogin = "smoke_broadcaster" };
        balance = CPHHost.Messages[CPHHost.Messages.Count - 1];
        if (balance != "@Smoke_User: 1/3, дополнительных: 16")
            throw new InvalidOperationException("Admin grants/duplicate/role checks changed the wrong balance: " + balance);

        SetDailyCap(tipBot, engine, 5);
        CPHHost.SetIdentity("smoke-balance-custom-cap");
        Require(adapter.BalanceCommand(), "BalanceCommand with nondefault daily cap");
        balance = CPHHost.Messages[CPHHost.Messages.Count - 1];
        if (balance != "@Smoke_User: 1/5, дополнительных: 16")
            throw new InvalidOperationException("Balance response did not use the nondefault daily cap: " + balance);
        CPHHost.SetAdminCommand("smoke-admin-custom-cap", 3, true, "Smoke_User 1");
        Require(adapter.AdminGrantCommand(), "AdminGrantCommand with nondefault daily cap");
        if (CPHHost.Messages[CPHHost.Messages.Count - 1]
            != "@Smoke_User: начислено 1 дополнительных типов. теперь 1/5 + 17 типов")
            throw new InvalidOperationException("Admin grant response did not use the nondefault daily cap: "
                + CPHHost.Messages[CPHHost.Messages.Count - 1]);
        SetDailyCap(tipBot, engine, 3);
        string restoredCustomCapGrant = RequestText(baseUrl + "admin/api/paid?userId=" + smokeUserId
            + "&delta=-1&requestId=" + Guid.NewGuid().ToString("D"), true);
        if (!restoredCustomCapGrant.Contains("\"paidBalance\":\"16\""))
            throw new InvalidOperationException("Nondefault daily-cap test cleanup failed.");
        CPHHost.SetIdentity("smoke-balance-default-cap-restored");
        Require(adapter.BalanceCommand(), "BalanceCommand after restoring default daily cap");
        balance = CPHHost.Messages[CPHHost.Messages.Count - 1];
        if (balance != "@Smoke_User: 1/3, дополнительных: 16")
            throw new InvalidOperationException("Default daily cap was not restored: " + balance);

        if ((bool)Invoke(overlay, "Complete", new object[] { long.Parse(firstOutboxId) }) != true
            || Count(Invoke(overlay, "GetQueueSnapshot"), "Active") != 1)
            throw new InvalidOperationException("Browser-equivalent completion did not remove exactly the completed item.");

        Invoke(engine, "SetTipsPaused", new object[] { false });
        CPHHost.SetIdentity("smoke-tip-resumed-0001");
        Require(adapter.TipCommand(), "TipCommand after resume");
        if (Count(Invoke(overlay, "GetQueueSnapshot"), "Active") != 2)
            throw new InvalidOperationException("Resuming tips did not enqueue a new alert.");

        // Local-only tip blocking uses the same fail-closed role evidence as AdminGrant.
        int queueBeforeBlock = QueueCount(overlay);
        CPHHost.SetAdminCommand("smoke-block-viewer", 1, false, "Smoke_User");
        if (adapter.BlockTipsCommand())
            throw new InvalidOperationException("Viewer passed the tip-block role gate.");
        CPHHost.DispatchNativeResponse();
        if (CPHHost.Messages[CPHHost.Messages.Count - 1]
            != "Команда !остудить доступна только стримеру и модераторам.")
            throw new InvalidOperationException("Tip-block denied response is unclear.");
        CPHHost.SetAdminCommand("smoke-block-missing-auth", null, null, "Smoke_User");
        if (adapter.BlockTipsCommand())
            throw new InvalidOperationException("Missing authorization arguments passed the tip-block gate.");
        CPHHost.DispatchNativeResponse();

        CPHHost.SetAdminCommand("smoke-block-input0", 3, true, null);
        CPHHost.Args["input0"] = "Smoke_User";
        if (adapter.BlockTipsCommand())
            throw new InvalidOperationException("input0 was incorrectly accepted as a tip-block target.");
        CPHHost.DispatchNativeResponse();
        if (!CPHHost.Messages[CPHHost.Messages.Count - 1].Contains("Использование: !остудить"))
            throw new InvalidOperationException("Missing tip-block rawInput/message did not produce usage.");
        CPHHost.SetAdminCommand("smoke-block-extra-arg", 3, true, "Smoke_User unexpected");
        if (adapter.BlockTipsCommand())
            throw new InvalidOperationException("Tip-block accepted extra Start-adjusted arguments.");
        CPHHost.DispatchNativeResponse();
        CPHHost.SetAdminCommand("smoke-block-no-arg", 3, true, "!остудить");
        if (adapter.BlockTipsCommand())
            throw new InvalidOperationException("Tip-block accepted a full rawInput command without a target.");
        CPHHost.DispatchNativeResponse();
        CPHHost.SetAdminCommand("smoke-block-precedence", 3, true, "@Smoke_User",
            "!остудитьfake @Smoke_User");
        if (adapter.BlockTipsCommand())
            throw new InvalidOperationException("Invalid full message was bypassed by valid tip-block rawInput.");
        CPHHost.DispatchNativeResponse();

        CPHHost.SetAdminCommand("smoke-block-unknown", 3, true, "unknown_lurker");
        Require(adapter.BlockTipsCommand(), "unknown local tip-block target");
        if (!CPHHost.Messages[CPHHost.Messages.Count - 1].Contains("не найден")
            || !CPHHost.Messages[CPHHost.Messages.Count - 1].Contains("запись не создана автоматически"))
            throw new InvalidOperationException("Unknown tip-block target did not receive a no-create response.");

        CPHHost.SetChatUser("smoke-twin-chat-1", "223456781", "twin_one", "Двойной");
        Require(adapter.ProcessChatMessage(), "first ambiguous-name local user");
        CPHHost.SetChatUser("smoke-twin-chat-2", "223456782", "twin_two", "Двойной");
        Require(adapter.ProcessChatMessage(), "second ambiguous-name local user");
        CPHHost.SetAdminCommand("smoke-block-ambiguous", 3, true, "@Двойной");
        Require(adapter.BlockTipsCommand(), "ambiguous Cyrillic tip-block target");
        if (!CPHHost.Messages[CPHHost.Messages.Count - 1].Contains("неоднозначно"))
            throw new InvalidOperationException("Ambiguous Cyrillic target did not receive a clear response.");

        CPHHost.SetAdminCommand("smoke-block-raw-full", 3, true, "!остудить   @SMOKE_USER");
        Require(adapter.BlockTipsCommand(), "full-command rawInput tip-block parser");
        if (CPHHost.Messages[CPHHost.Messages.Count - 1] != "@Smoke_User: типы заблокированы.")
            throw new InvalidOperationException("Tip-block success response changed.");
        messageCount = CPHHost.Messages.Count;
        Require(adapter.BlockTipsCommand(), "duplicate tip-block msgId");
        if (CPHHost.Messages.Count != messageCount)
            throw new InvalidOperationException("Duplicate tip-block msgId produced another confirmation.");
        CPHHost.SetIdentity("smoke-tip-blocked-0001");
        Require(adapter.TipCommand(), "blocked chat tip");
        if (CPHHost.Messages[CPHHost.Messages.Count - 1] != "ты типать не можешь"
            || QueueCount(overlay) != queueBeforeBlock)
            throw new InvalidOperationException("Blocked chat tip response/no-dispatch contract failed.");

        CPHHost.SetAdminCommand("smoke-unblock-start-adjusted", "3", "true", "  @smoke_user  ");
        Require(adapter.UnblockTipsCommand(), "Start-adjusted rawInput unblock parser");
        if (CPHHost.Messages[CPHHost.Messages.Count - 1] != "@Smoke_User: типы разблокированы.")
            throw new InvalidOperationException("Tip-unblock success response changed.");
        messageCount = CPHHost.Messages.Count;
        Require(adapter.UnblockTipsCommand(), "duplicate tip-unblock msgId");
        if (CPHHost.Messages.Count != messageCount)
            throw new InvalidOperationException("Duplicate tip-unblock msgId produced another confirmation.");
        CPHHost.SetAdminCommand("smoke-block-full-message", 4, null, "invalid rawInput",
            "!остудить   @Smoke_User");
        Require(adapter.BlockTipsCommand(), "full-message tip-block precedence");
        CPHHost.SetAdminCommand("smoke-unblock-full-message", null, null, null,
            "!помиловать @SMOKE_USER");
        CPHHost.Args["isBroadcaster"] = true;
        Require(adapter.UnblockTipsCommand(), "full-message unblock with Boolean broadcaster authorization");
        if (QueueCount(overlay) != queueBeforeBlock)
            throw new InvalidOperationException("Local block/unblock commands created or dispatched a tip alert.");

        // Reuse the existing 30-second action for stream-session detection.
        CPHHost.IsStreaming = true;
        Require(adapter.RetryOutbox(), "Start avatar stream session");
        object avatarSession = Invoke(engine, "GetAvatarSession", new object[0]);
        string firstSessionId = (string)Property(avatarSession, "SessionId");
        Require(adapter.RetryOutbox(), "Reuse avatar stream session");
        string reusedSessionId = (string)Property(Invoke(engine, "GetAvatarSession", new object[0]), "SessionId");
        CPHHost.IsStreaming = false;
        Require(adapter.RetryOutbox(), "End avatar stream session");
        bool endedSession = (bool)Property(Invoke(engine, "GetAvatarSession", new object[0]), "Active");
        CPHHost.IsStreaming = true;
        Require(adapter.RetryOutbox(), "Start next avatar stream session");
        string nextSessionId = (string)Property(Invoke(engine, "GetAvatarSession", new object[0]), "SessionId");
        CPHHost.IsStreaming = false;
        Require(adapter.RetryOutbox(), "End next avatar stream session");
        if (string.IsNullOrWhiteSpace(firstSessionId) || firstSessionId != reusedSessionId
            || endedSession || string.IsNullOrWhiteSpace(nextSessionId) || nextSessionId == firstSessionId)
            throw new InvalidOperationException("Avatar session start/reuse/end semantics failed.");

        Require(adapter.OnlineBackup(), "OnlineBackup");
        string backupDirectory = Path.Combine(Directory.GetParent(appRoot).FullName, "backups", "sqlite");
        int backups = Directory.GetFiles(backupDirectory, "tipbot-*.db").Length;
        if (backups != 1) throw new InvalidOperationException("OnlineBackup did not create exactly one checked backup.");
        int responseDiagnostics = CPHHost.Logs.Count(line =>
            line.StartsWith("INFO: TipBot response diagnostic: bot-ready=", StringComparison.Ordinal));
        int broadcasterDiagnostics = CPHHost.Logs.Count(line =>
            line.StartsWith("INFO: TipBot response diagnostic: broadcaster-ready=", StringComparison.Ordinal));
        if (responseDiagnostics != CPHHost.NonemptyResponseCount
            || broadcasterDiagnostics != CPHHost.NonemptyResponseCount
            || CPHHost.BotReadCount != 3 + CPHHost.NonemptyResponseCount
            || CPHHost.BroadcasterReadCount != CPHHost.NonemptyResponseCount)
            throw new InvalidOperationException("Every native response must have exactly one preceding bot and broadcaster guard diagnostic.");

        // Extension commands use trusted host identity, the same ensure/consume path,
        // direct bot/no-fallback error chat, and stable per-channel idempotency keys.
        const string extensionChannel = "555666777";
        const string extensionViewer = "987654321";
        CPHHost.IsStreaming = true;
        SetExtensionUser(adapter, new TwitchUserInfoEx
        {
            UserId = extensionViewer,
            UserLogin = "trusted_extension_login",
            UserName = "Trusted_Extension_Name",
            ProfileImageUrl = null
        });
        int extensionBaseQueue = QueueCount(overlay);
        int directCount = CPHHost.DirectMessages.Count;
        object extensionFirst = adapter.HandleExtensionTip(ExtensionCommand(
            tipBot, "extension-request-00000001", extensionChannel, extensionViewer));
        RequireExtension(extensionFirst, "success", false, "2", "3", "free");
        string extensionOutbox = (string)Property(extensionFirst, "OutboxId");
        if (string.IsNullOrWhiteSpace(extensionOutbox)
            || QueueCount(overlay) != extensionBaseQueue + 1
            || CPHHost.DirectMessages.Count != directCount)
            throw new InvalidOperationException("Initial extension tip did not preserve 3+3 initialization, outbox dispatch, or silent success.");
        object extensionDuplicate = adapter.HandleExtensionTip(ExtensionCommand(
            tipBot, "extension-request-00000001", extensionChannel, extensionViewer));
        RequireExtension(extensionDuplicate, "success", true, "2", "3", "free");
        if ((string)Property(extensionDuplicate, "OutboxId") != extensionOutbox
            || QueueCount(overlay) != extensionBaseQueue + 1
            || CPHHost.DirectMessages.Count != directCount)
            throw new InvalidOperationException("Same-key extension idempotency spent twice, duplicated an alert, or emitted chat.");

        CPHHost.SetAdminCommand("smoke-extension-block", 3, true, "@trusted_extension_login");
        Require(adapter.BlockTipsCommand(), "block known extension user locally");
        messageCount = CPHHost.Messages.Count;
        Require(adapter.BlockTipsCommand(), "duplicate extension-user block");
        if (CPHHost.Messages.Count != messageCount)
            throw new InvalidOperationException("Duplicate extension-user block emitted another native confirmation.");
        object extensionBlocked = adapter.HandleExtensionTip(ExtensionCommand(
            tipBot, "extension-request-blocked-1", extensionChannel, extensionViewer));
        RequireExtension(extensionBlocked, "blocked", false, "2", "3", "none");
        if (CPHHost.DirectMessages.Count != directCount + 1
            || CPHHost.DirectMessages[CPHHost.DirectMessages.Count - 1] != "ты типать не можешь"
            || QueueCount(overlay) != extensionBaseQueue + 1)
            throw new InvalidOperationException("Blocked Extension wire outcome/direct-chat/no-dispatch parity failed.");
        CPHHost.SetAdminCommand("smoke-extension-unblock", 4, null, "!помиловать trusted_extension_login");
        Require(adapter.UnblockTipsCommand(), "unblock known extension user locally");
        directCount = CPHHost.DirectMessages.Count;

        Invoke(engine, "SetTipsPaused", new object[] { true });
        object extensionPaused = adapter.HandleExtensionTip(ExtensionCommand(
            tipBot, "extension-request-00000002", extensionChannel, extensionViewer));
        RequireExtension(extensionPaused, "paused", false, "2", "3", "none");
        object extensionPausedDuplicate = adapter.HandleExtensionTip(ExtensionCommand(
            tipBot, "extension-request-00000002", extensionChannel, extensionViewer));
        RequireExtension(extensionPausedDuplicate, "paused", true, "2", "3", "none");
        if (CPHHost.DirectMessages.Count != directCount + 2
            || CPHHost.DirectMessages[CPHHost.DirectMessages.Count - 1]
                != "@Trusted_Extension_Name: приём типов приостановлен."
            || QueueCount(overlay) != extensionBaseQueue + 1)
            throw new InvalidOperationException("Paused extension result/direct-chat/no-dispatch parity failed.");

        Invoke(engine, "SetTipsPaused", new object[] { false });
        for (int i = 0; i < 5; i++)
        {
            object spent = adapter.HandleExtensionTip(ExtensionCommand(
                tipBot, "extension-spend-0000000" + i, extensionChannel, extensionViewer));
            if ((string)Property(spent, "Outcome") != "success")
                throw new InvalidOperationException("Extension balance exhaustion setup failed.");
        }
        int exhaustedQueue = QueueCount(overlay);
        object extensionEmpty = adapter.HandleExtensionTip(ExtensionCommand(
            tipBot, "extension-request-00000003", extensionChannel, extensionViewer));
        RequireExtension(extensionEmpty, "no_balance", false, "0", "0", "none");
        object extensionEmptyDuplicate = adapter.HandleExtensionTip(ExtensionCommand(
            tipBot, "extension-request-00000003", extensionChannel, extensionViewer));
        RequireExtension(extensionEmptyDuplicate, "no_balance", true, "0", "0", "none");
        if (CPHHost.DirectMessages.Count != directCount + 4
            || CPHHost.DirectMessages[CPHHost.DirectMessages.Count - 1]
                != "@Trusted_Extension_Name Нет доступных типов. Ежедневные: 0; платные: 0."
            || QueueCount(overlay) != exhaustedQueue)
            throw new InvalidOperationException("No-balance extension result/direct-chat/no-dispatch parity failed.");

        CPHHost.ExtendedUser = null;
        object extensionError = adapter.HandleExtensionTip(ExtensionCommand(
            tipBot, "extension-request-00000004", extensionChannel, extensionViewer));
        RequireExtension(extensionError, "error", false, "0", "0", "none");
        if (CPHHost.DirectMessages.Count != directCount + 5
            || !CPHHost.DirectMessages[CPHHost.DirectMessages.Count - 1].Contains("Не удалось выполнить !tip"))
            throw new InvalidOperationException("Extension identity failure did not return an explicit error and direct chat.");
        CPHHost.ExtendedUser = null;

        object originalProfile = Invoke(engine, "GetChatCommandProfile", new object[0]);
        object restoreProfile = Invoke(engine, "GetChatCommandProfile", new object[0]);
        object editedProfile = originalProfile;
        foreach (object alias in (System.Collections.IEnumerable)Property(editedProfile, "Aliases"))
        {
            if ((string)Property(alias, "Operation") == "tip")
                ((System.Collections.IList)Property(alias, "Commands")).Add("!типнуть");
        }
        foreach (object response in (System.Collections.IEnumerable)Property(editedProfile, "Responses"))
        {
            if ((string)Property(response, "Key") == "tip.paused") SetProperty(response, "Text", "@{user}: стоп типы");
            if ((string)Property(response, "Key") == "balance.success")
                SetProperty(response, "Text", "{user} имеет {free}/{dailyCap} и {paid}");
        }
        object commandProfileRequest = Activator.CreateInstance(tipBot.GetType("TipBot.ChatCommandProfileRequest", true));
        SetProperty(commandProfileRequest, "RequestId", Guid.NewGuid().ToString("D"));
        SetProperty(commandProfileRequest, "Profile", editedProfile);
        Invoke(engine, "SetChatCommandProfile", commandProfileRequest);
        Invoke(engine, "SetTipsPaused", new object[] { true });
        CPHHost.SetIdentity("smoke-runtime-alias-paused");
        CPHHost.Args["message"] = "!типнуть";
        Require(adapter.ProcessChatMessage(), "runtime alias and paused response template");
        if (CPHHost.Messages[CPHHost.Messages.Count - 1] != "@Smoke_User: стоп типы")
            throw new InvalidOperationException("Runtime alias/response template was not applied by generic dispatcher.");
        CPHHost.SetIdentity("smoke-runtime-balance-template");
        CPHHost.Args["message"] = "!скокатипов";
        Require(adapter.ProcessChatMessage(), "runtime balance response template");
        if (CPHHost.Messages[CPHHost.Messages.Count - 1] != "Smoke_User имеет 0/3 и 16")
            throw new InvalidOperationException("Runtime balance template was not applied by generic dispatcher: "
                + CPHHost.Messages[CPHHost.Messages.Count - 1]);
        Invoke(engine, "SetTipsPaused", new object[] { false });
        CPHHost.SetIdentity("smoke-runtime-target-balance");
        CPHHost.Args["role"] = "3";
        CPHHost.Args["message"] = "!скокатипов @Smoke_User";
        Require(adapter.ProcessChatMessage(), "moderator target balance through generic dispatcher");
        if (CPHHost.Messages[CPHHost.Messages.Count - 1] != "Smoke_User имеет 0/3 и 16")
            throw new InvalidOperationException("Moderator target balance template failed: " + CPHHost.Messages[CPHHost.Messages.Count - 1]);
        object restoreProfileRequest = Activator.CreateInstance(tipBot.GetType("TipBot.ChatCommandProfileRequest", true));
        SetProperty(restoreProfileRequest, "RequestId", Guid.NewGuid().ToString("D"));
        SetProperty(restoreProfileRequest, "Profile", originalProfile);
        Invoke(engine, "SetChatCommandProfile", restoreProfileRequest);

        adapter.Dispose();
        if ((bool)Property(overlay, "IsRunning"))
            throw new InvalidOperationException("Dispose did not stop the local overlay listener.");

        return new SmokeReport
        {
            ChildDomainId = AppDomain.CurrentDomain.Id,
            MessageCount = CPHHost.Messages.Count,
            AlertCount = Count(Invoke(overlay, "GetQueueSnapshot"), "Active"),
            BackupCount = backups,
            DatabaseBytes = new FileInfo(database).Length,
            ExternalId = expectedExternalId,
            BalanceResponse = balance,
            TipBotLocation = tipBot.Location,
            SqliteLocation = sqlite.Location,
        };
    }

    private static object Engine(CPHInline_TipBotAdapterSmoke adapter)
    {
        FieldInfo field = typeof(CPHInline_TipBotAdapterSmoke).GetField("_engine",
            BindingFlags.Static | BindingFlags.NonPublic);
        object engine = field == null ? null : field.GetValue(null);
        if (engine == null) throw new InvalidOperationException("Central did not initialize TipBotEngine.");
        return engine;
    }

    private static byte[] RequestBytes(string url, out string cacheControl, out string contentType)
    {
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.Method = "GET";
        request.Timeout = 5000;
        request.Proxy = null;
        using (var response = (HttpWebResponse)request.GetResponse())
        using (var input = response.GetResponseStream())
        using (var buffer = new MemoryStream())
        {
            cacheControl = response.Headers["Cache-Control"];
            contentType = response.ContentType;
            input.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    private static string RequestText(string url, bool adminPost)
    {
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.Method = adminPost ? "POST" : "GET";
        request.Timeout = 5000;
        if (adminPost)
        {
            request.ContentLength = 0;
            request.Headers["X-TipBot-Local"] = "1";
            Uri uri = new Uri(url);
            request.Headers["Origin"] = uri.Scheme + "://" + uri.Authority;
            request.Headers["Sec-Fetch-Site"] = "same-origin";
        }
        using (var response = (HttpWebResponse)request.GetResponse())
        using (var reader = new StreamReader(response.GetResponseStream()))
            return reader.ReadToEnd();
    }

    private static object ExtensionBridgeState(CPHInline_TipBotAdapterSmoke adapter)
    {
        return typeof(CPHInline_TipBotAdapterSmoke).GetField("_extensionBridge",
            BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
    }

    private static void SetExtensionUser(CPHInline_TipBotAdapterSmoke adapter, TwitchUserInfoEx user)
    {
        Type hostType = adapter.GetType().Assembly.GetType("CPHHost", true);
        FieldInfo field = hostType.GetField("ExtendedUser", BindingFlags.Public | BindingFlags.Static);
        if (field == null) throw new MissingFieldException(hostType.FullName, "ExtendedUser");
        field.SetValue(null, user);
        object assigned = field.GetValue(null);
        if (assigned == null || ((TwitchUserInfoEx)assigned).UserLogin != user.UserLogin
            || ((TwitchUserInfoEx)assigned).UserName != user.UserName)
            throw new InvalidOperationException("Failed to initialize extension identity in the smoke AppDomain.");
    }

    private static void SetDailyCap(Assembly tipBot, object engine, int dailyCap)
    {
        object request = Activator.CreateInstance(tipBot.GetType("TipBot.AdminSettingsRequest", true));
        SetProperty(request, "RequestId", Guid.NewGuid().ToString("D"));
        SetProperty(request, "PaidTipsPerUnit", 3);
        SetProperty(request, "DonationUnitRub", 50);
        SetProperty(request, "DailyCap", dailyCap);
        SetProperty(request, "InitialFree", 3);
        SetProperty(request, "InitialPaid", 3);
        object result = Invoke(engine, "SetAdminSettings", request);
        if (!(bool)Property(result, "Ok") || (int)Property(result, "DailyCap") != dailyCap)
            throw new InvalidOperationException("Daily-cap setup failed: " + dailyCap);
    }

    private static object ExtensionCommand(Assembly tipBot, string requestId, string channelId, string viewerId)
    {
        object command = Activator.CreateInstance(tipBot.GetType("TipBot.ExtensionTipCommand", true));
        SetProperty(command, "Type", "consume_tip");
        SetProperty(command, "RequestId", requestId);
        SetProperty(command, "ChannelId", channelId);
        SetProperty(command, "ViewerId", viewerId);
        return command;
    }

    private static void RequireExtension(object result, string outcome, bool duplicate,
        string free, string paid, string spent)
    {
        if ((string)Property(result, "Type") != "tip_result"
            || (string)Property(result, "Outcome") != outcome
            || (bool)Property(result, "IsDuplicate") != duplicate
            || (string)Property(result, "FreeBalance") != free
            || (string)Property(result, "PaidBalance") != paid
            || (string)Property(result, "SpentBalance") != spent)
            throw new InvalidOperationException("Extension result DTO did not match the expected operation result. Actual: "
                + string.Join("|", Property(result, "Type"), Property(result, "Outcome"),
                    Property(result, "IsDuplicate"), Property(result, "FreeBalance"),
                    Property(result, "PaidBalance"), Property(result, "SpentBalance")));
    }

    private static int QueueCount(object overlay)
    {
        object snapshot = Invoke(overlay, "GetQueueSnapshot");
        return Count(snapshot, "Active") + Count(snapshot, "Pending");
    }

    private static void SetProperty(object target, string name, object value)
    {
        target.GetType().GetProperty(name).SetValue(target, value, null);
    }

    private static object OverlayService(CPHInline_TipBotAdapterSmoke adapter)
    {
        FieldInfo field = typeof(CPHInline_TipBotAdapterSmoke).GetField("_overlayService",
            BindingFlags.Static | BindingFlags.NonPublic);
        object service = field == null ? null : field.GetValue(null);
        if (service == null) throw new InvalidOperationException("Central did not initialize LocalOverlayService.");
        return service;
    }

    private static object Invoke(object target, string method, params object[] arguments)
    {
        return target.GetType().GetMethod(method).Invoke(target, arguments);
    }

    private static object Property(object target, string name)
    {
        return target.GetType().GetProperty(name).GetValue(target, null);
    }

    private static int Count(object snapshot, string property)
    {
        return ((ICollection)Property(snapshot, property)).Count;
    }

    private static object Item(object snapshot, string property, int index)
    {
        return ((IList)Property(snapshot, property))[index];
    }

    private static Assembly LoadedAssembly(string simpleName)
    {
        Assembly assembly = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == simpleName);
        if (assembly == null) throw new InvalidOperationException(simpleName + " was not loaded in child AppDomain.");
        return assembly;
    }

    private static void Require(bool result, string method)
    {
        if (!result) throw new InvalidOperationException(method + " returned false: " + string.Join(" | ", CPHHost.Logs));
        CPHHost.DispatchNativeResponse();
    }

    private static string StableExternalId(string eventKey)
    {
        using (SHA256 sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes("tip\0" + eventKey));
            return "tip-" + BitConverter.ToString(hash, 0, 14).Replace("-", "").ToLowerInvariant();
        }
    }
}

public static class HostLoaderSmoke
{
    public static int Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Usage: HostLoaderSmoke.exe <isolated-app-root>");
        string appRoot = Path.GetFullPath(args[0]);
        AssertDefaultDomainClean();
        AppDomain child = null;
        try
        {
            AppDomainSetup setup = new AppDomainSetup
            {
                ApplicationBase = AppDomain.CurrentDomain.BaseDirectory,
                ShadowCopyFiles = "false",
            };
            child = AppDomain.CreateDomain("TipBotHostLoaderSmoke", null, setup);
            RemoteSmokeRunner runner = (RemoteSmokeRunner)child.CreateInstanceAndUnwrap(
                typeof(RemoteSmokeRunner).Assembly.FullName, typeof(RemoteSmokeRunner).FullName);
            SmokeReport report = runner.Run(appRoot, AppDomain.CurrentDomain.Id);
            AssertDefaultDomainClean();
            Console.WriteLine("Separate net48 AppDomain: OK (default {0}, child {1})",
                AppDomain.CurrentDomain.Id, report.ChildDomainId);
            Console.WriteLine("Explicit child-domain deployed-bin loads: {0}; {1}",
                report.SqliteLocation, report.TipBotLocation);
            Console.WriteLine("Real temporary SQLite DB initialized: {0} bytes; online backups: {1}",
                report.DatabaseBytes, report.BackupCount);
            Console.WriteLine("Startup Twitch bot diagnostic: ready/login, null bot and type-only exception sanitization: OK");
            Console.WriteLine("Per-response Info bot/broadcaster guard diagnostics: ready/login, null and sanitized bot exception; exact 1:1 correlation: OK");
            Console.WriteLine("Production local overlay and admin API: enqueue without DA, pause/resume, paid dedupe, completion and Dispose: OK");
            Console.WriteLine("Central public methods and reflection DTO/results: OK");
            Console.WriteLine("Chat/tip/donation/admin-grant/tip-block/duplicate/retry/backup, default/nondefault daily cap and response arguments: OK");
            Console.WriteLine("Successful tip and duplicate admin grant dispatch no empty native response: OK");
        Console.WriteLine("Extension missing/disabled/invalid local config remains offline without breaking startup recovery: OK");
        Console.WriteLine("Extension trusted identity, 3+3 initialization, success/duplicate/blocked/pause/no-balance/error DTOs and direct chat: OK");
            Console.WriteLine("OBS connection-0 delegates and no-script marker/byte-identical inactive PNG routes: OK");
            Console.WriteLine("Admin/tip-block authorization, Cyrillic and rawInput/message parsing, no-create unknown/ambiguous targets: OK");
            Console.WriteLine("External network calls: none (local recording stubs; loopback listener lifecycle only)");
            return 0;
        }
        finally
        {
            if (child != null) AppDomain.Unload(child);
        }
    }

    private static void AssertDefaultDomainClean()
    {
        string[] forbidden = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetName().Name)
            .Where(n => n == "TipBot" || n == "System.Data.SQLite").ToArray();
        if (forbidden.Length != 0)
            throw new InvalidOperationException("TipBot/SQLite leaked into default AppDomain: " + string.Join(", ", forbidden));
    }
}
