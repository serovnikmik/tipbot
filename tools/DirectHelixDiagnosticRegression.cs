using System;
using System.Collections.Generic;
using System.Threading.Tasks;

public sealed class TwitchUserInfo
{
    public string UserId { get; set; }
}

public class CPHHost
{
    private readonly _V9hBGmrnMAK1VH3sAfq9kELOfUM _twitchService;
    public TwitchUserInfo Bot { get; set; }
    public TwitchUserInfo Broadcaster { get; set; }
    public List<string> Logs { get; private set; } = new List<string>();

    public CPHHost(_V9hBGmrnMAK1VH3sAfq9kELOfUM service)
    {
        _twitchService = service;
        Bot = new TwitchUserInfo { UserId = "1001" };
        Broadcaster = new TwitchUserInfo { UserId = "2002" };
    }

    public TwitchUserInfo TwitchGetBot() { return Bot; }
    public TwitchUserInfo TwitchGetBroadcaster() { return Broadcaster; }
    public void LogInfo(string message) { Logs.Add(message); }
    public void LogError(string message) { Logs.Add(message); }
}

public class CPHHostBase
{
    public CPHHost CPH;
}

public class _V9hBGmrnMAK1VH3sAfq9kELOfUM
{
    private readonly _4zCJvguCYcq8EHl0xBmpmHw1YSD _9YM78frvqw6BFLzgJoiqC4AXHV2;
    public _V9hBGmrnMAK1VH3sAfq9kELOfUM(_4zCJvguCYcq8EHl0xBmpmHw1YSD client)
    {
        _9YM78frvqw6BFLzgJoiqC4AXHV2 = client;
    }
}

public class _4zCJvguCYcq8EHl0xBmpmHw1YSD
{
    private readonly Func<Task<_7g275nFIUcumfmWk6Ua4pZOAISH>> _behavior;
    public int Calls { get; private set; }
    public string BroadcasterId { get; private set; }
    public string SenderId { get; private set; }
    public string Message { get; private set; }
    public string ReplyParentMessageId { get; private set; }
    public bool ForSourceOnly { get; private set; }

    public _4zCJvguCYcq8EHl0xBmpmHw1YSD(Func<Task<_7g275nFIUcumfmWk6Ua4pZOAISH>> behavior)
    {
        _behavior = behavior;
    }

    public Task<_7g275nFIUcumfmWk6Ua4pZOAISH> _lJJDvucfEpQGTyw4E7qo8ZOFFnR(
        string broadcasterId, string senderId, string message, string replyParentMessageId, bool forSourceOnly)
    {
        Calls++;
        BroadcasterId = broadcasterId;
        SenderId = senderId;
        Message = message;
        ReplyParentMessageId = replyParentMessageId;
        ForSourceOnly = forSourceOnly;
        return _behavior();
    }
}

public class _7g275nFIUcumfmWk6Ua4pZOAISH
{
    private readonly string _messageId;
    private readonly bool _isSent;
    private readonly string _dropCode;
    private readonly string _dropReason;

    public _7g275nFIUcumfmWk6Ua4pZOAISH(string messageId, bool isSent, string dropCode, string dropReason)
    {
        _messageId = messageId;
        _isSent = isSent;
        _dropCode = dropCode;
        _dropReason = dropReason;
    }

    public string _wRF2teibJ0SPS8OKXKY4A3hkg0H() { return _messageId; }
    public bool _ZLytL5r88FLsNv1cNb38ixy0uyc() { return _isSent; }
    public string _oFElQJwFDDz6ezsbqiIC4ixYZzQ() { return _dropCode; }
    public string _4DOWC8VfHHxOBJDxy4CkNoThfdn() { return _dropReason; }
}

public sealed class DiagnosticHttpException : Exception
{
    public int StatusCode { get; private set; }
    public DiagnosticHttpException(int statusCode, string message) : base(message) { StatusCode = statusCode; }
}

internal static class DirectHelixDiagnosticRegression
{
    private static int Main()
    {
        SuccessfulSend();
        DroppedSend();
        NullClientFailsBeforeSend();
        InvalidIdentityFailsBeforeSend();
        SynchronousFailureIsSanitized();
        AsynchronousFailureIsSanitized();
        Console.WriteLine("Direct Helix diagnostic fake-host regression: PASS");
        Console.WriteLine("Success/drop result fields, exact IDs/args, ASCII unique text, one invocation, await, preflight refusal: OK");
        Console.WriteLine("No token/header access, exception messages, Twitch IDs, or diagnostic chat text logged; no network used: OK");
        return 0;
    }

