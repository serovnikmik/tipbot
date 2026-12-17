using System;
using System.Collections.Generic;

// Runtime smoke stubs only. Every host operation is local and recorded; there
// are no Twitch, OBS, DonationAlerts, HTTP, or other network implementations.
public class TwitchUserInfo
{
    public string UserId { get; set; }
    public string UserLogin { get; set; }
    public string UserName { get; set; }
}

public sealed class TwitchUserInfoEx : TwitchUserInfo
{
    public string UserId { get; set; }
    public string UserLogin { get; set; }
    public string UserName { get; set; }
    public string ProfileImageUrl { get; set; }
}

public sealed class CPHHost
{
    public static readonly Dictionary<string, object> Args = new Dictionary<string, object>(StringComparer.Ordinal);
    public static readonly List<string> Messages = new List<string>();
    public static readonly List<string> DirectMessages = new List<string>();
    public static readonly List<string> Logs = new List<string>();
    public static readonly List<string> AlertExternalIds = new List<string>();
    public static readonly List<string> AlertHeaders = new List<string>();
    public static readonly List<string> ExecutedMethods = new List<string>();
    public static readonly List<string> ObsRawCalls = new List<string>();
    public static bool IsStreaming = true;
    public static bool ObsConnected;
    public static Func<string, string, string> ObsRawHandler;
    public static bool AcceptCustomAlert = true;
    public static int BotReadCount;
    public static int BroadcasterReadCount;
    public static int NonemptyResponseCount;
    public static TwitchUserInfo Bot;
    public static TwitchUserInfo Broadcaster;
    public static TwitchUserInfoEx ExtendedUser;
    public static Exception BotError;

    public static void Reset()
    {
        Args.Clear();
        Messages.Clear();
        DirectMessages.Clear();
        Logs.Clear();
        AlertExternalIds.Clear();
        AlertHeaders.Clear();
        ExecutedMethods.Clear();
        ObsRawCalls.Clear();
        IsStreaming = true;
        ObsConnected = false;
        ObsRawHandler = null;
        AcceptCustomAlert = true;
        BotReadCount = 0;
        BroadcasterReadCount = 0;
        NonemptyResponseCount = 0;
        Bot = new TwitchUserInfo { UserLogin = "smoke_bot" };
        Broadcaster = new TwitchUserInfo { UserLogin = "smoke_broadcaster" };
        BotError = null;
        ExtendedUser = null;
    }

    public static void SetIdentity(string eventId)
    {
        SetChatUser(eventId, "123456789", "smoke_user", "Smoke_User");
    }

    public static void SetChatUser(string eventId, string userId, string login, string displayName)
    {
        Args.Clear();
        Args["msgId"] = eventId;
        Args["userId"] = userId;
        Args["userName"] = login;
        Args["user"] = displayName;
    }

    public static void SetAdminCommand(string eventId, object role, object isModerator,
        string rawInput, string fullMessage = null)
    {
        SetIdentity(eventId);
        if (role != null) Args["role"] = role;
        if (isModerator != null) Args["isModerator"] = isModerator;
        if (rawInput != null) Args["rawInput"] = rawInput;
        if (fullMessage != null) Args["message"] = fullMessage;
    }

    public void LogWarn(string message) { Logs.Add("WARN: " + message); }
    public void LogError(string message) { Logs.Add("ERROR: " + message); }
    public void LogInfo(string message) { Logs.Add("INFO: " + message); }
    public void LogDebug(string message) { Logs.Add("DEBUG: " + message); }
    public void SendMessage(string message, bool useBot = true, bool fallback = true)
    {
        if (!useBot || fallback) throw new InvalidOperationException("Extension direct chat must use bot without fallback.");
        DirectMessages.Add(message);
    }
    public TwitchUserInfo TwitchGetBot()
    {
        BotReadCount++;
        if (BotError != null) throw BotError;
        return Bot;
    }
    public TwitchUserInfo TwitchGetBroadcaster()
    {
        BroadcasterReadCount++;
        return Broadcaster;
    }
    public TwitchUserInfo TwitchGetUserInfoById(string userId)
    {
        if (ExtendedUser == null) return null;
        return new TwitchUserInfo
        {
            UserId = userId,
            UserLogin = "trusted_extension_login",
            UserName = "Trusted_Extension_Name"
        };
    }
    public TwitchUserInfoEx TwitchGetExtendedUserInfoById(string userId) { return ExtendedUser; }
    public TwitchUserInfoEx TwitchGetExtendedUserInfoByLogin(string login) { return ExtendedUser; }
    public static bool DispatchNativeResponse()
    {
        object value;
        if (!Args.TryGetValue("tipBotResponse", out value)) return false;
        string message = value as string;
        if (string.IsNullOrWhiteSpace(message)) return false;
        // Local model of the imported native If(Is Null or Empty) -> Break guard,
        // followed by Twitch Send Message type 10. No network implementation exists.
        Messages.Add(message);
        return true;
    }
    public bool ObsIsStreaming(int connection = 0)
    {
        if (connection != 0) throw new ArgumentOutOfRangeException("connection");
        return IsStreaming;
    }
    public bool ObsIsConnected(int connection = 0)
    {
        if (connection != 0) throw new ArgumentOutOfRangeException("connection");
        return ObsConnected;
    }
    public string ObsSendRaw(string requestType, string data, int connection = 0)
    {
        if (connection != 0) throw new ArgumentOutOfRangeException("connection");
        ObsRawCalls.Add(requestType + "|" + data);
        return ObsRawHandler == null ? "{}" : ObsRawHandler(requestType, data);
    }
    public bool TryGetArg<T>(string name, out T value)
    {
        object found;
        if (Args.TryGetValue(name, out found) && found is T)
        {
            value = (T)found;
            return true;
        }
        value = default(T);
        return false;
    }
    public void SetGlobalVar(string name, object value, bool persisted = false) { }
    public T GetGlobalVar<T>(string name, bool persisted = false) { return default(T); }
    public void SetArgument(string name, object value)
    {
        Args[name] = value;
        if (name == "tipBotResponse" && !string.IsNullOrEmpty(value as string)) NonemptyResponseCount++;
        if (name == "daAlertExternalId") AlertExternalIds.Add((string)value);
        if (name == "daAlertHeader") AlertHeaders.Add((string)value);
    }
    public bool RegisterCustomTrigger(string name, string code, string[] categories) { return true; }
    public void TriggerCodeEvent(string code, Dictionary<string, object> arguments = null) { }
    public bool ExecuteMethod(string name, string method)
    {
        if (name != "DonationAlert Method Collection" || method != "SendCustomAlert")
            throw new InvalidOperationException("Unexpected smoke host method dispatch.");
        ExecutedMethods.Add(name + "." + method);
        return AcceptCustomAlert;
    }
}

public class CPHHostBase
{
    public CPHHost CPH = new CPHHost();
    public Dictionary<string, object> args { get { return CPHHost.Args; } }
}
