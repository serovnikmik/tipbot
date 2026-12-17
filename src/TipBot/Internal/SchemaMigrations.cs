using System;
using System.Data.SQLite;
using System.Globalization;

namespace TipBot.Internal
{
    internal static class SchemaMigrations
    {
        private const int CurrentVersion = 8;

        internal static void Apply(SqliteDatabase database, string nowUtc)
        {
            database.Write(connection =>
            {
                int version = Convert.ToInt32(SqliteDatabase.Scalar(connection, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
                if (version > CurrentVersion) throw new InvalidOperationException("Database schema is newer than this library.");
                if (version < 1) ApplyVersion1(connection, nowUtc);
                if (version < 2) ApplyVersion2(connection, nowUtc);
                if (version < 3) ApplyVersion3(connection, nowUtc);
                if (version < 4) ApplyVersion4(connection, nowUtc);
                if (version < 5) ApplyVersion5(connection, nowUtc);
                if (version < 6) ApplyVersion6(connection, nowUtc);
                if (version < 7) ApplyVersion7(connection, nowUtc);
                if (version < 8) ApplyVersion8(connection, nowUtc);
                SqliteDatabase.Execute(connection, "PRAGMA user_version = " + CurrentVersion.ToString(CultureInfo.InvariantCulture) + ";");
                return true;
            });
        }

        private static void ApplyVersion8(SQLiteConnection connection, string nowUtc)
        {
            SqliteDatabase.Execute(connection,
                "CREATE INDEX IF NOT EXISTS ix_ledger_user_event_id ON ledger(twitch_user_id, event_type, ledger_id);");
            SqliteDatabase.Execute(connection,
                "INSERT OR IGNORE INTO schema_migrations(version, applied_utc) VALUES (8, $now);",
                SqliteDatabase.Parameter("$now", nowUtc));
        }

        private static void ApplyVersion7(SQLiteConnection connection, string nowUtc)
        {
            const string sql = @"
CREATE TABLE daily_grants_v7 (
    twitch_user_id TEXT NOT NULL REFERENCES users(twitch_user_id) ON DELETE CASCADE,
    local_date TEXT NOT NULL,
    grant_type TEXT NOT NULL CHECK (grant_type IN ('initial', 'daily')),
    free_granted INTEGER NOT NULL CHECK (free_granted BETWEEN 0 AND 2147483647),
    created_utc TEXT NOT NULL,
    PRIMARY KEY (twitch_user_id, local_date)
);
INSERT INTO daily_grants_v7(twitch_user_id, local_date, grant_type, free_granted, created_utc)
SELECT twitch_user_id, local_date, grant_type, free_granted, created_utc FROM daily_grants;
DROP TABLE daily_grants;
ALTER TABLE daily_grants_v7 RENAME TO daily_grants;
";
            SqliteDatabase.Execute(connection, sql);
            SqliteDatabase.Execute(connection,
                "INSERT OR IGNORE INTO schema_migrations(version, applied_utc) VALUES (7, $now);",
                SqliteDatabase.Parameter("$now", nowUtc));
        }

        private static void ApplyVersion6(SQLiteConnection connection, string nowUtc)
        {
            SqliteDatabase.Execute(connection,
                "ALTER TABLE users ADD COLUMN tip_blocked INTEGER NOT NULL DEFAULT 0 CHECK (tip_blocked IN (0, 1));");
            SqliteDatabase.Execute(connection,
                "INSERT OR IGNORE INTO schema_migrations(version, applied_utc) VALUES (6, $now);",
                SqliteDatabase.Parameter("$now", nowUtc));
        }

        private static void ApplyVersion5(SQLiteConnection connection, string nowUtc)
        {
            SqliteDatabase.Execute(connection,
                "ALTER TABLE users ADD COLUMN admin_note TEXT NOT NULL DEFAULT '' CHECK (length(admin_note) <= 1000);");
            SqliteDatabase.Execute(connection,
                "INSERT OR IGNORE INTO schema_migrations(version, applied_utc) VALUES (5, $now);",
                SqliteDatabase.Parameter("$now", nowUtc));
        }

        private static void ApplyVersion4(SQLiteConnection connection, string nowUtc)
        {
            const string sql = @"
CREATE TABLE daily_grants_v4 (
    twitch_user_id TEXT NOT NULL REFERENCES users(twitch_user_id) ON DELETE CASCADE,
    local_date TEXT NOT NULL,
    grant_type TEXT NOT NULL CHECK (grant_type IN ('initial', 'daily')),
    free_granted INTEGER NOT NULL CHECK (free_granted BETWEEN 0 AND 3),
    created_utc TEXT NOT NULL,
    PRIMARY KEY (twitch_user_id, local_date)
);
INSERT INTO daily_grants_v4(twitch_user_id, local_date, grant_type, free_granted, created_utc)
SELECT twitch_user_id, local_date, grant_type, free_granted, created_utc FROM daily_grants;
DROP TABLE daily_grants;
ALTER TABLE daily_grants_v4 RENAME TO daily_grants;

CREATE TABLE IF NOT EXISTS donations (
    donation_id TEXT NOT NULL PRIMARY KEY,
    donor_name TEXT NOT NULL,
    amount_rub TEXT NOT NULL,
    message TEXT NOT NULL,
    donation_type TEXT NOT NULL,
    created_utc TEXT NOT NULL,
    processed_utc TEXT NOT NULL,
    outcome TEXT NOT NULL,
    credited_paid INTEGER NOT NULL,
    is_test INTEGER NOT NULL DEFAULT 0 CHECK (is_test IN (0, 1)),
    test_marked_utc TEXT NULL
);
CREATE INDEX IF NOT EXISTS ix_donations_processed ON donations(processed_utc DESC, donation_id DESC);
";
            SqliteDatabase.Execute(connection, sql);
            SqliteDatabase.Execute(connection,
                "INSERT OR IGNORE INTO schema_migrations(version, applied_utc) VALUES (4, $now);",
                SqliteDatabase.Parameter("$now", nowUtc));
        }

        private static void ApplyVersion3(SQLiteConnection connection, string nowUtc)
        {
            const string sql = @"
CREATE TABLE IF NOT EXISTS app_state (
    key TEXT NOT NULL PRIMARY KEY,
    value TEXT NOT NULL,
    updated_utc TEXT NOT NULL
);
";
            SqliteDatabase.Execute(connection, sql);
            SqliteDatabase.Execute(connection, @"
INSERT OR IGNORE INTO app_state(key, value, updated_utc) VALUES ('tips_paused', '0', $now);
INSERT OR IGNORE INTO schema_migrations(version, applied_utc) VALUES (3, $now);",
                SqliteDatabase.Parameter("$now", nowUtc));
        }

        private static void ApplyVersion2(SQLiteConnection connection, string nowUtc)
        {
            const string sql = @"
ALTER TABLE outbox ADD COLUMN twitch_user_id TEXT NULL;
ALTER TABLE outbox ADD COLUMN user_color TEXT NULL;
ALTER TABLE outbox ADD COLUMN palette_index INTEGER NULL CHECK (palette_index BETWEEN 0 AND 7);
ALTER TABLE users ADD COLUMN chat_color TEXT NULL;
";
            SqliteDatabase.Execute(connection, sql);
            SqliteDatabase.Execute(connection,
                "INSERT OR IGNORE INTO schema_migrations(version, applied_utc) VALUES (2, $now);",
                SqliteDatabase.Parameter("$now", nowUtc));
        }

        private static void ApplyVersion1(SQLiteConnection connection, string nowUtc)
        {
            const string sql = @"
CREATE TABLE IF NOT EXISTS schema_migrations (
    version INTEGER NOT NULL PRIMARY KEY,
    applied_utc TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS users (
    twitch_user_id TEXT NOT NULL PRIMARY KEY,
    login TEXT NOT NULL,
    display_name TEXT NOT NULL,
    normalized_login TEXT NOT NULL UNIQUE,
    normalized_display_name TEXT NOT NULL,
    free_balance INTEGER NOT NULL CHECK (free_balance >= 0),
    paid_balance INTEGER NOT NULL CHECK (paid_balance >= 0),
    created_utc TEXT NOT NULL,
    updated_utc TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_users_normalized_display_name ON users(normalized_display_name);

CREATE TABLE IF NOT EXISTS daily_grants (
    twitch_user_id TEXT NOT NULL REFERENCES users(twitch_user_id) ON DELETE CASCADE,
    local_date TEXT NOT NULL,
    grant_type TEXT NOT NULL CHECK (grant_type IN ('initial', 'daily')),
    free_granted INTEGER NOT NULL CHECK (free_granted IN (0, 1)),
    created_utc TEXT NOT NULL,
    PRIMARY KEY (twitch_user_id, local_date)
);

CREATE TABLE IF NOT EXISTS ledger (
    ledger_id INTEGER PRIMARY KEY AUTOINCREMENT,
    twitch_user_id TEXT NOT NULL REFERENCES users(twitch_user_id) ON DELETE CASCADE,
    event_type TEXT NOT NULL,
    event_key TEXT NOT NULL,
    free_delta INTEGER NOT NULL,
    paid_delta INTEGER NOT NULL,
    reason TEXT NOT NULL,
    created_utc TEXT NOT NULL,
    UNIQUE (event_type, event_key)
);
CREATE INDEX IF NOT EXISTS ix_ledger_user ON ledger(twitch_user_id, ledger_id);

CREATE TABLE IF NOT EXISTS processed_events (
    event_type TEXT NOT NULL,
    event_key TEXT NOT NULL,
    result_json TEXT NOT NULL,
    processed_utc TEXT NOT NULL,
    PRIMARY KEY (event_type, event_key)
);

CREATE TABLE IF NOT EXISTS outbox (
    outbox_id INTEGER PRIMARY KEY AUTOINCREMENT,
    source_event_type TEXT NOT NULL,
    source_event_key TEXT NOT NULL,
    kind TEXT NOT NULL,
    payload TEXT NOT NULL,
    status TEXT NOT NULL CHECK (status IN ('pending', 'claimed', 'acknowledged', 'dead')),
    attempts INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    available_utc TEXT NOT NULL,
    claim_token TEXT NULL,
    claim_until_utc TEXT NULL,
    last_error TEXT NULL,
    created_utc TEXT NOT NULL,
    updated_utc TEXT NOT NULL,
    UNIQUE (source_event_type, source_event_key)
);
CREATE INDEX IF NOT EXISTS ix_outbox_pending ON outbox(status, available_utc, outbox_id);
CREATE INDEX IF NOT EXISTS ix_outbox_claim ON outbox(status, claim_until_utc);
";
            SqliteDatabase.Execute(connection, sql);
            SqliteDatabase.Execute(connection,
                "INSERT OR IGNORE INTO schema_migrations(version, applied_utc) VALUES (1, $now);",
                SqliteDatabase.Parameter("$now", nowUtc));
        }
    }
}
