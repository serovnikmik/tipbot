using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Runtime.Serialization;
using TipBot.Internal;

namespace TipBot
{
    [DataContract]
    public sealed class ChatCommandProfile
    {
        public ChatCommandProfile()
        {
            Aliases = new List<ChatCommandAlias>();
            Responses = new List<ChatCommandResponse>();
        }

        [DataMember(Name = "version", Order = 1)] public int Version { get; set; }
        [DataMember(Name = "aliases", Order = 2)] public List<ChatCommandAlias> Aliases { get; set; }
        [DataMember(Name = "responses", Order = 3)] public List<ChatCommandResponse> Responses { get; set; }
    }

    [DataContract]
    public sealed class ChatCommandAlias
    {
        public ChatCommandAlias()
        {
            Commands = new List<string>();
        }

        [DataMember(Name = "operation", Order = 1)] public string Operation { get; set; }
        [DataMember(Name = "commands", Order = 2)] public List<string> Commands { get; set; }
    }

    [DataContract]
    public sealed class ChatCommandResponse
    {
        [DataMember(Name = "key", Order = 1)] public string Key { get; set; }
        [DataMember(Name = "text", Order = 2)] public string Text { get; set; }
        [DataMember(Name = "defaultText", Order = 3)] public string DefaultText { get; set; }
    }

    public sealed class ChatCommandProfileRequest
    {
        public string RequestId { get; set; }
        public ChatCommandProfile Profile { get; set; }
    }

    [DataContract]
    public sealed class ChatCommandProfileResult
    {
        [DataMember(Name = "ok", Order = 1)] public bool Ok { get; set; }
        [DataMember(Name = "isDuplicate", Order = 2)] public bool IsDuplicate { get; set; }
        [DataMember(Name = "profile", Order = 3)] public ChatCommandProfile Profile { get; set; }
    }

    public sealed partial class TipBotEngine
    {
        private const string ChatCommandProfileKey = "chat_command_profile";
        private const int MaxChatCommandAliasLength = 64;
        private const int MaxChatCommandResponseLength = 500;

        private static readonly string[] ChatCommandOperations =
        {
            "tip", "balance", "admin-grant", "block", "unblock"
        };

        private static readonly string[] ChatCommandResponseKeys =
        {
            "tip.success", "tip.no_balance", "tip.paused", "tip.blocked", "tip.error", "tip.missing_identity",
            "balance.success", "balance.error", "balance.missing_identity",
            "balance.unknown", "balance.ambiguous", "balance.permission_denied", "balance.usage",
            "admin-grant.success", "admin-grant.unknown", "admin-grant.ambiguous", "admin-grant.usage",
            "admin-grant.permission_denied", "admin-grant.missing_identity", "admin-grant.error",
            "block.success", "block.unknown", "block.ambiguous", "block.usage",
            "block.permission_denied", "block.missing_identity", "block.error",
            "unblock.success", "unblock.unknown", "unblock.ambiguous", "unblock.usage",
            "unblock.permission_denied", "unblock.missing_identity", "unblock.error"
        };

        private static readonly HashSet<string> ChatCommandPlaceholders = new HashSet<string>(new[]
        {
            "user", "target", "amount", "free", "paid", "dailyCap", "command"
        }, StringComparer.Ordinal);

        public ChatCommandProfile GetChatCommandProfile()
        {
            return _database.Read(ReadChatCommandProfile);
        }

        public ChatCommandProfileResult SetChatCommandProfile(ChatCommandProfileRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            string requestId = Guard.Required(request.RequestId, "RequestId");
            ChatCommandProfile profile = CanonicalChatCommandProfile(request.Profile);
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);

            return _database.Write(connection =>
            {
                ChatCommandProfileResult stored;
                if (EventStore.TryGet(connection, SqliteDatabase.AdminPanelCommandProfileEvent, requestId, out stored))
                {
                    return new ChatCommandProfileResult
                    {
                        Ok = true,
                        IsDuplicate = true,
                        Profile = ReadChatCommandProfile(connection)
                    };
                }

                string json = ResultJson.Serialize(profile);
                SqliteDatabase.Execute(connection, @"
INSERT INTO app_state(key, value, updated_utc) VALUES ($key, $value, $now)
ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_utc = excluded.updated_utc;",
                    SqliteDatabase.Parameter("$key", ChatCommandProfileKey),
                    SqliteDatabase.Parameter("$value", json), SqliteDatabase.Parameter("$now", nowUtc));
                var result = new ChatCommandProfileResult { Ok = true, IsDuplicate = false, Profile = profile };
                EventStore.Save(connection, SqliteDatabase.AdminPanelCommandProfileEvent, requestId, result, nowUtc);
                return result;
            });
        }

        private static ChatCommandProfile ReadChatCommandProfile(SQLiteConnection connection)
        {
            object stored = SqliteDatabase.Scalar(connection,
                "SELECT value FROM app_state WHERE key = $key;", SqliteDatabase.Parameter("$key", ChatCommandProfileKey));
            if (stored == null) return DefaultChatCommandProfile();
            return MergeDefaultResponses(ResultJson.Deserialize<ChatCommandProfile>((string)stored));
        }

