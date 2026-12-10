using System;
using System.Globalization;
using System.Data.SQLite;

namespace TipBot.Internal
{
    internal static class ChatColorPalette
    {
        internal const int Count = 8;

        private static readonly string[] Colors =
        {
            "#7FFF00", "#00E5FF", "#FFD700", "#FF69B4",
            "#B794F6", "#FFA500", "#40E0D0", "#ADFF2F"
        };

        internal static string Normalize(string value)
        {
            if (value == null) return null;
            string color = value.Trim();
            if (color.Length != 7 || color[0] != '#') return null;
            for (int i = 1; i < color.Length; i++)
            {
                char c = color[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    return null;
            }
            return color.ToUpperInvariant();
        }

        internal static string Color(int paletteIndex)
        {
            if (paletteIndex < 0 || paletteIndex >= Colors.Length)
                throw new ArgumentOutOfRangeException("paletteIndex");
            return Colors[paletteIndex];
        }

        internal static int Next(SQLiteConnection connection)
        {
            object value = SqliteDatabase.Scalar(connection, "SELECT MAX(palette_index) FROM outbox;");
            int previous = value == null || value == DBNull.Value
                ? -1
                : Convert.ToInt32(value, CultureInfo.InvariantCulture);
            return (previous + 1) % Count;
        }
    }
}