    private static void SuccessfulSend()
    {
        var client = Client(new _7g275nFIUcumfmWk6Ua4pZOAISH("msg-123", true, null, null));
        var host = Host(client);
        bool result = new CPHInline_DirectHelixDiagnostic { CPH = host }.Execute();
        Assert(result, "successful send action result");
        Assert(client.Calls == 1, "exactly one send invocation");
        Assert(client.BroadcasterId == "2002" && client.SenderId == "1001", "broadcaster/sender IDs");
        Assert(client.ReplyParentMessageId == null && !client.ForSourceOnly, "null reply and forSourceOnly=false");
        Assert(client.Message.StartsWith("TIPBOT DIRECT HELIX DIAG ", StringComparison.Ordinal), "diagnostic prefix");
        Assert(IsAscii(client.Message) && client.Message.EndsWith("Z", StringComparison.Ordinal), "plain ASCII UTC message");
        Assert(host.Logs.Count == 1, "one result log");
        Assert(host.Logs[0].Contains("messageId=msg-123; isSent=True; dropCode=<null>; dropReason=<null>"), "result fields");
        Assert(!host.Logs[0].Contains(client.Message) && !host.Logs[0].Contains("1001") && !host.Logs[0].Contains("2002"), "sanitized result log");

        var secondClient = Client(new _7g275nFIUcumfmWk6Ua4pZOAISH("msg-456", true, "", ""));
        new CPHInline_DirectHelixDiagnostic { CPH = Host(secondClient) }.Execute();
        Assert(secondClient.Message != client.Message, "unique UTC text per execution");
    }

    private static void DroppedSend()
    {
        var client = Client(new _7g275nFIUcumfmWk6Ua4pZOAISH(null, false, "drop-code", "drop-reason"));
        var host = Host(client);
        Assert(new CPHInline_DirectHelixDiagnostic { CPH = host }.Execute(), "dropped send is a completed diagnostic");
        Assert(client.Calls == 1, "dropped send invoked once");
        Assert(host.Logs[0].Contains("messageId=<null>; isSent=False; dropCode=drop-code; dropReason=drop-reason"), "drop fields");
    }

    private static void NullClientFailsBeforeSend()
    {
        var host = new CPHHost(new _V9hBGmrnMAK1VH3sAfq9kELOfUM(null));
        Assert(!new CPHInline_DirectHelixDiagnostic { CPH = host }.Execute(), "null bot client refused");
        Assert(host.Logs.Count == 1 && host.Logs[0].Contains("status=BeforeSend"), "prefailure status");
        Assert(host.Logs[0].Contains("System.InvalidOperationException"), "prefailure type");
    }

    private static void InvalidIdentityFailsBeforeSend()
    {
        var client = Client(new _7g275nFIUcumfmWk6Ua4pZOAISH("unused", true, null, null));
        var host = Host(client);
        host.Bot.UserId = "not-numeric";
        Assert(!new CPHInline_DirectHelixDiagnostic { CPH = host }.Execute(), "invalid ID refused");
        Assert(client.Calls == 0 && host.Logs[0].Contains("status=BeforeSend"), "invalid ID fails before send");
    }

    private static void SynchronousFailureIsSanitized()
    {
        var client = new _4zCJvguCYcq8EHl0xBmpmHw1YSD(() => {
            throw new DiagnosticHttpException(401, "SECRET TOKEN AND HEADERS");
        });
        var host = Host(client);
        Assert(!new CPHInline_DirectHelixDiagnostic { CPH = host }.Execute(), "sync exception result");
        Assert(client.Calls == 1, "sync exception invoked once");
        Assert(host.Logs[0].Contains("DiagnosticHttpException") && host.Logs[0].Contains("status=InvokeFaulted")
            && host.Logs[0].Contains("httpStatus=401"), "sync exception type/status");
        Assert(!host.Logs[0].Contains("SECRET") && !host.Logs[0].Contains("HEADERS"), "sync exception message not logged");
    }

    private static void AsynchronousFailureIsSanitized()
    {
        var client = new _4zCJvguCYcq8EHl0xBmpmHw1YSD(() =>
            Task.FromException<_7g275nFIUcumfmWk6Ua4pZOAISH>(new InvalidOperationException("SECRET ASYNC DETAIL")));
        var host = Host(client);
        Assert(!new CPHInline_DirectHelixDiagnostic { CPH = host }.Execute(), "async exception result");
        Assert(client.Calls == 1 && host.Logs[0].Contains("status=Faulted"), "async exception invoked once/faulted");
        Assert(!host.Logs[0].Contains("SECRET"), "async exception message not logged");
    }

    private static _4zCJvguCYcq8EHl0xBmpmHw1YSD Client(_7g275nFIUcumfmWk6Ua4pZOAISH result)
    {
        return new _4zCJvguCYcq8EHl0xBmpmHw1YSD(() => Task.FromResult(result));
    }

    private static CPHHost Host(_4zCJvguCYcq8EHl0xBmpmHw1YSD client)
    {
        return new CPHHost(new _V9hBGmrnMAK1VH3sAfq9kELOfUM(client));
    }

    private static bool IsAscii(string value)
    {
        for (int i = 0; i < value.Length; i++) if (value[i] > 127) return false;
        return true;
    }

    private static void Assert(bool condition, string label)
    {
        if (!condition) throw new Exception("Fixture assertion failed: " + label);
    }
}
