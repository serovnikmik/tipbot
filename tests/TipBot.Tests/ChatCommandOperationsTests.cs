using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TipBot.Internal;

namespace TipBot.Tests
{
    public sealed class ChatCommandOperationsTests : TestBase
    {
        private ChatCommandProfileResult Set(ChatCommandProfile profile, string requestId = null)
        {
            return Engine.SetChatCommandProfile(new ChatCommandProfileRequest
            {
                RequestId = requestId ?? Guid.NewGuid().ToString("D"),
                Profile = profile
            });
        }

        private static ChatCommandAlias Alias(ChatCommandProfile profile, string operation)
        {
            return profile.Aliases.Single(alias => alias.Operation == operation);
        }

        private static string Response(ChatCommandProfile profile, string key)
        {
            return profile.Responses.Single(response => response.Key == key).Text;
        }

        private static void SetResponse(ChatCommandProfile profile, string key, string text)
        {
            profile.Responses.Single(response => response.Key == key).Text = text;
        }

        [Test]
        public void DefaultsContainEveryCurrentAliasAndResponse()
        {
            ChatCommandProfile profile = Engine.GetChatCommandProfile();

            Assert.AreEqual(1, profile.Version);
            CollectionAssert.AreEqual(new[] { "tip", "balance", "admin-grant", "block", "unblock" },
                profile.Aliases.Select(alias => alias.Operation).ToArray());
            CollectionAssert.AreEqual(new[] { "!tip", "!тип", "!t" }, Alias(profile, "tip").Commands);
            CollectionAssert.AreEqual(new[] { "!скокатипов" }, Alias(profile, "balance").Commands);
            CollectionAssert.AreEqual(new[] { "!датьтипы" }, Alias(profile, "admin-grant").Commands);
            CollectionAssert.AreEqual(new[] { "!остудить" }, Alias(profile, "block").Commands);
            CollectionAssert.AreEqual(new[] { "!помиловать" }, Alias(profile, "unblock").Commands);

            var expected = new Dictionary<string, string>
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
            Assert.AreEqual(expected.Count, profile.Responses.Count);
            foreach (KeyValuePair<string, string> response in expected)
                Assert.AreEqual(response.Value, Response(profile, response.Key), response.Key);
            Assert.AreEqual(0, Count("processed_events"));
        }

        [Test]
        public void DefaultResponseMetadataIsAuthoritativeAndSurvivesCustomText()
        {
            ChatCommandProfile profile = Engine.GetChatCommandProfile();
            ChatCommandResponse response = profile.Responses.Single(item => item.Key == "tip.paused");
            response.Text = "Пользовательская пауза";
            response.DefaultText = "Подменённый default";

            ChatCommandProfileResult saved = Set(profile, "profile-default-metadata");

            ChatCommandResponse savedResponse = saved.Profile.Responses.Single(item => item.Key == "tip.paused");
            Assert.AreEqual("Пользовательская пауза", savedResponse.Text);
            Assert.AreEqual("@{user}: приём типов приостановлен.", savedResponse.DefaultText);
            Engine = CreateEngine();
            ChatCommandResponse restarted = Engine.GetChatCommandProfile().Responses.Single(item => item.Key == "tip.paused");
            Assert.AreEqual(savedResponse.Text, restarted.Text);
            Assert.AreEqual(savedResponse.DefaultText, restarted.DefaultText);
        }

