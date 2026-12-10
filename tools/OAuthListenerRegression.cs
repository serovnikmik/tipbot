// Local-only regression harness. Uses synthetic callback data and no token exchange.
using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using Newtonsoft.Json.Linq;

internal static class OAuthListenerRegression
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Redirect = "http://127.0.0.1:8554/donationAlertsRedirectUri/";

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static object Field(Service service, string name)
    {
        return typeof(Service).GetField(name, PrivateInstance).GetValue(service);
    }

    private static HttpListener WaitForListener(Service service, HttpListener previous)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            HttpListener listener = Field(service, "Listener") as HttpListener;
            if (listener != null && !ReferenceEquals(listener, previous))
            {
                try
                {
                    if (listener.IsListening)
                        return listener;
                }
                catch (ObjectDisposedException)
                {
                }
            }
            Thread.Sleep(20);
        }
        throw new TimeoutException("Loopback listener did not start");
    }

    private static void RequireDisposed(System.Timers.Timer timer)
    {
        Require(timer != null, "Per-listener timer was not published");
        Require(!timer.AutoReset, "OAuth timeout must be one-shot");
        Require(!timer.Enabled, "OAuth timer remains enabled after finally");
        try
        {
            timer.Start();
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        throw new InvalidOperationException("Disposed OAuth timer accepted Start");
    }

    private static void SendSyntheticCode()
    {
        HttpWebRequest request = (HttpWebRequest)WebRequest.Create(Redirect + "?code=synthetic-loopback-value");
        request.Method = "GET";
        request.Timeout = 5000;
        using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
        {
            Require(response.StatusCode == HttpStatusCode.OK, "Synthetic callback was not acknowledged");
            using (Stream stream = response.GetResponseStream())
            using (var reader = new StreamReader(stream))
                reader.ReadToEnd();
        }
    }

    private static void RequireCleared(Service service)
    {
        Require(Field(service, "Listener") == null, "Listener was not cleared in finally");
        Require(Field(service, "AuthTimer") == null, "Timer reference was not cleared in finally");
        Require(!(bool)Field(service, "AuthInProgress"), "One-in-flight flag was not released");
    }

    private static void TestCustomAlertResponseLogging()
    {
        var logger = new RecordingLogger();
        var inline = new CPHInline();
        typeof(CPHInline).GetProperty("Logger", PrivateInstance).SetValue(
            inline, new CPHInline.PrefixedLogger(logger), null);
        MethodInfo log = typeof(CPHInline).GetMethod("LogCustomAlertResponse", PrivateInstance);
        Require(log != null, "Custom-alert response logger is missing");
        log.Invoke(inline, new object[] {
            "{\"data\":{\"id\":\"id\\nCONTROL\",\"is_shown\":false,\"shown_at\":null," +
            "\"created_at\":\"2026-12-07T00:00:00Z\",\"access_token\":\"nested-secret\"}," +
            "\"access_token\":\"outer-secret\"}"
        });
        string[] messages = logger.DebugMessages;
        string result = messages[messages.Length - 1];
        Require(result.Contains("Custom alert response data") && result.Contains("id=id CONTROL"),
            "Selected custom-alert response fields/control sanitization missing");
        Require(result.ToLowerInvariant().Contains("is_shown=false") && result.Contains("shown_at=<null>") &&
                result.Contains("created_at=") && result.Contains("2026-12-07T00:00:00Z"),
            "Selected is_shown/shown_at/created_at response fields missing");
        Require(!result.Contains("secret") && !result.Contains("access_token") && !result.Contains("\n"),
            "Custom-alert logger exposed unselected/raw response data");

        log.Invoke(inline, new object[] { "not-json-sensitive-response" });
        result = logger.DebugMessages[logger.DebugMessages.Length - 1];
        Require(result.Contains("response data unavailable") && result.Contains("JsonReaderException") &&
                !result.Contains("not-json-sensitive-response"),
            "Malformed response must log only availability/exception type");

        MethodInfo safe = typeof(CPHInline).GetMethod(
            "SafeCustomAlertResponseField", BindingFlags.Static | BindingFlags.NonPublic);
        string longValue = (string)safe.Invoke(null, new object[] { new JValue(new string('x', 200)) });
        Require(longValue.Length == 131 && longValue.EndsWith("...", StringComparison.Ordinal),
            "Response fields must be length bounded");
        Require((string)safe.Invoke(null, new object[] { new JObject() }) == "<non-scalar>",
            "Structured response values must not be serialized into logs");
    }

    public static int Main()
    {
        FieldInfo publicTimeout = typeof(Service).GetField(
            "AuthTimeoutMilliseconds", BindingFlags.Static | BindingFlags.NonPublic);
        Require(publicTimeout != null && (double)publicTimeout.GetRawConstantValue() == 120000.0,
            "Public OAuth flow must allow exactly 120000 ms");

        var logger = new RecordingLogger();
        var service = new Service(new Client(), new CPHInline.PrefixedLogger(logger));
        int callbacks = 0;
        Service.HandleCode handler = delegate (string code)
        {
            callbacks++;
            return code;
        };

        // Real timeout closes GetContextAsync, returns false, and runs only once.
        Task<bool> timedOut = Task.Run(() => service.ServeAndListenAuth(handler, 150.0));
        HttpListener oldListener = WaitForListener(service, null);
        var oldTimer = (System.Timers.Timer)Field(service, "AuthTimer");
        Require(oldTimer != null && oldTimer.Interval == 150.0 && !oldTimer.AutoReset,
            "Test listener did not receive its own one-shot timer");
        Require(!service.ServeAndListenAuth(handler, 150.0), "Second in-flight auth was accepted");
        Require(ReferenceEquals(oldListener, Field(service, "Listener")),
            "Rejected auth replaced the active listener");
        Require(timedOut.Wait(5000), "Timeout did not release the blocked auth action");
        Require(!timedOut.Result, "Timeout unexpectedly reported an authorization code");
        RequireCleared(service);
        RequireDisposed(oldTimer);
        Thread.Sleep(500);
        Require(Array.FindAll(logger.DebugMessages, message =>
            message == "-- Donation Alerts: Server has been closed by timeout").Length == 1,
            "Timeout was not exactly one-shot");

        // Start a newer flow and explicitly simulate a queued callback from the old timer.
        Task<bool> newer = Task.Run(() => service.ServeAndListenAuth(handler, 2000.0));
        HttpListener newListener = WaitForListener(service, oldListener);
        var newTimer = (System.Timers.Timer)Field(service, "AuthTimer");
        MethodInfo close = typeof(Service).GetMethod("CloseAuthListener", PrivateInstance);
        close.Invoke(service, new object[] { oldListener });
        Thread.Sleep(300);
        Require(ReferenceEquals(newListener, Field(service, "Listener")) && newListener.IsListening,
            "Stale timeout closed or replaced the newer listener");
        SendSyntheticCode();
        Require(newer.Wait(5000), "Normal callback close left the auth action blocked");
        Require(newer.Result && callbacks == 1, "Browser/code callback behavior changed");
        RequireCleared(service);
        RequireDisposed(newTimer);

        TestCustomAlertResponseLogging();

        Console.WriteLine("OAuth loopback regression: PASS");
        Console.WriteLine("120000 ms public timeout; one in-flight auth; one-shot timeout/disposal: OK");
        Console.WriteLine("Normal callback close and expected timeout close have no unhandled disposal exception: OK");
        Console.WriteLine("Queued stale timeout cannot close a newer listener; listener/timer fields cleared: OK");
        Console.WriteLine("Custom-alert logs contain only sanitized id/is_shown/shown_at/created_at; no raw response: OK");
        return 0;
    }

    private sealed class RecordingLogger : IInlineInvokeProxy
    {
        private readonly object Sync = new object();
        private readonly System.Collections.Generic.List<string> Debug = new System.Collections.Generic.List<string>();

        public string[] DebugMessages
        {
            get { lock (Sync) return Debug.ToArray(); }
        }

        public void LogWarn(string message) { }
        public void LogDebug(string message) { lock (Sync) Debug.Add(message); }
    }
}
