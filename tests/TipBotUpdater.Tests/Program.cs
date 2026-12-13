using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TipBotUpdater.Tests
{
    internal static class Program
    {
        private static int Main()
        {
            var tests = new List<KeyValuePair<string, Action>>
            {
                Test("Stable versions are strict", VersionTests.StrictStable),
                Test("Release tags and package names match exactly", VersionTests.NamesAndTags),
                Test("GitHub ArrayList assets are recognized", ReleaseClientTests.GitHubArrayListAssets),
                Test("Relocation plan uses an isolated GUID runner", RelocationTests.Plan),
                Test("Windows process arguments are quoted", RelocationTests.Quoting),
                Test("InstallRoot and v2 derived paths are exact", PathModelTests.DerivedPaths),
                Test("Runner derives and validates its instance", PathModelTests.RunnerValidation),
                Test("Update script receives InstallRoot and automatic backup", PathModelTests.ScriptArguments),
                Test("Journal and status mirror into InstallRoot logs", PathModelTests.JournalMirror),
                Test("Successful automatic backup retention keeps newest five", BackupAndRollbackTests.RetentionSixToFive),
                Test("Rollback uses app and automatic backup paths", BackupAndRollbackTests.RollbackUsesAppAndAutoBackupPaths),
                Test("Valid package verifies and extracts", PackageTests.Valid),
                Test("Package embedded version must match", PackageTests.WrongVersion),
                Test("Manifest tampering is rejected", PackageTests.ManifestTamper),
                Test("Manifest file list is exact", PackageTests.ManifestExtraEntry),
                Test("Manifest-consistent incomplete packages are rejected", PackageTests.MissingRequiredPayload),
                Test("Streamer.bot sidecars are exact", PackageTests.BadSbSidecar),
                Test("Traversal and Windows path tricks are rejected", PackageTests.UnsafePaths),
                Test("Duplicate ZIP entries are rejected", PackageTests.Duplicates),
                Test("Secrets and runtime data are rejected", PackageTests.ForbiddenData)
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
            if (!string.Equals(expected, actual, StringComparison.Ordinal))
                throw new Exception("Expected <" + expected + "> but got <" + actual + ">.");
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
        private static int _next;
        internal DisposableDirectory()
        {
            Path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-work",
                Guid.NewGuid().ToString("N") + "-" + (++_next).ToString());
            Directory.CreateDirectory(Path);
        }
        internal string Path { get; private set; }
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
    }
}