        private static ChatCommandProfile DefaultChatCommandProfile()
        {
            var profile = new ChatCommandProfile { Version = 1 };
            AddDefaultAliases(profile, "tip", "!tip", "!тип", "!t");
            AddDefaultAliases(profile, "balance", "!скокатипов");
            AddDefaultAliases(profile, "admin-grant", "!датьтипы");
            AddDefaultAliases(profile, "block", "!остудить");
            AddDefaultAliases(profile, "unblock", "!помиловать");

            string[,] responses =
            {
                { "tip.success", "" },
                { "tip.no_balance", "@{user} Нет доступных типов. Ежедневные: {free}; платные: {paid}." },
                { "tip.paused", "@{user}: приём типов приостановлен." },
                { "tip.blocked", "ты типать не можешь" },
                { "tip.error", "@{user} Не удалось выполнить !tip. Попробуйте позже." },
                { "tip.missing_identity", "Не удалось выполнить !tip: событие Twitch не содержит нужных данных." },
                { "balance.success", "@{user}: {free}/{dailyCap}, дополнительных: {paid}" },
                { "balance.error", "Не удалось получить баланс типов. Попробуйте позже." },
                { "balance.missing_identity", "" },
                { "balance.unknown", "Пользователь @{target} не найден в локальной базе TipBot. Сначала он должен написать сообщение в чат; запись не создана автоматически." },
                { "balance.ambiguous", "Имя @{target} неоднозначно в локальной базе TipBot; типы не начислены." },
                { "balance.permission_denied", "Команда !скокатипов доступна только стримеру и модераторам." },
                { "balance.usage", "Использование: !скокатипов [@ник_пользователя]." },
                { "admin-grant.success", "@{target}: начислено {amount} дополнительных типов. теперь {free}/{dailyCap} + {paid} типов" },
                { "admin-grant.unknown", "Пользователь @{target} не найден в локальной базе TipBot. Сначала он должен написать сообщение в чат; запись не создана автоматически." },
                { "admin-grant.ambiguous", "Имя @{target} неоднозначно в локальной базе TipBot; типы не начислены." },
                { "admin-grant.usage", "Использование: !датьтипы имя_пользователя x; x — целое число от 1 до 1000000." },
                { "admin-grant.permission_denied", "Команда !датьтипы доступна только стримеру и модераторам." },
                { "admin-grant.missing_identity", "Не удалось выполнить !датьтипы: событие Twitch не содержит нужных данных." },
                { "admin-grant.error", "Не удалось выполнить !датьтипы. Попробуйте позже." },
                { "block.success", "@{target}: типы заблокированы." },
                { "block.unknown", "Пользователь @{target} не найден в локальной базе TipBot. Сначала он должен написать сообщение в чат; запись не создана автоматически." },
                { "block.ambiguous", "Имя @{target} неоднозначно в локальной базе TipBot; состояние блокировки типов не изменено." },
                { "block.usage", "Использование: !остудить имя_пользователя." },
                { "block.permission_denied", "Команда !остудить доступна только стримеру и модераторам." },
                { "block.missing_identity", "Не удалось выполнить !остудить: событие Twitch не содержит нужных данных." },
                { "block.error", "Не удалось выполнить !остудить. Попробуйте позже." },
                { "unblock.success", "@{target}: типы разблокированы." },
                { "unblock.unknown", "Пользователь @{target} не найден в локальной базе TipBot. Сначала он должен написать сообщение в чат; запись не создана автоматически." },
                { "unblock.ambiguous", "Имя @{target} неоднозначно в локальной базе TipBot; состояние блокировки типов не изменено." },
                { "unblock.usage", "Использование: !помиловать имя_пользователя." },
                { "unblock.permission_denied", "Команда !помиловать доступна только стримеру и модераторам." },
                { "unblock.missing_identity", "Не удалось выполнить !помиловать: событие Twitch не содержит нужных данных." },
                { "unblock.error", "Не удалось выполнить !помиловать. Попробуйте позже." }
            };
            for (int i = 0; i < responses.GetLength(0); i++)
                profile.Responses.Add(new ChatCommandResponse
                {
                    Key = responses[i, 0],
                    Text = responses[i, 1],
                    DefaultText = responses[i, 1]
                });
            return profile;
        }

        private static ChatCommandProfile MergeDefaultResponses(ChatCommandProfile profile)
        {
            if (profile == null) throw new ArgumentNullException("Profile");
            ChatCommandProfile defaults = DefaultChatCommandProfile();
            foreach (ChatCommandAlias defaultAlias in defaults.Aliases)
            {
                ChatCommandAlias existing = profile.Aliases.Find(alias => alias.Operation == defaultAlias.Operation);
                if (existing == null) profile.Aliases.Add(defaultAlias);
            }
            foreach (ChatCommandResponse defaultResponse in defaults.Responses)
            {
                if (!profile.Responses.Exists(response => response.Key == defaultResponse.Key))
                    profile.Responses.Add(defaultResponse);
            }
            return CanonicalChatCommandProfile(profile);
        }

