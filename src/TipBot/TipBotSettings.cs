using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace TipBot
{
    [DataContract]
    public sealed class TipBotSettings
    {
        [DataMember(Name = "targetCurrency", Order = 1)]
        public string TargetCurrency { get; set; }

        [DataMember(Name = "donationUnitRub", Order = 2)]
        public int DonationUnitRub { get; set; }

        [DataMember(Name = "paidTipsPerUnit", Order = 3)]
        public int PaidTipsPerUnit { get; set; }

        [DataMember(Name = "freeBalanceCap", Order = 4)]
        public int FreeBalanceCap { get; set; }

        [DataMember(Name = "streamerName", Order = 5)]
        public string StreamerName { get; set; }

        [DataMember(Name = "keywords", Order = 6)]
        public List<string> Keywords { get; set; }

        [DataMember(Name = "busyTimeoutMilliseconds", Order = 7)]
        public int BusyTimeoutMilliseconds { get; set; }

        public TipBotSettings()
        {
            SetDefaults();
        }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            SetDefaults();
        }

        private void SetDefaults()
        {
            TargetCurrency = "RUB";
            DonationUnitRub = 50;
            PaidTipsPerUnit = 3;
            FreeBalanceCap = 3;
            StreamerName = "RAKIYANA";
            Keywords = new List<string> { "тип", "типы", "типов" };
            BusyTimeoutMilliseconds = 5000;
        }

        internal void Validate()
        {
            if (string.IsNullOrWhiteSpace(TargetCurrency)) throw new ArgumentException("Target currency is required.");
            if (!string.Equals(TargetCurrency, "RUB", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Donation amounts must be supplied in the configured RUB account currency.");
            if (DonationUnitRub <= 0) throw new ArgumentException("Donation unit must be positive.");
            if (PaidTipsPerUnit <= 0) throw new ArgumentException("Paid tips per unit must be positive.");
            if (FreeBalanceCap < 1) throw new ArgumentException("Free balance cap must be at least one.");
            if (string.IsNullOrWhiteSpace(StreamerName)) throw new ArgumentException("Streamer name is required.");
            if (BusyTimeoutMilliseconds <= 0) throw new ArgumentException("Busy timeout must be positive.");
            if (Keywords == null || Keywords.Count == 0) throw new ArgumentException("At least one keyword is required.");
            foreach (string keyword in Keywords)
            {
                if (string.IsNullOrWhiteSpace(keyword)) throw new ArgumentException("Keywords cannot be empty.");
                if (keyword.Trim() != keyword || ContainsWhitespace(keyword))
                    throw new ArgumentException("Each keyword must be one trimmed, whitespace-delimited token.");
            }
        }

        private static bool ContainsWhitespace(string value)
        {
            foreach (char c in value) if (char.IsWhiteSpace(c)) return true;
            return false;
        }
    }

    public static class TipBotConfiguration
    {
        public static TipBotSettings Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentNullException("path");
            using (FileStream stream = File.OpenRead(path))
            {
                var serializer = new DataContractJsonSerializer(typeof(TipBotSettings));
                var settings = (TipBotSettings)serializer.ReadObject(stream);
                if (settings == null) throw new InvalidDataException("Configuration is empty.");
                settings.Validate();
                return settings;
            }
        }

        public static void Save(string path, TipBotSettings settings)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentNullException("path");
            if (settings == null) throw new ArgumentNullException("settings");
            settings.Validate();
            using (FileStream stream = File.Create(path))
            using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, true, true))
            {
                new DataContractJsonSerializer(typeof(TipBotSettings)).WriteObject(writer, settings);
                writer.Flush();
            }
        }
    }
}
