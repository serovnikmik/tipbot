using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using NUnit.Framework;
using TipBot.Internal;

namespace TipBot.Tests
{
    public sealed class LocalOverlayServiceTests : TestBase
    {
        private readonly List<LocalOverlayService> _services = new List<LocalOverlayService>();
        private readonly List<string> _contentRoots = new List<string>();

        [TearDown]
        public override void TearDown()
        {
            UpdaterLauncher.ResetForTests();
            foreach (LocalOverlayService service in _services) service.Dispose();
            base.TearDown();
        }

        private static string NextVersion(int increment = 1)
        {
            Version current = Version.Parse(TipBotVersion.Current);
            return current.Major + "." + current.Minor + "." + (current.Build + increment);
        }

        private LocalOverlayService Service(Func<string, string, string> resolver = null)
        {
            string root = Path.Combine(RunDirectory, "install-" + _services.Count.ToString(), "app", "TipBot");
            Directory.CreateDirectory(Path.Combine(root, "overlay"));
            Directory.CreateDirectory(Path.Combine(root, "admin"));
            Directory.CreateDirectory(Path.Combine(root, "assets", "fonts"));
            Directory.CreateDirectory(Path.Combine(root, "assets", "avatars"));
            Directory.CreateDirectory(Path.Combine(root, "marker"));
            File.WriteAllText(Path.Combine(root, "overlay", "index.html"), "<!doctype html><title>test overlay</title>");
            File.WriteAllText(Path.Combine(root, "admin", "index.html"), "<!doctype html><title>test admin</title>");
            File.WriteAllBytes(Path.Combine(root, "assets", "tip-frame-empty.png"), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(root, "assets", "tip-button-inactive-112x50.png"), new byte[] { 7, 8, 9 });
            File.WriteAllText(Path.Combine(root, "marker", "index.html"),
                "<!doctype html><style>#marker{background:url('/assets/tip-button-inactive-112x50.png') 0 0/100% 100%;opacity:.85;pointer-events:none}</style><div id=marker></div>",
                new UTF8Encoding(false));
            File.WriteAllBytes(Path.Combine(root, "assets", "fonts", "radiance-light.otf"), new byte[] { 4, 5, 6 });
            File.WriteAllBytes(Path.Combine(root, "assets", "Ui_coins.mp3"), new byte[] { (byte)'I', (byte)'D', (byte)'3', 6 });
            var service = new LocalOverlayService(Engine, root, Path.Combine(root, "assets", "avatars"), resolver, 0);
            _services.Add(service);
            _contentRoots.Add(root);
            return service;
        }

        private void Execute(string sql, params System.Data.SQLite.SQLiteParameter[] parameters)
        {
            var builder = new System.Data.SQLite.SQLiteConnectionStringBuilder { DataSource = DatabasePath, Version = 3, Pooling = false };
            using (var connection = new System.Data.SQLite.SQLiteConnection(builder.ToString()))
            using (var command = new System.Data.SQLite.SQLiteCommand(sql, connection))
            {
                connection.Open();
                if (parameters != null) command.Parameters.AddRange(parameters);
                command.ExecuteNonQuery();
            }
        }

        private OutboxItem Claimed(string eventId = "overlay-tip")
        {
            if (Count("users") == 0) Chat();
            Tip(eventId);
            return Engine.ClaimOutbox(new OutboxClaimRequest { Limit = 1 }).Items.Single();
        }

        [Test]
        public void QueueDedupesLimitsActiveAndAcknowledgesOnlyOnComplete()
        {
            Chat();
            Donate("overlay-fund", 100);
            var claimed = new List<OutboxItem>();
            for (int i = 0; i < 6; i++)
            {
                Tip("overlay-six-" + i);
                claimed.Add(Engine.ClaimOutbox(new OutboxClaimRequest { Limit = 1 }).Items.Single());
            }
            LocalOverlayService service = Service();
            foreach (OutboxItem item in claimed) Assert.IsTrue(service.Enqueue(item, "RAKIYANA"));
            Assert.IsTrue(service.Enqueue(claimed[0], "RAKIYANA"));

            OverlayQueueSnapshot snapshot = service.GetQueueSnapshot();
            Assert.AreEqual(4, snapshot.Active.Count);
            Assert.AreEqual(2, snapshot.Pending.Count);
            Assert.AreEqual(9000, snapshot.HoldMilliseconds);
            CollectionAssert.AreEqual(claimed.Take(4).Select(x => x.OutboxId.ToString()), snapshot.Active.Select(x => x.Id));
            Assert.AreEqual("claimed", Scalar("SELECT status FROM outbox WHERE outbox_id = $id;",
                new System.Data.SQLite.SQLiteParameter("$id", claimed[0].OutboxId)));

            long completed = claimed[1].OutboxId;
            Assert.IsTrue(service.Complete(completed));
            Assert.IsTrue(service.Complete(completed), "Completion must be idempotent after a lost HTTP response.");
            snapshot = service.GetQueueSnapshot();
            CollectionAssert.AreEqual(new[] { claimed[0].OutboxId, claimed[2].OutboxId, claimed[3].OutboxId, claimed[4].OutboxId }
                .Select(x => x.ToString()), snapshot.Active.Select(x => x.Id));
            Assert.AreEqual(claimed[5].OutboxId.ToString(), snapshot.Pending.Single().Id);
            Assert.AreEqual("acknowledged", Scalar("SELECT status FROM outbox WHERE outbox_id = $id;",
                new System.Data.SQLite.SQLiteParameter("$id", completed)));
        }

        [Test]
        public void ClaimLeaseRecoversAfterServiceReloadWithoutChangingMetadata()
        {
            OutboxItem first = Claimed("overlay-reload");
            LocalOverlayService service = Service();
            service.Enqueue(first, "RAKIYANA");
            service.Dispose();
            Assert.AreEqual("claimed", Scalar("SELECT status FROM outbox;"));

            Clock.UtcNow = Clock.UtcNow.AddMinutes(2);
            OutboxItem recovered = Engine.ClaimOutbox(new OutboxClaimRequest { Limit = 1 }).Items.Single();
            Assert.AreNotEqual(first.ClaimToken, recovered.ClaimToken);
            Assert.AreEqual(first.TwitchUserId, recovered.TwitchUserId);
            Assert.AreEqual(first.UserColor, recovered.UserColor);
            Assert.AreEqual(first.PaletteIndex, recovered.PaletteIndex);
            Assert.IsFalse(service.Complete(first.OutboxId), "The stale claim token must not acknowledge a reloaded item.");

            LocalOverlayService restarted = Service();
            restarted.Enqueue(recovered, "RAKIYANA");
            Assert.IsTrue(restarted.Complete(recovered.OutboxId));
        }

        [Test]
        public void ExtensionMarkerRouteServesExactNoScriptPayloadAndByteIdenticalPng()
        {
            LocalOverlayService service = Service();
            service.Start();
            string cache = null;
            string contentType = null;
            string marker = Request(service.BaseUrl + "extension/marker", "GET", out HttpStatusCode status,
                inspect: response => { cache = response.Headers["Cache-Control"]; contentType = response.ContentType; });
            Assert.AreEqual(HttpStatusCode.OK, status);
            Assert.AreEqual("no-store", cache);
            StringAssert.StartsWith("text/html", contentType);
            StringAssert.Contains("opacity:.85", marker);
            StringAssert.Contains("100% 100%", marker);
            StringAssert.Contains("tip-button-inactive-112x50.png", marker);
            StringAssert.DoesNotContain("<script", marker);
            StringAssert.DoesNotContain("fetch(", marker);
            StringAssert.DoesNotContain("Twitch.ext", marker);

            byte[] png = RequestBytes(service.BaseUrl + "assets/tip-button-inactive-112x50.png", "GET",
                out HttpStatusCode pngStatus);
            Assert.AreEqual(HttpStatusCode.OK, pngStatus);
            CollectionAssert.AreEqual(new byte[] { 7, 8, 9 }, png);
            string allow = null;
            Request(service.BaseUrl + "extension/marker", "POST", out HttpStatusCode postStatus,
                inspect: response => allow = response.Headers["Allow"]);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, postStatus);
            Assert.AreEqual("GET", allow);
            Request(service.BaseUrl + "extension/marker/", "GET", out HttpStatusCode slashStatus);
            Assert.AreEqual(HttpStatusCode.NotFound, slashStatus);
        }

