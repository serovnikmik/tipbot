using System;
using System.Data.SQLite;
using System.Globalization;
using System.Runtime.Serialization;
using TipBot.Internal;

namespace TipBot
{
    [DataContract]
    public sealed class TipSoundVolumeResult
    {
        [DataMember(Name = "ok", Order = 1)] public bool Ok { get; set; }
        [DataMember(Name = "isDuplicate", Order = 2)] public bool IsDuplicate { get; set; }
        [DataMember(Name = "volume", Order = 3)] public int Volume { get; set; }
    }

    public sealed partial class TipBotEngine
    {
        private const string TipSoundVolumeKey = "tip_sound_volume";

        public int GetTipSoundVolume()
        {
            return _database.Read(ReadTipSoundVolume);
        }

        private static int ReadTipSoundVolume(SQLiteConnection connection)
        {
            object stored = SqliteDatabase.Scalar(connection,
                "SELECT value FROM app_state WHERE key = $key;", SqliteDatabase.Parameter("$key", TipSoundVolumeKey));
            if (stored == null) return 50;
            int value;
            if (!int.TryParse(Convert.ToString(stored, CultureInfo.InvariantCulture), NumberStyles.None,
                    CultureInfo.InvariantCulture, out value) || value < 0 || value > 100)
                throw new InvalidOperationException("Stored tip sound volume is invalid.");
            return value;
        }

        public TipSoundVolumeResult SetTipSoundVolume(string requestId, int volume)
        {
            Guid parsed;
            if (!Guid.TryParseExact(requestId, "D", out parsed)) throw new ArgumentException("RequestId must be a canonical UUID.", "requestId");
            if (volume < 0 || volume > 100) throw new ArgumentOutOfRangeException("volume", "Tip sound volume must be between 0 and 100.");
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);
            return _database.Write(connection =>
            {
                TipSoundVolumeResult stored;
                if (EventStore.TryGet(connection, SqliteDatabase.AdminPanelTipSoundVolumeEvent, parsed.ToString("D"), out stored))
                    return new TipSoundVolumeResult { Ok = true, IsDuplicate = true, Volume = ReadTipSoundVolume(connection) };
                SetAppStateValue(connection, TipSoundVolumeKey, volume, nowUtc);
                var result = new TipSoundVolumeResult { Ok = true, IsDuplicate = false, Volume = volume };
                EventStore.Save(connection, SqliteDatabase.AdminPanelTipSoundVolumeEvent, parsed.ToString("D"), result, nowUtc);
                return result;
            });
        }
    }
}
