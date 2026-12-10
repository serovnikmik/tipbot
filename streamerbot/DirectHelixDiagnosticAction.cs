using System;
using System.Globalization;
using System.Reflection;
using System.Threading.Tasks;

// Streamer.bot 1.0.7 one-shot bot Helix chat diagnostic.
// This action deliberately has no TipBot dependency and reads no token/header members.
public class CPHInline
{
    private const string LogPrefix = "TIPBOT DIRECT HELIX DIAG";
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags PublicInstance = BindingFlags.Instance | BindingFlags.Public;

    public bool Execute()
    {
        return RunAsync().GetAwaiter().GetResult();
    }

    private async Task<bool> RunAsync()
    {
        Task sendTask = null;
        bool invocationAttempted = false;
        bool invocationReturned = false;
        try
        {
            var bot = CPH.TwitchGetBot();
            var broadcaster = CPH.TwitchGetBroadcaster();
            if (bot == null || broadcaster == null)
                throw new InvalidOperationException("Twitch bot/broadcaster identity is unavailable.");
            string senderId = RequireTwitchId(bot.UserId);
            string broadcasterId = RequireTwitchId(broadcaster.UserId);

            Type proxyType = CPH.GetType();
            FieldInfo serviceField = proxyType.GetField("_twitchService", PrivateInstance);
            if (serviceField == null || serviceField.FieldType.FullName != "_V9hBGmrnMAK1VH3sAfq9kELOfUM")
                throw new MissingFieldException("Expected TwitchService field was not found.");
            object service = serviceField.GetValue(CPH);
            if (service == null || service.GetType() != serviceField.FieldType)
                throw new InvalidOperationException("Configured TwitchService is unavailable or has an unexpected type.");

            FieldInfo botClientField = serviceField.FieldType.GetField("_9YM78frvqw6BFLzgJoiqC4AXHV2", PrivateInstance);
            if (botClientField == null || botClientField.FieldType.FullName != "_4zCJvguCYcq8EHl0xBmpmHw1YSD")
                throw new MissingFieldException("Expected bot Helix client field was not found.");
            object botClient = botClientField.GetValue(service);
            if (botClient == null || botClient.GetType() != botClientField.FieldType)
                throw new InvalidOperationException("Configured bot Helix client is unavailable or has an unexpected type.");

            MethodInfo send = botClientField.FieldType.GetMethod("_lJJDvucfEpQGTyw4E7qo8ZOFFnR", PublicInstance);
            ValidateSendMethod(send);
            Type resultType = send.ReturnType.GetGenericArguments()[0];
            PropertyInfo taskResult = send.ReturnType.GetProperty("Result", PublicInstance);
            if (taskResult == null || taskResult.PropertyType != resultType || taskResult.GetIndexParameters().Length != 0)
                throw new MissingMemberException("Expected Task result property was not found.");

            MethodInfo messageId = GetResultGetter(resultType, "_wRF2teibJ0SPS8OKXKY4A3hkg0H", typeof(string));
            MethodInfo isSent = GetResultGetter(resultType, "_ZLytL5r88FLsNv1cNb38ixy0uyc", typeof(bool));
            MethodInfo dropCode = GetResultGetter(resultType, "_oFElQJwFDDz6ezsbqiIC4ixYZzQ", typeof(string));
            MethodInfo dropReason = GetResultGetter(resultType, "_4DOWC8VfHHxOBJDxy4CkNoThfdn", typeof(string));

            string utc = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
            string message = "TIPBOT DIRECT HELIX DIAG " + utc;

            // All reflection and identity checks are complete. This is the sole send invocation.
            invocationAttempted = true;
            object taskObject = send.Invoke(botClient, new object[] {
                broadcasterId, senderId, message, null, false
            });
            invocationReturned = true;
            sendTask = taskObject as Task;
            if (sendTask == null || !send.ReturnType.IsInstanceOfType(taskObject))
                throw new InvalidOperationException("Helix send returned an unexpected task object.");
            await sendTask.ConfigureAwait(false);

            object result = taskResult.GetValue(taskObject, null);
            if (result == null || !resultType.IsInstanceOfType(result))
                throw new InvalidOperationException("Helix send returned an unexpected result object.");
            object[] values = new object[] {
                messageId.Invoke(result, null),
                isSent.Invoke(result, null),
                dropCode.Invoke(result, null),
                dropReason.Invoke(result, null)
            };
            CPH.LogInfo(LogPrefix + " RESULT messageId=" + SafeResult(values[0])
                + "; isSent=" + SafeResult(values[1])
                + "; dropCode=" + SafeResult(values[2])
                + "; dropReason=" + SafeResult(values[3]));
            return true;
        }
        catch (Exception ex)
        {
            Exception error = Unwrap(ex);
            string status = sendTask != null ? sendTask.Status.ToString()
                : invocationAttempted ? (invocationReturned ? "InvalidTask" : "InvokeFaulted") : "BeforeSend";
            CPH.LogError(LogPrefix + " ERROR exception=" + error.GetType().FullName
                + "; status=" + status + PublicStatusCode(error));
            return false;
        }
    }

    private static string RequireTwitchId(string value)
    {
        if (string.IsNullOrEmpty(value)) throw new InvalidOperationException("Twitch user ID is empty.");
        for (int i = 0; i < value.Length; i++)
            if (value[i] < '0' || value[i] > '9')
                throw new InvalidOperationException("Twitch user ID is not numeric.");
        return value;
    }

    private static void ValidateSendMethod(MethodInfo send)
    {
        if (send == null || !send.IsPublic || send.IsStatic || !send.ReturnType.IsGenericType
            || send.ReturnType.GetGenericTypeDefinition() != typeof(Task<>)
            || send.ReturnType.GetGenericArguments()[0].FullName != "_7g275nFIUcumfmWk6Ua4pZOAISH")
            throw new MissingMethodException("Expected result-returning Helix send method was not found.");
        ParameterInfo[] parameters = send.GetParameters();
        Type[] expected = new Type[] { typeof(string), typeof(string), typeof(string), typeof(string), typeof(bool) };
        if (parameters.Length != expected.Length) throw new MissingMethodException("Helix send signature differs.");
        for (int i = 0; i < expected.Length; i++)
            if (parameters[i].ParameterType != expected[i])
                throw new MissingMethodException("Helix send signature differs.");
    }

    private static MethodInfo GetResultGetter(Type resultType, string name, Type returnType)
    {
        MethodInfo getter = resultType.GetMethod(name, PublicInstance);
        if (getter == null || !getter.IsPublic || getter.IsStatic || getter.ReturnType != returnType
            || getter.GetParameters().Length != 0)
            throw new MissingMethodException("Expected Helix result getter was not found.");
        return getter;
    }

    private static string SafeResult(object value)
    {
        if (value == null) return "<null>";
        string text = Convert.ToString(value, CultureInfo.InvariantCulture);
        if (text.Length == 0) return "<empty>";
        return text.Replace("\r", " ").Replace("\n", " ");
    }

    private static Exception Unwrap(Exception error)
    {
        while (error is TargetInvocationException && error.InnerException != null)
            error = error.InnerException;
        return error;
    }

    private static string PublicStatusCode(Exception error)
    {
        try
        {
            PropertyInfo property = error.GetType().GetProperty("StatusCode", PublicInstance);
            if (property == null || property.GetIndexParameters().Length != 0) return "";
            object value = property.GetValue(error, null);
            if (value == null) return "";
            if (!(value is int) && !(value is Enum)) return "";
            return "; httpStatus=" + Convert.ToString(value, CultureInfo.InvariantCulture);
        }
        catch
        {
            return "";
        }
    }
}
