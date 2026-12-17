using System;
using System.Collections.Generic;
using System.Data.SQLite;

namespace TipBot.Internal
{
    internal sealed class UserRecord
    {
        internal string TwitchUserId;
        internal string Login;
        internal string DisplayName;
        internal long FreeBalance;
        internal long PaidBalance;
        internal string ChatColor;
        internal string Note;
        internal bool TipBlocked;
    }

    internal static class UserStore
    {
        internal static UserRecord FindById(SQLiteConnection connection, string twitchUserId)
        {
            using (SQLiteCommand command = SqliteDatabase.Command(connection,
                "SELECT twitch_user_id, login, display_name, free_balance, paid_balance, chat_color, admin_note, tip_blocked FROM users WHERE twitch_user_id = $id;"))
            {
                command.Parameters.AddWithValue("$id", twitchUserId);
                using (SQLiteDataReader reader = command.ExecuteReader())
                {
                    return reader.Read() ? ReadUser(reader) : null;
                }
            }
        }

        internal static List<UserRecord> FindByNormalizedName(SQLiteConnection connection, string normalizedName)
        {
            var users = new List<UserRecord>();
            using (SQLiteCommand command = SqliteDatabase.Command(connection,
                @"SELECT twitch_user_id, login, display_name, free_balance, paid_balance, chat_color, admin_note, tip_blocked
                  FROM users WHERE normalized_login = $name OR normalized_display_name = $name
                  ORDER BY twitch_user_id;"))
            {
                command.Parameters.AddWithValue("$name", normalizedName);
                using (SQLiteDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read()) users.Add(ReadUser(reader));
                }
            }
            return users;
        }

        internal static List<UserRecord> FindAll(SQLiteConnection connection)
        {
            return FindUsers(connection,
                @"SELECT users.twitch_user_id, users.login, users.display_name, users.free_balance, users.paid_balance,
                         users.chat_color, users.admin_note, users.tip_blocked,
                         (SELECT MAX(ledger.ledger_id) FROM ledger
                          WHERE ledger.twitch_user_id = users.twitch_user_id AND ledger.event_type = 'tip') AS last_tip_ledger_id
                  FROM users
                  ORDER BY last_tip_ledger_id IS NULL, last_tip_ledger_id DESC,
                           users.normalized_display_name, users.normalized_login, users.twitch_user_id;");
        }

        internal static List<UserRecord> FindWithFreeBalanceAbove(SQLiteConnection connection, long cap)
        {
            return FindUsers(connection,
                @"SELECT twitch_user_id, login, display_name, free_balance, paid_balance, chat_color, admin_note, tip_blocked
                  FROM users WHERE free_balance > $cap ORDER BY twitch_user_id;",
                SqliteDatabase.Parameter("$cap", cap));
        }

        private static List<UserRecord> FindUsers(SQLiteConnection connection, string sql, params SQLiteParameter[] parameters)
        {
            var users = new List<UserRecord>();
            using (SQLiteCommand command = SqliteDatabase.Command(connection, sql))
            {
                if (parameters != null) command.Parameters.AddRange(parameters);
                using (SQLiteDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read()) users.Add(ReadUser(reader));
                }
            }
            return users;
        }

        internal static void Insert(SQLiteConnection connection, string id, string login, string displayName,
            string normalizedLogin, string normalizedDisplayName, long freeBalance, long paidBalance, string nowUtc,
            string chatColor = null)
        {
            SqliteDatabase.Execute(connection, @"
INSERT INTO users(twitch_user_id, login, display_name, normalized_login, normalized_display_name,
                  free_balance, paid_balance, created_utc, updated_utc, chat_color)
VALUES ($id, $login, $displayName, $normalizedLogin, $normalizedDisplayName, $free, $paid, $now, $now, $chatColor);",
                SqliteDatabase.Parameter("$id", id), SqliteDatabase.Parameter("$login", login),
                SqliteDatabase.Parameter("$displayName", displayName),
                SqliteDatabase.Parameter("$normalizedLogin", normalizedLogin),
                SqliteDatabase.Parameter("$normalizedDisplayName", normalizedDisplayName),
                SqliteDatabase.Parameter("$free", freeBalance), SqliteDatabase.Parameter("$paid", paidBalance),
                SqliteDatabase.Parameter("$now", nowUtc), SqliteDatabase.Parameter("$chatColor", chatColor));
        }

        internal static void UpdateIdentity(SQLiteConnection connection, string id, string login, string displayName,
            string normalizedLogin, string normalizedDisplayName, string nowUtc, string chatColor = null)
        {
            SqliteDatabase.Execute(connection, @"
UPDATE users SET login = $login, display_name = $displayName, normalized_login = $normalizedLogin,
                 normalized_display_name = $normalizedDisplayName, chat_color = COALESCE($chatColor, chat_color),
                 updated_utc = $now
WHERE twitch_user_id = $id;",
                SqliteDatabase.Parameter("$login", login), SqliteDatabase.Parameter("$displayName", displayName),
                SqliteDatabase.Parameter("$normalizedLogin", normalizedLogin),
                SqliteDatabase.Parameter("$normalizedDisplayName", normalizedDisplayName),
                SqliteDatabase.Parameter("$chatColor", chatColor), SqliteDatabase.Parameter("$now", nowUtc),
                SqliteDatabase.Parameter("$id", id));
        }

        internal static void UpdateBalances(SQLiteConnection connection, string id, long freeBalance, long paidBalance, string nowUtc)
        {
            SqliteDatabase.Execute(connection,
                "UPDATE users SET free_balance = $free, paid_balance = $paid, updated_utc = $now WHERE twitch_user_id = $id;",
                SqliteDatabase.Parameter("$free", freeBalance), SqliteDatabase.Parameter("$paid", paidBalance),
                SqliteDatabase.Parameter("$now", nowUtc), SqliteDatabase.Parameter("$id", id));
        }

        internal static void UpdateNote(SQLiteConnection connection, string id, string note, string nowUtc)
        {
            SqliteDatabase.Execute(connection,
                "UPDATE users SET admin_note = $note, updated_utc = $now WHERE twitch_user_id = $id;",
                SqliteDatabase.Parameter("$note", note), SqliteDatabase.Parameter("$now", nowUtc),
                SqliteDatabase.Parameter("$id", id));
        }

        internal static void UpdateChatColor(SQLiteConnection connection, string id, string chatColor, string nowUtc)
        {
            if (chatColor == null) return;
            SqliteDatabase.Execute(connection,
                "UPDATE users SET chat_color = $chatColor, updated_utc = $now WHERE twitch_user_id = $id;",
                SqliteDatabase.Parameter("$chatColor", chatColor), SqliteDatabase.Parameter("$now", nowUtc),
                SqliteDatabase.Parameter("$id", id));
        }

        internal static void UpdateTipBlocked(SQLiteConnection connection, string id, bool blocked, string nowUtc)
        {
            SqliteDatabase.Execute(connection,
                "UPDATE users SET tip_blocked = $blocked, updated_utc = $now WHERE twitch_user_id = $id;",
                SqliteDatabase.Parameter("$blocked", blocked ? 1 : 0), SqliteDatabase.Parameter("$now", nowUtc),
                SqliteDatabase.Parameter("$id", id));
        }

        private static UserRecord ReadUser(SQLiteDataReader reader)
        {
            return new UserRecord
            {
                TwitchUserId = reader.GetString(0),
                Login = reader.GetString(1),
                DisplayName = reader.GetString(2),
                FreeBalance = reader.GetInt64(3),
                PaidBalance = reader.GetInt64(4),
                ChatColor = reader.IsDBNull(5) ? null : reader.GetString(5),
                Note = reader.GetString(6),
                TipBlocked = reader.GetInt64(7) != 0
            };
        }
    }
}
