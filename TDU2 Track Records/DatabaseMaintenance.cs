using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;

namespace TDU2_Track_Records
{
    internal static class DatabaseMaintenance
    {
        internal static string ResolvePath(string connectionString)
        {
            string path = new SQLiteConnectionStringBuilder(connectionString).DataSource;
            if (string.IsNullOrWhiteSpace(path) || path == ":memory:")
                throw new InvalidOperationException("The configured database is not a local file.");
            if (path.StartsWith("|DataDirectory|", StringComparison.OrdinalIgnoreCase))
                path = Path.Combine(AppData.DirectoryPath, path.Substring("|DataDirectory|".Length).TrimStart('\\', '/'));
            return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, path));
        }

        internal static string Check(string path, string reference)
        {
            using (var current = Open(path, readOnly: true))
            {
                CheckIntegrity(current);
                if (!File.Exists(reference))
                    return "SQLite integrity check passed. The reference database is unavailable for schema comparison.";

                using (var expected = Open(reference, readOnly: true))
                {
                    var currentSchema = ReadSchema(current);
                    var expectedSchema = ReadSchema(expected);
                    if (currentSchema.ContainsKey("events") && expectedSchema.TryGetValue("tracks", out var legacyEvents)
                        && !expectedSchema.ContainsKey("events"))
                    {
                        expectedSchema.Remove("tracks");
                        expectedSchema.Add("events", legacyEvents);
                    }
                    var differences = new List<string>();
                    int currentVersion = SchemaVersion(current);
                    int expectedVersion = SchemaVersion(expected);
                    if (currentVersion < expectedVersion)
                        differences.Add($"schema version {currentVersion} → {expectedVersion}");

                    foreach (var table in expectedSchema)
                    {
                        if (!currentSchema.TryGetValue(table.Key, out var currentTable))
                        {
                            differences.Add(table.Key + " (missing table)");
                            continue;
                        }
                        foreach (var column in table.Value.Columns)
                        {
                            if (!currentTable.Columns.TryGetValue(column.Key, out var definition) || !definition.Equals(column.Value))
                                differences.Add(table.Key + "." + column.Key);
                        }
                        foreach (var column in currentTable.Columns)
                        {
                            if (column.Value.NotNull && column.Value.DefaultSql == null &&
                                !table.Value.Columns.ContainsKey(column.Key))
                                differences.Add(table.Key + "." + column.Key + " (extra required column)");
                        }
                        if (!currentTable.UniqueKeys.SetEquals(table.Value.UniqueKeys))
                            differences.Add(table.Key + " (unique keys)");
                        if (!currentTable.ForeignKeys.SetEquals(table.Value.ForeignKeys))
                            differences.Add(table.Key + " (foreign keys)");
                    }

                    return differences.Count == 0
                        ? "SQLite integrity check passed. The release's required tables, columns and key constraints match."
                        : $"SQLite integrity check passed, but {differences.Count} required schema entries differ. " +
                          $"A data migration is recommended before using this release with this database. " +
                          $"Examples: {string.Join(", ", differences.Take(5))}.";
                }
            }
        }

        internal static string CreateBackup(string path)
        {
            string folder = Path.Combine(Path.GetDirectoryName(path), "backups");
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, $"track-records-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db");
            string temporary = file + ".partial";
            try
            {
                using (var source = Open(path, readOnly: true))
                using (var command = source.CreateCommand())
                {
                    command.CommandText = "VACUUM INTO @file";
                    command.Parameters.AddWithValue("@file", temporary);
                    command.ExecuteNonQuery();
                }
                using (var backup = Open(temporary, readOnly: true))
                    CheckIntegrity(backup);
                File.Move(temporary, file);
                return file;
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }

        internal static string Optimize(string path)
        {
            string backup = CreateBackup(path);
            using (var connection = Open(path, readOnly: false))
            {
                CheckIntegrity(connection);
                using (var command = new SQLiteCommand("ANALYZE;", connection))
                    command.ExecuteNonQuery();
            }
            return backup;
        }

        private static SQLiteConnection Open(string path, bool readOnly)
        {
            var settings = new SQLiteConnectionStringBuilder
            {
                DataSource = path,
                ReadOnly = readOnly,
                FailIfMissing = true,
                DefaultTimeout = 10
            };
            var connection = new SQLiteConnection(settings.ConnectionString);
            try
            {
                connection.Open();
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        private static void CheckIntegrity(SQLiteConnection connection)
        {
            using (var command = new SQLiteCommand("PRAGMA quick_check(1);", connection))
            {
                string result = Convert.ToString(command.ExecuteScalar());
                if (result != "ok")
                    throw new InvalidDataException("SQLite reported an integrity problem. Restore a verified backup or recover the database before migrating. " + result);
            }
        }

        private sealed class TableSchema
        {
            internal readonly Dictionary<string, (string Affinity, int PrimaryKey, bool NotNull, string DefaultSql)> Columns =
                new Dictionary<string, (string, int, bool, string)>(StringComparer.OrdinalIgnoreCase);
            internal readonly HashSet<string> UniqueKeys = new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<string> ForeignKeys = new HashSet<string>(StringComparer.Ordinal);
        }

        private static int SchemaVersion(SQLiteConnection connection)
        {
            using (var command = new SQLiteCommand("PRAGMA user_version;", connection))
                return Convert.ToInt32(command.ExecuteScalar());
        }

        private static Dictionary<string, TableSchema> ReadSchema(SQLiteConnection connection)
        {
            const string sql = @"
                SELECT m.name, p.name, p.type, p.pk, p.[notnull], p.dflt_value
                FROM sqlite_master m JOIN pragma_table_info(m.name) p
                WHERE m.type='table' AND substr(m.name, 1, 7) <> 'sqlite_';";
            var tables = new Dictionary<string, TableSchema>(StringComparer.OrdinalIgnoreCase);
            using (var command = new SQLiteCommand(sql, connection))
            using (var rows = command.ExecuteReader())
            {
                while (rows.Read())
                {
                    string table = rows.GetString(0);
                    if (!tables.TryGetValue(table, out var schema))
                    {
                        schema = new TableSchema();
                        tables.Add(table, schema);
                    }
                    schema.Columns.Add(rows.GetString(1), (Affinity(rows.GetString(2)), rows.GetInt32(3),
                        rows.GetInt32(4) != 0, rows.IsDBNull(5) ? null : rows.GetString(5)));
                }
            }

            const string keys = @"
                SELECT table_name, 0, GROUP_CONCAT(part, '|') || COALESCE(' ' || MAX(extra_sql), '')
                FROM (
                    SELECT m.name AS table_name, i.name AS index_name,
                           printf('%Q:%d:%Q', UPPER(x.name), x.[desc], UPPER(x.coll)) AS part,
                           CASE WHEN i.partial=1 OR x.cid=-2 THEN d.sql END AS extra_sql
                    FROM sqlite_master m
                    JOIN pragma_index_list(m.name) i
                    JOIN pragma_index_xinfo(i.name) x
                    LEFT JOIN sqlite_master d ON d.type='index' AND d.name=i.name
                    WHERE m.type='table' AND substr(m.name, 1, 7)<>'sqlite_' AND i.[unique]=1 AND x.[key]=1
                    ORDER BY m.name, i.name, x.seqno
                ) GROUP BY table_name, index_name
                UNION ALL
                SELECT table_name, 1, GROUP_CONCAT(part, '|')
                FROM (
                    SELECT m.name AS table_name, f.id AS fk_id,
                           printf('%Q:%Q:%Q:%Q:%Q:%Q', UPPER(f.[table]), UPPER(f.[from]), UPPER(f.[to]),
                                  UPPER(f.on_update), UPPER(f.on_delete), UPPER(f.[match])) AS part
                    FROM sqlite_master m JOIN pragma_foreign_key_list(m.name) f
                    WHERE m.type='table' AND substr(m.name, 1, 7)<>'sqlite_'
                    ORDER BY m.name, f.id, f.seq
                ) GROUP BY table_name, fk_id;";
            using (var command = new SQLiteCommand(keys, connection))
            using (var rows = command.ExecuteReader())
            {
                while (rows.Read())
                {
                    var schema = tables[rows.GetString(0)];
                    var constraints = rows.GetInt32(1) == 0 ? schema.UniqueKeys : schema.ForeignKeys;
                    constraints.Add(rows.GetString(2));
                }
            }
            return tables;
        }

        private static string Affinity(string declaredType)
        {
            string type = declaredType.ToUpperInvariant();
            if (type.Contains("INT"))
                return "INTEGER";
            if (type.Contains("CHAR") || type.Contains("CLOB") || type.Contains("TEXT"))
                return "TEXT";
            if (type.Length == 0 || type.Contains("BLOB"))
                return "BLOB";
            return type.Contains("REAL") || type.Contains("FLOA") || type.Contains("DOUB") ? "REAL" : "NUMERIC";
        }
    }
}
