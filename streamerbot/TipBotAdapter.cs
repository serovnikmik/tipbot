using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

// Streamer.bot Execute C# Code name: TipBot Method Collection
// Deliberately no TipBot/System.Data.SQLite compile-time references: this named
// method collection owns the explicit load boundary inside its host AppDomain.
public class CPHInline
{
    private static readonly string AppRoot = ResolveAppRoot();
    private static readonly string InstallRoot = ResolveInstallRoot(AppRoot);
    private static readonly string RuntimeRoot = Path.Combine(AppRoot, "TipBot");
    private static readonly string DatabasePath = Path.Combine(RuntimeRoot, "data", "tipbot.db");
    private static readonly string ConfigPath = Path.Combine(RuntimeRoot, "config", "settings.json");
    private static readonly string ExtensionConfigPath = Path.Combine(RuntimeRoot, "config", "extension.local.json");
    private static readonly string BackupDirectory = Path.Combine(InstallRoot, "backups", "sqlite");
    private static readonly string ManagedSqlitePath = Path.Combine(RuntimeRoot, "bin", "System.Data.SQLite.dll");
    private static readonly string TipBotAssemblyPath = Path.Combine(RuntimeRoot, "bin", "TipBot.dll");
    private static readonly string NativeSqlitePath = Path.Combine(RuntimeRoot, "bin", "e_sqlite3.dll");
    private static readonly string AvatarCacheDirectory = Path.Combine(RuntimeRoot, "data", "avatars");
    private static readonly string UpdaterExePath = Path.Combine(InstallRoot, "updater", "TipBotUpdater.exe");
    private const int OverlayPort = 18765;
    private const int MaxOutboxAttempts = 5;
    private const int MaxAdminGrantAmount = 1000000;

    private static readonly object EngineLock = new object();
    private static object _engine;
    private static Type _engineType;
    private static IntPtr _nativeSqlite;
    private static object _overlayService;
    private static object _extensionBridge;
    private static string _streamerName = "RAKIYANA";
    private static bool _lifecycleRegistered;
    private static bool _overlayRefreshCompleted;

    public void Dispose()
    {
        ShutdownExtensionBridge();
        ShutdownOverlay();
    }

    public bool Execute()
    {
        CPH.LogError("TipBot Method Collection is not a standalone action. Call one of its named methods.");
        return false;
    }

    public bool ProcessChatMessage()
    {
        CPH.SetArgument("tipBotResponse", "");
        try
        {
            string msgId, userId, login, displayName;
            if (!TryReadChatIdentity(out msgId, out userId, out login, out displayName)) return false;
            object engine = GetEngine();
            object request = NewDto("TipBot.ChatMessageRequest",
                new string[] { "EventId", "TwitchUserId", "Login", "DisplayName", "ChatColor", "IsLive" },
                new object[] { msgId, userId, login, displayName, ReadChatColor(), IsObsStreaming() });
            InvokeEngine(engine, "ProcessChatMessage", request);
            string fullMessage;
            if (!CPH.TryGetArg<string>("message", out fullMessage) || string.IsNullOrWhiteSpace(fullMessage)) return true;
            object profile = InvokeEngine(engine, "GetChatCommandProfile");
            DispatchConfiguredChatCommand(engine, profile, msgId, userId, login, displayName, fullMessage);
            return true;
        }
        catch (Exception ex)
        {
            return LogFailure("chat message processing", ex);
        }
    }

