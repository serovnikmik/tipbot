using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using NUnit.Framework;
using TipBot.Internal;

namespace TipBot.Tests
{
    public sealed class UserTipBlockHttpTests : TestBase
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
            Directory.CreateDirectory(Path.Combine(root, "admin"));
            Directory.CreateDirectory(Path.Combine(root, "assets", "avatars"));
            File.WriteAllText(Path.Combine(root, "admin", "index.html"), "<!doctype html><title>test admin</title>");
            _service = new LocalOverlayService(Engine, root, Path.Combine(root, "assets", "avatars"), null, 0);
            _service.Start();
            return _service;
        }

        private static string PathFor(string userId, bool blocked, string requestId)
        {
            return "admin/api/user/tip-block?userId=" + userId + "&blocked=" + (blocked ? "1" : "0")
                + "&requestId=" + requestId;
        }

        [Test]
        public void TipBlockRouteReturnsCanonicalUserDeduplicatesAndExposesSnapshotAfterRestart()
        {
            Chat();
            Engine.SetAdminUserNote(new AdminUserNoteRequest
            {
                RequestId = "block-http-note",
                TwitchUserId = "100",
                Note = "private note"
            });
            LocalOverlayService service = Service();
            long ledger = Count("ledger");
            long outbox = Count("outbox");
            string requestId = Guid.NewGuid().ToString("D");

            string blockedJson = AdminPost(service, PathFor("100", true, requestId), out HttpStatusCode blockedStatus);
            Assert.AreEqual(HttpStatusCode.OK, blockedStatus);
            AdminUserTipBlockResponse blocked = ResultJson.Deserialize<AdminUserTipBlockResponse>(blockedJson);
            Assert.IsTrue(blocked.Ok);
            Assert.IsFalse(blocked.Duplicate);
            Assert.AreEqual("100", blocked.User.TwitchUserId);
            Assert.AreEqual("user100", blocked.User.Login);
            Assert.AreEqual("User100", blocked.User.DisplayName);
            Assert.AreEqual("3", blocked.User.FreeBalance);
            Assert.AreEqual("3", blocked.User.PaidBalance);
            Assert.AreEqual("private note", blocked.User.Note);
            Assert.IsTrue(blocked.User.TipBlocked);
            StringAssert.Contains("\"avatarUrl\":\"/assets/twitch-profile-icon.png\",\"tipBlocked\":true}",
                blockedJson.Replace("\\/", "/"));

            string duplicateJson = AdminPost(service, PathFor("999", false, requestId.ToUpperInvariant()),
                out HttpStatusCode duplicateStatus);
            Assert.AreEqual(HttpStatusCode.OK, duplicateStatus);
            AdminUserTipBlockResponse duplicate = ResultJson.Deserialize<AdminUserTipBlockResponse>(duplicateJson);
            Assert.IsTrue(duplicate.Duplicate);
            Assert.AreEqual("100", duplicate.User.TwitchUserId);
            Assert.IsTrue(duplicate.User.TipBlocked);

            string snapshotJson = Request(service.BaseUrl + "admin/api/snapshot", "GET", out HttpStatusCode snapshotStatus);
            Assert.AreEqual(HttpStatusCode.OK, snapshotStatus);
            AdminSnapshotResponse snapshot = ResultJson.Deserialize<AdminSnapshotResponse>(snapshotJson);
            Assert.IsTrue(snapshot.Users.Single().TipBlocked);
            Assert.AreEqual("private note", snapshot.Users.Single().Note);
            Engine = CreateEngine();
            Assert.IsTrue(Engine.GetAdminPanelSnapshot(0).Users.Single().TipBlocked);

            string unblockedJson = AdminPost(service, PathFor("100", false, Guid.NewGuid().ToString("D")),
                out HttpStatusCode unblockedStatus);
            Assert.AreEqual(HttpStatusCode.OK, unblockedStatus);
            Assert.IsFalse(ResultJson.Deserialize<AdminUserTipBlockResponse>(unblockedJson).User.TipBlocked);
            Assert.AreEqual(ledger, Count("ledger"));
            Assert.AreEqual(outbox, Count("outbox"));
            Assert.AreEqual(2, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM processed_events WHERE event_type = 'user-tip-block';")));
        }

        [Test]
        public void TipBlockRouteRejectsInvalidQueriesAndUnknownUsersWithoutFinancialChanges()
        {
            Chat();
            LocalOverlayService service = Service();
            long processed = Count("processed_events");
            string id = Guid.NewGuid().ToString("D");
            string[] invalidPaths =
            {
                "admin/api/user/tip-block?blocked=1&requestId=" + id,
                "admin/api/user/tip-block?userId=abc&blocked=1&requestId=" + id,
                "admin/api/user/tip-block?userId=100&requestId=" + id,
                "admin/api/user/tip-block?userId=100&blocked=yes&requestId=" + id,
                "admin/api/user/tip-block?userId=100&blocked=2&requestId=" + id,
                "admin/api/user/tip-block?userId=100&blocked=1&requestId=not-a-guid",
                "admin/api/user/tip-block?userId=100&blocked=1&requestId=" + Guid.NewGuid().ToString("B")
            };
            foreach (string path in invalidPaths)
            {
                AdminPost(service, path, out HttpStatusCode status);
                Assert.AreEqual(HttpStatusCode.BadRequest, status, path);
            }
            Assert.AreEqual(processed, Count("processed_events"));
            Assert.IsFalse(Engine.GetAdminPanelSnapshot(0).Users.Single().TipBlocked);

            string unknownId = Guid.NewGuid().ToString("D");
            AdminPost(service, PathFor("999", true, unknownId), out HttpStatusCode unknownStatus);
            Assert.AreEqual(HttpStatusCode.NotFound, unknownStatus);
            AdminPost(service, PathFor("100", false, unknownId.ToUpperInvariant()), out HttpStatusCode duplicateStatus);
            Assert.AreEqual(HttpStatusCode.NotFound, duplicateStatus);
            Assert.AreEqual(1, Count("users"));
            Assert.AreEqual(1, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
            Assert.AreEqual(1, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM processed_events WHERE event_type = 'user-tip-block';")));
        }

        [Test]
        public void TipBlockRouteRequiresPostAndAdminMetadataAndHasNoCors()
        {
            Chat();
            LocalOverlayService service = Service();
            string path = PathFor("100", true, Guid.NewGuid().ToString("D"));

            Request(service.BaseUrl + path, "POST", out HttpStatusCode forbidden);
            Assert.AreEqual(HttpStatusCode.Forbidden, forbidden);
            string allow = null;
            Request(service.BaseUrl + path, "GET", out HttpStatusCode getStatus,
                inspect: response => allow = response.Headers["Allow"]);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, getStatus);
            Assert.AreEqual("POST", allow);
            string allowOrigin = "sentinel";
            Request(service.BaseUrl + path, "OPTIONS", out HttpStatusCode optionsStatus,
                inspect: response => allowOrigin = response.Headers["Access-Control-Allow-Origin"]);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, optionsStatus);
            Assert.IsNull(allowOrigin);
            AdminPost(service, path, out HttpStatusCode crossOrigin,
                request => request.Headers["Origin"] = "https://example.com");
            Assert.AreEqual(HttpStatusCode.Forbidden, crossOrigin);
            Assert.IsFalse(Engine.GetAdminPanelSnapshot(0).Users.Single().TipBlocked);

            string json = AdminPost(service, path, out HttpStatusCode validStatus,
                request =>
                {
                    request.Headers["Origin"] = "http://127.0.0.1:" + service.Port;
                    request.Headers["Sec-Fetch-Site"] = "same-origin";
                }, response => allowOrigin = response.Headers["Access-Control-Allow-Origin"]);
            Assert.AreEqual(HttpStatusCode.OK, validStatus);
            Assert.IsNull(allowOrigin);
            Assert.IsTrue(ResultJson.Deserialize<AdminUserTipBlockResponse>(json).User.TipBlocked);
        }

        [Test]
        public void PaidNoteAndSnapshotResponsesKeepTipBlockedAppendedAndBalancesIndependent()
        {
            Chat();
            LocalOverlayService service = Service();
            AdminPost(service, PathFor("100", true, Guid.NewGuid().ToString("D")), out HttpStatusCode blockStatus);
            Assert.AreEqual(HttpStatusCode.OK, blockStatus);

            string paidJson = AdminPost(service,
                "admin/api/paid?userId=100&delta=1&requestId=" + Guid.NewGuid().ToString("D"),
                out HttpStatusCode paidStatus);
            Assert.AreEqual(HttpStatusCode.OK, paidStatus);
            AdminPaidResponse paid = ResultJson.Deserialize<AdminPaidResponse>(paidJson);
            Assert.AreEqual("4", paid.User.PaidBalance);
            Assert.IsTrue(paid.User.TipBlocked);

            string noteJson = AdminPost(service,
                "admin/api/user/note?userId=100&requestId=" + Guid.NewGuid().ToString("D"),
                out HttpStatusCode noteStatus, request =>
                {
                    request.ContentType = "text/plain; charset=utf-8";
                    byte[] body = Encoding.UTF8.GetBytes("unchanged flag");
                    request.ContentLength = body.Length;
                    using (Stream stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                });
            Assert.AreEqual(HttpStatusCode.OK, noteStatus);
            AdminUserNoteResponse note = ResultJson.Deserialize<AdminUserNoteResponse>(noteJson);
            Assert.AreEqual("unchanged flag", note.User.Note);
            Assert.IsTrue(note.User.TipBlocked);

            string snapshotJson = Request(service.BaseUrl + "admin/api/snapshot", "GET", out HttpStatusCode snapshotStatus);
            AdminSnapshotResponse snapshot = ResultJson.Deserialize<AdminSnapshotResponse>(snapshotJson);
            Assert.AreEqual(HttpStatusCode.OK, snapshotStatus);
            Assert.IsTrue(snapshot.Users.Single().TipBlocked);
            Assert.AreEqual("unchanged flag", snapshot.Users.Single().Note);
            Assert.AreEqual("4", snapshot.Users.Single().PaidBalance);
            Assert.AreEqual(0, Count("outbox"));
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
