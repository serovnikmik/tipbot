using System;
using System.Collections.Generic;

public sealed class DiagnosticCall
{
    public string Name;
    public string Method;
    public Dictionary<string, object> Args;
}

public class CPHHost
{
    public readonly Dictionary<string, object> Args = new Dictionary<string, object>();
    public readonly List<DiagnosticCall> Calls = new List<DiagnosticCall>();
    public readonly List<int> Delays = new List<int>();
    public readonly List<string> Logs = new List<string>();
    public bool[] Results = new bool[] { true, true };
    public bool ThrowFirst;

    public void SetArgument(string name, object value) { Args[name] = value; }
    public void RecordDelay(int milliseconds) { Delays.Add(milliseconds); }
    public void LogInfo(string message) { Logs.Add(message); }
    public void LogError(string message) { Logs.Add(message); }

    public bool ExecuteMethod(string name, string method)
    {
        int index = Calls.Count;
        Calls.Add(new DiagnosticCall {
            Name = name, Method = method, Args = new Dictionary<string, object>(Args),
        });
        if (ThrowFirst && index == 0) throw new InvalidOperationException("secret must not be logged");
        return Results[index];
    }
}

public class CPHHostBase
{
    public CPHHost CPH;
}

internal static class DaRenderingDiagnosticRegression
{
    private const string Image = "";

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string Arg(DiagnosticCall call, string name)
    {
        object value;
        Require(call.Args.TryGetValue(name, out value), "missing argument " + name);
        return value as string;
    }

    private static void CheckCall(DiagnosticCall call, string prefix, string header, string shown)
    {
        Require(call.Name == "DonationAlert Method Collection" && call.Method == "SendCustomAlert",
            "named-method dispatch differs");
        string id = Arg(call, "daAlertExternalId");
        Require(id != null && id.Length == 32 && id.StartsWith(prefix, StringComparison.Ordinal),
            "external ID must be fresh/prefixed/32 characters");
        Require(Arg(call, "daAlertHeader") == header, "static header differs");
        Require(!string.IsNullOrEmpty(Arg(call, "daAlertMessage")), "message must be static and nonempty");
        Require(Arg(call, "daAlertImageUrl") == Image, "image URL must be empty so image_url is omitted");
        Require(Arg(call, "daAlertSoundUrl") == "", "sound URL must be empty");
        Require(Arg(call, "daAlertIsShown") == shown, "is_shown differs");
        Require(call.Args.Count == 6, "unexpected diagnostic argument");
    }

    public static int Main()
    {
        var host = new CPHHost { Results = new bool[] { true, false } };
        bool result = new CPHInline_DaRenderingDiagnostic { CPH = host }.Execute();
        Require(!result, "combined bool must be false when either call returns false");
        Require(host.Calls.Count == 2, "exactly two calls required");
        Require(host.Delays.Count == 1 && host.Delays[0] == 12000, "one 12-second wait required");
        CheckCall(host.Calls[0], "da0", "DA STATIC TEST ZERO", "0");
        CheckCall(host.Calls[1], "da1", "DA STATIC TEST ONE", "1");
        Require(Arg(host.Calls[0], "daAlertExternalId") != Arg(host.Calls[1], "daAlertExternalId"),
            "the two calls must use unique IDs");
        Require(host.Logs.Exists(x => x.Contains("ZERO result=True")) &&
                host.Logs.Exists(x => x.Contains("ONE result=False")), "bool result logs missing");

        var failures = new CPHHost { Results = new bool[] { true, true }, ThrowFirst = true };
        Require(!new CPHInline_DaRenderingDiagnostic { CPH = failures }.Execute(),
            "first exception must produce false aggregate result");
        Require(failures.Calls.Count == 2 && failures.Delays.Count == 1,
            "first exception must not retry or suppress the second call/wait");
        Require(failures.Logs.Exists(x => x.Contains("System.InvalidOperationException")) &&
                !failures.Logs.Exists(x => x.Contains("secret must not be logged")),
            "exception logging must be type-only");

        var repeated = new CPHHost();
        new CPHInline_DaRenderingDiagnostic { CPH = repeated }.Execute();
        new CPHInline_DaRenderingDiagnostic { CPH = repeated }.Execute();
        Require(repeated.Calls.Count == 4 && repeated.Delays.Count == 2, "no hidden retries");
        var ids = new HashSet<string>();
        foreach (DiagnosticCall call in repeated.Calls) ids.Add(Arg(call, "daAlertExternalId"));
        Require(ids.Count == 4, "fresh IDs required across executions");

        Console.WriteLine("DA rendering diagnostic fake-host regression: PASS");
        Console.WriteLine("Exactly two named-method calls, unique 32-char IDs, static payloads, omitted image, empty sound, one 12000 ms wait: OK");
        Console.WriteLine("Bool logs, false/exception behavior, no retry, no real delay/network/token access: OK");
        return 0;
    }
}