    private void DispatchConfiguredChatCommand(object engine, object profile, string msgId,
        string userId, string login, string displayName, string fullMessage)
    {
        string[] tokens = fullMessage.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return;
        string command = tokens[0];
        if (HasConfiguredAlias(profile, "tip", command))
        {
            if (tokens.Length != 1) return;
            object request = NewDto("TipBot.TipRequest",
                new string[] { "EventId", "TwitchUserId", "ChatColor" },
                new object[] { msgId, userId, ReadChatColor() });
            object result = InvokeEngine(engine, "ConsumeTip", request);
            string outcome = Get(result, "Outcome").ToString();
            var replacements = new Dictionary<string, string>
            {
                ["user"] = displayName,
                ["free"] = ((long)Get(result, "FreeBalance")).ToString(CultureInfo.InvariantCulture),
                ["paid"] = ((long)Get(result, "PaidBalance")).ToString(CultureInfo.InvariantCulture),
                ["command"] = command
            };
            if (outcome == "Blocked") SendConfiguredChat(profile, "tip.blocked", replacements);
            else if (outcome == "Paused") SendConfiguredChat(profile, "tip.paused", replacements);
            else if (outcome == "NoBalance") SendConfiguredChat(profile, "tip.no_balance", replacements);
            else if (outcome != "Success") SendConfiguredChat(profile, "tip.error", replacements);
            else SendConfiguredChat(profile, "tip.success", replacements);
            if (outcome == "Success" && !(bool)Get(result, "IsDuplicate") && Get(result, "OutboxId") != null)
            {
                try { DispatchPending(engine, 100); }
                catch (Exception ex) { LogFailure("immediate outbox dispatch; retry remains persisted", ex); }
            }
            return;
        }
        if (HasConfiguredAlias(profile, "balance", command))
        {
            if (tokens.Length == 1)
            {
                object balance = InvokeEngine(engine, "GetBalances", userId);
                if (!(bool)Get(balance, "Exists")) throw new InvalidOperationException("User is missing after generic chat ensure.");
                SendConfiguredChat(profile, "balance.success", new Dictionary<string, string>
                {
                    ["user"] = displayName,
                    ["free"] = ((long)Get(balance, "FreeBalance")).ToString(CultureInfo.InvariantCulture),
                    ["paid"] = ((long)Get(balance, "PaidBalance")).ToString(CultureInfo.InvariantCulture),
                    ["dailyCap"] = ((int)Get(balance, "DailyCap")).ToString(CultureInfo.InvariantCulture),
                    ["command"] = command
                });
                return;
            }
            if (tokens.Length != 2)
            {
                SendConfiguredChat(profile, "balance.usage", new Dictionary<string, string> { ["command"] = command });
                return;
            }
            if (!HasAdminPermission(userId))
            {
                SendConfiguredChat(profile, "balance.permission_denied", new Dictionary<string, string> { ["command"] = command });
                return;
            }
            string targetName = tokens[1];
            if (targetName[0] == '@') targetName = targetName.Substring(1);
            if (string.IsNullOrWhiteSpace(targetName))
            {
                SendConfiguredChat(profile, "balance.usage", new Dictionary<string, string> { ["command"] = command });
                return;
            }
            object targetBalance = InvokeEngine(engine, "GetBalancesByTarget", targetName);
            string outcome = Get(targetBalance, "Outcome").ToString();
            if (outcome == "UnknownUser")
            {
                SendConfiguredChat(profile, "balance.unknown", new Dictionary<string, string> { ["target"] = targetName });
                return;
            }
            if (outcome == "AmbiguousUser")
            {
                SendConfiguredChat(profile, "balance.ambiguous", new Dictionary<string, string> { ["target"] = targetName });
                return;
            }
            if (outcome != "Success") throw new InvalidOperationException("Unexpected balance target outcome.");
            SendConfiguredChat(profile, "balance.success", new Dictionary<string, string>
            {
                ["user"] = (string)Get(targetBalance, "DisplayName"),
                ["free"] = ((long)Get(targetBalance, "FreeBalance")).ToString(CultureInfo.InvariantCulture),
                ["paid"] = ((long)Get(targetBalance, "PaidBalance")).ToString(CultureInfo.InvariantCulture),
                ["dailyCap"] = ((int)Get(targetBalance, "DailyCap")).ToString(CultureInfo.InvariantCulture),
                ["command"] = command
            });
            return;
        }
        if (HasConfiguredAlias(profile, "admin-grant", command))
        {
            if (!HasAdminPermission(userId))
            {
                SendConfiguredChat(profile, "admin-grant.permission_denied", new Dictionary<string, string> { ["command"] = command });
                return;
            }
            if (tokens.Length != 3)
            {
                SendConfiguredChat(profile, "admin-grant.usage", new Dictionary<string, string> { ["command"] = command });
                return;
            }
            string targetName = tokens[1];
            if (targetName[0] == '@') targetName = targetName.Substring(1);
            int amount;
            if (string.IsNullOrWhiteSpace(targetName)
                || !int.TryParse(tokens[2], NumberStyles.None, CultureInfo.InvariantCulture, out amount)
                || amount <= 0 || amount > MaxAdminGrantAmount)
            {
                SendConfiguredChat(profile, "admin-grant.usage", new Dictionary<string, string> { ["command"] = command });
                return;
            }
            object request = NewDto("TipBot.AdminGrantRequest",
                new string[] { "EventId", "TargetName", "Amount" }, new object[] { msgId, targetName, amount });
            object result = InvokeEngine(engine, "AdminGrant", request);
            string outcome = Get(result, "Outcome").ToString();
            if (outcome == "UnknownUser")
            {
                SendConfiguredChat(profile, "admin-grant.unknown", new Dictionary<string, string> { ["target"] = targetName });
                return;
            }
            if (outcome == "AmbiguousUser")
            {
                SendConfiguredChat(profile, "admin-grant.ambiguous", new Dictionary<string, string> { ["target"] = targetName });
                return;
            }
            if (outcome != "Success") throw new InvalidOperationException("Unexpected admin grant outcome.");
            if ((bool)Get(result, "IsDuplicate")) return;
            SendConfiguredChat(profile, "admin-grant.success", new Dictionary<string, string>
            {
                ["target"] = (string)Get(result, "TargetDisplayName"),
                ["amount"] = ((int)Get(result, "Amount")).ToString(CultureInfo.InvariantCulture),
                ["free"] = ((long)Get(result, "FreeBalance")).ToString(CultureInfo.InvariantCulture),
                ["paid"] = ((long)Get(result, "PaidBalance")).ToString(CultureInfo.InvariantCulture),
                ["dailyCap"] = ((int)Get(result, "DailyCap")).ToString(CultureInfo.InvariantCulture),
                ["command"] = command
            });
            return;
        }
        bool block = HasConfiguredAlias(profile, "block", command);
        bool unblock = !block && HasConfiguredAlias(profile, "unblock", command);
        if (!block && !unblock) return;
        string operation = block ? "block" : "unblock";
        if (!HasAdminPermission(userId))
        {
            SendConfiguredChat(profile, operation + ".permission_denied", new Dictionary<string, string> { ["command"] = command });
            return;
        }
        if (tokens.Length != 2)
        {
            SendConfiguredChat(profile, operation + ".usage", new Dictionary<string, string> { ["command"] = command });
            return;
        }
        string target = tokens[1];
        if (target[0] == '@') target = target.Substring(1);
        if (string.IsNullOrWhiteSpace(target))
        {
            SendConfiguredChat(profile, operation + ".usage", new Dictionary<string, string> { ["command"] = command });
            return;
        }
        object blockRequest = NewDto("TipBot.UserTipBlockRequest",
            new string[] { "RequestId", "TwitchUserId", "TargetName", "Blocked" },
            new object[] { msgId, null, target, block });
        object blockResult = InvokeEngine(engine, "SetUserTipBlocked", blockRequest);
        string blockOutcome = Get(blockResult, "Outcome").ToString();
        if (blockOutcome == "UnknownUser")
        {
            SendConfiguredChat(profile, operation + ".unknown", new Dictionary<string, string> { ["target"] = target });
            return;
        }
        if (blockOutcome == "AmbiguousUser")
        {
            SendConfiguredChat(profile, operation + ".ambiguous", new Dictionary<string, string> { ["target"] = target });
            return;
        }
        if (blockOutcome != "Success") throw new InvalidOperationException("Unexpected user tip-block outcome.");
        if ((bool)Get(blockResult, "TipBlocked") != block)
            throw new InvalidOperationException("User tip-block result does not match the requested state.");
        if ((bool)Get(blockResult, "IsDuplicate")) return;
        SendConfiguredChat(profile, operation + ".success", new Dictionary<string, string>
        {
            ["target"] = (string)Get(blockResult, "TargetDisplayName"), ["command"] = command
        });
    }

