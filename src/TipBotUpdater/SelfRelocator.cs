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
        public static RelocationPlan CreatePlan(string expectedVersion, string installRoot)
        {
            StableVersion version = StableVersion.Parse(expectedVersion);
            InstallPaths paths = InstallPaths.FromInstallRoot(installRoot);
            string work = Path.Combine(paths.UpdatesRoot, Guid.NewGuid().ToString("D"));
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

        internal static int RelocateAndExit(InstallPaths paths, string sourceExe, string expectedVersion)
        {
            RelocationPlan plan = CreatePlan(expectedVersion, paths.InstallRoot);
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


    }
}
