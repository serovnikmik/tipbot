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
    public sealed class AdminDailyHttpTests : TestBase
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

        private static string DailyPath(string requestId = null, string userId = "100", string delta = "1")
        {
            return "admin/api/daily?userId=" + userId + "&delta=" + delta
                + "&requestId=" + (requestId ?? Guid.NewGuid().ToString("D"));
        }

        private static AdminSettingsRequest Settings(string requestId, int cap, int initialFree = 3, int initialPaid = 3)
        {
            return new AdminSettingsRequest
            {
                RequestId = requestId,
                PaidTipsPerUnit = 3,
                DonationUnitRub = 50,
                DailyCap = cap,
                InitialFree = initialFree,
                InitialPaid = initialPaid,
                DailyGrant = 1
            };
        }

        private void Execute(string sql)
        {
            var builder = new SQLiteConnectionStringBuilder { DataSource = DatabasePath, Version = 3, Pooling = false };
            using (var connection = new SQLiteConnection(builder.ToString()))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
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
        public void DailyPostReturnsFullCanonicalUserAndChangedPayloadDuplicateReturnsOriginal()
        {
            Engine.SetAdminSettings(Settings(Guid.NewGuid().ToString("D"), 4));
            Chat();
            Donate("daily-http-donation", 50);
            Engine.SetAdminUserNote(new AdminUserNoteRequest
            {
                RequestId = Guid.NewGuid().ToString("D"), TwitchUserId = "100", Note = "заметка\nkeep"
            });
            Engine.SetUserTipBlocked(new UserTipBlockRequest
            {
                RequestId = Guid.NewGuid().ToString("D"), TwitchUserId = "100", Blocked = true
            });
            LocalOverlayService service = Service();
            string avatar = Path.Combine(RunDirectory, "install", "app", "TipBot", "assets", "avatars", "100.png");
            File.WriteAllBytes(avatar, new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2 });
            string requestId = Guid.NewGuid().ToString("D");

            string json = AdminPost(service, DailyPath(requestId), out HttpStatusCode status);

            Assert.AreEqual(HttpStatusCode.OK, status);
            AdminDailyResponse response = ResultJson.Deserialize<AdminDailyResponse>(json);
            Assert.IsTrue(response.Ok);
            Assert.IsFalse(response.Duplicate);
            Assert.AreEqual("100", response.User.TwitchUserId);
            Assert.AreEqual("user100", response.User.Login);
            Assert.AreEqual("User100", response.User.DisplayName);
            Assert.AreEqual("4", response.User.FreeBalance);
            Assert.AreEqual("6", response.User.PaidBalance);
            Assert.AreEqual("заметка\nkeep", response.User.Note);
            Assert.IsTrue(response.User.TipBlocked);
            StringAssert.StartsWith("/assets/avatars/100.png?v=", response.User.AvatarUrl);

            string duplicateJson = AdminPost(service, DailyPath(requestId.ToUpperInvariant(), "999", "-1"),
                out HttpStatusCode duplicateStatus);
            AdminDailyResponse duplicate = ResultJson.Deserialize<AdminDailyResponse>(duplicateJson);
            Assert.AreEqual(HttpStatusCode.OK, duplicateStatus);
            Assert.IsTrue(duplicate.Ok);
            Assert.IsTrue(duplicate.Duplicate);
            Assert.AreEqual("100", duplicate.User.TwitchUserId);
            Assert.AreEqual("4", duplicate.User.FreeBalance);
            Assert.AreEqual("6", duplicate.User.PaidBalance);
            Assert.AreEqual("заметка\nkeep", duplicate.User.Note);
            Assert.IsTrue(duplicate.User.TipBlocked);
            Assert.AreEqual(4, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(6, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-daily' AND event_key = '" + requestId + "' AND free_delta = 1 AND paid_delta = 0;")));
            Assert.AreEqual(0, Count("outbox"));
            AdminPanelSnapshot snapshot = Engine.GetAdminPanelSnapshot(0);
            Assert.AreEqual("3", snapshot.DonationPaidTotal);
            Assert.AreEqual("50.00", snapshot.DonationRevenueRub);

            string paidJson = AdminPost(service, "admin/api/paid?userId=100&delta=1&requestId=" + Guid.NewGuid().ToString("D"),
                out HttpStatusCode paidStatus);
            AdminPaidResponse paid = ResultJson.Deserialize<AdminPaidResponse>(paidJson);
            Assert.AreEqual(HttpStatusCode.OK, paidStatus);
            Assert.AreEqual("4", paid.User.FreeBalance);
            Assert.AreEqual("7", paid.User.PaidBalance);
            Assert.AreEqual("заметка\nkeep", paid.User.Note);
            Assert.IsTrue(paid.User.TipBlocked);
        }

        [Test]
        public void DailyPostReturnsConflictAtZeroAndCapNotFoundForUnknownAndBadRequestForInvalidInput()
        {
            Chat();
            LocalOverlayService service = Service();
            string cappedId = Guid.NewGuid().ToString("D");

            string cappedJson = AdminPost(service, DailyPath(cappedId), out HttpStatusCode cappedStatus);
            Assert.AreEqual(HttpStatusCode.Conflict, cappedStatus);
            StringAssert.Contains("cap", cappedJson);
            Engine.SetAdminSettings(Settings(Guid.NewGuid().ToString("D"), 4));
            AdminPost(service, DailyPath(cappedId, delta: "-1", userId: "999"), out HttpStatusCode cappedDuplicateStatus);
            Assert.AreEqual(HttpStatusCode.Conflict, cappedDuplicateStatus);
            Assert.AreEqual(3, Engine.GetBalances("100").FreeBalance);

            Execute("UPDATE users SET free_balance = 0 WHERE twitch_user_id = '100';");
            string zeroJson = AdminPost(service, DailyPath(delta: "-1"), out HttpStatusCode zeroStatus);
            Assert.AreEqual(HttpStatusCode.Conflict, zeroStatus);
            StringAssert.Contains("zero", zeroJson);
            AdminPost(service, DailyPath(userId: "999"), out HttpStatusCode unknownStatus);
            Assert.AreEqual(HttpStatusCode.NotFound, unknownStatus);
            long processed = Count("processed_events");

            string[] invalidPaths =
            {
                "admin/api/daily",
                DailyPath(userId: ""), DailyPath(userId: "abc"), DailyPath(userId: "100%20"),
                DailyPath(userId: new string('1', 33)),
                DailyPath(delta: ""), DailyPath(delta: "0"), DailyPath(delta: "2"),
                DailyPath(delta: "-2"), DailyPath(delta: "%2B1"), DailyPath(delta: "1.0"),
                DailyPath(requestId: ""), DailyPath(requestId: "not-a-guid"),
                DailyPath(requestId: Guid.NewGuid().ToString("B")), DailyPath(requestId: Guid.NewGuid().ToString("N")),
                DailyPath() + "&delta=-1", DailyPath() + "&requestId=" + Guid.NewGuid().ToString("D")
            };
            foreach (string path in invalidPaths)
            {
                AdminPost(service, path, out HttpStatusCode invalidStatus);
                Assert.AreEqual(HttpStatusCode.BadRequest, invalidStatus, path);
            }

            Assert.AreEqual(0, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(3, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(processed, Count("processed_events"));
            Assert.AreEqual(0, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-daily';")));
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void DailyPostRequiresPostAndExistingAdminSecurityWithoutCors()
        {
            Engine.SetAdminSettings(Settings(Guid.NewGuid().ToString("D"), 4));
            Chat();
            LocalOverlayService service = Service();
            string path = DailyPath();
            long processed = Count("processed_events");

            Request(service.BaseUrl + path, "POST", out HttpStatusCode forbidden);
            Assert.AreEqual(HttpStatusCode.Forbidden, forbidden);
            Request(service.BaseUrl + path, "GET", out HttpStatusCode getStatus,
                inspect: response => Assert.AreEqual("POST", response.Headers["Allow"]));
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, getStatus);
            string cors = "sentinel";
            Request(service.BaseUrl + path, "OPTIONS", out HttpStatusCode optionsStatus,
                inspect: response => cors = response.Headers["Access-Control-Allow-Origin"]);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, optionsStatus);
            Assert.IsNull(cors);
            AdminPost(service, path, out HttpStatusCode wrongHeader,
                request => request.Headers["X-TipBot-Local"] = "0");
            Assert.AreEqual(HttpStatusCode.Forbidden, wrongHeader);
            AdminPost(service, path, out HttpStatusCode wrongHost, request => request.Host = "127.0.0.1:1");
            Assert.AreEqual(HttpStatusCode.Forbidden, wrongHost);
            AdminPost(service, path, out HttpStatusCode wrongOrigin,
                request => request.Headers["Origin"] = "https://example.com");
            Assert.AreEqual(HttpStatusCode.Forbidden, wrongOrigin);
            AdminPost(service, path, out HttpStatusCode crossSite,
                request => request.Headers["Sec-Fetch-Site"] = "cross-site");
            Assert.AreEqual(HttpStatusCode.Forbidden, crossSite);
            Assert.AreEqual(3, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(processed, Count("processed_events"));

            AdminPost(service, path, out HttpStatusCode validStatus, request =>
            {
                request.Headers["Origin"] = "http://127.0.0.1:" + service.Port;
                request.Headers["Sec-Fetch-Site"] = "same-origin";
            }, response => cors = response.Headers["Access-Control-Allow-Origin"]);
            Assert.AreEqual(HttpStatusCode.OK, validStatus);
            Assert.IsNull(cors);
            Assert.AreEqual(4, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(3, Engine.GetBalances("100").PaidBalance);
        }

        [Test]
        public void ConcurrentHttpDuplicatesApplyExactlyOnceAndReturnOriginalUser()
        {
            Engine.SetAdminSettings(Settings(Guid.NewGuid().ToString("D"), 3, initialFree: 0));
            Chat();
            LocalOverlayService service = Service();
            string path = DailyPath("11111111-1111-1111-1111-111111111111");
            var statuses = new HttpStatusCode[18];
            var responses = new AdminDailyResponse[statuses.Length];

            Parallel.For(0, statuses.Length, i =>
            {
                string json = AdminPost(service, path, out statuses[i]);
                responses[i] = ResultJson.Deserialize<AdminDailyResponse>(json);
            });

            Assert.IsTrue(statuses.All(status => status == HttpStatusCode.OK));
            Assert.AreEqual(1, responses.Count(response => !response.Duplicate));
            Assert.IsTrue(responses.All(response => response.Ok && response.User.FreeBalance == "1"
                && response.User.PaidBalance == "3" && response.User.TwitchUserId == "100"));
            Assert.AreEqual(1, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(3, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM ledger WHERE event_type = 'admin-panel-daily' AND event_key = '11111111-1111-1111-1111-111111111111';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar("SELECT COUNT(*) FROM processed_events WHERE event_type = 'admin-panel-daily' AND event_key = '11111111-1111-1111-1111-111111111111';")));
            Assert.AreEqual(0, Count("outbox"));
        }
    }
}
