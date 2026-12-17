using System;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using TipBot.Internal;

namespace TipBot.Tests
{
    public sealed class AdminSettingsHttpTests : TestBase
    {
        private LocalOverlayService _service;

        [TearDown]
        public override void TearDown()
        {
            if (_service != null) _service.Dispose();
            base.TearDown();
        }

        private LocalOverlayService Service()
        {
            string root = Path.Combine(RunDirectory, "install", "app", "TipBot");
            Directory.CreateDirectory(Path.Combine(root, "overlay"));
            Directory.CreateDirectory(Path.Combine(root, "admin"));
            Directory.CreateDirectory(Path.Combine(root, "assets", "avatars"));
            File.WriteAllText(Path.Combine(root, "admin", "index.html"), "test");
            _service = new LocalOverlayService(Engine, root, Path.Combine(root, "assets", "avatars"), null, 0);
            _service.Start();
            return _service;
        }

        private static string SettingsPath(string requestId = null, string x = "3", string y = "50",
            string cap = "3", string initialFree = "3", string initialPaid = "3", string dailyGrant = null)
        {
            return "admin/api/settings?requestId=" + (requestId ?? Guid.NewGuid().ToString("D"))
                + "&paidTipsPerUnit=" + x + "&donationUnitRub=" + y + "&dailyCap=" + cap
                + "&initialFree=" + initialFree + "&initialPaid=" + initialPaid
                + (dailyGrant == null ? "" : "&dailyGrant=" + dailyGrant);
        }

        private void Execute(string sql, params SQLiteParameter[] parameters)
        {
            var builder = new SQLiteConnectionStringBuilder { DataSource = DatabasePath, Version = 3, Pooling = false };
            using (var connection = new SQLiteConnection(builder.ToString()))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                if (parameters != null) command.Parameters.AddRange(parameters);
                command.ExecuteNonQuery();
            }
        }

