using System;
using System.IO;
using System.Net;
using System.Reflection;

namespace TipBotUpdater
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            try
            {
                string currentExe = Assembly.GetExecutingAssembly().Location;
                if (args.Length == 1)
                {
                    StableVersion.Parse(args[0]);
                    if (!File.Exists(currentExe)) throw new UpdateException("Current updater executable is missing.");
                    InstallPaths paths = InstallPaths.FromInitialUpdater(currentExe);
                    return SelfRelocator.RelocateAndExit(paths, currentExe, args[0]);
                }
                if (args.Length == 3 && string.Equals(args[0], "--runner", StringComparison.Ordinal))
                {
                    StableVersion expected = StableVersion.Parse(args[2]);
                    string workRoot = Path.GetFullPath(args[1]);
                    InstallPaths paths = InstallPaths.FromRunner(workRoot, currentExe);
                    return new UpdateCoordinator(paths, workRoot, expected).Run();
                }
                Console.Error.WriteLine("Usage: TipBotUpdater.exe <expectedVersion>");
                return 2;
            }
            catch (Exception ex)
            {
                UpdateException safe = ex as UpdateException;
                Console.Error.WriteLine(safe != null ? safe.Message : "TipBotUpdater failed with " + ex.GetType().Name + ".");
                return 1;
            }
        }
    }
}
