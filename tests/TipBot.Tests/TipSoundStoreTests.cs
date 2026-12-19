using System;
using System.IO;
using NUnit.Framework;

namespace TipBot.Tests
{
    public sealed class TipSoundStoreTests : TestBase
    {
        private string Root()
        {
            string root = Path.Combine(RunDirectory, "TipBot");
            Directory.CreateDirectory(Path.Combine(root, "assets"));
            File.WriteAllBytes(Path.Combine(root, "assets", "Ui_coins.mp3"), new byte[] { (byte)'I', (byte)'D', (byte)'3', 9 });
            return root;
        }

        [Test]
        public void DefaultSoundIsUiCoinsAndCustomUploadSurvivesRestart()
        {
            string root = Root();
            var store = new TipSoundStore(root);
            Assert.AreEqual("Ui_coins.mp3", store.Current.Name);
            Assert.AreEqual("/assets/Ui_coins.mp3", store.Current.Url);
            CollectionAssert.AreEqual(new byte[] { (byte)'I', (byte)'D', (byte)'3', 9 }, store.ReadCurrent().Content);

            string requestId = Guid.NewGuid().ToString("D");
            byte[] uploaded = { (byte)'I', (byte)'D', (byte)'3', 1, 2, 3 };
            TipSoundInfo saved = store.Save(requestId, "mp3", "custom.mp3", uploaded);
            Assert.AreEqual(requestId, saved.Version);
            Assert.AreEqual("custom.mp3", saved.Name);
            Assert.AreEqual("/assets/tip-sound?v=" + requestId, saved.Url);
            CollectionAssert.AreEqual(uploaded, store.ReadCurrent().Content);
            Assert.AreEqual("audio/mpeg", store.ReadCurrent().ContentType);
            Assert.AreEqual(saved.Version, store.Save(requestId, "mp3", "custom.mp3", uploaded).Version);

            var restarted = new TipSoundStore(root);
            Assert.AreEqual(saved.Version, restarted.Current.Version);
            CollectionAssert.AreEqual(uploaded, restarted.ReadCurrent().Content);
            Assert.AreEqual(1, Directory.GetDirectories(Path.Combine(root, "data", "tip-sound")).Length);
            TipSoundInfo fallback = store.Reset(Guid.NewGuid().ToString("D"));
            Assert.AreEqual("Ui_coins.mp3", fallback.Name);
            Assert.IsNull(fallback.Version);
            Assert.AreEqual("/assets/Ui_coins.mp3", store.Current.Url);
            Assert.AreEqual(0, Directory.GetDirectories(Path.Combine(root, "data", "tip-sound")).Length);
        }

        [Test]
        public void InvalidReplacementPreservesPreviousSoundAndWavOggAreAccepted()
        {
            string root = Root();
            var store = new TipSoundStore(root);
            string requestId = Guid.NewGuid().ToString("D");
            byte[] uploaded = { (byte)'I', (byte)'D', (byte)'3', 4, 5 };
            store.Save(requestId, "mp3", "custom.mp3", uploaded);
            Assert.Catch<ArgumentException>(() => store.Save(Guid.NewGuid().ToString("D"), "mp3", "bad.mp3", new byte[] { 1, 2, 3 }));
            CollectionAssert.AreEqual(uploaded, store.ReadCurrent().Content);
            Assert.AreEqual(requestId, store.Current.Version);

            byte[] wav = { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 4, 0, 0, 0, (byte)'W', (byte)'A', (byte)'V', (byte)'E' };
            store.Save(Guid.NewGuid().ToString("D"), "wav", "sound.wav", wav);
            Assert.AreEqual("audio/wav", store.ReadCurrent().ContentType);
            CollectionAssert.AreEqual(wav, store.ReadCurrent().Content);
            byte[] ogg = { (byte)'O', (byte)'g', (byte)'g', (byte)'S', 0 };
            store.Save(Guid.NewGuid().ToString("D"), "ogg", "sound.ogg", ogg);
            Assert.AreEqual("audio/ogg", store.ReadCurrent().ContentType);
            CollectionAssert.AreEqual(ogg, store.ReadCurrent().Content);
        }

        [Test]
        public void VolumeIsStrictPersistentAndDeduplicated()
        {
            Assert.AreEqual(50, Engine.GetTipSoundVolume());
            string zeroRequest = Guid.NewGuid().ToString("D");
            TipSoundVolumeResult zero = Engine.SetTipSoundVolume(zeroRequest, 0);
            Assert.AreEqual(0, zero.Volume);
            Assert.IsFalse(zero.IsDuplicate);
            TipSoundVolumeResult duplicate = Engine.SetTipSoundVolume(zeroRequest, 100);
            Assert.IsTrue(duplicate.IsDuplicate);
            Assert.AreEqual(0, duplicate.Volume);
            Assert.AreEqual(0, Engine.GetTipSoundVolume());

            Engine.SetTipSoundVolume(Guid.NewGuid().ToString("D"), 100);
            Engine = CreateEngine();
            Assert.AreEqual(100, Engine.GetTipSoundVolume());
            Assert.Catch<ArgumentOutOfRangeException>(() => Engine.SetTipSoundVolume(Guid.NewGuid().ToString("D"), 101));
            Assert.Catch<ArgumentException>(() => Engine.SetTipSoundVolume("not-a-guid", 50));
            Assert.AreEqual(2, Count("processed_events"));
        }
    }
}
