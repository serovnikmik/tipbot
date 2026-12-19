using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Text;
using NUnit.Framework;
using TipBot.Internal;

namespace TipBot.Tests
{
    public sealed class StreamerAvatarHttpTests : TestBase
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
            File.WriteAllText(Path.Combine(root, "admin", "index.html"), "test");
            File.WriteAllBytes(Path.Combine(root, "assets", "rakiyana_avatar_icon.png"),
                ImageBytes(5, 7, ImageFormat.Png, graphics => graphics.Clear(Color.Orange)));
            _service = new LocalOverlayService(Engine, root, Path.Combine(root, "assets", "avatars"), null, 0);
            _service.Start();
            return _service;
        }

        [Test]
        public void ReplacementRecropDuplicateAssetsAndTrailingJsonFieldsWorkWithoutFinancialChanges()
        {
            Chat();
            Tip("streamer-avatar-http-seed");
            LocalOverlayService service = Service();
            long ledger = Count("ledger");
            long outbox = Count("outbox");
            byte[] png = ImageBytes(600, 400, ImageFormat.Png, graphics =>
            {
                graphics.Clear(Color.Blue);
                using (var red = new SolidBrush(Color.Red))
                    graphics.FillRectangle(red, 412, 0, 188, 400);
            });

            string replacementId = Guid.NewGuid().ToString("D");
            StreamerAvatarMutationResponse replacement = PostAvatar(service, replacementId,
                "image/png", png, 0, 0, 412, 234);
            Assert.IsTrue(replacement.Ok);
            Assert.IsFalse(replacement.Duplicate);
            Assert.AreEqual(replacementId, replacement.Avatar.Version);
            Assert.AreEqual(600, replacement.Avatar.OriginalWidth);
            Assert.AreEqual(400, replacement.Avatar.OriginalHeight);
            AssertCrop(replacement.Avatar, 0, 0, 412, 234);

            byte[] firstOriginal = Asset(service, replacement.Avatar.OriginalUrl, 600, 400);
            byte[] firstCrop = Asset(service, replacement.Avatar.Url, 412, 234);
            using (Bitmap bitmap = ReadBitmap(firstCrop))
                Assert.AreEqual(Color.Blue.ToArgb(), bitmap.GetPixel(300, 100).ToArgb());

            string recropId = Guid.NewGuid().ToString("D");
            StreamerAvatarMutationResponse recrop = PostAvatar(service, recropId,
                "application/x-www-form-urlencoded", new byte[0], 188, 166, 412, 234);
            Assert.IsFalse(recrop.Duplicate);
            Assert.AreEqual(recropId, recrop.Avatar.Version);
            Assert.AreEqual("/assets/streamer-avatar.png?v=" + recropId, recrop.Avatar.Url);
            Assert.AreEqual("/assets/streamer-avatar-original.png?v=" + recropId, recrop.Avatar.OriginalUrl);
            AssertCrop(recrop.Avatar, 188, 166, 412, 234);
            CollectionAssert.AreEqual(firstOriginal, Asset(service, recrop.Avatar.OriginalUrl, 600, 400),
                "Recrop must retain the original upload byte-for-byte.");
            byte[] recropped = Asset(service, recrop.Avatar.Url, 412, 234);
            using (Bitmap bitmap = ReadBitmap(recropped))
                Assert.AreEqual(Color.Red.ToArgb(), bitmap.GetPixel(300, 100).ToArgb());

            StreamerAvatarMutationResponse duplicate = PostAvatar(service, recropId.ToUpperInvariant(),
                "application/x-www-form-urlencoded", new byte[0], 0, 0, 412, 234);
            Assert.IsTrue(duplicate.Ok);
            Assert.IsTrue(duplicate.Duplicate);
            AssertDetails(recrop.Avatar, duplicate.Avatar);
            CollectionAssert.AreEqual(recropped, Asset(service, recrop.Avatar.Url, 412, 234));

            string snapshotJson = Text(Request(service.BaseUrl + "admin/api/snapshot", "GET", null,
                out HttpStatusCode snapshotStatus));
            Assert.AreEqual(HttpStatusCode.OK, snapshotStatus);
            AdminSnapshotResponse snapshot = ResultJson.Deserialize<AdminSnapshotResponse>(snapshotJson);
            AssertDetails(recrop.Avatar, snapshot.StreamerAvatar);
            StringAssert.Contains("\"dailyGrant\":1,\"streamerAvatar\":", snapshotJson);
            StringAssert.EndsWith("}}", snapshotJson);

            string queueJson = Text(Request(service.BaseUrl + "queue.json", "GET", null,
                out HttpStatusCode queueStatus));
            Assert.AreEqual(HttpStatusCode.OK, queueStatus);
            OverlayQueueSnapshot queue = ResultJson.Deserialize<OverlayQueueSnapshot>(queueJson);
            Assert.AreEqual(recrop.Avatar.Url, queue.StreamerAvatarUrl);
            StringAssert.EndsWith(",\"streamerAvatarUrl\":\"" + recrop.Avatar.Url
                    + "\",\"tipSoundUrl\":\"/assets/Ui_coins.mp3\",\"tipSoundVolume\":50}",
                queueJson.Replace("\\/", "/"));

            string jpegId = Guid.NewGuid().ToString("D");
            byte[] jpeg = ImageBytes(412, 234, ImageFormat.Jpeg, graphics => graphics.Clear(Color.Purple));
            StreamerAvatarMutationResponse jpegReplacement = PostAvatar(service, jpegId,
                "image/jpeg", jpeg, 0, 0, 412, 234);
            Assert.IsFalse(jpegReplacement.Duplicate);
            Assert.AreEqual(412, jpegReplacement.Avatar.OriginalWidth);
            Assert.AreEqual(234, jpegReplacement.Avatar.OriginalHeight);
            Asset(service, jpegReplacement.Avatar.OriginalUrl, 412, 234);
            Asset(service, jpegReplacement.Avatar.Url, 412, 234);

            Assert.AreEqual(ledger, Count("ledger"));
            Assert.AreEqual(outbox, Count("outbox"));
        }

        [Test]
        public void InvalidCropCorruptBodyAndWrongContentTypePreservePreviousAvatar()
        {
            Chat();
            LocalOverlayService service = Service();
            long ledger = Count("ledger");
            long outbox = Count("outbox");
            byte[] valid = ImageBytes(600, 400, ImageFormat.Png, graphics => graphics.Clear(Color.Green));
            StreamerAvatarMutationResponse saved = PostAvatar(service, Guid.NewGuid().ToString("D"),
                "image/png", valid, 20, 30, 412, 234);
            byte[] original = Asset(service, saved.Avatar.OriginalUrl, 600, 400);
            byte[] cropped = Asset(service, saved.Avatar.Url, 412, 234);

            string[] invalidCrops =
            {
                "x=-1&y=0&width=412&height=234",
                "x=189&y=0&width=412&height=234",
                "x=0&y=0&width=200&height=200",
                "x=0&y=0&width=0&height=234",
                "x=1.5&y=0&width=412&height=234"
            };
            foreach (string crop in invalidCrops)
            {
                AdminPost(service, "admin/api/streamer-avatar?requestId=" + Guid.NewGuid().ToString("D") + "&" + crop,
                    out HttpStatusCode status, valid, request => request.ContentType = "image/png");
                Assert.AreEqual(HttpStatusCode.BadRequest, status, crop);
                AssertPreserved(service, saved.Avatar, original, cropped);
            }

            byte[] corrupt = { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2, 3 };
            AdminPost(service, AvatarPath(Guid.NewGuid().ToString("D")), out HttpStatusCode corruptStatus,
                corrupt, request => request.ContentType = "image/png");
            Assert.AreEqual(HttpStatusCode.BadRequest, corruptStatus);
            AssertPreserved(service, saved.Avatar, original, cropped);

            AdminPost(service, AvatarPath(Guid.NewGuid().ToString("D")), out HttpStatusCode wrongTypeStatus,
                valid, request => request.ContentType = "text/plain");
            Assert.AreEqual(HttpStatusCode.BadRequest, wrongTypeStatus);
            AssertPreserved(service, saved.Avatar, original, cropped);

            AdminPost(service, AvatarPath(Guid.NewGuid().ToString("D")), out HttpStatusCode nonemptyRecropStatus,
                new byte[] { 1 }, request => request.ContentType = "application/x-www-form-urlencoded");
            Assert.AreEqual(HttpStatusCode.BadRequest, nonemptyRecropStatus);
            AssertPreserved(service, saved.Avatar, original, cropped);

            AdminPost(service, AvatarPath("not-a-guid"), out HttpStatusCode invalidIdStatus,
                valid, request => request.ContentType = "image/png");
            Assert.AreEqual(HttpStatusCode.BadRequest, invalidIdStatus);
            AssertPreserved(service, saved.Avatar, original, cropped);
            Assert.AreEqual(ledger, Count("ledger"));
            Assert.AreEqual(outbox, Count("outbox"));
        }

        [Test]
        public void AdminMethodHostHeaderOriginAndFetchSiteProtectionsPreservePreviousAvatar()
        {
            Chat();
            LocalOverlayService service = Service();
            long ledger = Count("ledger");
            long outbox = Count("outbox");
            byte[] valid = ImageBytes(600, 400, ImageFormat.Png, graphics => graphics.Clear(Color.Green));
            StreamerAvatarMutationResponse saved = PostAvatar(service, Guid.NewGuid().ToString("D"),
                "image/png", valid, 0, 0, 412, 234);
            byte[] original = Asset(service, saved.Avatar.OriginalUrl, 600, 400);
            byte[] cropped = Asset(service, saved.Avatar.Url, 412, 234);
            string path = AvatarPath(Guid.NewGuid().ToString("D"), "20", "30");

            Request(service.BaseUrl + path, "POST", new byte[0], out HttpStatusCode missingHeader,
                request => request.ContentType = "application/x-www-form-urlencoded");
            Assert.AreEqual(HttpStatusCode.Forbidden, missingHeader);
            AdminPost(service, path, out HttpStatusCode wrongOrigin, new byte[0], request =>
            {
                request.ContentType = "application/x-www-form-urlencoded";
                request.Headers["Origin"] = "https://example.com";
            });
            Assert.AreEqual(HttpStatusCode.Forbidden, wrongOrigin);
            AdminPost(service, path, out HttpStatusCode wrongFetchSite, new byte[0], request =>
            {
                request.ContentType = "application/x-www-form-urlencoded";
                request.Headers["Sec-Fetch-Site"] = "cross-site";
            });
            Assert.AreEqual(HttpStatusCode.Forbidden, wrongFetchSite);
            AdminPost(service, path, out HttpStatusCode wrongHost, new byte[0], request =>
            {
                request.ContentType = "application/x-www-form-urlencoded";
                request.Host = "localhost:" + service.Port;
            });
            Assert.AreEqual(HttpStatusCode.Forbidden, wrongHost);

            string allow = null;
            Request(service.BaseUrl + path, "GET", null, out HttpStatusCode getStatus,
                inspect: response => allow = response.Headers["Allow"]);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, getStatus);
            Assert.AreEqual("POST", allow);
            string cors = "sentinel";
            Request(service.BaseUrl + path, "OPTIONS", null, out HttpStatusCode optionsStatus,
                inspect: response => cors = response.Headers["Access-Control-Allow-Origin"]);
            Assert.AreEqual(HttpStatusCode.MethodNotAllowed, optionsStatus);
            Assert.IsNull(cors);
            AssertPreserved(service, saved.Avatar, original, cropped);

            byte[] validResponse = AdminPost(service, path, out HttpStatusCode validStatus, new byte[0], request =>
            {
                request.ContentType = "application/x-www-form-urlencoded";
                request.Headers["Origin"] = "http://127.0.0.1:" + service.Port;
                request.Headers["Sec-Fetch-Site"] = "same-origin";
            }, inspect => cors = inspect.Headers["Access-Control-Allow-Origin"]);
            Assert.AreEqual(HttpStatusCode.OK, validStatus);
            Assert.IsNull(cors);
            Assert.IsFalse(ResultJson.Deserialize<StreamerAvatarMutationResponse>(Text(validResponse)).Duplicate);
            Assert.AreEqual(ledger, Count("ledger"));
            Assert.AreEqual(outbox, Count("outbox"));
        }

        private static StreamerAvatarMutationResponse PostAvatar(LocalOverlayService service, string requestId,
            string contentType, byte[] body, int x, int y, int width, int height)
        {
            byte[] response = AdminPost(service, AvatarPath(requestId, x.ToString(), y.ToString(),
                width.ToString(), height.ToString()), out HttpStatusCode status, body,
                request => request.ContentType = contentType);
            Assert.AreEqual(HttpStatusCode.OK, status, Text(response));
            return ResultJson.Deserialize<StreamerAvatarMutationResponse>(Text(response));
        }

        private static string AvatarPath(string requestId, string x = "0", string y = "0",
            string width = "412", string height = "234")
        {
            return "admin/api/streamer-avatar?requestId=" + requestId + "&x=" + x + "&y=" + y
                + "&width=" + width + "&height=" + height;
        }

        private static byte[] Asset(LocalOverlayService service, string path, int width, int height)
        {
            string contentType = null;
            byte[] bytes = Request(service.BaseUrl.TrimEnd('/') + path, "GET", null,
                out HttpStatusCode status, inspect: response => contentType = response.ContentType);
            Assert.AreEqual(HttpStatusCode.OK, status);
            Assert.AreEqual("image/png", contentType);
            AssertPngSignature(bytes);
            using (Bitmap bitmap = ReadBitmap(bytes))
            {
                Assert.AreEqual(width, bitmap.Width);
                Assert.AreEqual(height, bitmap.Height);
            }
            return bytes;
        }

        private static void AssertPreserved(LocalOverlayService service, StreamerAvatarDetails expected,
            byte[] original, byte[] cropped)
        {
            CollectionAssert.AreEqual(original, Asset(service, expected.OriginalUrl,
                expected.OriginalWidth, expected.OriginalHeight));
            CollectionAssert.AreEqual(cropped, Asset(service, expected.Url, 412, 234));
            string json = Text(Request(service.BaseUrl + "admin/api/snapshot", "GET", null,
                out HttpStatusCode status));
            Assert.AreEqual(HttpStatusCode.OK, status);
            AssertDetails(expected, ResultJson.Deserialize<AdminSnapshotResponse>(json).StreamerAvatar);
        }

        private static byte[] AdminPost(LocalOverlayService service, string path, out HttpStatusCode status,
            byte[] body = null, Action<HttpWebRequest> configure = null, Action<HttpWebResponse> inspect = null)
        {
            return Request(service.BaseUrl + path, "POST", body, out status, request =>
            {
                request.Headers["X-TipBot-Local"] = "1";
                if (configure != null) configure(request);
            }, inspect);
        }

        private static byte[] Request(string url, string method, byte[] body, out HttpStatusCode status,
            Action<HttpWebRequest> configure = null, Action<HttpWebResponse> inspect = null)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = method;
            request.Proxy = null;
            request.Timeout = 10000;
            request.ReadWriteTimeout = 10000;
            if (method == "POST") request.ContentLength = body == null ? 0 : body.LongLength;
            if (configure != null) configure(request);
            if (method == "POST" && body != null && body.Length != 0)
            {
                using (Stream stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
            }
            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    status = response.StatusCode;
                    if (inspect != null) inspect(response);
                    return ReadAll(response.GetResponseStream());
                }
            }
            catch (WebException exception)
            {
                var response = exception.Response as HttpWebResponse;
                if (response == null) throw;
                using (response)
                {
                    status = response.StatusCode;
                    if (inspect != null) inspect(response);
                    return ReadAll(response.GetResponseStream());
                }
            }
        }

        private static byte[] ReadAll(Stream stream)
        {
            using (stream)
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                return buffer.ToArray();
            }
        }

        private static string Text(byte[] bytes)
        {
            return Encoding.UTF8.GetString(bytes);
        }

        private static byte[] ImageBytes(int width, int height, ImageFormat format, Action<Graphics> draw)
        {
            using (var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            {
                using (Graphics graphics = Graphics.FromImage(bitmap)) draw(graphics);
                using (var stream = new MemoryStream())
                {
                    bitmap.Save(stream, format);
                    return stream.ToArray();
                }
            }
        }

        private static Bitmap ReadBitmap(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes, false))
            using (Image image = Image.FromStream(stream, true, true))
                return new Bitmap(image);
        }

        private static void AssertPngSignature(byte[] bytes)
        {
            Assert.GreaterOrEqual(bytes.Length, 8);
            CollectionAssert.AreEqual(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a },
                new[] { bytes[0], bytes[1], bytes[2], bytes[3], bytes[4], bytes[5], bytes[6], bytes[7] });
        }

        private static void AssertCrop(StreamerAvatarDetails actual, int x, int y, int width, int height)
        {
            Assert.AreEqual(x, actual.CropX);
            Assert.AreEqual(y, actual.CropY);
            Assert.AreEqual(width, actual.CropWidth);
            Assert.AreEqual(height, actual.CropHeight);
        }

        private static void AssertDetails(StreamerAvatarDetails expected, StreamerAvatarDetails actual)
        {
            Assert.IsNotNull(actual);
            Assert.AreEqual(expected.Version, actual.Version);
            Assert.AreEqual(expected.Url, actual.Url);
            Assert.AreEqual(expected.OriginalUrl, actual.OriginalUrl);
            Assert.AreEqual(expected.OriginalWidth, actual.OriginalWidth);
            Assert.AreEqual(expected.OriginalHeight, actual.OriginalHeight);
            AssertCrop(actual, expected.CropX, expected.CropY, expected.CropWidth, expected.CropHeight);
        }
    }
}
