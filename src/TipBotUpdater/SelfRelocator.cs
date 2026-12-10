using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace TipBotUpdater
{
    public sealed class RelocationPlan
    {
        internal RelocationPlan(string workRoot, string runnerPath, string expectedVersion)
        {
            WorkRoot = workRoot;
            RunnerPath = runnerPath;
            ExpectedVersion = expectedVersion;
        }

        public string WorkRoot { get; private set; }
        public string RunnerPath { get; private set; }
        public string ExpectedVersion { get; private set; }
        public string RunnerArguments
        {
            get { return "--runner " + SelfRelocator.QuoteArgument(WorkRoot) + " " + SelfRelocator.QuoteArgument(ExpectedVersion); }
        }
    }

    public static class SelfRelocator
    {
        public static RelocationPlan CreatePlan(string expectedVersion, string updatesRoot)
        {
            StableVersion version = StableVersion.Parse(expectedVersion);
            string root = Path.GetFullPath(updatesRoot);
            string work = Path.Combine(root, Guid.NewGuid().ToString("D"));
            return new RelocationPlan(work, Path.Combine(work, "runner", "TipBotUpdater.exe"), version.Canonical);
        }

        public static string QuoteArgument(string value)
        {
            if (value == null) throw new ArgumentNullException("value");
            if (value.Length > 0 && value.IndexOfAny(new[] { ' ', '\t', '"', '\\' }) < 0) return value;
            StringBuilder result = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') result.Append('\\', slashes * 2 + 1).Append('"');
                else result.Append('\\', slashes).Append(c);
                slashes = 0;
            }
            result.Append('\\', slashes * 2).Append('"');
            return result.ToString();
        }

        internal static int RelocateAndExit(string sourceExe, string expectedVersion)
        {
            RelocationPlan plan = CreatePlan(expectedVersion, UpdatePaths.UpdatesRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(plan.RunnerPath));
            string temporary = plan.RunnerPath + ".tmp";
            File.Copy(sourceExe, temporary, false);
            File.Move(temporary, plan.RunnerPath);
            ProcessStartInfo start = new ProcessStartInfo
            {
                FileName = plan.RunnerPath,
                Arguments = plan.RunnerArguments,
                WorkingDirectory = Path.GetDirectoryName(plan.RunnerPath),
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (Process process = Process.Start(start))
            {
                if (process == null) throw new UpdateException("Unable to start the relocated updater.");
            }
            return 0;
        }

        internal static void ValidateRunner(string workRoot, string currentExe)
        {
            string work = Path.GetFullPath(workRoot).TrimEnd(Path.DirectorySeparatorChar);
            string updates = Path.GetFullPath(UpdatePaths.UpdatesRoot).TrimEnd(Path.DirectorySeparatorChar);
            if (!string.Equals(Path.GetDirectoryName(work), updates, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("Runner work directory is outside the fixed update root.");
            Guid id;
            if (!Guid.TryParseExact(Path.GetFileName(work), "D", out id))
                throw new UpdateException("Runner work directory name is invalid.");
            string expectedExe = Path.Combine(work, "runner", "TipBotUpdater.exe");
            if (!string.Equals(Path.GetFullPath(currentExe), expectedExe, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("Runner executable is not in its relocated directory.");
        }
    }
}
