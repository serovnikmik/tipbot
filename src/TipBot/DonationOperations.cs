using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using TipBot.Internal;

namespace TipBot
{
    public sealed partial class TipBotEngine
    {
        public DonationResult ProcessDonation(DonationRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            string donationId = Guard.Required(request.DonationAlertsId, "DonationAlertsId");
            if (request.AmountRub < 0) throw new ArgumentOutOfRangeException("AmountRub", "Donation amount cannot be negative.");
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);
            string createdUtc = DonationCreatedUtc(request.CreatedUtc, nowUtc);

            return _database.Write(connection =>
            {
                DonationResult duplicate;
                if (EventStore.TryGet(connection, SqliteDatabase.DonationEvent, donationId, out duplicate))
                {
                    SaveDonation(connection, request, donationId, createdUtc, nowUtc, duplicate);
                    duplicate.IsDuplicate = true;
                    return duplicate;
                }

                DonationPricingInfo pricing = GetDonationPricing(connection);
                long paidTips = CalculatePaidTips(request.AmountRub, pricing);
                DonationResult result;
                if (paidTips == 0)
                {
                    result = DonationResult(donationId, DonationOutcome.AmountBelowUnit, null, 0, null);
                }
                else if (!ContainsKeyword(request.Message))
                {
                    result = DonationResult(donationId, DonationOutcome.KeywordNotFound, null, 0, null);
                }
                else if (string.IsNullOrWhiteSpace(request.DonorName))
                {
                    result = DonationResult(donationId, DonationOutcome.UnknownUser, null, 0, null);
                }
                else
                {
                    string normalizedName = Guard.NormalizeName(request.DonorName);
                    List<UserRecord> matches = UserStore.FindByNormalizedName(connection, normalizedName);
                    if (matches.Count == 0)
                    {
                        result = DonationResult(donationId, DonationOutcome.UnknownUser, null, 0, null);
                    }
                    else if (matches.Count > 1)
                    {
                        result = DonationResult(donationId, DonationOutcome.AmbiguousUser, null, 0, null);
                    }
                    else
                    {
                        UserRecord user = matches[0];
                        if (user.PaidBalance > long.MaxValue - paidTips) throw new OverflowException("Paid balance overflow.");
                        user.PaidBalance += paidTips;
                        UserStore.UpdateBalances(connection, user.TwitchUserId, user.FreeBalance, user.PaidBalance, nowUtc);
                        EventStore.AddLedger(connection, user.TwitchUserId, SqliteDatabase.DonationEvent, donationId,
                            0, paidTips, "donation", nowUtc);
                        result = DonationResult(donationId, DonationOutcome.Credited, user.TwitchUserId, paidTips, user);
                    }
                }

                SaveDonation(connection, request, donationId, createdUtc, nowUtc, result);
                EventStore.Save(connection, SqliteDatabase.DonationEvent, donationId, result, nowUtc);
                return result;
            });
        }

        private static string DonationCreatedUtc(string value, string fallbackUtc)
        {
            DateTimeOffset parsed;
            if (!string.IsNullOrWhiteSpace(value) && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out parsed))
                return TimeFormat.Utc(parsed);
            return fallbackUtc;
        }

        private static void SaveDonation(SQLiteConnection connection, DonationRequest request, string donationId,
            string createdUtc, string processedUtc, DonationResult result)
        {
            SqliteDatabase.Execute(connection, @"
INSERT OR IGNORE INTO donations(donation_id, donor_name, amount_rub, message, donation_type,
                                created_utc, processed_utc, outcome, credited_paid)
VALUES ($id, $donor, $amount, $message, 'donation', $created, $processed, $outcome, $credited);",
                SqliteDatabase.Parameter("$id", donationId),
                SqliteDatabase.Parameter("$donor", request.DonorName ?? string.Empty),
                SqliteDatabase.Parameter("$amount", request.AmountRub.ToString(CultureInfo.InvariantCulture)),
                SqliteDatabase.Parameter("$message", request.Message ?? string.Empty),
                SqliteDatabase.Parameter("$created", createdUtc),
                SqliteDatabase.Parameter("$processed", processedUtc),
                SqliteDatabase.Parameter("$outcome", result.Outcome.ToString()),
                SqliteDatabase.Parameter("$credited", result.PaidTipsCredited));
        }

        public static bool TryParseConvertedAmount(string value, out decimal amount)
        {
            // The DA producer uses invariant double round-trip format. Thousands
            // separators and host-culture comma decimal forms are deliberately rejected.
            const NumberStyles styles = NumberStyles.AllowLeadingSign
                | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
            return decimal.TryParse(value, styles, CultureInfo.InvariantCulture, out amount);
        }

        private static long CalculatePaidTips(decimal amountRub, DonationPricingInfo pricing)
        {
            decimal units = Math.Floor(amountRub / pricing.DonationUnitRub);
            decimal tips = units * pricing.PaidTipsPerUnit;
            if (tips > long.MaxValue) throw new OverflowException("Donation produces too many paid tips.");
            return (long)tips;
        }

        private bool ContainsKeyword(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return false;
            string[] tokens = message.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            foreach (string token in tokens) if (_keywords.Contains(token)) return true;
            return false;
        }

        private static DonationResult DonationResult(string donationId, DonationOutcome outcome,
            string userId, long credited, UserRecord user)
        {
            return new DonationResult
            {
                DonationAlertsId = donationId,
                Outcome = outcome,
                TwitchUserId = userId,
                PaidTipsCredited = credited,
                FreeBalance = user == null ? 0 : user.FreeBalance,
                PaidBalance = user == null ? 0 : user.PaidBalance
            };
        }
    }
}
