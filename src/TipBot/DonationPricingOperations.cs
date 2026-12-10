using System;
using System.Data.SQLite;
using System.Globalization;
using TipBot.Internal;

namespace TipBot
{
    public sealed class DonationPricingInfo
    {
        public int PaidTipsPerUnit { get; set; }
        public int DonationUnitRub { get; set; }
    }

    public sealed partial class TipBotEngine
    {
        private const string PaidTipsPerUnitKey = "paid_tips_per_unit";
        private const string DonationUnitRubKey = "donation_unit_rub";

        public DonationPricingInfo GetDonationPricing()
        {
            return _database.Read(connection => GetDonationPricing(connection));
        }

        public void SetDonationPricing(int paidTipsPerUnit, int donationUnitRub)
        {
            if (paidTipsPerUnit <= 0) throw new ArgumentOutOfRangeException("paidTipsPerUnit", "Paid tips per unit must be positive.");
            if (donationUnitRub <= 0) throw new ArgumentOutOfRangeException("donationUnitRub", "Donation unit must be positive.");
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);

            _database.Write(connection =>
            {
                SetDonationPricingValue(connection, PaidTipsPerUnitKey, paidTipsPerUnit, nowUtc);
                SetDonationPricingValue(connection, DonationUnitRubKey, donationUnitRub, nowUtc);
                return true;
            });
        }

        private DonationPricingInfo GetDonationPricing(SQLiteConnection connection)
        {
            return new DonationPricingInfo
            {
                PaidTipsPerUnit = DonationPricingValue(connection, PaidTipsPerUnitKey, _settings.PaidTipsPerUnit),
                DonationUnitRub = DonationPricingValue(connection, DonationUnitRubKey, _settings.DonationUnitRub)
            };
        }

        private static int DonationPricingValue(SQLiteConnection connection, string key, int fallback)
        {
            object stored = SqliteDatabase.Scalar(connection,
                "SELECT value FROM app_state WHERE key = $key;", SqliteDatabase.Parameter("$key", key));
            int value;
            if (stored != null && int.TryParse(Convert.ToString(stored, CultureInfo.InvariantCulture),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value > 0)
                return value;
            return fallback;
        }

        private static void SetDonationPricingValue(SQLiteConnection connection, string key, int value, string nowUtc)
        {
            SqliteDatabase.Execute(connection, @"
INSERT INTO app_state(key, value, updated_utc) VALUES ($key, $value, $now)
ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_utc = excluded.updated_utc;",
                SqliteDatabase.Parameter("$key", key),
                SqliteDatabase.Parameter("$value", value.ToString(CultureInfo.InvariantCulture)),
                SqliteDatabase.Parameter("$now", nowUtc));
        }
    }
}