    private static bool HasConfiguredAlias(object profile, string operation, string command)
    {
        foreach (object alias in (System.Collections.IEnumerable)Get(profile, "Aliases"))
        {
            if (!string.Equals((string)Get(alias, "Operation"), operation, StringComparison.Ordinal)) continue;
            foreach (string candidate in (System.Collections.IEnumerable)Get(alias, "Commands"))
                if (string.Equals(candidate, command, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private void SendConfiguredChat(object profile, string key, Dictionary<string, string> replacements)
    {
        foreach (object response in (System.Collections.IEnumerable)Get(profile, "Responses"))
        {
            if (!string.Equals((string)Get(response, "Key"), key, StringComparison.Ordinal)) continue;
            string text = (string)Get(response, "Text");
            if (replacements != null)
            {
                foreach (KeyValuePair<string, string> replacement in replacements)
                    text = text.Replace("{" + replacement.Key + "}", replacement.Value);
            }
            if (!string.IsNullOrEmpty(text)) SendChat(text);
            return;
        }
        throw new InvalidOperationException("Command response template is missing: " + key);
    }

    public bool TipCommand()
    {
        CPH.SetArgument("tipBotResponse", "");
        string displayName = null;
        try
        {
            string msgId, userId, login;
            if (!TryReadChatIdentity(out msgId, out userId, out login, out displayName))
            {
                SendChat("Не удалось выполнить !tip: событие Twitch не содержит нужных данных.");
                return false;
            }

            object result;
            return ProcessTip(msgId, userId, login, displayName, ReadChatColor(), false, out result);
        }
        catch (Exception ex)
        {
            LogFailure("tip command", ex);
            SendTipFailure(displayName);
            return false;
        }
    }

    public object HandleExtensionTip(object command)
    {
        string requestId = null;
        string displayName = null;
        try
        {
            requestId = ((string)Get(command, "RequestId")).Trim();
            string channelId = ((string)Get(command, "ChannelId")).Trim();
            string viewerId = ((string)Get(command, "ViewerId")).Trim();
            var info = CPH.TwitchGetUserInfoById(viewerId);
            if (info == null || string.IsNullOrWhiteSpace(info.UserLogin) || string.IsNullOrWhiteSpace(info.UserName))
                throw new InvalidOperationException("Twitch returned no trusted extension viewer identity. info="
                    + (info == null ? "null" : "login='" + info.UserLogin + "', name='" + info.UserName + "', id='" + info.UserId + "'"));
            if (!string.IsNullOrWhiteSpace(info.UserId)
                && !string.Equals(info.UserId.Trim(), viewerId, StringComparison.Ordinal))
                throw new InvalidOperationException("Twitch returned a mismatched extension viewer identity.");
            string login = info.UserLogin.Trim();
            displayName = info.UserName.Trim();

            object result;
            ProcessTip("extension:" + channelId + ":" + requestId, viewerId, login, displayName,
                null, true, out result);
            return NewExtensionResult(requestId, result);
        }
        catch (Exception ex)
        {
            LogFailure("extension tip", ex);
            SendExtensionChat(TipFailureMessage(displayName));
            return NewExtensionError(requestId);
        }
    }

    private bool ProcessTip(string eventId, string userId, string login, string displayName,
        string chatColor, bool directChat, out object result)
    {
        object engine = GetEngine();
        object ensure = NewDto("TipBot.EnsureUserRequest",
            new string[] { "TwitchUserId", "Login", "DisplayName", "ChatColor", "IsLive" },
            new object[] { userId, login, displayName, chatColor, IsObsStreaming() });
        InvokeEngine(engine, "EnsureUserAndDailyGrant", ensure);
        object request = NewDto("TipBot.TipRequest",
            new string[] { "EventId", "TwitchUserId", "ChatColor" }, new object[] { eventId, userId, chatColor });
        result = InvokeEngine(engine, "ConsumeTip", request);

        string outcome = Get(result, "Outcome").ToString();
        string response = TipResponseMessage(result, displayName);
        if (response != null)
        {
            if (directChat) SendExtensionChat(response);
            else SendChat(response);
        }
        if (outcome == "Paused" || outcome == "NoBalance" || outcome == "Blocked") return true;
        if (outcome != "Success") return false;

        // ConsumeTip has committed and closed its SQLite transaction before this network call.
        if (!(bool)Get(result, "IsDuplicate") && Get(result, "OutboxId") != null)
        {
            try { DispatchPending(engine, 100); }
            catch (Exception ex) { LogFailure("immediate outbox dispatch; retry remains persisted", ex); }
        }
        return true;
    }

    private static string TipResponseMessage(object result, string displayName)
    {
        string outcome = Get(result, "Outcome").ToString();
        if (outcome == "Blocked") return "ты типать не можешь";
        if (outcome == "Paused") return "@" + displayName + ": приём типов приостановлен.";
        if (outcome == "NoBalance")
        {
            return "@" + displayName + " Нет доступных типов. Ежедневные: "
                + ((long)Get(result, "FreeBalance")).ToString(CultureInfo.InvariantCulture) + "; платные: "
                + ((long)Get(result, "PaidBalance")).ToString(CultureInfo.InvariantCulture) + ".";
        }
        return outcome == "Success" ? null : TipFailureMessage(displayName);
    }

    private static string TipFailureMessage(string displayName)
    {
        return (string.IsNullOrWhiteSpace(displayName) ? "" : "@" + displayName + " ")
            + "Не удалось выполнить !tip. Попробуйте позже.";
    }

    private object NewExtensionResult(string requestId, object result)
    {
        string outcome = Get(result, "Outcome").ToString();
        string wireOutcome;
        switch (outcome)
        {
            case "Success": wireOutcome = "success"; break;
            case "NoBalance": wireOutcome = "no_balance"; break;
            case "Paused": wireOutcome = "paused"; break;
            case "Blocked": wireOutcome = "blocked"; break;
            case "UserNotFound": wireOutcome = "user_not_found"; break;
            default: return NewExtensionError(requestId);
        }
        object outboxId = Get(result, "OutboxId");
        return NewDto("TipBot.ExtensionTipResult",
            new string[] { "Type", "RequestId", "Outcome", "IsDuplicate", "FreeBalance", "PaidBalance",
                "SpentBalance", "OutboxId" },
            new object[] { "tip_result", requestId, wireOutcome, (bool)Get(result, "IsDuplicate"),
                ((long)Get(result, "FreeBalance")).ToString(CultureInfo.InvariantCulture),
                ((long)Get(result, "PaidBalance")).ToString(CultureInfo.InvariantCulture),
                Get(result, "SpentBalance").ToString().ToLowerInvariant(),
                outboxId == null ? "" : ((long)outboxId).ToString(CultureInfo.InvariantCulture) });
    }

    private object NewExtensionError(string requestId)
    {
        return NewDto("TipBot.ExtensionTipResult", new string[] { "Type", "RequestId", "Outcome" },
            new object[] { "tip_result", requestId ?? "", "error" });
    }

    public bool BalanceCommand()
    {
        CPH.SetArgument("tipBotResponse", "");
        string displayName = null;
        try
        {
            string msgId, userId, login;
            if (!TryReadChatIdentity(out msgId, out userId, out login, out displayName)) return false;
            object engine = GetEngine();
            object ensure = NewDto("TipBot.EnsureUserRequest",
                new string[] { "TwitchUserId", "Login", "DisplayName", "IsLive" },
                new object[] { userId, login, displayName, IsObsStreaming() });
            InvokeEngine(engine, "EnsureUserAndDailyGrant", ensure);
            object balance = InvokeEngine(engine, "GetBalances", userId);
            if (!(bool)Get(balance, "Exists"))
                throw new InvalidOperationException("User is missing immediately after EnsureUserAndDailyGrant.");
            SendChat("@" + displayName + ": "
                + ((long)Get(balance, "FreeBalance")).ToString(CultureInfo.InvariantCulture) + "/"
                + ((int)Get(balance, "DailyCap")).ToString(CultureInfo.InvariantCulture) + ", дополнительных: "
                + ((long)Get(balance, "PaidBalance")).ToString(CultureInfo.InvariantCulture));
            return true;
        }
        catch (Exception ex)
        {
            LogFailure("balance command", ex);
            SendChat("Не удалось получить баланс типов. Попробуйте позже.");
            return false;
        }
    }

    public bool AdminGrantCommand()
    {
        CPH.SetArgument("tipBotResponse", "");
        string displayName = null;
        try
        {
            string msgId, userId, login;
            if (!TryReadChatIdentity(out msgId, out userId, out login, out displayName))
            {
                SendChat("Не удалось выполнить !датьтипы: событие Twitch не содержит нужных данных.");
                return false;
            }

            if (!HasAdminPermission(userId))
            {
                SendChat("Команда !датьтипы доступна только стримеру и модераторам.");
                return false;
            }

            string targetName, amountToken;
            if (!TryParseAdminGrantInput(out targetName, out amountToken))
            {
                SendAdminGrantUsage();
                return false;
            }
            int amount;
            if (!int.TryParse(amountToken, NumberStyles.None, CultureInfo.InvariantCulture, out amount)
                || amount <= 0 || amount > MaxAdminGrantAmount)
            {
                SendAdminGrantUsage();
                return false;
            }
            if (targetName[0] == '@') targetName = targetName.Substring(1);
            if (string.IsNullOrWhiteSpace(targetName))
            {
                SendAdminGrantUsage();
                return false;
            }

            object request = NewDto("TipBot.AdminGrantRequest",
                new string[] { "EventId", "TargetName", "Amount" },
                new object[] { msgId, targetName, amount });
            object result = InvokeEngine(GetEngine(), "AdminGrant", request);
            string outcome = Get(result, "Outcome").ToString();
            if (outcome == "UnknownUser")
            {
                SendChat("Пользователь @" + targetName + " не найден в локальной базе TipBot. "
                    + "Сначала он должен написать сообщение в чат; запись не создана автоматически.");
                return true;
            }
            if (outcome == "AmbiguousUser")
            {
                SendChat("Имя @" + targetName + " неоднозначно в локальной базе TipBot; типы не начислены.");
                return true;
            }
            if (outcome != "Success")
                throw new InvalidOperationException("Unexpected admin grant outcome.");
            if ((bool)Get(result, "IsDuplicate")) return true;

            SendChat("@" + (string)Get(result, "TargetDisplayName") + ": начислено "
                + ((int)Get(result, "Amount")).ToString(CultureInfo.InvariantCulture)
                + " дополнительных типов. теперь "
                + ((long)Get(result, "FreeBalance")).ToString(CultureInfo.InvariantCulture) + "/"
                + ((int)Get(result, "DailyCap")).ToString(CultureInfo.InvariantCulture) + " + "
                + ((long)Get(result, "PaidBalance")).ToString(CultureInfo.InvariantCulture) + " типов");
            return true;
        }
        catch (Exception ex)
        {
            LogFailure("admin grant command", ex);
            SendChat("Не удалось выполнить !датьтипы. Попробуйте позже.");
            return false;
        }
    }

    public bool BlockTipsCommand()
    {
        return SetUserTipBlockedCommand(true);
    }

    public bool UnblockTipsCommand()
    {
        return SetUserTipBlockedCommand(false);
    }

    private bool SetUserTipBlockedCommand(bool blocked)
    {
        string commandName = blocked ? "!остудить" : "!помиловать";
        CPH.SetArgument("tipBotResponse", "");
        try
        {
            string msgId, userId, login, displayName;
            if (!TryReadChatIdentity(out msgId, out userId, out login, out displayName))
            {
                SendChat("Не удалось выполнить " + commandName + ": событие Twitch не содержит нужных данных.");
                return false;
            }
            if (!HasAdminPermission(userId))
            {
                SendChat("Команда " + commandName + " доступна только стримеру и модераторам.");
                return false;
            }

            string targetName;
            if (!TryParseUserTipBlockInput(commandName, out targetName))
            {
                SendChat("Использование: " + commandName + " имя_пользователя.");
                return false;
            }
            if (targetName[0] == '@') targetName = targetName.Substring(1);
            if (string.IsNullOrWhiteSpace(targetName))
            {
                SendChat("Использование: " + commandName + " имя_пользователя.");
                return false;
            }

            object request = NewDto("TipBot.UserTipBlockRequest",
                new string[] { "RequestId", "TwitchUserId", "TargetName", "Blocked" },
                new object[] { msgId, null, targetName, blocked });
            object result = InvokeEngine(GetEngine(), "SetUserTipBlocked", request);
            string outcome = Get(result, "Outcome").ToString();
            if (outcome == "UnknownUser")
            {
                SendChat("Пользователь @" + targetName + " не найден в локальной базе TipBot. "
                    + "Сначала он должен написать сообщение в чат; запись не создана автоматически.");
                return true;
            }
            if (outcome == "AmbiguousUser")
            {
                SendChat("Имя @" + targetName + " неоднозначно в локальной базе TipBot; "
                    + "состояние блокировки типов не изменено.");
                return true;
            }
            if (outcome != "Success")
                throw new InvalidOperationException("Unexpected user tip-block outcome.");
            if ((bool)Get(result, "TipBlocked") != blocked)
                throw new InvalidOperationException("User tip-block result does not match the requested state.");
            if ((bool)Get(result, "IsDuplicate")) return true;

            SendChat("@" + (string)Get(result, "TargetDisplayName")
                + (blocked ? ": типы заблокированы." : ": типы разблокированы."));
            return true;
        }
        catch (Exception ex)
        {
            LogFailure("user tip-block command", ex);
            SendChat("Не удалось выполнить " + commandName + ". Попробуйте позже.");
            return false;
        }
    }

    public bool ProcessDonation()
    {
        string donationId = null;
        try
        {
            string createdAt, donorName, donationType, originalAmount, currency, convertedAmount;
            if (!TryRequiredArg("daId", false, out donationId)
                || !TryRequiredArg("daCreatedAt", true, out createdAt)
                || !TryRequiredArg("daUsername", false, out donorName)
                || !TryRequiredArg("daType", false, out donationType)
                || !TryRequiredArg("daAmount", false, out originalAmount)
                || !TryRequiredArg("daCurrency", false, out currency)
                || !TryRequiredArg("daAmountConverted", false, out convertedAmount)) return false;

            if (string.Equals(donationType, "audio", StringComparison.OrdinalIgnoreCase))
            {
                CPH.LogDebug("TipBot ignored an audio donation; only text donations can credit types.");
                return true;
            }
            if (!string.Equals(donationType, "text", StringComparison.OrdinalIgnoreCase))
            {
                CPH.LogWarn("TipBot skipped donation " + donationId + ": unsupported daType.");
                return false;
            }

            string message;
            if (!TryRequiredArg("daMessage", true, out message)) return false;
            decimal amountRub;
            if (!TryParseConvertedAmount(convertedAmount, out amountRub))
            {
                CPH.LogWarn("TipBot skipped donation " + donationId
                    + ": daAmountConverted is not a strict invariant decimal.");
                return false;
            }
            if (amountRub < 0)
            {
                CPH.LogWarn("TipBot skipped donation " + donationId + ": negative converted amount.");
                return false;
            }

            object engine = GetEngine();
            object request = NewDto("TipBot.DonationRequest",
                new string[] { "DonationAlertsId", "DonorName", "AmountRub", "Message", "CreatedUtc" },
                new object[] { donationId, donorName, amountRub, message, createdAt });
            InvokeEngine(engine, "ProcessDonation", request);
            return true;
        }
        catch (Exception ex)
        {
            return LogFailure("donation processing", ex);
        }
    }

    public bool RetryOutbox()
    {
        try
        {
            object engine = GetEngine();
            try { UpdateAvatarSession(engine); }
            catch (Exception ex) { LogFailure("avatar stream-session detection", ex); }
            DispatchPending(engine, 100);
            return true;
        }
        catch (Exception ex)
        {
            return LogFailure("scheduled outbox retry", ex);
        }
    }

    public bool Startup()
    {
        object engine;
        try { engine = GetEngine(); }
        catch (Exception ex) { return LogFailure("startup initialization; check deployed DLLs and settings.json", ex); }

        try
        {
            var bot = CPH.TwitchGetBot();
            if (bot == null)
                CPH.LogWarn("TipBot Twitch diagnostic: bot-ready=false; bot-only sends exit before Helix");
            else
                CPH.LogInfo("TipBot Twitch diagnostic: bot-ready=true; login=" + bot.UserLogin);
        }
        catch (Exception ex)
        {
            CPH.LogWarn("TipBot Twitch diagnostic failed (" + ex.GetType().Name + ").");
        }

        try
        {
            object overlay = GetOverlayService(engine);
            Invoke(overlay, "Start", new object[0]);
            CPH.LogInfo("TipBot local overlay: " + Get(overlay, "BaseUrl") + "overlay");
        }
        catch (Exception ex) { return LogFailure("local overlay startup", ex); }

        try { StartExtensionBridge(); }
        catch (Exception ex) { LogFailure("extension bridge startup; existing recovery remains available", ex); }

        CPH.LogInfo("TipBot initialized from AppDomain-derived app/runtime roots. Starting persisted outbox recovery.");
        try { DispatchPending(engine, 100); }
        catch (Exception ex) { LogFailure("startup outbox recovery; scheduled retry remains available", ex); }
        return true;
    }

    public bool OnlineBackup()
    {
        try
        {
            object result = InvokeEngine(GetEngine(), "Backup", BackupDirectory, 10);
            if (!(bool)Get(result, "IntegrityCheckPassed"))
                throw new InvalidOperationException("Backup integrity check did not pass.");
            CPH.LogInfo("TipBot online SQLite backup completed and passed integrity checks. Deleted old backups: "
                + ((int)Get(result, "DeletedBackups")).ToString(CultureInfo.InvariantCulture) + ".");
            return true;
        }
        catch (Exception ex)
        {
            return LogFailure("online backup; check " + BackupDirectory + " and disk space", ex);
        }
    }

    private static string ResolveAppRoot()
    {
        string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
        if (string.IsNullOrWhiteSpace(baseDirectory))
            throw new InvalidOperationException("The host AppDomain has no application base directory.");
        string fullPath = Path.GetFullPath(baseDirectory.Trim());
        string root = Path.GetPathRoot(fullPath);
        if (string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase)) return fullPath;
        return fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string ResolveInstallRoot(string appRoot)
    {
        DirectoryInfo parent = Directory.GetParent(appRoot);
        if (parent == null) throw new InvalidOperationException("The host app directory has no install-root parent.");
        return parent.FullName;
    }

    private static Type GetEngineType()
    {
        lock (EngineLock)
        {
            if (!_lifecycleRegistered)
            {
                AppDomain.CurrentDomain.DomainUnload += delegate { ShutdownExtensionBridge(); ShutdownOverlay(); };
                AppDomain.CurrentDomain.ProcessExit += delegate { ShutdownExtensionBridge(); ShutdownOverlay(); };
                _lifecycleRegistered = true;
            }
            if (_engineType != null) return _engineType;
            EnsureNativeSqliteLoaded();
            // The order is intentional: the managed SQLite provider must already be
            // loadable before TipBot.dll is loaded in this named method's AppDomain.
            Assembly.LoadFrom(ManagedSqlitePath);
            Assembly tipBotAssembly = Assembly.LoadFrom(TipBotAssemblyPath);
            _engineType = tipBotAssembly.GetType("TipBot.TipBotEngine", true);
            return _engineType;
        }
    }

    private static object GetEngine()
    {
        lock (EngineLock)
        {
            if (_engine != null) return _engine;
            Type engineType = GetEngineType();
            Directory.CreateDirectory(Path.Combine(RuntimeRoot, "data"));
            Directory.CreateDirectory(BackupDirectory);
            Type configurationType = engineType.Assembly.GetType("TipBot.TipBotConfiguration", true);
            object settings = InvokeStatic(configurationType, "Load", ConfigPath);
            _streamerName = (string)Get(settings, "StreamerName");
            object engine = Activator.CreateInstance(engineType,
                new object[] { DatabasePath, settings, null, null });
            _engine = engine;
            return _engine;
        }
    }

    private static void EnsureNativeSqliteLoaded()
    {
        if (_nativeSqlite != IntPtr.Zero) return;
        if (!File.Exists(NativeSqlitePath))
            throw new FileNotFoundException("Deploy the native SQLite library to the TipBot bin directory.", NativeSqlitePath);
        IntPtr handle = LoadLibrary(NativeSqlitePath);
        if (handle == IntPtr.Zero)
            throw new InvalidOperationException("LoadLibrary failed for e_sqlite3.dll; Win32 error "
                + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture) + ".");
        _nativeSqlite = handle;
    }

    private static object NewDto(string fullTypeName, string[] propertyNames, object[] values)
    {
        if (propertyNames.Length != values.Length) throw new ArgumentException("DTO property/value count mismatch.");
        Type type = GetEngineType().Assembly.GetType(fullTypeName, true);
        object instance = Activator.CreateInstance(type);
        for (int i = 0; i < propertyNames.Length; i++)
        {
            PropertyInfo property = type.GetProperty(propertyNames[i], BindingFlags.Public | BindingFlags.Instance);
            if (property == null) throw new MissingMemberException(type.FullName, propertyNames[i]);
            property.SetValue(instance, values[i], null);
        }
        return instance;
    }

    private static object InvokeEngine(object engine, string methodName, params object[] arguments)
    {
        return Invoke(engine, methodName, arguments);
    }

    private static object InvokeStatic(Type type, string methodName, params object[] arguments)
    {
        MethodInfo method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
        if (method == null) throw new MissingMethodException(type.FullName, methodName);
        return InvokeUnwrapped(method, null, arguments);
    }

    private static object Invoke(object target, string methodName, object[] arguments)
    {
        Type type = target.GetType();
        MethodInfo method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance);
        if (method == null) throw new MissingMethodException(type.FullName, methodName);
        return InvokeUnwrapped(method, target, arguments);
    }

    private static object InvokeUnwrapped(MethodInfo method, object target, object[] arguments)
    {
        try { return method.Invoke(target, arguments); }
        catch (TargetInvocationException ex)
        {
            if (ex.InnerException == null) throw;
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static object Get(object instance, string propertyName)
    {
        PropertyInfo property = instance.GetType().GetProperty(propertyName,
            BindingFlags.Public | BindingFlags.Instance);
        if (property == null) throw new MissingMemberException(instance.GetType().FullName, propertyName);
        return property.GetValue(instance, null);
    }

    private static bool TryParseConvertedAmount(string value, out decimal amount)
    {
        object[] arguments = new object[] { value, null };
        bool parsed = (bool)InvokeStatic(GetEngineType(), "TryParseConvertedAmount", arguments);
        amount = arguments[1] == null ? decimal.Zero : (decimal)arguments[1];
        return parsed;
    }

    private void TryRefreshOverlay()
    {
        lock (EngineLock)
        {
            if (_overlayRefreshCompleted) return;
            try
            {
                if (!IsObsConnected()) return;
                string response = SendObsRaw("PressInputPropertiesButton",
                    "{\"inputName\":\"Типы\",\"propertyName\":\"refreshnocache\"}");
                if (string.IsNullOrWhiteSpace(response)) return;
                _overlayRefreshCompleted = true;
                CPH.LogInfo("TipBot OBS browser source refresh requested for Типы.");
            }
            catch (Exception ex)
            {
                CPH.LogWarn("TipBot OBS browser source refresh failed (" + ex.GetType().Name + ").");
            }
        }
    }

    private void DispatchPending(object engine, int limit)
    {
        TryRefreshOverlay();
        // Claim immediately before each send. A process crash therefore consumes
        // an attempt only for the in-flight item, never for the rest of a batch.
        for (int i = 0; i < limit; i++)
        {
            object request = NewDto("TipBot.OutboxClaimRequest",
                new string[] { "Limit", "LeaseDuration" },
                new object[] { 1, TimeSpan.FromMinutes(15) });
            object batch = InvokeEngine(engine, "ClaimOutbox", request);
            IList items = (IList)Get(batch, "Items");
            if (items.Count == 0) break;
            DispatchOne(engine, items[0]);
        }
    }

    private void DispatchOne(object engine, object item)
    {
        object claimToken = Get(item, "ClaimToken");
        long outboxId = (long)Get(item, "OutboxId");
        if (claimToken == null)
        {
            CPH.LogError("TipBot outbox item " + outboxId.ToString(CultureInfo.InvariantCulture)
                + " has no claim token; it was not enqueued.");
            return;
        }
        if (!string.Equals((string)Get(item, "Kind"), "tip", StringComparison.Ordinal))
        {
            InvokeEngine(engine, "DeadLetterOutbox", outboxId, (Guid)claimToken, "Unsupported outbox kind.");
            return;
        }

        try
        {
            object overlay = GetOverlayService(engine);
            Invoke(overlay, "Start", new object[0]);
            bool accepted = (bool)Invoke(overlay, "Enqueue", new object[] { item, _streamerName });
            if (!accepted)
            {
                RetryOrDeadLetter(engine, item, "Local overlay rejected the claimed item.");
                return;
            }
            // Deliberately no AckOutbox here. LocalOverlayService retains the original
            // claim token and acknowledges only browser /complete after the exit animation.
        }
        catch (Exception ex)
        {
            CPH.LogWarn("TipBot local overlay enqueue failed with " + ex.GetType().Name
                + "; the persisted item will be retried without logging request data.");
            RetryOrDeadLetter(engine, item, "Local overlay enqueue threw an exception.");
        }
    }

    private void StartExtensionBridge()
    {
        lock (EngineLock)
        {
            if (_extensionBridge != null || !File.Exists(ExtensionConfigPath)) return;
            var file = new FileInfo(ExtensionConfigPath);
            if (file.Length > 16 * 1024) throw new InvalidDataException("Extension local configuration is too large.");
            Type configurationType = GetEngineType().Assembly.GetType("TipBot.ExtensionConfiguration", true);
            object settings = InvokeStatic(configurationType, "Load",
                new object[] { ExtensionConfigPath });
            if (settings == null || !(bool)Get(settings, "enabled")) return;

            var endpoint = new Uri((string)Get(settings, "ebsUrl"), UriKind.Absolute);
            Type type = GetEngineType().Assembly.GetType("TipBot.ExtensionBridge", true);
            var handler = new Func<object, object>(HandleExtensionTip);
            var log = new Action<string>(LogExtensionBridgeFailure);
            var obsConnected = new Func<bool>(IsObsConnected);
            var obsRaw = new Func<string, string, string>(SendObsRaw);
            object bridge = Activator.CreateInstance(type, new object[] {
                endpoint, (string)Get(settings, "channelId"), (string)Get(settings, "channelToken"),
                handler, log, obsConnected, obsRaw });
            Invoke(bridge, "Start", new object[0]);
            _extensionBridge = bridge;
        }
    }

    private void LogExtensionBridgeFailure(string message)
    {
        CPH.LogWarn(message);
    }

    private static void ShutdownExtensionBridge()
    {
        object bridge;
        lock (EngineLock)
        {
            bridge = _extensionBridge;
            _extensionBridge = null;
        }
        if (bridge == null) return;
        try { Invoke(bridge, "Dispose", new object[0]); }
        catch { }
    }

    private object GetOverlayService(object engine)
    {
        lock (EngineLock)
        {
            if (_overlayService != null) return _overlayService;
            Type type = GetEngineType().Assembly.GetType("TipBot.LocalOverlayService", true);
            Func<string, string, string> resolver = ResolveAvatarUrl;
            _overlayService = Activator.CreateInstance(type,
                new object[] { engine, RuntimeRoot, AvatarCacheDirectory, resolver, OverlayPort, UpdaterExePath });
            return _overlayService;
        }
    }

    private static void ShutdownOverlay()
    {
        lock (EngineLock)
        {
            if (_overlayService == null) return;
            try { Invoke(_overlayService, "Dispose", new object[0]); }
            catch { }
            _overlayService = null;
        }
    }

    private string ResolveAvatarUrl(string userId, string login)
    {
        try
        {
            var info = CPH.TwitchGetExtendedUserInfoById(userId);
            if (info != null && !string.IsNullOrWhiteSpace(info.ProfileImageUrl)) return info.ProfileImageUrl;
        }
        catch (Exception ex)
        {
            CPH.LogWarn("TipBot avatar ID lookup failed (" + ex.GetType().Name + "); trying login fallback.");
        }
        if (!string.IsNullOrWhiteSpace(login))
        {
            try
            {
                var info = CPH.TwitchGetExtendedUserInfoByLogin(login);
                if (info != null && !string.IsNullOrWhiteSpace(info.ProfileImageUrl)) return info.ProfileImageUrl;
            }
            catch (Exception ex)
            {
                CPH.LogWarn("TipBot avatar login lookup failed (" + ex.GetType().Name + "); using the local fallback icon.");
            }
        }
        return null;
    }

    private void RetryOrDeadLetter(object engine, object item, string error)
    {
        Guid token = (Guid)Get(item, "ClaimToken");
        long outboxId = (long)Get(item, "OutboxId");
        int attempts = (int)Get(item, "Attempts");
        object operation;
        if (attempts >= MaxOutboxAttempts)
        {
            operation = InvokeEngine(engine, "DeadLetterOutbox", outboxId, token, error);
            CPH.LogError("TipBot dead-lettered outbox item " + outboxId.ToString(CultureInfo.InvariantCulture)
                + " after " + attempts.ToString(CultureInfo.InvariantCulture)
                + " failed attempts. Check local overlay startup/assets and loopback availability.");
        }
        else
        {
            double seconds = Math.Min(300, 30 * Math.Pow(2, attempts - 1));
            operation = InvokeEngine(engine, "RetryOutbox", outboxId, token, error, TimeSpan.FromSeconds(seconds));
            CPH.LogWarn("TipBot scheduled outbox item " + outboxId.ToString(CultureInfo.InvariantCulture)
                + " for retry " + attempts.ToString(CultureInfo.InvariantCulture) + "/"
                + MaxOutboxAttempts.ToString(CultureInfo.InvariantCulture) + ".");
        }
        if (!(bool)Get(operation, "Success"))
            CPH.LogError("TipBot outbox retry/dead-letter update failed: " + Get(operation, "Status") + ".");
    }

    private static string StableExternalId(object item)
    {
        using (SHA256 sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes("tip\0" + (string)Get(item, "EventKey")));
            return "tip-" + BitConverter.ToString(hash, 0, 14).Replace("-", "").ToLowerInvariant();
        }
    }

    private string ReadChatColor()
    {
        object raw;
        if (!TryGetRawArg("color", out raw)) return null;
        string value = raw as string;
        if (value == null) return null;
        value = value.Trim();
        if (value.Length != 7 || value[0] != '#') return null;
        for (int i = 1; i < value.Length; i++)
        {
            char c = value[i];
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                return null;
        }
        return value.ToUpperInvariant();
    }

    private bool TryReadChatIdentity(out string msgId, out string userId, out string login, out string displayName)
    {
        msgId = userId = login = displayName = null;
        if (!TryRequiredArg("msgId", false, out msgId)
            || !TryRequiredArg("userId", false, out userId)
            || !TryRequiredArg("userName", false, out login)
            || !TryRequiredArg("user", false, out displayName)) return false;
        msgId = msgId.Trim();
        userId = userId.Trim();
        login = login.Trim();
        displayName = displayName.Trim();
        return true;
    }

    private bool TryRequiredArg(string name, bool allowEmpty, out string value)
    {
        if (!CPH.TryGetArg<string>(name, out value) || (!allowEmpty && string.IsNullOrWhiteSpace(value)))
        {
            CPH.LogWarn("TipBot event is missing required argument '" + name + "'.");
            return false;
        }
        return true;
    }

    private void UpdateAvatarSession(object engine)
    {
        bool streaming;
        try { streaming = CPH.ObsIsStreaming(0); }
        catch { return; } // An OBS read failure must not reset the persisted session.

        object session = InvokeEngine(engine, "GetAvatarSession", new object[0]);
        bool active = (bool)Get(session, "Active");
        if (streaming && !active) InvokeEngine(engine, "StartAvatarSession", new object[0]);
        else if (!streaming && active) InvokeEngine(engine, "EndAvatarSession", new object[0]);
    }

    private bool IsObsStreaming()
    {
        try { return CPH.ObsIsStreaming(0); }
        catch (Exception ex)
        {
            CPH.LogWarn("TipBot could not read OBS streaming status (" + ex.GetType().Name
                + "); treating this event as offline. Check OBS connection 0.");
            return false;
        }
    }

    private bool IsObsConnected()
    {
        return CPH.ObsIsConnected(0);
    }

    private string SendObsRaw(string requestType, string data)
    {
        return CPH.ObsSendRaw(requestType, data, 0);
    }

    private bool HasAdminPermission(string userId)
    {
        int role;
        bool hasRole = TryReadRole(out role);
        bool isBroadcaster = IsTrueArg("isBroadcaster")
            || (hasRole && role == 4) || IsMatchingBroadcaster(userId);
        bool isModerator = IsTrueArg("isModerator") || (hasRole && role == 3);
        if (isBroadcaster || isModerator) return true;

        // Diagnostic shapes only: never log IDs, names, message text, or raw argument values.
        CPH.LogWarn("TipBot admin grant denied; "
            + "role=" + ArgShape("role") + ",normalized="
            + (hasRole ? role.ToString(CultureInfo.InvariantCulture) : "invalid")
            + "; isBroadcaster=" + ArgShape("isBroadcaster")
            + "; isModerator=" + ArgShape("isModerator")
            + "; userId=" + ArgShape("userId")
            + "; broadcastUserId=" + ArgShape("broadcastUserId") + ".");
        return false;
    }

    private bool TryReadRole(out int role)
    {
        object value;
        if (!TryGetRawArg("role", out value) || value == null)
        {
            role = 0;
            return false;
        }
        if (value is int)
        {
            role = (int)value;
            return true;
        }
        string text = value as string;
        role = 0;
        return text != null && int.TryParse(text.Trim(), NumberStyles.None,
            CultureInfo.InvariantCulture, out role);
    }

    private bool IsTrueArg(string name)
    {
        object value;
        if (!TryGetRawArg(name, out value) || value == null) return false;
        if (value is bool) return (bool)value;
        string text = value as string;
        bool parsed;
        return text != null && bool.TryParse(text.Trim(), out parsed) && parsed;
    }

    private bool IsMatchingBroadcaster(string userId)
    {
        object value;
        if (!TryGetRawArg("broadcastUserId", out value)) return false;
        string broadcastUserId = value as string;
        return !string.IsNullOrWhiteSpace(userId) && !string.IsNullOrWhiteSpace(broadcastUserId)
            && string.Equals(userId.Trim(), broadcastUserId.Trim(), StringComparison.Ordinal);
    }

    private bool TryGetRawArg(string name, out object value)
    {
        value = null;
        return args != null && args.TryGetValue(name, out value);
    }

    private string ArgShape(string name)
    {
        object value;
        if (!TryGetRawArg(name, out value)) return "missing";
        return value == null ? "present/null" : "present/" + value.GetType().Name;
    }

    private bool TryParseAdminGrantInput(out string targetName, out string amountToken)
    {
        targetName = amountToken = null;
        string fullMessage;
        string[] tokens;
        if (CPH.TryGetArg<string>("message", out fullMessage) && !string.IsNullOrWhiteSpace(fullMessage))
        {
            tokens = fullMessage.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length != 3
                || !string.Equals(tokens[0], "!датьтипы", StringComparison.OrdinalIgnoreCase)) return false;
            targetName = tokens[1];
            amountToken = tokens[2];
            return true;
        }

        string rawInput;
        if (!CPH.TryGetArg<string>("rawInput", out rawInput) || string.IsNullOrWhiteSpace(rawInput))
        {
            CPH.LogWarn("TipBot admin grant event is missing documented rawInput/message arguments.");
            return false;
        }
        // Depending on the host path, rawInput can be Start-adjusted or the full command.
        tokens = rawInput.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        int offset;
        if (tokens.Length == 2)
            offset = 0;
        else if (tokens.Length == 3
                 && string.Equals(tokens[0], "!датьтипы", StringComparison.OrdinalIgnoreCase))
            offset = 1;
        else
            return false;
        targetName = tokens[offset];
        amountToken = tokens[offset + 1];
        return true;
    }

    private bool TryParseUserTipBlockInput(string commandName, out string targetName)
    {
        targetName = null;
        string fullMessage;
        string[] tokens;
        if (CPH.TryGetArg<string>("message", out fullMessage) && !string.IsNullOrWhiteSpace(fullMessage))
        {
            tokens = fullMessage.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length != 2
                || !string.Equals(tokens[0], commandName, StringComparison.OrdinalIgnoreCase)) return false;
            targetName = tokens[1];
            return true;
        }

        string rawInput;
        if (!CPH.TryGetArg<string>("rawInput", out rawInput) || string.IsNullOrWhiteSpace(rawInput))
        {
            CPH.LogWarn("TipBot user tip-block event is missing documented rawInput/message arguments.");
            return false;
        }
        // rawInput is either Start-adjusted (target only) or the complete command.
        tokens = rawInput.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 1)
        {
            if (tokens[0][0] == '!') return false;
            targetName = tokens[0];
        }
        else if (tokens.Length == 2
                 && string.Equals(tokens[0], commandName, StringComparison.OrdinalIgnoreCase))
            targetName = tokens[1];
        else
            return false;
        return true;
    }

