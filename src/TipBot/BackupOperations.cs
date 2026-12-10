using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;

namespace TipBot
{
    public sealed partial class TipBotEngine
    {
        public BackupResult Backup(string backupDirectory, int retention = 10)
        {
            if (string.IsNullOrWhiteSpace(backupDirectory)) throw new ArgumentNullException("backupDirectory");
            if (retention < 1) throw new ArgumentOutOfRangeException("retention", "Retention must keep at least one backup.");
            string directory = Path.GetFullPath(backupDirectory);
            Directory.CreateDirectory(directory);
            DateTimeOffset now = _clock.UtcNow;
            string fileName = "tipbot-" + now.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfffffff'Z'", CultureInfo.InvariantCulture)
                + "-" + Guid.NewGuid().ToString("N") + ".db";
            string backupPath = Path.Combine(directory, fileName);

            try
            {
                using (SQLiteConnection source = _database.OpenConnection())
                using (SQLiteConnection destination = CreateBackupConnection(backupPath))
                {
                    source.BackupDatabase(destination, "main", "main", -1, null, 100);
                }
                VerifyBackup(backupPath);
            }
            catch
            {
                if (File.Exists(backupPath)) File.Delete(backupPath);
                throw;
            }

            int deleted = ApplyRetention(directory, retention);
            return new BackupResult
            {
                BackupPath = backupPath,
                CreatedUtc = now,
                IntegrityCheckPassed = true,
                DeletedBackups = deleted
            };
        }

        private static SQLiteConnection CreateBackupConnection(string path)
        {
            var builder = new SQLiteConnectionStringBuilder
            {
                DataSource = path,
                Version = 3,
                Pooling = false,
                ForeignKeys = true
            };
            var connection = new SQLiteConnection(builder.ToString());
            connection.Open();
            return connection;
        }

        private static void VerifyBackup(string path)
        {
            using (SQLiteConnection connection = CreateBackupConnection(path))
            {
                using (SQLiteCommand command = new SQLiteCommand("PRAGMA integrity_check;", connection))
                using (SQLiteDataReader reader = command.ExecuteReader())
                {
                    bool found = false;
                    while (reader.Read())
                    {
                        found = true;
                        if (!string.Equals(reader.GetString(0), "ok", StringComparison.OrdinalIgnoreCase))
                            throw new IOException("SQLite backup integrity check failed.");
                    }
                    if (!found) throw new IOException("SQLite backup integrity check returned no result.");
                }
                object foreignKeyViolation;
                using (SQLiteCommand command = new SQLiteCommand("PRAGMA foreign_key_check;", connection))
                {
                    foreignKeyViolation = command.ExecuteScalar();
                }
                if (foreignKeyViolation != null) throw new IOException("SQLite backup foreign key check failed.");
            }
        }

        private static int ApplyRetention(string directory, int retention)
        {
            List<FileInfo> backups = new DirectoryInfo(directory).GetFiles("tipbot-*.db", SearchOption.TopDirectoryOnly)
                .OrderByDescending(file => file.Name, StringComparer.Ordinal).ToList();
            int deleted = 0;
            foreach (FileInfo file in backups.Skip(retention))
            {
                file.Delete();
                deleted++;
            }
            return deleted;
        }
    }
}
