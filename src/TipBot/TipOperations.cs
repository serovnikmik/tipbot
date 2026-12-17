using System;
using System.Data.SQLite;
using System.Globalization;
using TipBot.Internal;

namespace TipBot
{
    public sealed partial class TipBotEngine
    {
        public TipResult ConsumeTip(TipRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            string eventId = Guard.Required(request.EventId, "EventId");
            string userId = Guard.TwitchId(request.TwitchUserId);
            string requestedColor = ChatColorPalette.Normalize(request.ChatColor);
            string nowUtc = TimeFormat.Utc(_clock.UtcNow);

            return _database.Write(connection =>
            {
                TipResult duplicate;
                if (EventStore.TryGet(connection, SqliteDatabase.TipEvent, eventId, out duplicate))
                {
                    duplicate.IsDuplicate = true;
                    return duplicate;
                }

                UserRecord user = UserStore.FindById(connection, userId);
                if (user == null)
                {
                    TipResult missing = new TipResult
                    {
                        Outcome = TipOutcome.UserNotFound,
                        TwitchUserId = userId,
                        SpentBalance = BalanceKind.None
                    };
                    EventStore.Save(connection, SqliteDatabase.TipEvent, eventId, missing, nowUtc);
                    return missing;
                }

                if (GetTipsPaused(connection))
                {
                    TipResult paused = new TipResult
                    {
                        Outcome = TipOutcome.Paused,
                        TwitchUserId = userId,
                        SpentBalance = BalanceKind.None,
                        FreeBalance = user.FreeBalance,
                        PaidBalance = user.PaidBalance
                    };
                    EventStore.Save(connection, SqliteDatabase.TipEvent, eventId, paused, nowUtc);
                    return paused;
                }

                if (user.TipBlocked)
                {
                    TipResult blocked = new TipResult
                    {
                        Outcome = TipOutcome.Blocked,
                        TwitchUserId = userId,
                        SpentBalance = BalanceKind.None,
                        FreeBalance = user.FreeBalance,
                        PaidBalance = user.PaidBalance
                    };
                    EventStore.Save(connection, SqliteDatabase.TipEvent, eventId, blocked, nowUtc);
                    return blocked;
                }

                UserStore.UpdateChatColor(connection, userId, requestedColor, nowUtc);
                string userColor = requestedColor ?? user.ChatColor;

                if (user.FreeBalance == 0 && user.PaidBalance == 0)
                {
                    TipResult empty = new TipResult
                    {
                        Outcome = TipOutcome.NoBalance,
                        TwitchUserId = userId,
                        SpentBalance = BalanceKind.None,
                        FreeBalance = user.FreeBalance,
                        PaidBalance = user.PaidBalance
                    };
                    EventStore.Save(connection, SqliteDatabase.TipEvent, eventId, empty, nowUtc);
                    return empty;
                }

                BalanceKind spent = user.FreeBalance > 0 ? BalanceKind.Free : BalanceKind.Paid;
                if (spent == BalanceKind.Free) user.FreeBalance--;
                else user.PaidBalance--;
                UserStore.UpdateBalances(connection, userId, user.FreeBalance, user.PaidBalance, nowUtc);
                EventStore.AddLedger(connection, userId, SqliteDatabase.TipEvent, eventId,
                    spent == BalanceKind.Free ? -1 : 0, spent == BalanceKind.Paid ? -1 : 0, "tip", nowUtc);

                string alertText = user.DisplayName + " типнул " + _settings.StreamerName.Trim();
                int? paletteIndex = userColor == null ? (int?)ChatColorPalette.Next(connection) : null;
                SqliteDatabase.Execute(connection, @"
INSERT INTO outbox(source_event_type, source_event_key, kind, payload, status, attempts,
                   available_utc, claim_token, claim_until_utc, last_error, created_utc, updated_utc,
                   twitch_user_id, user_color, palette_index)
VALUES ($type, $key, 'tip', $payload, 'pending', 0, $now, NULL, NULL, NULL, $now, $now,
        $twitchUserId, $userColor, $paletteIndex);",
                    SqliteDatabase.Parameter("$type", SqliteDatabase.TipEvent),
                    SqliteDatabase.Parameter("$key", eventId), SqliteDatabase.Parameter("$payload", alertText),
                    SqliteDatabase.Parameter("$now", nowUtc), SqliteDatabase.Parameter("$twitchUserId", userId),
                    SqliteDatabase.Parameter("$userColor", userColor), SqliteDatabase.Parameter("$paletteIndex", paletteIndex));
                long outboxId = Convert.ToInt64(SqliteDatabase.Scalar(connection, "SELECT last_insert_rowid();"),
                    CultureInfo.InvariantCulture);
                var result = new TipResult
                {
                    Outcome = TipOutcome.Success,
                    TwitchUserId = userId,
                    SpentBalance = spent,
                    FreeBalance = user.FreeBalance,
                    PaidBalance = user.PaidBalance,
                    OutboxId = outboxId,
                    AlertText = alertText
                };
                EventStore.Save(connection, SqliteDatabase.TipEvent, eventId, result, nowUtc);
                return result;
            });
        }
    }
}
