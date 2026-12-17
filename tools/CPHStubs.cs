// Compile-only Streamer.bot host surface. No runtime behavior or credentials.
using System;
using System.Collections.Generic;

public sealed class TwitchUserInfo
{
    public string UserId { get; set; }
    public string UserLogin { get; set; }
    public string UserName { get; set; }
}

public sealed class TwitchUserInfoEx
{
    public string UserId { get; set; }
    public string UserLogin { get; set; }
    public string UserName { get; set; }
    public string ProfileImageUrl { get; set; }
}

public interface IInlineInvokeProxy
{
    void LogWarn(string message);
    void LogDebug(string message);
}

public class CPHHost : IInlineInvokeProxy
{
    public void LogWarn(string message) { }
    public void LogError(string message) { }
    public void LogInfo(string message) { }
    public void LogDebug(string message) { }
    public void SendMessage(string message) { }
    public void SendMessage(string message, bool useBot = true, bool fallback = true) { }
    public TwitchUserInfo TwitchGetBot() { return null; }
    public TwitchUserInfo TwitchGetBroadcaster() { return null; }
    public TwitchUserInfo TwitchGetUserInfoById(string userId) { return null; }
    public TwitchUserInfoEx TwitchGetExtendedUserInfoById(string userId) { return null; }
    public TwitchUserInfoEx TwitchGetExtendedUserInfoByLogin(string login) { return null; }
    public bool ObsIsStreaming(int connection = 0) { return false; }
    public bool ObsIsConnected(int connection = 0) { return false; }
    public string ObsSendRaw(string requestType, string data, int connection = 0) { return "{}"; }
    public bool TryGetArg<T>(string name, out T value) { value = default(T); return false; }
    public void SetGlobalVar(string name, object value, bool persisted = false) { }
    public T GetGlobalVar<T>(string name, bool persisted = false) { return default(T); }
    public void SetArgument(string name, object value) { }
    public bool RegisterCustomTrigger(string name, string code, string[] categories) { return true; }
    public void TriggerCodeEvent(string code, Dictionary<string, object> arguments = null) { }
    public bool ExecuteMethod(string name, string method) { return true; }
}

public class CPHHostBase
{
    public CPHHost CPH = new CPHHost();
    public Dictionary<string, object> args = new Dictionary<string, object>();
}