        [Test]
        public void AddedAliasAndAllSupportedTemplatePlaceholdersArePersisted()
        {
            ChatCommandProfile profile = Engine.GetChatCommandProfile();
            Alias(profile, "tip").Commands.Add("!типнуть");
            const string template = "{command}: {user} {target} {amount} {free} {paid} {dailyCap}";
            SetResponse(profile, "balance.success", template);

            ChatCommandProfileResult saved = Set(profile, "profile-alias-template");

            Assert.IsTrue(saved.Ok);
            Assert.IsFalse(saved.IsDuplicate);
            CollectionAssert.AreEqual(new[] { "!tip", "!тип", "!t", "!типнуть" }, Alias(saved.Profile, "tip").Commands);
            Assert.AreEqual(template, Response(saved.Profile, "balance.success"));
            Assert.AreEqual(template, Response(Engine.GetChatCommandProfile(), "balance.success"));
            Assert.AreEqual(1, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM app_state WHERE key = 'chat_command_profile';")));
            Assert.AreEqual(1, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM processed_events WHERE event_type = 'admin-panel-command-profile' AND event_key = 'profile-alias-template';")));
        }

        [Test]
        public void InvalidDocumentsPreserveThePreviousProfileAndDoNotCreateEvents()
        {
            ChatCommandProfile initial = Engine.GetChatCommandProfile();
            Alias(initial, "balance").Commands.Add("!баланс");
            SetResponse(initial, "tip.success", "Готово, {user}!");
            Set(initial, "profile-before-invalid");
            string stored = Convert.ToString(Scalar("SELECT value FROM app_state WHERE key = 'chat_command_profile';"));
            long processed = Count("processed_events");
            int invalidSequence = 0;

            Action<ChatCommandProfile>[] invalidChanges =
            {
                profile => profile.Version = 2,
                profile => profile.Aliases.RemoveAt(0),
                profile => profile.Aliases.Add(new ChatCommandAlias { Operation = "tip", Commands = new List<string> { "!other" } }),
                profile => Alias(profile, "tip").Operation = "unknown",
                profile => Alias(profile, "tip").Commands.Clear(),
                profile => Alias(profile, "tip").Commands.Add(""),
                profile => Alias(profile, "tip").Commands.Add(new string('x', 65)),
                profile => Alias(profile, "tip").Commands.Add("!two words"),
                profile => Alias(profile, "tip").Commands.Add("!TIP"),
                profile => Alias(profile, "balance").Commands.Add("!T"),
                profile => Alias(profile, "balance").Commands.Add("!DA_CONNECT"),
                profile => Alias(profile, "balance").Commands.Add("!da_start"),
                profile => profile.Responses.RemoveAt(0),
                profile => profile.Responses.Add(new ChatCommandResponse { Key = "tip.success", Text = "duplicate" }),
                profile => profile.Responses[0].Key = "tip.unknown",
                profile => SetResponse(profile, "tip.success", new string('x', 501)),
                profile => SetResponse(profile, "tip.success", "line\nfeed"),
                profile => SetResponse(profile, "tip.success", "bad {placeholder}"),
                profile => SetResponse(profile, "tip.success", "bad {user"),
                profile => SetResponse(profile, "tip.success", "bad user}"),
                profile => SetResponse(profile, "tip.success", "bad {user{free}}")
            };

            foreach (Action<ChatCommandProfile> change in invalidChanges)
            {
                invalidSequence++;
                ChatCommandProfile invalid = Engine.GetChatCommandProfile();
                change(invalid);
                Assert.Catch<ArgumentException>(() => Set(invalid, "invalid-profile-" + invalidSequence));
                Assert.AreEqual(stored, Convert.ToString(Scalar("SELECT value FROM app_state WHERE key = 'chat_command_profile';")));
                Assert.AreEqual(processed, Count("processed_events"));
            }

            ChatCommandProfile current = Engine.GetChatCommandProfile();
            CollectionAssert.Contains(Alias(current, "balance").Commands, "!баланс");
            Assert.AreEqual("Готово, {user}!", Response(current, "tip.success"));
        }

        [Test]
        public void DuplicateReturnsCurrentCanonicalProfileAndSurvivesRestart()
        {
            ChatCommandProfile firstProfile = Engine.GetChatCommandProfile();
            Alias(firstProfile, "tip").Commands.Add("!first");
            SetResponse(firstProfile, "tip.paused", "Пауза для {user}");
            ChatCommandProfileResult first = Set(firstProfile, "profile-duplicate");

            ChatCommandProfile secondProfile = Engine.GetChatCommandProfile();
            Alias(secondProfile, "block").Commands.Add("!блок");
            SetResponse(secondProfile, "block.success", "{target} заблокирован через {command}");
            Set(secondProfile, "profile-newer");

            ChatCommandProfile ignored = Engine.GetChatCommandProfile();
            Alias(ignored, "unblock").Commands.Add("!ignored");
            ChatCommandProfileResult duplicate = Set(ignored, "profile-duplicate");

            Assert.IsFalse(first.IsDuplicate);
            Assert.IsTrue(duplicate.Ok);
            Assert.IsTrue(duplicate.IsDuplicate);
            CollectionAssert.Contains(Alias(duplicate.Profile, "tip").Commands, "!first");
            CollectionAssert.Contains(Alias(duplicate.Profile, "block").Commands, "!блок");
            CollectionAssert.DoesNotContain(Alias(duplicate.Profile, "unblock").Commands, "!ignored");
            Assert.AreEqual("Пауза для {user}", Response(duplicate.Profile, "tip.paused"));
            Assert.AreEqual("{target} заблокирован через {command}", Response(duplicate.Profile, "block.success"));
            Assert.AreEqual(2, Convert.ToInt64(Scalar(
                "SELECT COUNT(*) FROM processed_events WHERE event_type = 'admin-panel-command-profile';")));

            Engine = CreateEngine();
            ChatCommandProfile restarted = Engine.GetChatCommandProfile();
            Assert.AreEqual(ResultJson.Serialize(duplicate.Profile), ResultJson.Serialize(restarted));
            ChatCommandProfileResult afterRestart = Set(firstProfile, "profile-duplicate");
            Assert.IsTrue(afterRestart.IsDuplicate);
            Assert.AreEqual(ResultJson.Serialize(restarted), ResultJson.Serialize(afterRestart.Profile));
        }

        [Test]
        public void ExactAliasAndResponseLimitsAndEmptySilentResponsesAreAccepted()
        {
            ChatCommandProfile profile = Engine.GetChatCommandProfile();
            Alias(profile, "balance").Commands[0] = new string('я', 64);
            SetResponse(profile, "balance.success", new string('x', 500));
            SetResponse(profile, "tip.success", "");
            SetResponse(profile, "balance.missing_identity", "");

            ChatCommandProfileResult saved = Set(profile, "profile-limits");

            Assert.IsTrue(saved.Ok);
            Assert.AreEqual(64, Alias(saved.Profile, "balance").Commands[0].Length);
            Assert.AreEqual(500, Response(saved.Profile, "balance.success").Length);
            Assert.AreEqual("", Response(saved.Profile, "tip.success"));
            Assert.AreEqual("", Response(saved.Profile, "balance.missing_identity"));
        }
    }
}
