using System;
using System.Data;
using System.Data.SQLite;
using System.Globalization;
using System.IO;

namespace TipBot.Internal
{
    internal sealed class SqliteDatabase
    {
        internal const string ChatEvent = "chat";
        internal const string TipEvent = "tip";
        internal const string DonationEvent = "donation";
        internal const string AdminGrantEvent = "admin-grant";
        internal const string AdminPanelAdjustEvent = "admin-panel-adjust";
        internal const string AdminPanelDailyEvent = "admin-panel-daily";
        internal const string AdminPanelNoteEvent = "admin-panel-note";
        internal const string AdminPanelSettingsEvent = "admin-panel-settings";
        internal const string AdminPanelCommandProfileEvent = "admin-panel-command-profile";
        internal const string AdminPanelTipSoundVolumeEvent = "admin-panel-tip-sound-volume";
        internal const string UserTipBlockEvent = "user-tip-block";

        private readonly string _connectionString;
        private readonly int _busyTimeoutMilliseconds;

        internal SqliteDatabase(string databasePath, int busyTimeoutMilliseconds, IClock clock)
        {
            if (string.IsNullOrWhiteSpace(databasePath)) throw new ArgumentNullException("databasePath");
            string fullPath = Path.GetFullPath(databasePath);
            string directory = Path.GetDirectoryName(fullPath);
            if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);
            _busyTimeoutMilliseconds = busyTimeoutMilliseconds;
            var builder = new SQLiteConnectionStringBuilder
            {
                DataSource = fullPath,
                Version = 3,
                Pooling = false,
                ForeignKeys = true,
                DefaultTimeout = Math.Max(1, busyTimeoutMilliseconds / 1000)
            };
            _connectionString = builder.ToString();
            ConfigureWal();
            SchemaMigrations.Apply(this, TimeFormat.Utc(clock.UtcNow));
        }

        internal SQLiteConnection OpenConnection()
        {
            var connection = new SQLiteConnection(_connectionString);
            try
            {
                connection.Open();
                Execute(connection, "PRAGMA foreign_keys = ON;");
                Execute(connection, "PRAGMA busy_timeout = " + _busyTimeoutMilliseconds.ToString(CultureInfo.InvariantCulture) + ";");
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        private void ConfigureWal()
        {
            using (var connection = OpenConnection())
            {
                object mode = Scalar(connection, "PRAGMA journal_mode = WAL;");
                if (!string.Equals(Convert.ToString(mode, CultureInfo.InvariantCulture), "wal", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("SQLite WAL journal mode could not be enabled.");
            }
        }

        internal T Read<T>(Func<SQLiteConnection, T> action)
        {
            using (var connection = OpenConnection())
            {
                return action(connection);
            }
        }

        internal T Write<T>(Func<SQLiteConnection, T> action)
        {
            using (var connection = OpenConnection())
            {
                Execute(connection, "BEGIN IMMEDIATE;");
                bool committed = false;
                try
                {
                    T result = action(connection);
                    Execute(connection, "COMMIT;");
                    committed = true;
                    return result;
                }
                finally
                {
                    if (!committed) Execute(connection, "ROLLBACK;");
                }
            }
        }

        internal static SQLiteCommand Command(SQLiteConnection connection, string sql)
        {
            return new SQLiteCommand(sql, connection);
        }

        internal static int Execute(SQLiteConnection connection, string sql, params SQLiteParameter[] parameters)
        {
            using (SQLiteCommand command = Command(connection, sql))
            {
                if (parameters != null) command.Parameters.AddRange(parameters);
                return command.ExecuteNonQuery();
            }
        }

        internal static object Scalar(SQLiteConnection connection, string sql, params SQLiteParameter[] parameters)
        {
            using (SQLiteCommand command = Command(connection, sql))
            {
                if (parameters != null) command.Parameters.AddRange(parameters);
                return command.ExecuteScalar();
            }
        }

        internal static SQLiteParameter Parameter(string name, object value)
        {
            return new SQLiteParameter(name, value ?? DBNull.Value);
        }
    }
}
