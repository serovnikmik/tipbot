using System;
using System.Collections.Generic;
using System.IO;

namespace TipBotInstaller.Tests
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--host-smoke") return HostSmoke.Run();
            if (args.Length == 1 && args[0] == "--ui-smoke") return UiSmoke.Run();
            var tests = new List<KeyValuePair<string, Action>>
            {
                Test("Real payload manifest and deployment", PayloadTests.ValidDeploy),
                Test("Clean profile receives exact imports and bindings", ProfileTests.Valid),
                Test("Profile write failure restores all original bytes", ProfileTests.Rollback),
                Test("OBS authentication matches the documented algorithm", ProtocolTests.ObsAuthenticationVector),
                Test("Twitch broadcaster and bot response variants", ProtocolTests.TwitchAccounts),
                Test("ZIP traversal is refused", ProtocolTests.ZipTraversal),
                Test("Official Streamer.bot release identity is pinned", ProtocolTests.HostReleasePin)
            };
            int failed = 0;
            foreach (KeyValuePair<string, Action> test in tests)
            {
                try { test.Value(); Console.WriteLine("PASS " + test.Key); }
                catch (Exception ex) { failed++; Console.WriteLine("FAIL " + test.Key + ": " + ex.Message); }
            }
            Console.WriteLine((tests.Count - failed) + " passed, " + failed + " failed, 0 skipped");
            return failed == 0 ? 0 : 1;
        }

        private static KeyValuePair<string, Action> Test(string name, Action action)
        {
            return new KeyValuePair<string, Action>(name, action);
        }
    }

    internal static class Assert
    {
        internal static void True(bool value, string message)
        {
            if (!value) throw new Exception(message);
        }

        internal static void Equal(string expected, string actual)
        {
            if (expected != actual) throw new Exception("Expected <" + expected + "> but got <" + actual + ">.");
        }

        internal static void Equal(int expected, int actual)
        {
            if (expected != actual) throw new Exception("Expected <" + expected + "> but got <" + actual + ">.");
        }

        internal static void Throws(Action action)
        {
            try { action(); }
            catch { return; }
            throw new Exception("Expected operation to fail closed.");
        }
    }

    internal sealed class DisposableDirectory : IDisposable
    {
        internal DisposableDirectory()
        {
            Path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-work", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }
        internal string Path { get; private set; }
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
    }
}
