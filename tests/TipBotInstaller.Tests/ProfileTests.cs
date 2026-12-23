using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TipBotInstaller.Tests
{
    internal static class ProfileTests
    {
        internal static void Valid()
        {
            using (var temporary = new DisposableDirectory())
            using (PayloadPackage payload = PayloadPackage.Open())
            {
                InstallPaths paths = InstallPaths.From(Path.Combine(temporary.Path, "install"));
                CreateProfile(paths);
                ProfileResult result = ProfileInstaller.Apply(paths, payload.PackageRoot, TipBotInstaller.ProductVersion.Value,
                    new ObsConnectionSettings("127.0.0.1", 4455, "test-password"));
                Assert.Equal(15, result.ActionCount);
                Assert.Equal(2, result.CommandCount);
                Assert.Equal(2, result.TimerCount);
                Dictionary<string, object> actions = Json.ReadObject(Path.Combine(paths.DataRoot, "actions.json"));
                IList imported = Json.RequiredArray(actions, "actions");
                AssertTrigger(imported, "TipBot Chat Message", 133);
                AssertTrigger(imported, "TipBot Donation", 18002);
                AssertTrigger(imported, "TipBot Startup", 706);
                AssertTrigger(imported, "TipBot Outbox Retry", 701);
                AssertTrigger(imported, "TipBot Online Backup", 701);
                Dictionary<string, object> commands = Json.ReadObject(Path.Combine(paths.DataRoot, "commands.json"));
                foreach (Dictionary<string, object> command in Json.RequiredArray(commands, "commands").Cast<object>()
                    .Select(v => Json.Object(v, "command")))
                {
                    Assert.True((bool)command["enabled"], "DonationAlerts command is disabled.");
                    Assert.Equal("Broadcaster", (string)Json.RequiredArray(command, "permittedGroups")[0]);
                    Assert.Equal(0, Json.RequiredArray(command, "permittedUsers").Count);
                }
                Dictionary<string, object> settings = Json.ReadObject(Path.Combine(paths.DataRoot, "settings.json"));
                Assert.Equal("preserve", Json.String(Json.RequiredObject(settings, "custom"), "value"));
                Assert.True((bool)Json.RequiredObject(settings, "websockets")["autoStart"], "Loopback WebSocket was not enabled.");
                IList timers = Json.RequiredArray(Json.RequiredObject(settings, "timedActions"), "timers");
                Assert.Equal(30, (int)Json.Object(timers[0], "timer")["interval"]);
                Assert.Equal(21600, (int)Json.Object(timers[1], "timer")["interval"]);
                Dictionary<string, object> obs = Json.ReadObject(Path.Combine(paths.DataRoot, "obs.json"));
                Dictionary<string, object> connection = Json.Object(Json.RequiredArray(obs, "connections")[0], "connection");
                Assert.Equal("127.0.0.1", Json.String(connection, "host"));
                Assert.Equal(4455, Json.Int32(connection, "port"));
                Assert.True((bool)connection["default"] && (bool)connection["autoConnect"], "OBS connection 0 is not automatic/default.");
                byte[] before = File.ReadAllBytes(Path.Combine(paths.DataRoot, "actions.json"));
                Assert.Throws(() => ProfileInstaller.Apply(paths, payload.PackageRoot, TipBotInstaller.ProductVersion.Value,
                    new ObsConnectionSettings("127.0.0.1", 4455, "test-password")));
                Assert.True(before.SequenceEqual(File.ReadAllBytes(Path.Combine(paths.DataRoot, "actions.json"))),
                    "Collision retry changed the installed profile.");
            }
        }

        internal static void Rollback()
        {
            using (var temporary = new DisposableDirectory())
            using (PayloadPackage payload = PayloadPackage.Open())
            {
                InstallPaths paths = InstallPaths.From(Path.Combine(temporary.Path, "install"));
                CreateProfile(paths);
                var original = new Dictionary<string, byte[]>();
                foreach (string name in new[] { "actions.json", "commands.json", "settings.json", "obs.json" })
                    original[name] = File.ReadAllBytes(Path.Combine(paths.DataRoot, name));
                bool injected = false;
                Assert.Throws(() => ProfileInstaller.Apply(paths, payload.PackageRoot, TipBotInstaller.ProductVersion.Value,
                    new ObsConnectionSettings("127.0.0.1", 4455, "secret"), path =>
                    {
                        if (!injected && Path.GetFileName(path) == "settings.json")
                        {
                            injected = true;
                            throw new InstallerException("Disposable write failure.");
                        }
                    }));
                Assert.True(injected, "Write failure was not injected.");
                foreach (KeyValuePair<string, byte[]> item in original)
                    Assert.True(item.Value.SequenceEqual(File.ReadAllBytes(Path.Combine(paths.DataRoot, item.Key))),
                        "Rollback differs for " + item.Key);
            }
        }

        private static void CreateProfile(InstallPaths paths)
        {
            Directory.CreateDirectory(paths.DataRoot);
            Json.WriteAtomic(Path.Combine(paths.DataRoot, "actions.json"), new Dictionary<string, object>
            {
                { "version", 24 }, { "t", "" }, { "blocking", false }, { "collapsedGroups", new object[0] },
                { "groups", new object[0] }, { "queues", new object[0] }, { "actions", new object[0] }
            });
            Json.WriteAtomic(Path.Combine(paths.DataRoot, "commands.json"), new Dictionary<string, object>
            {
                { "version", 7 }, { "t", "" }, { "commands", new object[0] }
            });
            Json.WriteAtomic(Path.Combine(paths.DataRoot, "settings.json"), new Dictionary<string, object>
            {
                { "timedActions", new Dictionary<string, object> { { "timers", new object[0] } } },
                { "websockets", new Dictionary<string, object>
                {
                    { "autoStart", false }, { "address", "127.0.0.1" }, { "port", 8080 },
                    { "endpoint", "/" }, { "enableAuth", false }, { "authEnforce", false }
                } },
                { "custom", new Dictionary<string, object> { { "value", "preserve" } } }
            });
            Json.WriteAtomic(Path.Combine(paths.DataRoot, "obs.json"), new Dictionary<string, object>
            {
                { "version", 1 }, { "t", "" }, { "connections", new object[0] }
            });
        }

        private static void AssertTrigger(IList actions, string name, int type)
        {
            Dictionary<string, object> action = actions.Cast<object>().Select(v => Json.Object(v, "action"))
                .Single(a => Json.String(a, "name") == name);
            IList triggers = Json.RequiredArray(action, "triggers");
            Assert.Equal(1, triggers.Count);
            Assert.Equal(type, Json.Int32(Json.Object(triggers[0], "trigger"), "type"));
        }
    }
}