        private static string Request(string url, string method, out HttpStatusCode status,
            Action<HttpWebRequest> configure = null, Action<HttpWebResponse> inspect = null)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = method;
            request.Proxy = null;
            request.Timeout = 10000;
            request.ReadWriteTimeout = 10000;
            if (method == "POST") request.ContentLength = 0;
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
            catch (WebException exception)
            {
                var response = exception.Response as HttpWebResponse;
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

        private static string AdminPost(LocalOverlayService service, string path, out HttpStatusCode status,
            Action<HttpWebRequest> configure = null, Action<HttpWebResponse> inspect = null)
        {
            return Request(service.BaseUrl + path, "POST", out status, request =>
            {
                request.Headers["X-TipBot-Local"] = "1";
                if (configure != null) configure(request);
            }, inspect);
        }

        [Test]
        public void SettingsPostReturnsCanonicalSettingsAndUsersAndDuplicateUsesCurrentState()
        {
            Chat("100");
            Chat("200");
            Engine.SetAdminUserNote(new AdminUserNoteRequest { RequestId = "http-note", TwitchUserId = "100", Note = "note" });
            Engine.SetUserTipBlocked(new UserTipBlockRequest { RequestId = "http-block", TwitchUserId = "100", Blocked = true });
            Engine.SetAdminSettings(new AdminSettingsRequest { RequestId = "http-old", PaidTipsPerUnit = 3, DonationUnitRub = 50, DailyCap = 5, InitialFree = 3, InitialPaid = 3, DailyGrant = 2 });
            Execute("UPDATE users SET free_balance = 4, paid_balance = 0 WHERE twitch_user_id = '100';");
            LocalOverlayService service = Service();
            string requestId = Guid.NewGuid().ToString("D");

            string json = AdminPost(service, SettingsPath(requestId, "4", "40", "3", "2", "6", "4"), out HttpStatusCode status);
            Assert.AreEqual(HttpStatusCode.OK, status);
            AdminSettingsResponse saved = ResultJson.Deserialize<AdminSettingsResponse>(json);
            Assert.IsTrue(saved.Ok);
            Assert.IsFalse(saved.Duplicate);
            Assert.AreEqual(4, saved.PaidTipsPerUnit);
            Assert.AreEqual(40, saved.DonationUnitRub);
            Assert.AreEqual(3, saved.DailyCap);
            Assert.AreEqual(2, saved.InitialFree);
            Assert.AreEqual(6, saved.InitialPaid);
            Assert.AreEqual(4, saved.DailyGrant);
            AdminUserResponse converted = saved.Users.Single(user => user.TwitchUserId == "100");
            Assert.AreEqual("3", converted.FreeBalance);
            Assert.AreEqual("1", converted.PaidBalance);
            Assert.AreEqual("note", converted.Note);
            Assert.IsTrue(converted.TipBlocked);
            Assert.AreEqual("3", saved.Users.Single(user => user.TwitchUserId == "200").FreeBalance);

            AdminPost(service, SettingsPath(cap: "2", initialFree: "1", initialPaid: "5"), out HttpStatusCode nextStatus);
            Assert.AreEqual(HttpStatusCode.OK, nextStatus);
            string duplicateJson = AdminPost(service, SettingsPath(requestId.ToUpperInvariant(), "9", "90", "1", "0", "0"),
                out HttpStatusCode duplicateStatus);
            AdminSettingsResponse duplicate = ResultJson.Deserialize<AdminSettingsResponse>(duplicateJson);
            Assert.AreEqual(HttpStatusCode.OK, duplicateStatus);
            Assert.IsTrue(duplicate.Duplicate);
            Assert.AreEqual(3, duplicate.PaidTipsPerUnit);
            Assert.AreEqual(50, duplicate.DonationUnitRub);
            Assert.AreEqual(2, duplicate.DailyCap);
            Assert.AreEqual(1, duplicate.InitialFree);
            Assert.AreEqual(5, duplicate.InitialPaid);
            Assert.AreEqual(4, duplicate.DailyGrant);
            Assert.AreEqual("2", duplicate.Users.Single(user => user.TwitchUserId == "100").FreeBalance);
            Assert.AreEqual("2", duplicate.Users.Single(user => user.TwitchUserId == "100").PaidBalance);
            Assert.AreEqual(3, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE reason = 'daily-cap-decrease';")));

            string snapshotJson = Request(service.BaseUrl + "admin/api/snapshot", "GET", out HttpStatusCode snapshotStatus);
            AdminSnapshotResponse snapshot = ResultJson.Deserialize<AdminSnapshotResponse>(snapshotJson);
            Assert.AreEqual(HttpStatusCode.OK, snapshotStatus);
            Assert.AreEqual(2, snapshot.DailyCap);
            Assert.AreEqual(1, snapshot.InitialFree);
            Assert.AreEqual(5, snapshot.InitialPaid);
            Assert.AreEqual(4, snapshot.DailyGrant);

            string legacy = AdminPost(service, "admin/api/donation-rate?paidTipsPerUnit=8&donationUnitRub=80", out HttpStatusCode legacyStatus);
            Assert.AreEqual(HttpStatusCode.OK, legacyStatus);
            Assert.AreEqual("{\"ok\":true,\"paidTipsPerUnit\":8,\"donationUnitRub\":80}", legacy);
            Assert.AreEqual(2, Engine.GetAdminPanelSnapshot(0).DailyCap);
            Assert.AreEqual(4, Engine.GetAdminPanelSnapshot(0).DailyGrant);
        }

        [Test]
        public void SettingsPostEnforcesMethodSecurityStrictValuesUuidAndCrossFieldValidation()
        {
            Chat();
            LocalOverlayService service = Service();
            string validPath = SettingsPath(cap: "4", initialFree: "2", initialPaid: "1");
            long processed = Count("processed_events");

            Request(service.BaseUrl + validPath, "POST", out HttpStatusCode forbidden);
            Assert.AreEqual(HttpStatusCode.Forbidden, forbidden);
            string allow = null;
            Request(service.BaseUrl + validPath, "GET", out HttpStatusCode getStatus,
                inspect: response => allow = response.Headers["Allow"]);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, getStatus);
            Assert.AreEqual("POST", allow);
            string cors = "sentinel";
            Request(service.BaseUrl + validPath, "OPTIONS", out HttpStatusCode optionsStatus,
                inspect: response => cors = response.Headers["Access-Control-Allow-Origin"]);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, optionsStatus);
            Assert.IsNull(cors);
            AdminPost(service, validPath, out HttpStatusCode originStatus,
                request => request.Headers["Origin"] = "https://example.com");
            Assert.AreEqual(HttpStatusCode.Forbidden, originStatus);
            AdminPost(service, validPath, out HttpStatusCode fetchStatus,
                request => request.Headers["Sec-Fetch-Site"] = "cross-site");
            Assert.AreEqual(HttpStatusCode.Forbidden, fetchStatus);

            string[] invalidPaths =
            {
                SettingsPath(requestId: "not-a-guid"),
                SettingsPath(requestId: Guid.NewGuid().ToString("B")),
                SettingsPath(x: "0"), SettingsPath(x: "-1"), SettingsPath(x: "+1"),
                SettingsPath(x: "1.0"), SettingsPath(x: "2147483648"), SettingsPath(x: "%20"),
                SettingsPath(y: "0"), SettingsPath(y: "1,000"),
                SettingsPath(cap: "0"), SettingsPath(cap: "-1"), SettingsPath(cap: "2147483648"),
                SettingsPath(initialFree: "-1"), SettingsPath(initialFree: "2147483648"),
                SettingsPath(initialPaid: "-1"), SettingsPath(initialPaid: "2147483648"),
                SettingsPath(dailyGrant: "-1"), SettingsPath(dailyGrant: "+1"),
                SettingsPath(dailyGrant: "1.0"), SettingsPath(dailyGrant: "2147483648"),
                SettingsPath(dailyGrant: "%20"), SettingsPath(dailyGrant: ""),
                SettingsPath(dailyGrant: "1") + "&dailyGrant=2",
                SettingsPath(cap: "3", initialFree: "4"),
                "admin/api/settings?paidTipsPerUnit=3&donationUnitRub=50&dailyCap=3&initialFree=3&initialPaid=3",
                SettingsPath() + "&dailyCap=2"
            };
            foreach (string path in invalidPaths)
            {
                AdminPost(service, path, out HttpStatusCode invalidStatus);
                Assert.AreEqual(HttpStatusCode.BadRequest, invalidStatus, path);
            }
            Assert.AreEqual(processed, Count("processed_events"));
            Assert.AreEqual(3, Engine.GetAdminPanelSnapshot(0).DailyCap);

            AdminPost(service, validPath, out HttpStatusCode validStatus,
                request =>
                {
                    request.Headers["Origin"] = "http://127.0.0.1:" + service.Port;
                    request.Headers["Sec-Fetch-Site"] = "same-origin";
                }, response => cors = response.Headers["Access-Control-Allow-Origin"]);
            Assert.AreEqual(HttpStatusCode.OK, validStatus);
            Assert.IsNull(cors);
            Assert.AreEqual(4, Engine.GetAdminPanelSnapshot(0).DailyCap);
            Assert.AreEqual(processed + 1, Count("processed_events"));
        }