    private void SendAdminGrantUsage()
    {
        SendChat("Использование: !датьтипы имя_пользователя x; x — целое число от 1 до 1000000.");
    }

    private void SendTipFailure(string displayName)
    {
        SendChat(TipFailureMessage(displayName));
    }

    private void SendExtensionChat(string message)
    {
        try { CPH.SendMessage(message, true, false); }
        catch (Exception ex)
        {
            CPH.LogError("TipBot extension chat response failed (" + ex.GetType().Name + ").");
        }
    }

    private void SendChat(string message)
    {
        try
        {
            var bot = CPH.TwitchGetBot();
            if (bot == null)
                CPH.LogInfo("TipBot response diagnostic: bot-ready=false");
            else
                CPH.LogInfo("TipBot response diagnostic: bot-ready=true; login=" + bot.UserLogin);
        }
        catch (Exception ex)
        {
            CPH.LogInfo("TipBot response diagnostic: bot-ready=false; diagnostic=" + ex.GetType().Name);
        }
        try
        {
            var broadcaster = CPH.TwitchGetBroadcaster();
            if (broadcaster == null)
                CPH.LogInfo("TipBot response diagnostic: broadcaster-ready=false");
            else
                CPH.LogInfo("TipBot response diagnostic: broadcaster-ready=true; login=" + broadcaster.UserLogin);
        }
        catch (Exception ex)
        {
            CPH.LogInfo("TipBot response diagnostic: broadcaster-ready=false; diagnostic=" + ex.GetType().Name);
        }
        CPH.SetArgument("tipBotResponse", message);
    }

    private bool LogFailure(string operation, Exception ex)
    {
        while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
        CPH.LogError("TipBot " + operation + " failed (" + ex.GetType().Name
            + "). Check host deployment/configuration; sensitive event data was not logged.");
        return false;
    }

    private sealed class ExtensionLocalSettings
    {
        // Lowercase POCO names are the versioned local JSON field names.
        public bool enabled { get; set; }
        public string ebsUrl { get; set; }
        public string channelId { get; set; }
        public string channelToken { get; set; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string lpFileName);
}
