using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace TipBotInstaller
{
    internal sealed class ProfileResult
    {
        internal int ActionCount { get; set; }
        internal int CommandCount { get; set; }
        internal int TimerCount { get; set; }
        internal string BackupPath { get; set; }
    }

    internal static class ProfileInstaller
    {
        private const string ChatAction = "TipBot Chat Message";
        private const string DonationAction = "TipBot Donation";
        private const string StartupAction = "TipBot Startup";
        private const string RetryAction = "TipBot Outbox Retry";
        private const string BackupAction = "TipBot Online Backup";
        private const string RetryTimerId = "71ef11b7-2749-4b0f-81ca-a362a6a16ea2";
        private const string BackupTimerId = "629bafbf-f9fa-4480-b94d-8a5cea1005c9";
        private static readonly string[] ConfigNames = { "actions.json", "commands.json", "settings.json", "obs.json" };

        internal static ProfileResult Apply(InstallPaths paths, string packageRoot, string expectedVersion,
            ObsConnectionSettings obsSettings, Action<string> beforeWrite = null)
        {
            string actionsPath = Path.Combine(paths.DataRoot, "actions.json");
            string commandsPath = Path.Combine(paths.DataRoot, "commands.json");
            string settingsPath = Path.Combine(paths.DataRoot, "settings.json");
            string obsPath = Path.Combine(paths.DataRoot, "obs.json");
            Dictionary<string, object> actions = Json.ReadObject(actionsPath);
            Dictionary<string, object> commands = Json.ReadObject(commandsPath);
            Dictionary<string, object> settings = Json.ReadObject(settingsPath);
            Dictionary<string, object> obs = Json.ReadObject(obsPath);
            Dictionary<string, object> da = SbImport.Data(
                SbImport.Decode(Path.Combine(packageRoot, "streamerbot", "install.patched.sb")), "1.1.0");
            Dictionary<string, object> tipbot = SbImport.Data(
                SbImport.Decode(Path.Combine(packageRoot, "streamerbot", "tipbot.sb")), expectedVersion);
            ValidateImport(da, 4, 1, 2, "DonationAlerts");
            ValidateImport(tipbot, 11, 1, 0, "TipBot");
            if (Json.Int32(actions, "version") != 24 || Json.Int32(commands, "version") != 7
                || Json.Int32(obs, "version") != 1)
                throw new InstallerException("Streamer.bot 1.0.7 profile schema is not supported.");

            IList liveActions = Json.RequiredArray(actions, "actions");
            IList liveQueues = Json.RequiredArray(actions, "queues");
            IList liveCommands = Json.RequiredArray(commands, "commands");
            Dictionary<string, object> timedActions = Json.RequiredObject(settings, "timedActions");
            EnableLoopbackWebSocket(settings);
            IList timers = Json.RequiredArray(timedActions, "timers");
            IList connections = Json.RequiredArray(obs, "connections");
            if (connections.Count != 0)
                throw new InstallerException("The clean installer requires an empty Streamer.bot OBS connection list.");
            AssertNoCollisions(liveActions, liveQueues, liveCommands, da, tipbot);
            AssertTimerCollisions(timers);

            string timestamp = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);
            string backupPath = CreateBackup(paths, actionsPath, commandsPath, settingsPath, obsPath);
            try
            {
                AddImport(liveActions, liveQueues, liveCommands, da, true);
                AddImport(liveActions, liveQueues, liveCommands, tipbot, false);
                AddHostTriggers(liveActions);
                timers.Add(Timer(RetryTimerId, RetryAction, 30));
                timers.Add(Timer(BackupTimerId, BackupAction, 21600));
                connections.Add(ObsConnection(obsSettings));
                actions["t"] = timestamp;
                commands["t"] = timestamp;
                obs["t"] = timestamp;

                if (beforeWrite != null) beforeWrite(actionsPath);
                Json.WriteAtomic(actionsPath, actions);
                if (beforeWrite != null) beforeWrite(commandsPath);
                Json.WriteAtomic(commandsPath, commands);
                if (beforeWrite != null) beforeWrite(settingsPath);
                Json.WriteAtomic(settingsPath, settings);
                if (beforeWrite != null) beforeWrite(obsPath);
                Json.WriteAtomic(obsPath, obs);
                Verify(paths, liveActions.Count, liveCommands.Count, timers.Count, obsSettings);
                return new ProfileResult
                {
                    ActionCount = liveActions.Count,
                    CommandCount = liveCommands.Count,
                    TimerCount = timers.Count,
                    BackupPath = backupPath
                };
            }
            catch
            {
                RestoreBackup(backupPath, paths.DataRoot);
                throw;
            }
        }

        internal static void EnableLoopbackWebSocket(InstallPaths paths)
        {
            string path = Path.Combine(paths.DataRoot, "settings.json");
            Dictionary<string, object> settings = Json.ReadObject(path);
            EnableLoopbackWebSocket(settings);
            Json.WriteAtomic(path, settings);
        }

        private static void EnableLoopbackWebSocket(Dictionary<string, object> settings)
        {
            Dictionary<string, object> websocket = Json.RequiredObject(settings, "websockets");
            websocket["autoStart"] = true;
            websocket["address"] = "127.0.0.1";
            websocket["port"] = 8080;
            websocket["endpoint"] = "/";
            websocket["enableAuth"] = false;
            websocket["authEnforce"] = false;
        }

        private static void ValidateImport(Dictionary<string, object> data, int actionCount, int queueCount,
            int commandCount, string label)
        {
            if (Json.RequiredArray(data, "actions").Count != actionCount
                || Json.RequiredArray(data, "queues").Count != queueCount
                || Json.RequiredArray(data, "commands").Count != commandCount)
                throw new InstallerException(label + " import has an unexpected object count.");
        }

        private static void AssertNoCollisions(IList actions, IList queues, IList commands,
            Dictionary<string, object> da, Dictionary<string, object> tipbot)
        {
            var actionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var actionNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (Dictionary<string, object> action in actions.Cast<object>().Select(v => Json.Object(v, "action")))
            {
                actionIds.Add(Json.String(action, "id"));
                actionNames.Add(Json.String(action, "name"));
            }
            var queueIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, object> queue in queues.Cast<object>().Select(v => Json.Object(v, "queue")))
                queueIds.Add(Json.String(queue, "id"));
            var commandIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var commandNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (Dictionary<string, object> command in commands.Cast<object>().Select(v => Json.Object(v, "command")))
            {
                commandIds.Add(Json.String(command, "id"));
                commandNames.Add(Json.String(command, "name"));
            }
            foreach (Dictionary<string, object> data in new[] { da, tipbot })
            {
                foreach (Dictionary<string, object> action in Json.RequiredArray(data, "actions").Cast<object>()
                    .Select(v => Json.Object(v, "import action")))
                    if (!actionIds.Add(Json.String(action, "id")) || !actionNames.Add(Json.String(action, "name")))
                        throw new InstallerException("Streamer.bot profile contains an import action collision.");
                foreach (Dictionary<string, object> queue in Json.RequiredArray(data, "queues").Cast<object>()
                    .Select(v => Json.Object(v, "import queue")))
                    if (!queueIds.Add(Json.String(queue, "id")))
                        throw new InstallerException("Streamer.bot profile contains an import queue collision.");
                foreach (Dictionary<string, object> command in Json.RequiredArray(data, "commands").Cast<object>()
                    .Select(v => Json.Object(v, "import command")))
                    if (!commandIds.Add(Json.String(command, "id")) || !commandNames.Add(Json.String(command, "name")))
                        throw new InstallerException("Streamer.bot profile contains an import command collision.");
            }
        }

        private static void AssertTimerCollisions(IList timers)
        {
            foreach (Dictionary<string, object> timer in timers.Cast<object>().Select(v => Json.Object(v, "timer")))
            {
                string id = Json.String(timer, "id");
                string name = Json.String(timer, "name");
                if (string.Equals(id, RetryTimerId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(id, BackupTimerId, StringComparison.OrdinalIgnoreCase)
                    || name == RetryAction || name == BackupAction)
                    throw new InstallerException("Streamer.bot profile contains a TipBot timer collision.");
            }
        }

        private static void AddImport(IList liveActions, IList liveQueues, IList liveCommands,
            Dictionary<string, object> data, bool enableCommands)
        {
            foreach (object queue in Json.RequiredArray(data, "queues")) liveQueues.Add(queue);
            foreach (object action in Json.RequiredArray(data, "actions")) liveActions.Add(action);
            foreach (Dictionary<string, object> command in Json.RequiredArray(data, "commands").Cast<object>()
                .Select(v => Json.Object(v, "import command")))
            {
                if (enableCommands)
                {
                    command["enabled"] = true;
                    command["permittedUsers"] = new object[0];
                    command["permittedGroups"] = new object[] { "Broadcaster" };
                }
                liveCommands.Add(command);
            }
        }

        private static void AddHostTriggers(IList actions)
        {
            Dictionary<string, Dictionary<string, object>> byName = actions.Cast<object>()
                .Select(v => Json.Object(v, "action")).ToDictionary(a => Json.String(a, "name"), StringComparer.Ordinal);
            AddTrigger(byName, ChatAction, Trigger(133, "c0d8c8b7-fb82-42fb-adbe-d343e76d9977"));
            Dictionary<string, object> donation = Trigger(18002, "aacbaadc-01ff-4cf2-952d-be078683c901");
            donation["name"] = "DA: Any donation";
            donation["eventName"] = "da.donation.any";
            AddTrigger(byName, DonationAction, donation);
            AddTrigger(byName, StartupAction, Trigger(706, "9593bf94-9a80-4e32-989c-eaa23400785a"));
            Dictionary<string, object> retry = Trigger(701, "89db4595-0674-4357-b320-8897eb2bd91f");
            retry["timerId"] = RetryTimerId;
            AddTrigger(byName, RetryAction, retry);
            Dictionary<string, object> backup = Trigger(701, "2bc3db3a-319b-47da-a27d-0204efc84219");
            backup["timerId"] = BackupTimerId;
            AddTrigger(byName, BackupAction, backup);
        }

        private static void AddTrigger(Dictionary<string, Dictionary<string, object>> actions, string name,
            Dictionary<string, object> trigger)
        {
            Dictionary<string, object> action;
            if (!actions.TryGetValue(name, out action)) throw new InstallerException("Imported action is missing: " + name);
            Json.RequiredArray(action, "triggers").Add(trigger);
        }

        private static Dictionary<string, object> Trigger(int type, string id)
        {
            return new Dictionary<string, object>
            {
                { "id", id }, { "type", type }, { "enabled", true }, { "exclusions", new object[0] }
            };
        }

        private static Dictionary<string, object> Timer(string id, string name, int interval)
        {
            return new Dictionary<string, object>
            {
                { "id", id }, { "name", name }, { "enabled", true }, { "repeat", true },
                { "interval", interval }, { "randomInterval", false }, { "upperInterval", 0 },
                { "lines", 0 }, { "counter", 0 }
            };
        }

        private static Dictionary<string, object> ObsConnection(ObsConnectionSettings settings)
        {
            return new Dictionary<string, object>
            {
                { "id", "e40eb27e-6af0-4c39-b68c-746a70097975" }, { "name", "OBS" },
                { "obsVersion", 1 }, { "host", settings.Host }, { "port", settings.Port },
                { "autoConnect", true }, { "reconnectOnDisconnect", true },
                { "password", settings.Password }, { "retryInterval", 5 }, { "default", true }
            };
        }

        private static string CreateBackup(InstallPaths paths, params string[] files)
        {
            string directory = Path.Combine(paths.BackupsRoot,
                DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-installer-profile");
            if (Directory.Exists(directory)) throw new InstallerException("Installer backup destination already exists.");
            Directory.CreateDirectory(directory);
            foreach (string file in files) File.Copy(file, Path.Combine(directory, Path.GetFileName(file)), false);
            return directory;
        }

        private static void RestoreBackup(string backupPath, string dataRoot)
        {
            foreach (string name in ConfigNames)
            {
                string source = Path.Combine(backupPath, name);
                string destination = Path.Combine(dataRoot, name);
                string temporary = destination + ".rollback-" + Guid.NewGuid().ToString("N") + ".tmp";
                File.Copy(source, temporary, false);
                if (File.Exists(destination)) File.Replace(temporary, destination, null);
                else File.Move(temporary, destination);
            }
        }

        private static void Verify(InstallPaths paths, int actionCount, int commandCount, int timerCount,
            ObsConnectionSettings obsSettings)
        {
            Dictionary<string, object> actions = Json.ReadObject(Path.Combine(paths.DataRoot, "actions.json"));
            Dictionary<string, object> commands = Json.ReadObject(Path.Combine(paths.DataRoot, "commands.json"));
            Dictionary<string, object> settings = Json.ReadObject(Path.Combine(paths.DataRoot, "settings.json"));
            Dictionary<string, object> obs = Json.ReadObject(Path.Combine(paths.DataRoot, "obs.json"));
            if (Json.RequiredArray(actions, "actions").Count != actionCount
                || Json.RequiredArray(commands, "commands").Count != commandCount
                || Json.RequiredArray(Json.RequiredObject(settings, "timedActions"), "timers").Count != timerCount)
                throw new InstallerException("Installed Streamer.bot profile verification failed.");
            IList connections = Json.RequiredArray(obs, "connections");
            if (connections.Count != 1) throw new InstallerException("Installed OBS connection verification failed.");
            Dictionary<string, object> connection = Json.Object(connections[0], "OBS connection");
            if (Json.String(connection, "host") != obsSettings.Host || Json.Int32(connection, "port") != obsSettings.Port
                || Json.String(connection, "password") != obsSettings.Password)
                throw new InstallerException("Installed OBS connection content differs from the requested settings.");
        }
    }
}
