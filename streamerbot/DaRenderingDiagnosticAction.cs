using System;
using System.Threading;

// Streamer.bot 1.0.7 controlled DonationAlerts custom-alert rendering diagnostic.
// Exactly two named-method calls, one 12-second wait, no retry or startup behavior.
public class CPHInline
{
    private const string Methods = "DonationAlert Method Collection";
    private const string ImageUrl = "";
    private const string LogPrefix = "TIPBOT DA RENDER DIAG";

    public bool Execute()
    {
        string zeroId = NewExternalId("da0");
        bool zero = Send(zeroId, "DA STATIC TEST ZERO",
            "\u00A0", "0");
        CPH.LogInfo(LogPrefix + " ZERO result=" + zero);

        Thread.Sleep(12000);

        string oneId = NewExternalId("da1");
        bool one = Send(oneId, "DA STATIC TEST ONE",
            "Controlled static rendering diagnostic with is_shown=1.", "1");
        CPH.LogInfo(LogPrefix + " ONE result=" + one);
        return zero && one;
    }

    private static string NewExternalId(string prefix)
    {
        // DonationAlerts limits external_id to 32 characters. Each call gets a fresh GUID.
        return prefix + Guid.NewGuid().ToString("N").Substring(0, 32 - prefix.Length);
    }

    private bool Send(string externalId, string header, string message, string isShown)
    {
        CPH.SetArgument("daAlertExternalId", externalId);
        CPH.SetArgument("daAlertHeader", header);
        CPH.SetArgument("daAlertMessage", message);
        CPH.SetArgument("daAlertImageUrl", ImageUrl);
        CPH.SetArgument("daAlertSoundUrl", "");
        CPH.SetArgument("daAlertIsShown", isShown);
        try
        {
            return CPH.ExecuteMethod(Methods, "SendCustomAlert");
        }
        catch (Exception ex)
        {
            // A failed first call never causes a retry and never suppresses the second call.
            CPH.LogError(LogPrefix + " call exception=" + ex.GetType().FullName);
            return false;
        }
    }
}