        [Test]
        public void TipSoundRoutesPersistVolumeAndReplaceCurrentAudio()
        {
            LocalOverlayService service = Service();
            service.Start();
            Assert.AreEqual("/assets/Ui_coins.mp3", service.GetQueueSnapshot().TipSoundUrl);
            Assert.AreEqual(50, service.GetQueueSnapshot().TipSoundVolume);

            string volumeId = Guid.NewGuid().ToString("D");
            string volume = AdminPost(service, "admin/api/tip-sound/volume?requestId=" + volumeId + "&volume=43", out HttpStatusCode volumeStatus);
            Assert.AreEqual(HttpStatusCode.OK, volumeStatus);
            StringAssert.Contains("\"volume\":43", volume);
            Assert.AreEqual(43, service.GetQueueSnapshot().TipSoundVolume);

            string requestId = Guid.NewGuid().ToString("D");
            byte[] sound = { (byte)'I', (byte)'D', (byte)'3', 7, 8, 9 };
            string path = "admin/api/tip-sound?requestId=" + requestId + "&format=mp3&name=custom.mp3";
            string uploaded = AdminPost(service, path, out HttpStatusCode uploadStatus, request =>
            {
                request.ContentType = "audio/mpeg";
                request.ContentLength = sound.Length;
                using (Stream output = request.GetRequestStream()) output.Write(sound, 0, sound.Length);
            });
            Assert.AreEqual(HttpStatusCode.OK, uploadStatus);
            StringAssert.Contains("\"name\":\"custom.mp3\"", uploaded);
            StringAssert.Contains("\"volume\":43", uploaded);
            Assert.AreEqual("/assets/tip-sound?v=" + requestId, service.GetQueueSnapshot().TipSoundUrl);
            CollectionAssert.AreEqual(sound, RequestBytes(service.BaseUrl + "assets/tip-sound", "GET", out HttpStatusCode soundStatus));
            Assert.AreEqual(HttpStatusCode.OK, soundStatus);

            string duplicate = AdminPost(service, path, out HttpStatusCode duplicateStatus, request =>
            {
                request.ContentType = "audio/mpeg";
                request.ContentLength = sound.Length;
                using (Stream output = request.GetRequestStream()) output.Write(sound, 0, sound.Length);
            });
            Assert.AreEqual(HttpStatusCode.OK, duplicateStatus);
            StringAssert.Contains("\"duplicate\":true", duplicate);

            string snapshot = Request(service.BaseUrl + "admin/api/snapshot", "GET", out HttpStatusCode snapshotStatus);
            Assert.AreEqual(HttpStatusCode.OK, snapshotStatus);
            StringAssert.Contains("\"tipSound\":{\"version\":\"" + requestId + "\",\"name\":\"custom.mp3\"", snapshot);
            StringAssert.Contains("\"volume\":43", snapshot);
            AdminPost(service, "admin/api/tip-sound/volume?requestId=" + Guid.NewGuid().ToString("D") + "&volume=101", out HttpStatusCode invalidVolume);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalidVolume);
            Request(service.BaseUrl + path, "POST", out HttpStatusCode forbidden);
            Assert.AreEqual(HttpStatusCode.Forbidden, forbidden);
            string reset = AdminPost(service, "admin/api/tip-sound/reset?requestId=" + Guid.NewGuid().ToString("D"), out HttpStatusCode resetStatus);
            Assert.AreEqual(HttpStatusCode.OK, resetStatus);
            StringAssert.Contains("\"name\":\"Ui_coins.mp3\"", reset);
            Assert.AreEqual("/assets/Ui_coins.mp3", service.GetQueueSnapshot().TipSoundUrl);
            Assert.AreEqual(50, service.GetQueueSnapshot().TipSoundVolume);
            StringAssert.Contains("\"volume\":50", reset);
        }

        [Test]
        public void ListenerLifecycleRoutesAndCompletionAreLoopbackFunctional()
        {
            OutboxItem item = Claimed("overlay-http");
            LocalOverlayService service = Service();
            service.Start();
            int port = service.Port;
            service.Start();
            Assert.AreEqual(port, service.Port);
            Assert.IsTrue(service.IsRunning);
            Assert.IsTrue(service.Enqueue(item, "RAKIYANA"));

            string overlay = Request(service.BaseUrl + "overlay", "GET", out HttpStatusCode overlayStatus);
            Assert.AreEqual(HttpStatusCode.OK, overlayStatus);
            StringAssert.Contains("test overlay", overlay);
            string queue = Request(service.BaseUrl + "queue.json", "GET", out HttpStatusCode queueStatus);
            Assert.AreEqual(HttpStatusCode.OK, queueStatus);
            StringAssert.Contains(item.OutboxId.ToString(), queue);
            Request(service.BaseUrl + "assets/fonts/radiance-light.otf", "GET", out HttpStatusCode fontStatus);
            Assert.AreEqual(HttpStatusCode.OK, fontStatus);
            Request(service.BaseUrl + "assets/not-whitelisted.txt", "GET", out HttpStatusCode missingStatus);
            Assert.AreEqual(HttpStatusCode.NotFound, missingStatus);

            Request(service.BaseUrl + "complete?id=" + item.OutboxId, "POST", out HttpStatusCode completeStatus);
            Assert.AreEqual(HttpStatusCode.OK, completeStatus);
            Assert.AreEqual("acknowledged", Scalar("SELECT status FROM outbox;"));
            service.Stop();
            service.Stop();
            Assert.IsFalse(service.IsRunning);
            service.Start();
            Assert.IsTrue(service.IsRunning);
            service.Dispose();
            service.Dispose();
            Assert.IsFalse(service.IsRunning);
        }

        [Test]
        public void AdminPageAndSnapshotExposeCamelCaseStringsRecentStatsAndVersionedAvatars()
        {
            Chat("100");
            Chat("200", login: "user200", displayName: "User200");
            Tip("admin-recent-first", "100");
            Clock.UtcNow = Clock.UtcNow.AddSeconds(1);
            Tip("admin-recent-second", "200");
            Donate("admin-donation", 100);
            LocalOverlayService service = Service();
            string cache = Path.Combine(_contentRoots.Last(), "assets", "avatars", "100.png");
            File.WriteAllBytes(cache, new byte[] { 0x89, 0x50, 0x4e, 0x47, 0, 0, 0, 0, 0, 0 });
            var modified = new DateTime(2026, 2, 3, 4, 5, 6, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(cache, modified);
            service.Start();

            string adminCache = null;
            string admin = Request(service.BaseUrl + "admin", "GET", out HttpStatusCode adminStatus,
                inspect: response => adminCache = response.Headers["Cache-Control"]);
            Assert.AreEqual(HttpStatusCode.OK, adminStatus);
            StringAssert.Contains("test admin", admin);
            Assert.AreEqual("no-store", adminCache);
            Request(service.BaseUrl + "admin/", "GET", out HttpStatusCode adminSlashStatus);
            Assert.AreEqual(HttpStatusCode.OK, adminSlashStatus);

            string snapshotCache = null;
            string json = Request(service.BaseUrl + "admin/api/snapshot", "GET", out HttpStatusCode status,
                inspect: response => snapshotCache = response.Headers["Cache-Control"]);
            Assert.AreEqual(HttpStatusCode.OK, status);
            Assert.AreEqual("no-store", snapshotCache);
            json = json.Replace("\\/", "/");
            StringAssert.StartsWith("{\"paused\":false,\"users\":[", json);
            StringAssert.Contains("\"twitchUserId\":\"100\",\"login\":\"user100\",\"displayName\":\"User100\"", json);
            StringAssert.Contains("\"freeBalance\":\"2\",\"paidBalance\":\"9\",\"note\":\"\"", json);
            StringAssert.Contains("\"avatarUrl\":\"/assets/avatars/100.png?v=" + modified.Ticks + "\"", json);
            StringAssert.Contains("\"twitchUserId\":\"200\"", json);
            StringAssert.Contains("\"avatarUrl\":\"/assets/twitch-profile-icon.png\"", json);
            StringAssert.Contains("\"recent\":[{\"displayName\":\"User200\",\"createdUtc\":\"", json);
            StringAssert.Contains("Z\",\"status\":\"pending\"},{\"displayName\":\"User100\",\"createdUtc\":\"", json);
            StringAssert.Contains("\"donations\":[{\"donationId\":\"admin-donation\",\"donorName\":\"user100\",\"amountRub\":\"100\",\"createdUtc\":\"", json);
            StringAssert.Contains("\"outcome\":\"Credited\",\"creditedPaid\":\"6\",\"isTest\":false}],\"donationPaidTotal\":\"6\"", json);
            StringAssert.Contains("\"donationRevenueRub\":\"100.00\",\"paidTipsPerUnit\":3,\"donationUnitRub\":50,\"dailyCap\":3,\"initialFree\":3,\"initialPaid\":3,\"version\":\"" + TipBotVersion.Current + "\",\"dailyGrant\":1,\"streamerAvatar\":{\"version\":null,\"url\":\"/assets/rakiyana_avatar_icon.png\",\"originalUrl\":\"/assets/rakiyana_avatar_icon.png\",\"originalWidth\":220,\"originalHeight\":124,\"cropX\":0,\"cropY\":0,\"cropWidth\":220,\"cropHeight\":124}", json);
            StringAssert.Contains("\"commandProfile\":{\"version\":1,\"aliases\":[", json);
            Assert.IsFalse(json.Contains("\"PaidBalance\""));
            Assert.IsFalse(json.Contains("\"paidBalance\":6"));
        }

        [Test]
        public void AdminSnapshotMapsRecentOutboxStatusesWithoutMutation()
        {
            Chat("100", displayName: "Pending");
            Tip("status-pending", "100");
            Chat("200", displayName: "Claimed");
            Tip("status-claimed", "200");
            Chat("300", displayName: "Acknowledged");
            Tip("status-acknowledged", "300");
            Chat("400", displayName: "Dead");
            Tip("status-dead", "400");
            Chat("500", displayName: "Missing");
            Tip("status-missing", "500");
            Execute("UPDATE outbox SET status = 'claimed' WHERE source_event_type = 'tip' AND source_event_key = 'status-claimed';");
            Execute("UPDATE outbox SET status = 'acknowledged' WHERE source_event_type = 'tip' AND source_event_key = 'status-acknowledged';");
            Execute("UPDATE outbox SET status = 'dead' WHERE source_event_type = 'tip' AND source_event_key = 'status-dead';");
            Execute("DELETE FROM outbox WHERE source_event_type = 'tip' AND source_event_key = 'status-missing';");

            string ledgerBefore = Convert.ToString(Scalar(@"
SELECT GROUP_CONCAT(value, '|') FROM (
    SELECT ledger_id || ':' || event_key || ':' || free_delta || ':' || paid_delta AS value
    FROM ledger ORDER BY ledger_id
);"));
            string outboxBefore = Convert.ToString(Scalar(@"
SELECT GROUP_CONCAT(value, '|') FROM (
    SELECT outbox_id || ':' || source_event_type || ':' || source_event_key || ':' || status || ':' || attempts || ':' ||
           COALESCE(claim_token, '') || ':' || COALESCE(claim_until_utc, '') || ':' || updated_utc AS value
    FROM outbox ORDER BY outbox_id
);"));
            string balancesBefore = Convert.ToString(Scalar(@"
SELECT GROUP_CONCAT(value, '|') FROM (
    SELECT twitch_user_id || ':' || free_balance || ':' || paid_balance AS value
    FROM users ORDER BY twitch_user_id
);"));

            AdminPanelSnapshot core = Engine.GetAdminPanelSnapshot(0);
            CollectionAssert.AreEqual(new[] { "Missing", "Dead", "Acknowledged", "Claimed", "Pending" },
                core.RecentTips.Select(tip => tip.DisplayName));
            CollectionAssert.AreEqual(new[] { "", "dead", "acknowledged", "claimed", "pending" },
                core.RecentTips.Select(tip => tip.OutboxStatus));

            LocalOverlayService service = Service();
            service.Start();
            string json = Request(service.BaseUrl + "admin/api/snapshot", "GET", out HttpStatusCode status);
            Assert.AreEqual(HttpStatusCode.OK, status);
            AdminSnapshotResponse response = ResultJson.Deserialize<AdminSnapshotResponse>(json);
            CollectionAssert.AreEqual(core.RecentTips.Select(tip => tip.OutboxStatus),
                response.Recent.Select(tip => tip.Status));
            const string createdUtc = "2026-01-01T20:00:00.0000000Z";
            StringAssert.Contains("{\"displayName\":\"Pending\",\"createdUtc\":\"" + createdUtc + "\",\"status\":\"pending\"}", json);
            StringAssert.Contains("{\"displayName\":\"Claimed\",\"createdUtc\":\"" + createdUtc + "\",\"status\":\"claimed\"}", json);
            StringAssert.Contains("{\"displayName\":\"Acknowledged\",\"createdUtc\":\"" + createdUtc + "\",\"status\":\"acknowledged\"}", json);
            StringAssert.Contains("{\"displayName\":\"Dead\",\"createdUtc\":\"" + createdUtc + "\",\"status\":\"dead\"}", json);
            StringAssert.Contains("{\"displayName\":\"Missing\",\"createdUtc\":\"" + createdUtc + "\",\"status\":\"\"}", json);

            Assert.AreEqual(ledgerBefore, Convert.ToString(Scalar(@"
SELECT GROUP_CONCAT(value, '|') FROM (
    SELECT ledger_id || ':' || event_key || ':' || free_delta || ':' || paid_delta AS value
    FROM ledger ORDER BY ledger_id
);")));
            Assert.AreEqual(outboxBefore, Convert.ToString(Scalar(@"
SELECT GROUP_CONCAT(value, '|') FROM (
    SELECT outbox_id || ':' || source_event_type || ':' || source_event_key || ':' || status || ':' || attempts || ':' ||
           COALESCE(claim_token, '') || ':' || COALESCE(claim_until_utc, '') || ':' || updated_utc AS value
    FROM outbox ORDER BY outbox_id
);")));
            Assert.AreEqual(balancesBefore, Convert.ToString(Scalar(@"
SELECT GROUP_CONCAT(value, '|') FROM (
    SELECT twitch_user_id || ':' || free_balance || ':' || paid_balance AS value
    FROM users ORDER BY twitch_user_id
);")));
            Assert.AreEqual(10, Count("ledger"));
            Assert.AreEqual(4, Count("outbox"));
        }

        [Test]
        public void AdminPausePersistsAndExistingClaimedQueueStillCompletes()
        {
            Chat();
            Donate("admin-pause-funds", 50);
            Tip("admin-pause-tip");
            OutboxItem item = Engine.ClaimOutbox(new OutboxClaimRequest { Limit = 1 }).Items.Single();
            LocalOverlayService service = Service();
            service.Start();
            Assert.IsTrue(service.Enqueue(item, "RAKIYANA"));

            string json = AdminPost(service, "admin/api/pause?paused=1", out HttpStatusCode pauseStatus);
            Assert.AreEqual(HttpStatusCode.OK, pauseStatus);
            Assert.AreEqual("{\"ok\":true,\"paused\":true}", json);
            Engine = CreateEngine();
            Assert.IsTrue(Engine.GetTipsPaused());
            Assert.AreEqual(TipOutcome.Paused, Tip("admin-new-paused-tip").Outcome);
            Assert.AreEqual(1, Count("outbox"));

            Request(service.BaseUrl + "complete?id=" + item.OutboxId, "POST", out HttpStatusCode completeStatus);
            Assert.AreEqual(HttpStatusCode.OK, completeStatus);
            Assert.AreEqual("acknowledged", Scalar("SELECT status FROM outbox WHERE outbox_id = $id;",
                new System.Data.SQLite.SQLiteParameter("$id", item.OutboxId)));

            AdminPost(service, "admin/api/pause?paused=0", out HttpStatusCode resumeStatus);
            Assert.AreEqual(HttpStatusCode.OK, resumeStatus);
            Assert.IsFalse(Engine.GetTipsPaused());
            AdminPost(service, "admin/api/pause?paused=yes", out HttpStatusCode invalidStatus);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalidStatus);
            Assert.IsFalse(Engine.GetTipsPaused());
        }

        [Test]
        public void AdminUpdateStatusReturnsSucceededThenNewestFailedRolledBackPayload()
        {
            LocalOverlayService service = Service();
            service.Start();
            var older = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
            WriteUpdateStatus("succeeded",
                "{\"state\":\"Succeeded\",\"expectedVersion\":\"2.0.1\",\"updatedUtc\":\"2026-12-10T10:00:00.0000000Z\",\"detail\":\"Updated host healthy.\"}",
                older);

            string succeeded = Request(service.BaseUrl + "admin/api/update/status", "GET", out HttpStatusCode succeededStatus);
            Assert.AreEqual(HttpStatusCode.OK, succeededStatus);
            Assert.AreEqual("{\"ok\":true,\"state\":\"Succeeded\",\"expectedVersion\":\"2.0.1\",\"updatedUtc\":\"2026-12-10T10:00:00.0000000Z\",\"detail\":\"Updated host healthy.\"}", succeeded);

            string detail = "rollback\r\n" + new string('x', 300);
            WriteUpdateStatus("failed",
                "{\"state\":\"FailedRolledBack\",\"expectedVersion\":\"2.0.2\",\"updatedUtc\":\"2026-12-10T10:01:00.0000000Z\",\"detail\":\""
                    + detail.Replace("\r", "\\r").Replace("\n", "\\n") + "\"}",
                older.AddSeconds(1));
            string failed = Request(service.BaseUrl + "admin/api/update/status", "GET", out HttpStatusCode failedStatus);
            string sanitizedDetail = ("rollback  " + new string('x', 300)).Substring(0, 256);
            Assert.AreEqual(HttpStatusCode.OK, failedStatus);
            Assert.AreEqual("{\"ok\":true,\"state\":\"FailedRolledBack\",\"expectedVersion\":\"2.0.2\",\"updatedUtc\":\"2026-12-10T10:01:00.0000000Z\",\"detail\":\""
                + sanitizedDetail + "\"}", failed);
        }

        [Test]
        public void AdminUpdateStatusReturnsNoneWithoutLogsOrMatchingFiles()
        {
            LocalOverlayService service = Service();
            service.Start();
            const string expected = "{\"ok\":true,\"state\":\"none\",\"expectedVersion\":\"\",\"updatedUtc\":\"\",\"detail\":\"\"}";

            string missing = Request(service.BaseUrl + "admin/api/update/status", "GET", out HttpStatusCode missingStatus);
            Assert.AreEqual(HttpStatusCode.OK, missingStatus);
            Assert.AreEqual(expected, missing);

            string logs = UpdateLogsDirectory();
            Directory.CreateDirectory(logs);
            File.WriteAllText(Path.Combine(logs, "unrelated.json"), "{}");
            string empty = Request(service.BaseUrl + "admin/api/update/status", "GET", out HttpStatusCode emptyStatus);
            Assert.AreEqual(HttpStatusCode.OK, emptyStatus);
            Assert.AreEqual(expected, empty);
        }

        [Test]
        public void AdminUpdateStatusSanitizesMalformedAndOversizedNewestFiles()
        {
            LocalOverlayService service = Service();
            service.Start();
            var older = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
            WriteUpdateStatus("valid",
                "{\"state\":\"Succeeded\",\"expectedVersion\":\"2.0.1\",\"updatedUtc\":\"2026-12-10T10:00:00.0000000Z\",\"detail\":\"valid\"}",
                older);
            WriteUpdateStatus("malformed", "not json C:\\secret\\status.json", older.AddSeconds(1));
            const string expected = "{\"ok\":true,\"state\":\"error\",\"expectedVersion\":\"\",\"updatedUtc\":\"\",\"detail\":\"Update status is unreadable.\"}";

            string malformed = Request(service.BaseUrl + "admin/api/update/status", "GET", out HttpStatusCode malformedStatus);
            Assert.AreEqual(HttpStatusCode.OK, malformedStatus);
            Assert.AreEqual(expected, malformed);
            Assert.IsFalse(malformed.Contains("C:\\"));
            Assert.IsFalse(malformed.Contains(RunDirectory));

            WriteUpdateStatus("oversized", new string('x', 64 * 1024 + 1), older.AddSeconds(2));
            string oversized = Request(service.BaseUrl + "admin/api/update/status", "GET", out HttpStatusCode oversizedStatus);
            Assert.AreEqual(HttpStatusCode.OK, oversizedStatus);
            Assert.AreEqual(expected, oversized);
        }

        [Test]
        public void AdminUpdateStatusIgnoresPathInjectionAndAllowsOnlyGet()
        {
            LocalOverlayService service = Service();
            service.Start();
            WriteUpdateStatus("current",
                "{\"state\":\"Succeeded\",\"expectedVersion\":\"2.0.1\",\"updatedUtc\":\"2026-12-10T10:00:00.0000000Z\",\"detail\":\"safe\"}",
                new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc));
            string outside = Path.Combine(RunDirectory, "outside-status.json");
            File.WriteAllText(outside,
                "{\"state\":\"Failed\",\"expectedVersion\":\"9.9.9\",\"updatedUtc\":\"injected\",\"detail\":\"injected\"}");

            string json = Request(service.BaseUrl + "admin/api/update/status?path=" + Uri.EscapeDataString(outside),
                "GET", out HttpStatusCode status);
            Assert.AreEqual(HttpStatusCode.OK, status);
            StringAssert.Contains("\"state\":\"Succeeded\"", json);
            Assert.IsFalse(json.Contains("injected"));
            Assert.IsFalse(json.Contains(outside));

            string allow = null;
            Request(service.BaseUrl + "admin/api/update/status", "POST", out HttpStatusCode postStatus,
                inspect: response => allow = response.Headers["Allow"]);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, postStatus);
            Assert.AreEqual("GET", allow);
            Request(service.BaseUrl + "admin/api/update/status", "OPTIONS", out HttpStatusCode optionsStatus);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, optionsStatus);
        }

        [Test]
        public void AdminUpdateApplyValidatesVersionSecurityAndMissingUpdaterWithoutLaunching()
        {
            int launches = 0;
            UpdaterLauncher.ConfigureForTests(path => false, info =>
            {
                launches++;
                return true;
            });
            LocalOverlayService service = Service();
            service.Start();
            string validVersion = NextVersion();
            string validPath = "admin/api/update/apply?version=" + validVersion;

            Request(service.BaseUrl + validPath, "POST", out HttpStatusCode forbidden);
            Assert.AreEqual(HttpStatusCode.Forbidden, forbidden);
            Request(service.BaseUrl + validPath, "GET", out HttpStatusCode getStatus);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, getStatus);
            Request(service.BaseUrl + validPath, "OPTIONS", out HttpStatusCode optionsStatus);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, optionsStatus);

            string[] invalidVersions =
            {
                "", "1.4", "1.4.0.0", "v1.4.1", "1.4.-1", "1.4.+1", "1.4.1%20",
                "1.4.1+meta", "01.4.1", "1.04.1", "1.4.2147483648", "1,0.4.1"
            };
            foreach (string version in invalidVersions)
            {
                AdminPost(service, "admin/api/update/apply?version=" + version, out HttpStatusCode status);
                Assert.AreEqual(HttpStatusCode.BadRequest, status, version);
            }
            AdminPost(service, "admin/api/update/apply?version=" + TipBotVersion.Current, out HttpStatusCode sameStatus);
            Assert.AreEqual(HttpStatusCode.Conflict, sameStatus);
            AdminPost(service, "admin/api/update/apply?version=1.9.999", out HttpStatusCode olderStatus);
            Assert.AreEqual(HttpStatusCode.Conflict, olderStatus);
            Assert.AreEqual(0, launches);

            string missing = AdminPost(service, validPath, out HttpStatusCode missingStatus);
            Assert.AreEqual(HttpStatusCode.NotFound, missingStatus);
            StringAssert.Contains("\"error\":\"Updater is not installed.\"", missing);
            Assert.IsFalse(missing.Contains("C:\\"));
            Assert.AreEqual(0, launches);

            UpdaterLauncher.ConfigureForTests(path => true, info => { throw new InvalidOperationException("sensitive detail"); });
            string failed = AdminPost(service, validPath, out HttpStatusCode failedStatus);
            Assert.AreEqual(HttpStatusCode.InternalServerError, failedStatus);
            StringAssert.Contains("\"error\":\"Updater could not be started.\"", failed);
            Assert.IsFalse(failed.Contains("sensitive detail"));
            Assert.IsFalse(failed.Contains("C:\\"));
        }

        [Test]
        public void AdminUpdateApplyLaunchesOnlyCanonicalUpdaterAndRejectsASecondApply()
        {
            int launches = 0;
            ProcessStartInfo captured = null;
            UpdaterLauncher.ConfigureForTests(path =>
            {
                Assert.AreEqual(LocalOverlayService.DefaultUpdaterExePath, path);
                return true;
            }, info =>
            {
                launches++;
                captured = info;
                return true;
            });
            LocalOverlayService service = Service();
            service.Start();

            string validVersion = NextVersion();
            string started = AdminPost(service, "admin/api/update/apply?version=" + validVersion, out HttpStatusCode startedStatus);
            Assert.AreEqual(HttpStatusCode.OK, startedStatus);
            Assert.AreEqual("{\"ok\":true,\"version\":\"" + validVersion + "\"}", started);
            Assert.AreEqual(1, launches);
            Assert.AreEqual(@"C:\TipStreamers.bot\updater\TipBotUpdater.exe", captured.FileName);
            Assert.AreEqual(@"C:\TipStreamers.bot\updater", captured.WorkingDirectory);
            Assert.AreEqual(validVersion, captured.Arguments);
            Assert.IsFalse(captured.UseShellExecute);

            AdminPost(service, "admin/api/update/apply?version=" + NextVersion(2), out HttpStatusCode secondStatus);
            Assert.AreEqual(HttpStatusCode.Conflict, secondStatus);
            Assert.AreEqual(1, launches);
        }

        [Test]
        public void UpdaterLaunchFlagRecoversAfterUpdaterExitedBeforeHostRestart()
        {
            UpdaterLauncher.ConfigureForTests(path => true, info => true, () => false);
            string version = NextVersion();
            Assert.AreEqual(UpdaterLaunchOutcome.Started,
                UpdaterLauncher.Apply(LocalOverlayService.DefaultUpdaterExePath, version));
            Assert.AreEqual(UpdaterLaunchOutcome.Started,
                UpdaterLauncher.Apply(LocalOverlayService.DefaultUpdaterExePath, version));
        }

        [Test]
        public void AdminDonationRateChangesFutureDonationsAndIsSecureAndIdempotent()
        {
            Chat();
            LocalOverlayService service = Service();
            service.Start();
            const string path = "admin/api/donation-rate?paidTipsPerUnit=5&donationUnitRub=25";

            Request(service.BaseUrl + path, "POST", out HttpStatusCode forbidden);
            Assert.AreEqual(HttpStatusCode.Forbidden, forbidden);
            Request(service.BaseUrl + path, "GET", out HttpStatusCode getStatus);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, getStatus);
            Request(service.BaseUrl + path, "OPTIONS", out HttpStatusCode optionsStatus);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, optionsStatus);
            Assert.AreEqual(3, Engine.GetDonationPricing().PaidTipsPerUnit);
            Assert.AreEqual(50, Engine.GetDonationPricing().DonationUnitRub);

            long ledgerBefore = Count("ledger");
            long outboxBefore = Count("outbox");
            string changed = AdminPost(service, path, out HttpStatusCode changedStatus);
            Assert.AreEqual(HttpStatusCode.OK, changedStatus);
            Assert.AreEqual("{\"ok\":true,\"paidTipsPerUnit\":5,\"donationUnitRub\":25}", changed);
            string repeated = AdminPost(service, path, out HttpStatusCode repeatedStatus);
            Assert.AreEqual(HttpStatusCode.OK, repeatedStatus);
            Assert.AreEqual(changed, repeated);
            Assert.AreEqual(ledgerBefore, Count("ledger"));
            Assert.AreEqual(outboxBefore, Count("outbox"));
            Assert.AreEqual(5, Engine.GetDonationPricing().PaidTipsPerUnit);
            Assert.AreEqual(25, Engine.GetDonationPricing().DonationUnitRub);

            DonationResult future = Donate("donation-rate-future", 99);
            Assert.AreEqual(DonationOutcome.Credited, future.Outcome);
            Assert.AreEqual(15, future.PaidTipsCredited);
            Assert.AreEqual(18, Engine.GetBalances("100").PaidBalance);
            string snapshot = Request(service.BaseUrl + "admin/api/snapshot", "GET", out HttpStatusCode snapshotStatus);
            Assert.AreEqual(HttpStatusCode.OK, snapshotStatus);
            StringAssert.Contains("\"donationPaidTotal\":\"15\",\"donationRevenueRub\":\"99.00\",\"paidTipsPerUnit\":5,\"donationUnitRub\":25", snapshot);
        }

        [Test]
        public void AdminDonationRateRejectsInvalidIntegersWithoutPartialUpdates()
        {
            Engine.SetDonationPricing(7, 70);
            LocalOverlayService service = Service();
            service.Start();
            long ledgerBefore = Count("ledger");
            long outboxBefore = Count("outbox");
            string[] invalidQueries =
            {
                "paidTipsPerUnit=0&donationUnitRub=50",
                "paidTipsPerUnit=-1&donationUnitRub=50",
                "paidTipsPerUnit=8&donationUnitRub=0",
                "paidTipsPerUnit=8&donationUnitRub=-50",
                "paidTipsPerUnit=1.5&donationUnitRub=50",
                "paidTipsPerUnit=3&donationUnitRub=50.5",
                "paidTipsPerUnit=1,000&donationUnitRub=50",
                "paidTipsPerUnit=3&donationUnitRub=1,000",
                "paidTipsPerUnit=2147483648&donationUnitRub=50",
                "paidTipsPerUnit=3&donationUnitRub=2147483648"
            };

            foreach (string query in invalidQueries)
            {
                AdminPost(service, "admin/api/donation-rate?" + query, out HttpStatusCode status);
                Assert.AreEqual(HttpStatusCode.BadRequest, status, query);
                Assert.AreEqual(7, Engine.GetDonationPricing().PaidTipsPerUnit, query);
                Assert.AreEqual(70, Engine.GetDonationPricing().DonationUnitRub, query);
            }
            Assert.AreEqual(ledgerBefore, Count("ledger"));
            Assert.AreEqual(outboxBefore, Count("outbox"));
        }

        [Test]
        public void AdminDonationTestIsIdempotentValidatedSecureAndExcludedOnlyFromStats()
        {
            Chat();
            Donate("donation-real", 100);
            Clock.UtcNow = Clock.UtcNow.AddSeconds(1);
            Donate("donation-marked", 50);
            LocalOverlayService service = Service();
            service.Start();
            long ledgerBefore = Count("ledger");
            long outboxBefore = Count("outbox");
            long paidBefore = Engine.GetBalances("100").PaidBalance;
            Assert.AreEqual(12, paidBefore);

            Request(service.BaseUrl + "admin/api/donation/test?id=donation-marked", "POST", out HttpStatusCode forbidden);
            Assert.AreEqual(HttpStatusCode.Forbidden, forbidden);
            AdminPost(service, "admin/api/donation/test?id=missing", out HttpStatusCode unknown);
            Assert.AreEqual(HttpStatusCode.NotFound, unknown);
            string[] invalidPaths =
            {
                "admin/api/donation/test",
                "admin/api/donation/test?id=",
                "admin/api/donation/test?id=%20%20",
                "admin/api/donation/test?id=" + new string('x', 201)
            };
            foreach (string path in invalidPaths)
            {
                AdminPost(service, path, out HttpStatusCode invalid);
                Assert.AreEqual(HttpStatusCode.BadRequest, invalid, path);
            }
            Assert.AreEqual(0, Convert.ToInt32(Scalar("SELECT is_test FROM donations WHERE donation_id = 'donation-marked';")));

            string marked = AdminPost(service, "admin/api/donation/test?id=donation-marked", out HttpStatusCode markedStatus);
            Assert.AreEqual(HttpStatusCode.OK, markedStatus);
            Assert.AreEqual("{\"ok\":true,\"isTest\":true}", marked);
            string duplicate = AdminPost(service, "admin/api/donation/test?id=donation-marked", out HttpStatusCode duplicateStatus);
            Assert.AreEqual(HttpStatusCode.OK, duplicateStatus);
            Assert.AreEqual(marked, duplicate);
            Assert.AreEqual(paidBefore, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(ledgerBefore, Count("ledger"));
            Assert.AreEqual(outboxBefore, Count("outbox"));
            Assert.AreEqual(1, Convert.ToInt32(Scalar("SELECT is_test FROM donations WHERE donation_id = 'donation-marked';")));
            Assert.AreEqual(0, Convert.ToInt32(Scalar("SELECT is_test FROM donations WHERE donation_id = 'donation-real';")));

            string snapshot = Request(service.BaseUrl + "admin/api/snapshot", "GET", out HttpStatusCode snapshotStatus);
            Assert.AreEqual(HttpStatusCode.OK, snapshotStatus);
            StringAssert.Contains("\"donationId\":\"donation-marked\",\"donorName\":\"user100\",\"amountRub\":\"50\",\"createdUtc\":\"2026-01-01T20:00:01.0000000Z\",\"outcome\":\"Credited\",\"creditedPaid\":\"3\",\"isTest\":true", snapshot);
            StringAssert.Contains("\"donationId\":\"donation-real\",\"donorName\":\"user100\",\"amountRub\":\"100\",\"createdUtc\":\"2026-01-01T20:00:00.0000000Z\",\"outcome\":\"Credited\",\"creditedPaid\":\"6\",\"isTest\":false", snapshot);
            StringAssert.Contains("\"donationPaidTotal\":\"6\"", snapshot);
        }

        [Test]
        public void AdminPaidSupportsPlusMinusDuplicateUnknownZeroAndStrictValidation()
        {
            Chat();
            LocalOverlayService service = Service();
            service.Start();
            string plusId = Guid.NewGuid().ToString("D");

            string plus = AdminPost(service, "admin/api/paid?userId=100&delta=1&requestId=" + plusId,
                out HttpStatusCode plusStatus);
            Assert.AreEqual(HttpStatusCode.OK, plusStatus);
            plus = plus.Replace("\\/", "/");
            StringAssert.Contains("\"duplicate\":false", plus);
            StringAssert.Contains("\"twitchUserId\":\"100\",\"login\":\"user100\",\"displayName\":\"User100\"", plus);
            StringAssert.Contains("\"freeBalance\":\"3\",\"paidBalance\":\"4\"", plus);
            StringAssert.Contains("\"avatarUrl\":\"/assets/twitch-profile-icon.png\"", plus);

            string duplicate = AdminPost(service, "admin/api/paid?userId=100&delta=1&requestId=" + plusId,
                out HttpStatusCode duplicateStatus);
            Assert.AreEqual(HttpStatusCode.OK, duplicateStatus);
            StringAssert.Contains("\"duplicate\":true", duplicate);
            Assert.AreEqual(4, Engine.GetBalances("100").PaidBalance);

            string minus = AdminPost(service, "admin/api/paid?userId=100&delta=-1&requestId=" + Guid.NewGuid().ToString("D"),
                out HttpStatusCode minusStatus);
            Assert.AreEqual(HttpStatusCode.OK, minusStatus);
            StringAssert.Contains("\"paidBalance\":\"3\"", minus);
            for (int i = 0; i < 3; i++)
            {
                AdminPost(service, "admin/api/paid?userId=100&delta=-1&requestId=" + Guid.NewGuid().ToString("D"),
                    out HttpStatusCode spendStatus);
                Assert.AreEqual(HttpStatusCode.OK, spendStatus);
            }
            AdminPost(service, "admin/api/paid?userId=100&delta=-1&requestId=" + Guid.NewGuid().ToString("D"),
                out HttpStatusCode zeroStatus);
            Assert.AreEqual(HttpStatusCode.Conflict, zeroStatus);
            AdminPost(service, "admin/api/paid?userId=999&delta=1&requestId=" + Guid.NewGuid().ToString("D"),
                out HttpStatusCode unknownStatus);
            Assert.AreEqual(HttpStatusCode.NotFound, unknownStatus);

            string[] invalid =
            {
                "userId=abc&delta=1&requestId=" + Guid.NewGuid().ToString("D"),
                "userId=100&delta=0&requestId=" + Guid.NewGuid().ToString("D"),
                "userId=100&delta=2&requestId=" + Guid.NewGuid().ToString("D"),
                "userId=100&delta=1&requestId=not-a-guid"
            };
            foreach (string query in invalid)
            {
                AdminPost(service, "admin/api/paid?" + query, out HttpStatusCode invalidStatus);
                Assert.AreEqual(HttpStatusCode.BadRequest, invalidStatus, query);
            }
            Assert.AreEqual(0, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void AdminPostRequiresCustomHeaderLoopbackHostAndSameOriginMetadata()
        {
            LocalOverlayService service = Service();
            service.Start();
            const string path = "admin/api/pause?paused=1";

            Request(service.BaseUrl + path, "POST", out HttpStatusCode missingHeader);
            Assert.AreEqual(HttpStatusCode.Forbidden, missingHeader);
            AdminPost(service, path, out HttpStatusCode wrongHeader, request => request.Headers["X-TipBot-Local"] = "0");
            Assert.AreEqual(HttpStatusCode.Forbidden, wrongHeader);
            AdminPost(service, path, out HttpStatusCode wrongHost, request => request.Host = "127.0.0.1:1");
            Assert.AreEqual(HttpStatusCode.Forbidden, wrongHost);
            AdminPost(service, path, out HttpStatusCode wrongOrigin,
                request => request.Headers["Origin"] = "https://example.com");
            Assert.AreEqual(HttpStatusCode.Forbidden, wrongOrigin);
            AdminPost(service, path, out HttpStatusCode wrongOriginPort,
                request => request.Headers["Origin"] = "http://127.0.0.1:1");
            Assert.AreEqual(HttpStatusCode.Forbidden, wrongOriginPort);
            AdminPost(service, path, out HttpStatusCode crossSite,
                request => request.Headers["Sec-Fetch-Site"] = "cross-site");
            Assert.AreEqual(HttpStatusCode.Forbidden, crossSite);
            Assert.IsFalse(Engine.GetTipsPaused());

            string allowOrigin = "sentinel";
            AdminPost(service, path, out HttpStatusCode validStatus, request =>
            {
                request.Headers["Origin"] = "http://127.0.0.1:" + service.Port;
                request.Headers["Sec-Fetch-Site"] = "same-origin";
            }, response => allowOrigin = response.Headers["Access-Control-Allow-Origin"]);
            Assert.AreEqual(HttpStatusCode.OK, validStatus);
            Assert.IsTrue(Engine.GetTipsPaused());
            Assert.IsNull(allowOrigin);

            Request(service.BaseUrl + "admin/api/pause?paused=0", "OPTIONS", out HttpStatusCode optionsStatus,
                request => request.Headers["X-TipBot-Local"] = "1",
                response => allowOrigin = response.Headers["Access-Control-Allow-Origin"]);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, optionsStatus);
            Assert.IsNull(allowOrigin);
            Assert.IsTrue(Engine.GetTipsPaused());
        }

        [Test]
        public void AdminAvatarRefreshForcesResolverAndFailuresPreserveCacheAndFallback()
        {
            Chat("100");
            Chat("200", login: "user200", displayName: "User200");
            var calls = new List<string>();
            LocalOverlayService service = Service((id, login) =>
            {
                calls.Add(id + ":" + login);
                throw new InvalidOperationException("offline");
            });
            string cache = Path.Combine(_contentRoots.Last(), "assets", "avatars", "100.png");
            byte[] original = { 0x89, 0x50, 0x4e, 0x47, 1, 2, 3, 4, 5, 6 };
            File.WriteAllBytes(cache, original);
            var modified = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(cache, modified);
            service.Start();

            AdminPost(service, "admin/api/avatar?userId=100", out HttpStatusCode cachedStatus);
            Assert.AreEqual(HttpStatusCode.BadGateway, cachedStatus);
            CollectionAssert.AreEqual(new[] { "100:user100" }, calls);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(cache));
            Assert.AreEqual(modified, File.GetLastWriteTimeUtc(cache));

            AdminPost(service, "admin/api/avatar?userId=200", out HttpStatusCode fallbackStatus);
            Assert.AreEqual(HttpStatusCode.BadGateway, fallbackStatus);
            CollectionAssert.AreEqual(new[] { "100:user100", "200:user200" }, calls);
            AdminPost(service, "admin/api/avatar?userId=999", out HttpStatusCode unknownStatus);
            Assert.AreEqual(HttpStatusCode.NotFound, unknownStatus);
            AdminPost(service, "admin/api/avatar?userId=abc", out HttpStatusCode invalidStatus);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalidStatus);
            Assert.AreEqual(2, calls.Count);

            string snapshot = Request(service.BaseUrl + "admin/api/snapshot", "GET", out HttpStatusCode snapshotStatus);
            Assert.AreEqual(HttpStatusCode.OK, snapshotStatus);
            snapshot = snapshot.Replace("\\/", "/");
            StringAssert.Contains("/assets/avatars/100.png?v=" + modified.Ticks, snapshot);
            StringAssert.Contains("\"twitchUserId\":\"200\",\"login\":\"user200\",\"displayName\":\"User200\",\"freeBalance\":\"3\",\"paidBalance\":\"3\",\"note\":\"\",\"avatarUrl\":\"/assets/twitch-profile-icon.png\"", snapshot);
        }

        [Test]
        public void AdminUnknownRoutesAndWrongMethodsAreRejected()
        {
            LocalOverlayService service = Service();
            service.Start();

            Request(service.BaseUrl + "admin/api/pause?paused=1", "GET", out HttpStatusCode pauseGet);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, pauseGet);
            Request(service.BaseUrl + "admin/api/donation/test?id=x", "GET", out HttpStatusCode donationGet);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, donationGet);
            AdminPost(service, "admin/api/snapshot", out HttpStatusCode snapshotPost);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, snapshotPost);
            Request(service.BaseUrl + "admin/api/unknown", "GET", out HttpStatusCode unknownApi);
            Assert.AreEqual(HttpStatusCode.NotFound, unknownApi);
            Request(service.BaseUrl + "admin/unknown", "GET", out HttpStatusCode unknownPage);
            Assert.AreEqual(HttpStatusCode.NotFound, unknownPage);
            Request(service.BaseUrl + "admin/api/avatar?userId=100", "OPTIONS", out HttpStatusCode options);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, options);
        }

        [Test]
        public void AvatarSessionRefreshesStaleCacheOncePerSessionAndKeepsOldFileOnFailure()
        {
            OutboxItem first = Claimed("avatar-session-first");
            int calls = 0;
            LocalOverlayService service = Service((id, login) =>
            {
                calls++;
                throw new InvalidOperationException("offline");
            });
            string cache = Path.Combine(_contentRoots.Last(), "assets", "avatars", first.TwitchUserId + ".png");
            byte[] original = { 0x89, 0x50, 0x4e, 0x47, 1, 2, 3, 4, 5, 6 };
            File.WriteAllBytes(cache, original);
            var stale = Clock.UtcNow.AddMinutes(-1).UtcDateTime;
            File.SetLastWriteTimeUtc(cache, stale);
            AvatarSessionInfo firstSession = Engine.StartAvatarSession();

            Assert.IsTrue(service.Enqueue(first, "RAKIYANA"));
            Assert.AreEqual(1, calls, "An active session must refresh an existing stale cache.");
            string expectedUrl = "/assets/avatars/100.png?v=" + stale.Ticks;
            Assert.AreEqual(expectedUrl, service.GetQueueSnapshot().Active.Single().AvatarUrl);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(cache));

            OutboxItem second = Claimed("avatar-session-second");
            Assert.IsTrue(service.Enqueue(second, "RAKIYANA"));
            Assert.AreEqual(1, calls, "A failed attempt must not be repeated for every tip in the same session.");
            Assert.AreEqual(expectedUrl, service.GetQueueSnapshot().Active.Last().AvatarUrl);

            Engine.EndAvatarSession();
            Clock.UtcNow = Clock.UtcNow.AddSeconds(1);
            AvatarSessionInfo secondSession = Engine.StartAvatarSession();
            Assert.AreNotEqual(firstSession.SessionId, secondSession.SessionId);
            OutboxItem third = Claimed("avatar-session-third");
            Assert.IsTrue(service.Enqueue(third, "RAKIYANA"));
            Assert.AreEqual(2, calls, "A new session must allow one new refresh attempt.");
            Assert.AreEqual(expectedUrl, service.GetQueueSnapshot().Active.Last().AvatarUrl);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(cache));
        }

        [Test]
        public void AvatarSessionFreshCacheSkipsResolverEvenAfterServiceRestart()
        {
            OutboxItem first = Claimed("avatar-session-fresh-first");
            int calls = 0;
            Func<string, string, string> resolver = (id, login) =>
            {
                calls++;
                throw new AssertionException("A fresh session cache must not be refreshed.");
            };
            LocalOverlayService service = Service(resolver);
            string root = _contentRoots.Last();
            string cacheDirectory = Path.Combine(root, "assets", "avatars");
            string cache = Path.Combine(cacheDirectory, first.TwitchUserId + ".png");
            File.WriteAllBytes(cache, new byte[] { 0x89, 0x50, 0x4e, 0x47, 0, 0, 0, 0, 0, 0 });
            AvatarSessionInfo session = Engine.StartAvatarSession();
            File.SetLastWriteTimeUtc(cache, Clock.UtcNow.UtcDateTime);

            Assert.IsTrue(service.Enqueue(first, "RAKIYANA"));
            Assert.AreEqual(0, calls);
            string expectedUrl = "/assets/avatars/100.png?v=" + Clock.UtcNow.UtcDateTime.Ticks;
            Assert.AreEqual(expectedUrl, service.GetQueueSnapshot().Active.Single().AvatarUrl);
            Assert.AreEqual(session.StartedUtc, Engine.GetAvatarSession().StartedUtc);
            service.Dispose();

            OutboxItem second = Claimed("avatar-session-fresh-second");
            var restarted = new LocalOverlayService(Engine, root, cacheDirectory, resolver, 0);
            _services.Add(restarted);
            Assert.IsTrue(restarted.Enqueue(second, "RAKIYANA"));
            Assert.AreEqual(0, calls, "Fresh mtime must skip resolution even though process-local attempt tracking is empty.");
            Assert.AreEqual(expectedUrl, restarted.GetQueueSnapshot().Active.Single().AvatarUrl);
        }

        [Test]
        public void AvatarFailureUsesFallbackAndCachedFileSkipsResolver()
        {
            OutboxItem first = Claimed("avatar-fallback");
            LocalOverlayService fallback = Service((id, login) => { throw new InvalidOperationException("offline"); });
            fallback.Enqueue(first, "RAKIYANA");
            Assert.AreEqual("/assets/twitch-profile-icon.png", fallback.GetQueueSnapshot().Active.Single().AvatarUrl);

            Clock.UtcNow = Clock.UtcNow.AddMinutes(2);
            OutboxItem second = Engine.ClaimOutbox(new OutboxClaimRequest { Limit = 1 }).Items.Single();
            LocalOverlayService cached = Service((id, login) => { throw new AssertionException("Resolver must not run for a cached avatar"); });
            // Locate this service's isolated cache through its public avatar route contract.
            string cache = Path.Combine(_contentRoots.Last(), "assets", "avatars", second.TwitchUserId + ".png");
            File.WriteAllBytes(cache, new byte[] { 0x89, 0x50, 0x4e, 0x47, 0, 0, 0, 0, 0, 0 });
            cached.Enqueue(second, "RAKIYANA");
            Assert.AreEqual("/assets/avatars/" + second.TwitchUserId + ".png?v=" + File.GetLastWriteTimeUtc(cache).Ticks,
                cached.GetQueueSnapshot().Active.Single().AvatarUrl);
        }

        [Test]
        public void AdminUserNoteHttpReturnsUserPersistsClearsAndDeduplicates()
        {
            Chat();
            Donate("note-http-funds", 100);
            LocalOverlayService service = Service();
            service.Start();
            long ledger = Count("ledger");
            long outbox = Count("outbox");
            string requestId = Guid.NewGuid().ToString("D");
            const string note = "  Заметка 😀\r\nsecond line  ";

            string savedJson = AdminNotePost(service, "100", requestId, Encoding.UTF8.GetBytes(note),
                out HttpStatusCode savedStatus);
            Assert.AreEqual(HttpStatusCode.OK, savedStatus);
            AdminUserNoteResponse saved = ResultJson.Deserialize<AdminUserNoteResponse>(savedJson);
            Assert.IsTrue(saved.Ok);
            Assert.IsFalse(saved.Duplicate);
            Assert.AreEqual("100", saved.User.TwitchUserId);
            Assert.AreEqual("user100", saved.User.Login);
            Assert.AreEqual("User100", saved.User.DisplayName);
            Assert.AreEqual("3", saved.User.FreeBalance);
            Assert.AreEqual("9", saved.User.PaidBalance);
            Assert.AreEqual(note, saved.User.Note);

            string duplicateJson = AdminNotePost(service, "100", requestId.ToUpperInvariant(), Encoding.UTF8.GetBytes("ignored"),
                out HttpStatusCode duplicateStatus);
            Assert.AreEqual(HttpStatusCode.OK, duplicateStatus);
            AdminUserNoteResponse duplicate = ResultJson.Deserialize<AdminUserNoteResponse>(duplicateJson);
            Assert.IsTrue(duplicate.Duplicate);
            Assert.AreEqual(note, duplicate.User.Note);

            string snapshotJson = Request(service.BaseUrl + "admin/api/snapshot", "GET", out HttpStatusCode snapshotStatus);
            Assert.AreEqual(HttpStatusCode.OK, snapshotStatus);
            AdminSnapshotResponse snapshot = ResultJson.Deserialize<AdminSnapshotResponse>(snapshotJson);
            Assert.AreEqual(note, snapshot.Users.Single().Note);
            Engine = CreateEngine();
            Assert.AreEqual(note, Engine.GetAdminPanelSnapshot(0).Users.Single().Note);

            string clearedJson = AdminNotePost(service, "100", Guid.NewGuid().ToString("D"), new byte[0],
                out HttpStatusCode clearedStatus);
            Assert.AreEqual(HttpStatusCode.OK, clearedStatus);
            Assert.AreEqual("", ResultJson.Deserialize<AdminUserNoteResponse>(clearedJson).User.Note);
            Assert.AreEqual("", Scalar("SELECT admin_note FROM users WHERE twitch_user_id = '100';"));
            Assert.AreEqual(ledger, Count("ledger"));
            Assert.AreEqual(outbox, Count("outbox"));
            Assert.AreEqual(2, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM processed_events WHERE event_type = 'admin-panel-note';")));
        }

        [Test]
        public void AdminUserNoteHttpRejectsInvalidUtf8BodiesLimitsAndQueries()
        {
            Chat();
            LocalOverlayService service = Service();
            service.Start();
            long processed = Count("processed_events");
            string[] invalidQueries =
            {
                "userId=abc&requestId=" + Guid.NewGuid().ToString("D"),
                "userId=100&requestId=not-a-guid",
                "userId=100&requestId=" + Guid.NewGuid().ToString("B")
            };
            foreach (string query in invalidQueries)
            {
                AdminNotePost(service, query, Encoding.UTF8.GetBytes("invalid"), out HttpStatusCode status);
                Assert.AreEqual(HttpStatusCode.BadRequest, status, query);
            }

            AdminNotePost(service, "100", Guid.NewGuid().ToString("D"), Encoding.UTF8.GetBytes("{}"),
                out HttpStatusCode jsonStatus, request => request.ContentType = "application/json");
            Assert.AreEqual(HttpStatusCode.BadRequest, jsonStatus);
            AdminNotePost(service, "100", Guid.NewGuid().ToString("D"), Encoding.UTF8.GetBytes("bad charset"),
                out HttpStatusCode charsetStatus, request => request.ContentType = "text/plain; charset=utf-16");
            Assert.AreEqual(HttpStatusCode.BadRequest, charsetStatus);
            AdminNotePost(service, "100", Guid.NewGuid().ToString("D"), new byte[] { 0xc3, 0x28 },
                out HttpStatusCode utf8Status);
            Assert.AreEqual(HttpStatusCode.BadRequest, utf8Status);
            AdminNotePost(service, "100", Guid.NewGuid().ToString("D"), Encoding.UTF8.GetBytes("before\0after"),
                out HttpStatusCode nulStatus);
            Assert.AreEqual(HttpStatusCode.BadRequest, nulStatus);
            AdminNotePost(service, "100", Guid.NewGuid().ToString("D"), new byte[4001],
                out HttpStatusCode bytesStatus);
            Assert.AreEqual(HttpStatusCode.BadRequest, bytesStatus);
            AdminNotePost(service, "100", Guid.NewGuid().ToString("D"),
                Encoding.UTF8.GetBytes(new string('x', 1001)), out HttpStatusCode charsStatus);
            Assert.AreEqual(HttpStatusCode.BadRequest, charsStatus);
            Assert.AreEqual("", Engine.GetAdminPanelSnapshot(0).Users.Single().Note);
            Assert.AreEqual(processed, Count("processed_events"));

            AdminNotePost(service, "999", Guid.NewGuid().ToString("D"), Encoding.UTF8.GetBytes("unknown"),
                out HttpStatusCode unknownStatus);
            Assert.AreEqual(HttpStatusCode.NotFound, unknownStatus);
            Assert.AreEqual(1, Count("users"));
            Assert.AreEqual(processed + 1, Count("processed_events"));
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void AdminUserNoteHttpChunkedBodiesAreBoundedAndStrictUtf8()
        {
            Chat();
            LocalOverlayService service = Service();
            service.Start();
            string requestId = Guid.NewGuid().ToString("D");
            const string note = "chunked 🚀\nзаметка";

            string json = AdminNotePost(service, "100", requestId, Encoding.UTF8.GetBytes(note),
                out HttpStatusCode status, chunked: true);
            Assert.AreEqual(HttpStatusCode.OK, status);
            Assert.AreEqual(note, ResultJson.Deserialize<AdminUserNoteResponse>(json).User.Note);

            AdminNotePost(service, "100", Guid.NewGuid().ToString("D"), new byte[4001],
                out HttpStatusCode oversizeStatus, chunked: true);
            Assert.AreEqual(HttpStatusCode.BadRequest, oversizeStatus);
            AdminNotePost(service, "100", Guid.NewGuid().ToString("D"), new byte[] { 0xf0, 0x28, 0x8c, 0x28 },
                out HttpStatusCode invalidStatus, chunked: true);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalidStatus);
            Assert.AreEqual(note, Engine.GetAdminPanelSnapshot(0).Users.Single().Note);
            Assert.AreEqual(1, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM processed_events WHERE event_type = 'admin-panel-note';")));
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void AdminUserNoteHttpRequiresMethodAdminMetadataAndHasNoCors()
        {
            Chat();
            LocalOverlayService service = Service();
            service.Start();
            string path = "admin/api/user/note?userId=100&requestId=" + Guid.NewGuid().ToString("D");

            Request(service.BaseUrl + path, "POST", out HttpStatusCode forbidden);
            Assert.AreEqual(HttpStatusCode.Forbidden, forbidden);
            string allow = null;
            Request(service.BaseUrl + path, "GET", out HttpStatusCode getStatus,
                inspect: response => allow = response.Headers["Allow"]);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, getStatus);
            Assert.AreEqual("POST", allow);
            string allowOrigin = "sentinel";
            Request(service.BaseUrl + path, "OPTIONS", out HttpStatusCode optionsStatus,
                response => { }, response => allowOrigin = response.Headers["Access-Control-Allow-Origin"]);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, optionsStatus);
            Assert.IsNull(allowOrigin);
            AdminNotePost(service, "100", Guid.NewGuid().ToString("D"), Encoding.UTF8.GetBytes("forbidden"),
                out HttpStatusCode originStatus, request => request.Headers["Origin"] = "https://example.com");
            Assert.AreEqual(HttpStatusCode.Forbidden, originStatus);
            Assert.AreEqual("", Engine.GetAdminPanelSnapshot(0).Users.Single().Note);

            string json = AdminNotePost(service, "100", Guid.NewGuid().ToString("D"), Encoding.UTF8.GetBytes("allowed"),
                out HttpStatusCode validStatus,
                request =>
                {
                    request.Headers["Origin"] = "http://127.0.0.1:" + service.Port;
                    request.Headers["Sec-Fetch-Site"] = "same-origin";
                }, response => allowOrigin = response.Headers["Access-Control-Allow-Origin"]);
            Assert.AreEqual(HttpStatusCode.OK, validStatus);
            Assert.IsNull(allowOrigin);
            Assert.AreEqual("allowed", ResultJson.Deserialize<AdminUserNoteResponse>(json).User.Note);
        }

        private string UpdateLogsDirectory()
        {
            string appRoot = Directory.GetParent(_contentRoots.Last()).FullName;
            return Path.Combine(Directory.GetParent(appRoot).FullName, "logs");
        }

        private string WriteUpdateStatus(string name, string json, DateTime lastWriteUtc)
        {
            string logs = UpdateLogsDirectory();
            Directory.CreateDirectory(logs);
            string path = Path.Combine(logs, "TipBotUpdater-" + name + ".status.json");
            File.WriteAllText(path, json, new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(path, lastWriteUtc);
            return path;
        }

        private static string AdminNotePost(LocalOverlayService service, string userId, string requestId, byte[] body,
            out HttpStatusCode status, Action<HttpWebRequest> configure = null,
            Action<HttpWebResponse> inspect = null, bool chunked = false)
        {
            return AdminNotePost(service, "userId=" + userId + "&requestId=" + requestId, body, out status,
                configure, inspect, chunked);
        }

        private static string AdminNotePost(LocalOverlayService service, string query, byte[] body,
            out HttpStatusCode status, Action<HttpWebRequest> configure = null,
            Action<HttpWebResponse> inspect = null, bool chunked = false)
        {
            return AdminPost(service, "admin/api/user/note?" + query, out status, request =>
            {
                request.ContentType = "text/plain; charset=utf-8";
                if (chunked)
                {
                    request.SendChunked = true;
                }
                else
                {
                    request.ContentLength = body.LongLength;
                }
                if (configure != null) configure(request);
                using (Stream stream = request.GetRequestStream())
                    stream.Write(body, 0, body.Length);
            }, inspect);
        }

        private static string AdminPost(LocalOverlayService service, string path, out HttpStatusCode status,
            Action<HttpWebRequest> configure = null, Action<HttpWebResponse> inspect = null)
        {
            return Request(service.BaseUrl + path, "POST", out status, request =>
            {
                request.Headers["X-TipBot-Local"] = "1";
                if (configure != null) configure(request);
            }, inspect);
        }

        private static byte[] RequestBytes(string url, string method, out HttpStatusCode status)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = method;
            request.Timeout = 5000;
            request.Proxy = null;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var input = response.GetResponseStream())
            using (var buffer = new MemoryStream())
            {
                status = response.StatusCode;
                input.CopyTo(buffer);
                return buffer.ToArray();
            }
        }

        private static string Request(string url, string method, out HttpStatusCode status,
            Action<HttpWebRequest> configure = null, Action<HttpWebResponse> inspect = null)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = method;
            if (method == "POST") request.ContentLength = 0;
            request.Timeout = 5000;
            request.ReadWriteTimeout = 5000;
            request.Proxy = null;
            if (configure != null) configure(request);
            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    status = response.StatusCode;
                    if (inspect != null) inspect(response);
                    return reader.ReadToEnd();
                }
            }
            catch (WebException ex)
            {
                var response = ex.Response as HttpWebResponse;
                if (response == null) throw;
                using (response)
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    status = response.StatusCode;
                    if (inspect != null) inspect(response);
                    return reader.ReadToEnd();
                }
            }
        }
    }
}
