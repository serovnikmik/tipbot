using System;
using System.IO;
using System.Net;
using System.Text;
using NUnit.Framework;
using TipBot.Internal;

namespace TipBot.Tests
{
    public sealed class AdminAbsoluteBalanceHttpTests : TestBase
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
            File.WriteAllText(Path.Combine(root, "admin", "index.html"), "test");
            _service = new LocalOverlayService(Engine, root, Path.Combine(root, "assets", "avatars"), null, 0);
            _service.Start();
            return _service;
        }

        private static string Request(string url, out HttpStatusCode status)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "POST";
            request.Proxy = null;
            request.ContentLength = 0;
            request.Headers["X-TipBot-Local"] = "1";
            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    status = response.StatusCode;
                    return reader.ReadToEnd();
                }
            }
            catch (WebException exception)
            {
                var response = (HttpWebResponse)exception.Response;
                if (response == null) throw;
                using (response)
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    status = response.StatusCode;
                    return reader.ReadToEnd();
                }
            }
        }

        private static string BalancePath(string kind, string query)
        {
            return "admin/api/" + kind + "?userId=100&requestId=" + Guid.NewGuid().ToString("D") + query;
        }

        [Test]
        public void PaidValueEndpointSupportsMaximumZeroNoOpDuplicateAndStrictValidation()
        {
            Chat();
            Engine.SetAdminUserNote(new AdminUserNoteRequest { RequestId = "absolute-note", TwitchUserId = "100", Note = "preserved" });
            Engine.SetUserTipBlocked(new UserTipBlockRequest { RequestId = "absolute-block", TwitchUserId = "100", Blocked = true });
            LocalOverlayService service = Service();
            string requestId = Guid.NewGuid().ToString("D");
            string maximumJson = Request(service.BaseUrl + "admin/api/paid?userId=100&requestId=" + requestId + "&value=" + long.MaxValue, out HttpStatusCode maximumStatus);
            AdminPaidResponse maximum = ResultJson.Deserialize<AdminPaidResponse>(maximumJson);
            Assert.AreEqual(HttpStatusCode.OK, maximumStatus);
            Assert.AreEqual(long.MaxValue.ToString(), maximum.User.PaidBalance);
            Assert.AreEqual("preserved", maximum.User.Note);
            Assert.IsTrue(maximum.User.TipBlocked);

            Request(service.BaseUrl + BalancePath("paid", "&value=" + long.MaxValue), out HttpStatusCode noOpStatus);
            Assert.AreEqual(HttpStatusCode.OK, noOpStatus);
            Assert.AreEqual(2, Count("ledger"));
            string duplicateJson = Request(service.BaseUrl + "admin/api/paid?userId=100&requestId=" + requestId + "&value=0", out HttpStatusCode duplicateStatus);
            AdminPaidResponse duplicate = ResultJson.Deserialize<AdminPaidResponse>(duplicateJson);
            Assert.AreEqual(HttpStatusCode.OK, duplicateStatus);
            Assert.IsTrue(duplicate.Duplicate);
            Assert.AreEqual(long.MaxValue.ToString(), duplicate.User.PaidBalance);

            string[] invalid = { "", "-1", "+1", "1.0", "1e3", "%201", "9223372036854775808" };
            foreach (string value in invalid)
            {
                Request(service.BaseUrl + BalancePath("paid", "&value=" + value), out HttpStatusCode status);
                Assert.AreEqual(HttpStatusCode.BadRequest, status, value);
            }
            Request(service.BaseUrl + BalancePath("paid", "&delta=1&value=2"), out HttpStatusCode bothStatus);
            Request(service.BaseUrl + BalancePath("paid", ""), out HttpStatusCode missingStatus);
            Assert.AreEqual(HttpStatusCode.BadRequest, bothStatus);
            Assert.AreEqual(HttpStatusCode.BadRequest, missingStatus);
            Assert.AreEqual(long.MaxValue, Engine.GetBalances("100").PaidBalance);
            Assert.AreEqual(2, Count("ledger"));

            string zeroJson = Request(service.BaseUrl + BalancePath("paid", "&value=0"), out HttpStatusCode zeroStatus);
            AdminPaidResponse zero = ResultJson.Deserialize<AdminPaidResponse>(zeroJson);
            Assert.AreEqual(HttpStatusCode.OK, zeroStatus);
            Assert.AreEqual("0", zero.User.PaidBalance);
            Assert.AreEqual(0, Count("outbox"));
        }

        [Test]
        public void DailyValueEndpointEnforcesCapAndRejectsMalformedValues()
        {
            Chat();
            LocalOverlayService service = Service();
            string setJson = Request(service.BaseUrl + BalancePath("daily", "&value=1"), out HttpStatusCode setStatus);
            AdminDailyResponse set = ResultJson.Deserialize<AdminDailyResponse>(setJson);
            Assert.AreEqual(HttpStatusCode.OK, setStatus);
            Assert.AreEqual("1", set.User.FreeBalance);
            Assert.AreEqual("3", set.User.PaidBalance);

            Request(service.BaseUrl + BalancePath("daily", "&value=4"), out HttpStatusCode capStatus);
            Assert.AreEqual(HttpStatusCode.Conflict, capStatus);
            string[] invalid = { "", "-1", "+1", "1.0", "1e3", "%201", "9223372036854775808" };
            foreach (string value in invalid)
            {
                Request(service.BaseUrl + BalancePath("daily", "&value=" + value), out HttpStatusCode status);
                Assert.AreEqual(HttpStatusCode.BadRequest, status, value);
            }
            Request(service.BaseUrl + BalancePath("daily", "&delta=1&value=2"), out HttpStatusCode bothStatus);
            Request(service.BaseUrl + BalancePath("daily", ""), out HttpStatusCode missingStatus);
            Assert.AreEqual(HttpStatusCode.BadRequest, bothStatus);
            Assert.AreEqual(HttpStatusCode.BadRequest, missingStatus);
            Assert.AreEqual(1, Engine.GetBalances("100").FreeBalance);
            Assert.AreEqual(2, Count("ledger"));
            Assert.AreEqual(0, Count("outbox"));
        }
    }
}
