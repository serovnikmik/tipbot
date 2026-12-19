using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.Serialization;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class StreamerAvatarStoreTests
    {
        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(TestContext.CurrentContext.TestDirectory, "test-data",
                "streamer-avatar-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            WriteFallback();
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }

        [Test]
        public void FallbackHasStableUrlsAndReadDoesNotPublishAnything()
        {
            var store = new StreamerAvatarStore(_root);
            StreamerAvatarInfo current = store.Current;
            Assert.IsNull(current.Version);
            Assert.AreEqual("/assets/rakiyana_avatar_icon.png", current.Url);
            Assert.AreEqual("/assets/rakiyana_avatar_icon.png", current.OriginalUrl);
            Assert.AreEqual(5, current.OriginalWidth);
            Assert.AreEqual(7, current.OriginalHeight);
            Assert.AreEqual(5, current.CropWidth);
            Assert.AreEqual(7, current.CropHeight);

            byte[] expected = File.ReadAllBytes(FallbackPath());
            CollectionAssert.AreEqual(expected, store.ReadCurrent(false).Content);
            CollectionAssert.AreEqual(expected, store.ReadCurrent(true).Content);
            Assert.AreEqual("image/png", store.ReadCurrent(false).ContentType);
            Assert.IsFalse(Directory.Exists(DataRoot()));

            current.Url = "mutated";
            Assert.AreEqual("/assets/rakiyana_avatar_icon.png", store.Current.Url);
            Assert.Catch<ArgumentException>(() => store.Save(Id(), null, null, 0, 0, 412, 234));
        }

        [Test]
        public void PngSaveStoresNormalizedOriginalAndExactPixelCrop()
        {
            byte[] body = ImageBytes(600, 400, ImageFormat.Png, (bitmap, graphics) =>
            {
                graphics.Clear(Color.Blue);
                using (var red = new SolidBrush(Color.Red))
                using (var green = new SolidBrush(Color.Lime))
                {
                    graphics.FillRectangle(red, 40, 30, 412, 234);
                    graphics.FillRectangle(green, 40, 30, 206, 117);
                }
            });
            var store = new StreamerAvatarStore(_root);
            string id = Id();
            StreamerAvatarInfo saved = store.Save(id, "image/png", body, 40, 30, 412, 234);

            Assert.AreEqual(id, saved.Version);
            Assert.AreEqual("/assets/streamer-avatar.png?v=" + id, saved.Url);
            Assert.AreEqual("/assets/streamer-avatar-original.png?v=" + id, saved.OriginalUrl);
            Assert.AreEqual(600, saved.OriginalWidth);
            Assert.AreEqual(400, saved.OriginalHeight);
            AssertCrop(saved, 40, 30, 412, 234);
            AssertInfo(saved, store.Current);

            using (Bitmap original = ReadBitmap(store.ReadCurrent(true)))
            using (Bitmap cropped = ReadBitmap(store.ReadCurrent(false)))
            {
                Assert.AreEqual(600, original.Width);
                Assert.AreEqual(400, original.Height);
                Assert.AreEqual(Color.Blue.ToArgb(), original.GetPixel(0, 0).ToArgb());
                Assert.AreEqual(Color.Lime.ToArgb(), original.GetPixel(50, 50).ToArgb());
                Assert.AreEqual(Color.Red.ToArgb(), original.GetPixel(300, 50).ToArgb());
                Assert.AreEqual(412, cropped.Width);
                Assert.AreEqual(234, cropped.Height);
                Assert.AreEqual(Color.Lime.ToArgb(), cropped.GetPixel(20, 20).ToArgb());
                Assert.AreEqual(Color.Red.ToArgb(), cropped.GetPixel(300, 20).ToArgb());
                Assert.AreEqual(Color.Red.ToArgb(), cropped.GetPixel(411, 233).ToArgb());
            }

            string generation = Path.Combine(DataRoot(), id);
            Assert.IsTrue(File.Exists(Path.Combine(generation, "original.png")));
            Assert.IsTrue(File.Exists(Path.Combine(generation, "cropped.png")));
            Assert.IsTrue(File.Exists(Path.Combine(generation, "crop.json")));
        }

        [Test]
        public void ReplacementAndRecropPublishNewGenerationsAndRemoveOldOnes()
        {
            var store = new StreamerAvatarStore(_root);
            string firstId = Id();
            store.Save(firstId, "image/png", SolidImage(600, 400, Color.Red),
                10, 10, 412, 234);

            string secondId = Id();
            byte[] splitImage = ImageBytes(800, 468, ImageFormat.Png, (bitmap, graphics) =>
            {
                graphics.Clear(Color.Blue);
                using (var yellow = new SolidBrush(Color.Yellow))
                    graphics.FillRectangle(yellow, 400, 0, 400, 468);
            });
            store.Save(secondId, "image/png", splitImage, 0, 0, 412, 234);
            byte[] secondOriginal = store.ReadCurrent(true).Content;
            Assert.IsFalse(Directory.Exists(Path.Combine(DataRoot(), firstId)));

            string recropId = Id();
            StreamerAvatarInfo recropped = store.Save(recropId, "ignored-for-recrop", null,
                388, 234, 412, 234);
            Assert.AreEqual(recropId, recropped.Version);
            AssertCrop(recropped, 388, 234, 412, 234);
            Assert.AreEqual(800, recropped.OriginalWidth);
            Assert.AreEqual(468, recropped.OriginalHeight);
            CollectionAssert.AreEqual(secondOriginal, store.ReadCurrent(true).Content);
            Assert.IsFalse(Directory.Exists(Path.Combine(DataRoot(), secondId)));

            using (Bitmap crop = ReadBitmap(store.ReadCurrent(false)))
            {
                Assert.AreEqual(Color.Yellow.ToArgb(), crop.GetPixel(50, 50).ToArgb());
                Assert.AreEqual(Color.Yellow.ToArgb(), crop.GetPixel(411, 233).ToArgb());
            }
        }

        [Test]
        public void DuplicateCurrentRequestIsIdempotentEvenWithDifferentArguments()
        {
            var store = new StreamerAvatarStore(_root);
            string id = Id();
            StreamerAvatarInfo saved = store.Save(id, "image/png", SolidImage(500, 400, Color.Red),
                10, 20, 412, 234);
            byte[] original = store.ReadCurrent(true).Content;
            byte[] cropped = store.ReadCurrent(false).Content;

            StreamerAvatarInfo duplicate = store.Save(id.ToUpperInvariant(), "not-an-image",
                new byte[] { 1, 2, 3 }, int.MaxValue, -1, 0, int.MaxValue);
            AssertInfo(saved, duplicate);
            AssertInfo(saved, store.Current);
            CollectionAssert.AreEqual(original, store.ReadCurrent(true).Content);
            CollectionAssert.AreEqual(cropped, store.ReadCurrent(false).Content);
            Assert.AreEqual(id, File.ReadAllText(Path.Combine(DataRoot(), "current.txt")));
        }

        [Test]
        public void ExifOrientationIsAppliedBeforeDimensionsAndCrop()
        {
            byte[] jpeg = ImageBytes(234, 412, ImageFormat.Jpeg, (bitmap, graphics) =>
            {
                graphics.Clear(Color.Blue);
                using (var red = new SolidBrush(Color.Red))
                    graphics.FillRectangle(red, 0, 0, 100, 100);
            }, 6);
            var store = new StreamerAvatarStore(_root);
            StreamerAvatarInfo saved = store.Save(Id(), "image/jpeg", jpeg, 0, 0, 412, 234);

            Assert.AreEqual(412, saved.OriginalWidth);
            Assert.AreEqual(234, saved.OriginalHeight);
            using (Bitmap original = ReadBitmap(store.ReadCurrent(true)))
            using (Bitmap cropped = ReadBitmap(store.ReadCurrent(false)))
            {
                Assert.AreEqual(412, original.Width);
                Assert.AreEqual(234, original.Height);
                Assert.AreEqual(412, cropped.Width);
                Assert.AreEqual(234, cropped.Height);
                Color rotatedRed = original.GetPixel(400, 20);
                Assert.Greater(rotatedRed.R, 180);
                Assert.Less(rotatedRed.G, 80);
                Assert.Less(rotatedRed.B, 80);
                Assert.Greater(original.GetPixel(20, 200).B, 180);
            }
        }

        [Test]
        public void InvalidUploadsAndBoundsPreservePublishedGeneration()
        {
            var store = new StreamerAvatarStore(_root);
            StreamerAvatarInfo saved = store.Save(Id(), "image/png", SolidImage(600, 400, Color.Green),
                20, 30, 412, 234);
            byte[] original = store.ReadCurrent(true).Content;
            byte[] cropped = store.ReadCurrent(false).Content;
            byte[] valid = SolidImage(500, 400, Color.Red);
            byte[] corruptPng = { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2, 3 };

            Action[] invalidSaves =
            {
                () => store.Save(Id(), "image/png; charset=binary", valid, 0, 0, 412, 234),
                () => store.Save(Id(), "image/png", new byte[] { 0xff, 0xd8, 0xff }, 0, 0, 412, 234),
                () => store.Save(Id(), "image/png", corruptPng, 0, 0, 412, 234),
                () => store.Save(Id(), "image/png", valid, -1, 0, 412, 234),
                () => store.Save(Id(), "image/png", valid, int.MaxValue, 0, 412, 234),
                () => store.Save(Id(), "image/png", valid, 0, 0, 0, 234),
                () => store.Save(Id(), "image/png", valid, 89, 0, 412, 234),
                () => store.Save(Id(), "image/png", valid, 0, 167, 412, 234),
                () => store.Save(Id(), "image/png", valid, 0, 0, 200, 200),
                () => store.Save(Id(), null, null, 0, 0, 200, 200),
                () => store.Save(Id(), "image/png", new byte[16 * 1024 * 1024 + 1], 0, 0, 412, 234)
            };

            foreach (Action invalidSave in invalidSaves)
            {
                Assert.Catch<ArgumentException>(() => invalidSave());
                AssertInfo(saved, store.Current);
                CollectionAssert.AreEqual(original, store.ReadCurrent(true).Content);
                CollectionAssert.AreEqual(cropped, store.ReadCurrent(false).Content);
            }
        }

        [Test]
        public void InvalidRequestIdsAreRejectedBeforeAnyPublication()
        {
            var store = new StreamerAvatarStore(_root);
            string[] invalidIds = { null, "", " ", Guid.NewGuid().ToString("N"),
                Guid.NewGuid().ToString("B"), "not-a-uuid" };
            foreach (string invalidId in invalidIds)
                Assert.Catch<ArgumentException>(() => store.Save(invalidId, "image/png",
                    SolidImage(412, 234, Color.Red), 0, 0, 412, 234));
            Assert.IsNull(store.Current.Version);
            Assert.IsFalse(Directory.Exists(DataRoot()));
        }

        [Test]
        public void DimensionAndPixelLimitsAreEnforced()
        {
            var store = new StreamerAvatarStore(_root);
            byte[] tooWide = SolidImage(6001, 1, Color.Red);
            Assert.Catch<ArgumentException>(() => store.Save(Id(), "image/png", tooWide, 0, 0, 1, 1));
            Assert.IsNull(store.Current.Version);

            byte[] tooManyPixels = SolidImage(5000, 4001, Color.Red);
            Assert.Catch<ArgumentException>(() => store.Save(Id(), "image/png", tooManyPixels, 0, 0, 412, 234));
            Assert.IsNull(store.Current.Version);
        }

        [Test]
        public void CropAspectToleranceAcceptsNearbyRatioAndRejectsDifferentRatio()
        {
            var store = new StreamerAvatarStore(_root);
            StreamerAvatarInfo saved = store.Save(Id(), "image/png", SolidImage(416, 234, Color.Red),
                0, 0, 416, 234);
            AssertCrop(saved, 0, 0, 416, 234);

            Assert.Catch<ArgumentException>(() => store.Save(Id(), "image/png",
                SolidImage(420, 234, Color.Blue), 0, 0, 420, 234));
            AssertInfo(saved, store.Current);
        }

        [Test]
        public void RestartLoadsPointerAndMetadataWithoutChangingBytes()
        {
            var store = new StreamerAvatarStore(_root);
            StreamerAvatarInfo saved = store.Save(Id(), "image/png", SolidImage(600, 400, Color.Purple),
                30, 40, 412, 234);
            byte[] original = store.ReadCurrent(true).Content;
            byte[] cropped = store.ReadCurrent(false).Content;

            var restarted = new StreamerAvatarStore(_root);
            AssertInfo(saved, restarted.Current);
            CollectionAssert.AreEqual(original, restarted.ReadCurrent(true).Content);
            CollectionAssert.AreEqual(cropped, restarted.ReadCurrent(false).Content);

            File.WriteAllText(Path.Combine(DataRoot(), "current.txt"), "broken-pointer");
            var invalidPointer = new StreamerAvatarStore(_root);
            Assert.IsNull(invalidPointer.Current.Version);
            Assert.AreEqual("/assets/rakiyana_avatar_icon.png", invalidPointer.Current.Url);
        }

        private void WriteFallback()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FallbackPath()));
            File.WriteAllBytes(FallbackPath(), SolidImage(5, 7, Color.Orange));
        }

        private string FallbackPath()
        {
            return Path.Combine(_root, "assets", "rakiyana_avatar_icon.png");
        }

        private string DataRoot()
        {
            return Path.Combine(_root, "data", "streamer-avatar");
        }

        private static string Id()
        {
            return Guid.NewGuid().ToString("D");
        }

        private static byte[] SolidImage(int width, int height, Color color)
        {
            return ImageBytes(width, height, ImageFormat.Png,
                (bitmap, graphics) => graphics.Clear(color));
        }

        private static byte[] ImageBytes(int width, int height, ImageFormat format,
            Action<Bitmap, Graphics> draw, int orientation = 0)
        {
            using (var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            {
                using (Graphics graphics = Graphics.FromImage(bitmap)) draw(bitmap, graphics);
                if (orientation != 0)
                {
                    var property = (PropertyItem)FormatterServices.GetUninitializedObject(typeof(PropertyItem));
                    property.Id = 0x0112;
                    property.Type = 3;
                    property.Len = 2;
                    property.Value = BitConverter.GetBytes((short)orientation);
                    bitmap.SetPropertyItem(property);
                }
                using (var stream = new MemoryStream())
                {
                    bitmap.Save(stream, format);
                    return stream.ToArray();
                }
            }
        }

        private static Bitmap ReadBitmap(StreamerAvatarFile file)
        {
            Assert.AreEqual("image/png", file.ContentType);
            using (var stream = new MemoryStream(file.Content, false))
            using (Image image = Image.FromStream(stream, true, true))
                return new Bitmap(image);
        }

        private static void AssertCrop(StreamerAvatarInfo info, int x, int y, int width, int height)
        {
            Assert.AreEqual(x, info.CropX);
            Assert.AreEqual(y, info.CropY);
            Assert.AreEqual(width, info.CropWidth);
            Assert.AreEqual(height, info.CropHeight);
        }

        private static void AssertInfo(StreamerAvatarInfo expected, StreamerAvatarInfo actual)
        {
            Assert.AreEqual(expected.Version, actual.Version);
            Assert.AreEqual(expected.Url, actual.Url);
            Assert.AreEqual(expected.OriginalUrl, actual.OriginalUrl);
            Assert.AreEqual(expected.OriginalWidth, actual.OriginalWidth);
            Assert.AreEqual(expected.OriginalHeight, actual.OriginalHeight);
            AssertCrop(actual, expected.CropX, expected.CropY, expected.CropWidth, expected.CropHeight);
        }
    }
}
