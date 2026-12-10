using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace TipBot.Internal
{
    internal static class Guard
    {
        internal static string Required(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException(name + " is required.", name);
            return value.Trim();
        }

        internal static string TwitchId(string value)
        {
            return Required(value, "TwitchUserId");
        }

        internal static string NormalizeName(string value)
        {
            return Required(value, "Name").ToLowerInvariant();
        }
    }

    internal static class TimeFormat
    {
        internal static string Utc(DateTimeOffset value)
        {
            return value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", System.Globalization.CultureInfo.InvariantCulture);
        }

        internal static DateTimeOffset ParseUtc(string value)
        {
            return DateTimeOffset.ParseExact(value, "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal);
        }

        internal static string LocalDate(DateTimeOffset utcNow, TimeZoneInfo timeZone)
        {
            return TimeZoneInfo.ConvertTime(utcNow, timeZone).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    internal static class ResultJson
    {
        internal static string Serialize<T>(T value)
        {
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var stream = new MemoryStream())
            {
                serializer.WriteObject(stream, value);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        internal static T Deserialize<T>(string value)
        {
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(value)))
            {
                return (T)serializer.ReadObject(stream);
            }
        }
    }
}