        private static void AddDefaultAliases(ChatCommandProfile profile, string operation, params string[] commands)
        {
            profile.Aliases.Add(new ChatCommandAlias { Operation = operation, Commands = new List<string>(commands) });
        }

        private static ChatCommandProfile CanonicalChatCommandProfile(ChatCommandProfile profile)
        {
            if (profile == null) throw new ArgumentNullException("Profile");
            if (profile.Version != 1)
                throw new ArgumentOutOfRangeException("Version", "Chat command profile version must be 1.");
            if (profile.Aliases == null) throw new ArgumentNullException("Aliases");
            if (profile.Responses == null) throw new ArgumentNullException("Responses");

            var aliases = new Dictionary<string, ChatCommandAlias>(StringComparer.Ordinal);
            var commands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ChatCommandAlias alias in profile.Aliases)
            {
                if (alias == null || alias.Operation == null || Array.IndexOf(ChatCommandOperations, alias.Operation) < 0)
                    throw new ArgumentException("Chat command profile contains an unknown operation.", "Aliases");
                if (aliases.ContainsKey(alias.Operation))
                    throw new ArgumentException("Each chat command operation must occur exactly once.", "Aliases");
                if (alias.Commands == null || alias.Commands.Count == 0)
                    throw new ArgumentException("Each chat command operation must have at least one alias.", "Aliases");

                foreach (string command in alias.Commands)
                {
                    ValidateChatCommandAlias(command);
                    if (!commands.Add(command))
                        throw new ArgumentException("Chat command aliases must be unique across all operations.", "Aliases");
                }
                aliases.Add(alias.Operation, alias);
            }
            if (aliases.Count != ChatCommandOperations.Length)
                throw new ArgumentException("Chat command profile must contain all five operations exactly once.", "Aliases");

            var responses = new Dictionary<string, ChatCommandResponse>(StringComparer.Ordinal);
            foreach (ChatCommandResponse response in profile.Responses)
            {
                if (response == null || response.Key == null || Array.IndexOf(ChatCommandResponseKeys, response.Key) < 0)
                    throw new ArgumentException("Chat command profile contains an unknown response key.", "Responses");
                if (responses.ContainsKey(response.Key))
                    throw new ArgumentException("Each chat command response key must occur exactly once.", "Responses");
                ValidateChatCommandResponse(response.Text);
                responses.Add(response.Key, response);
            }
            if (responses.Count != ChatCommandResponseKeys.Length)
                throw new ArgumentException("Chat command profile must contain every required response key exactly once.", "Responses");

            var defaultTexts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (ChatCommandResponse defaultResponse in DefaultChatCommandProfile().Responses)
                defaultTexts.Add(defaultResponse.Key, defaultResponse.Text);

            var canonical = new ChatCommandProfile { Version = 1 };
            foreach (string operation in ChatCommandOperations)
            {
                ChatCommandAlias alias = aliases[operation];
                canonical.Aliases.Add(new ChatCommandAlias
                {
                    Operation = operation,
                    Commands = new List<string>(alias.Commands)
                });
            }
            foreach (string key in ChatCommandResponseKeys)
            {
                canonical.Responses.Add(new ChatCommandResponse
                {
                    Key = key,
                    Text = responses[key].Text,
                    DefaultText = defaultTexts[key]
                });
            }
            return canonical;
        }

        private static void ValidateChatCommandAlias(string command)
        {
            if (command == null) throw new ArgumentNullException("Commands");
            if (command.Length == 0) throw new ArgumentException("Chat command aliases cannot be empty.", "Commands");
            if (command.Length > MaxChatCommandAliasLength)
                throw new ArgumentOutOfRangeException("Commands", "Chat command aliases cannot exceed 64 characters.");
            foreach (char c in command)
                if (char.IsWhiteSpace(c)) throw new ArgumentException("Chat command aliases cannot contain whitespace.", "Commands");
            if (string.Equals(command, "!da_connect", StringComparison.OrdinalIgnoreCase)
                || string.Equals(command, "!da_start", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("DonationAlerts connection commands are reserved.", "Commands");
        }

        private static void ValidateChatCommandResponse(string text)
        {
            if (text == null) throw new ArgumentNullException("Text");
            if (text.Length > MaxChatCommandResponseLength)
                throw new ArgumentOutOfRangeException("Text", "Chat command responses cannot exceed 500 characters.");
            foreach (char c in text)
                if (char.IsControl(c)) throw new ArgumentException("Chat command responses cannot contain control characters.", "Text");

            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '}')
                    throw new ArgumentException("Chat command response braces must be balanced.", "Text");
                if (text[i] != '{') continue;
                int close = text.IndexOf('}', i + 1);
                if (close < 0) throw new ArgumentException("Chat command response braces must be balanced.", "Text");
                string placeholder = text.Substring(i + 1, close - i - 1);
                if (!ChatCommandPlaceholders.Contains(placeholder))
                    throw new ArgumentException("Chat command response contains an invalid placeholder or unbalanced braces.", "Text");
                i = close;
            }
        }
    }
}
