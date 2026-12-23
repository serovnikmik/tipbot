using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace TipBotInstaller.Tests
{
    internal static class HostSmoke
    {
        private static string _frameworkFixtureRoot;
        private static bool _ownsFrameworkFixture;

        internal static int Run()
        {
            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "host-smoke", Guid.NewGuid().ToString("N"));
            InstallPaths paths = InstallPaths.From(Path.Combine(root, "install"));
            HostController host = new HostController(paths);
            bool success = false;
            try
            {
                Directory.CreateDirectory(root);
                using (PayloadPackage payload = PayloadPackage.Open())
                {
                    HostDownloader.DownloadAndExtract(Path.Combine(root, "download"), paths.AppRoot);
                    payload.Deploy(paths, "INSTALLER_SMOKE");
                    host.Start();
                    WaitForProfile(paths);
                    host.StopGracefully();
                    PrepareFrameworkReferences(paths);
                    ProfileInstaller.Apply(paths, payload.PackageRoot, TipBotInstaller.ProductVersion.Value,
                        new ObsConnectionSettings("127.0.0.1", 4455, "disposable-only"));
                    host.Start();
                    WaitForHealth();
                    VerifyWebSocketAndTip();
                    VerifyHiddenActivation(paths, host);
                }
                success = true;
                Console.WriteLine("PASS clean official host, profile, admin, overlay, WebSocket, test tip and hidden-window activation");
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL host smoke: " + ex.GetType().Name + ": " + ex.Message);
                Console.WriteLine("Preserved smoke directory: " + root);
                return 1;
            }
            finally
            {
                try { host.StopGracefully(); } catch { }
                if (_ownsFrameworkFixture)
                    try { Directory.Delete(_frameworkFixtureRoot, true); } catch { }
                if (success) try { Directory.Delete(root, true); } catch { }
            }
        }

        private static void VerifyWebSocketAndTip()
        {
            using (var client = new StreamerBotClient())
            using (var cancellation = new CancellationTokenSource(20000))
            {
                client.ConnectAsync(cancellation.Token).GetAwaiter().GetResult();
                Dictionary<string, object> actions = client.GetActionsAsync(cancellation.Token).GetAwaiter().GetResult();
                IList list = Json.RequiredArray(actions, "actions");
                var names = new HashSet<string>(list.Cast<object>().Select(v => Json.String(Json.Object(v, "action"), "name")),
                    StringComparer.Ordinal);
                Assert.True(names.IsSupersetOf(new[] { "TipBot Chat Message", "TipBot Startup", "-- DonationAlerts Code" }),
                    "Streamer.bot WebSocket GetActions does not contain the installed profile.");
                Dictionary<string, object> broadcaster = client.GetBroadcasterAsync(cancellation.Token).GetAwaiter().GetResult();
                TwitchAccounts.Parse(broadcaster);
                var test = new TwitchAccounts
                {
                    BroadcasterConnected = true,
                    BroadcasterId = "990001",
                    BroadcasterName = "installer_smoke"
                };
                client.TestTipAsync(test, cancellation.Token).GetAwaiter().GetResult();
            }
            var elapsed = Stopwatch.StartNew();
            while (elapsed.ElapsedMilliseconds < 15000)
            {
                using (var cancellation = new CancellationTokenSource(5000))
                {
                    Dictionary<string, object> snapshot = HealthChecker.GetSnapshotAsync(cancellation.Token).GetAwaiter().GetResult();
                    IList recent = Json.RequiredArray(snapshot, "recent");
                    if (recent.Count == 1) return;
                }
                Thread.Sleep(500);
            }
            throw new Exception("WebSocket DoAction test tip did not reach the TipBot ledger.");
        }

        private static void VerifyHiddenActivation(InstallPaths paths, HostController host)
        {
            Process process = Process.GetProcessesByName("Streamer.bot").Single(p =>
            {
                try { return string.Equals(Path.GetFullPath(p.MainModule.FileName), paths.HostExe, StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
            });
            try
            {
                IntPtr window = process.MainWindowHandle;
                Assert.True(window != IntPtr.Zero, "Host smoke main window is unavailable.");
                ShowWindow(window, 0);
                Thread.Sleep(500);
                Assert.True(!IsWindowVisible(window), "Host smoke could not hide the main window.");
                host.Start();
                var elapsed = Stopwatch.StartNew();
                while (!IsWindowVisible(window) && elapsed.ElapsedMilliseconds < 10000) Thread.Sleep(250);
                Assert.True(IsWindowVisible(window), "HostController.Start did not restore the hidden Streamer.bot window.");
            }
            finally { process.Dispose(); }
        }

        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);

        private static void PrepareFrameworkReferences(InstallPaths paths)
        {
            string relativeRoot = Path.GetFullPath(Path.Combine(paths.AppRoot, @"..\..\..\.."));
            _frameworkFixtureRoot = Path.Combine(relativeRoot, "Windows");
            _ownsFrameworkFixture = !Directory.Exists(_frameworkFixtureRoot);
            string destination = Path.Combine(_frameworkFixtureRoot, @"Microsoft.NET\Framework64\v4.0.30319");
            string source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                @"Microsoft.NET\Framework64\v4.0.30319");
            Directory.CreateDirectory(destination);
            foreach (string name in new[]
            {
                "mscorlib.dll", "System.Net.dll", "System.Web.Extensions.dll", "System.Web.dll",
                "System.Net.WebSockets.dll", "System.Net.Http.dll", "System.Threading.Tasks.dll",
                "System.dll", "System.Linq.dll", "System.Core.dll"
            }) File.Copy(Path.Combine(source, name), Path.Combine(destination, name), true);
        }

        private static void WaitForProfile(InstallPaths paths)
        {
            var elapsed = Stopwatch.StartNew();
            while (elapsed.ElapsedMilliseconds < 90000)
            {
                if (new[] { "actions.json", "commands.json", "settings.json", "obs.json" }
                    .All(name => File.Exists(Path.Combine(paths.DataRoot, name))))
                {
                    Thread.Sleep(3000);
                    return;
                }
                Thread.Sleep(500);
            }
            throw new Exception("Fresh Streamer.bot did not generate the required profile files.");
        }

        private static void WaitForHealth()
        {
            var elapsed = Stopwatch.StartNew();
            while (elapsed.ElapsedMilliseconds < 120000)
            {
                try
                {
                    using (var cancellation = new CancellationTokenSource(7000))
                    {
                        string version = HealthChecker.GetInstalledVersionAsync(cancellation.Token).GetAwaiter().GetResult();
                        HealthChecker.CheckOverlayAsync(cancellation.Token).GetAwaiter().GetResult();
                        Assert.Equal(TipBotInstaller.ProductVersion.Value, version);
                        return;
                    }
                }
                catch { Thread.Sleep(1000); }
            }
            throw new Exception("Real TipBot host did not become healthy.");
        }
    }
}