        [Test]
        public void SettingsPostReturnsConflictAndRollsBackOnPaidOverflow()
        {
            Chat();
            Engine.SetAdminSettings(new AdminSettingsRequest { RequestId = "http-overflow-old", PaidTipsPerUnit = 3, DonationUnitRub = 50, DailyCap = 5, InitialFree = 3, InitialPaid = 3, DailyGrant = 2 });
            Execute("UPDATE users SET free_balance = 4, paid_balance = $max WHERE twitch_user_id = '100';",
                new SQLiteParameter("$max", long.MaxValue));
            LocalOverlayService service = Service();
            long processed = Count("processed_events");

            string json = AdminPost(service, SettingsPath(cap: "3", dailyGrant: "4"), out HttpStatusCode status);

            Assert.AreEqual(HttpStatusCode.Conflict, status);
            StringAssert.Contains("overflow", json);
            Assert.AreEqual(5, Engine.GetAdminPanelSnapshot(0).DailyCap);
            Assert.AreEqual(2, Engine.GetAdminPanelSnapshot(0).DailyGrant);
            Assert.AreEqual(4, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(long.MaxValue, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(processed, Count("processed_events"));
            Assert.AreEqual(1, Count("ledger"));
        }

        [Test]
        public void ConcurrentHttpDuplicatesConvertOnceAndReturnSelfConsistentResponses()
        {
            Chat();
            Engine.SetAdminSettings(new AdminSettingsRequest { RequestId = "http-concurrent-old", PaidTipsPerUnit = 3, DonationUnitRub = 50, DailyCap = 5, InitialFree = 3, InitialPaid = 3 });
            Execute("UPDATE users SET free_balance = 4, paid_balance = 0 WHERE twitch_user_id = '100';");
            LocalOverlayService service = Service();
            string path = SettingsPath("11111111-1111-1111-1111-111111111111", cap: "3", dailyGrant: "2");
            var statuses = new HttpStatusCode[12];
            var responses = new AdminSettingsResponse[statuses.Length];

            Parallel.For(0, statuses.Length, i =>
            {
                string json = AdminPost(service, path, out statuses[i]);
                responses[i] = ResultJson.Deserialize<AdminSettingsResponse>(json);
            });

            Assert.IsTrue(statuses.All(status => status == HttpStatusCode.OK));
            Assert.AreEqual(1, responses.Count(response => !response.Duplicate));
            Assert.IsTrue(responses.All(response => response.DailyCap == 3 && response.DailyGrant == 2
                && response.Users.Single().FreeBalance == "3" && response.Users.Single().PaidBalance == "1"));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE reason = 'daily-cap-decrease';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM processed_events WHERE event_type = 'admin-panel-settings' AND event_key = '11111111-1111-1111-1111-111111111111';")));
        }
    }
}
