using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TDU2_Track_Records
{
    internal sealed class SavedProfileResult
    {
        public string ProfileKey { get; set; }
        public string ProfileName { get; set; }
        public string EventCode { get; set; }
        public string Kind { get; set; }
        public double Value { get; set; }
        public int? VehicleId { get; set; }
        internal bool HasFixedCar { get; set; }
        internal string VehicleVin { get; set; }
        public string CarName { get; set; }
        public string ResultKey { get; set; }
        public string SourceKind { get; set; }
        internal string SourceRef { get; set; }
        public long? AttemptDate { get; set; }
        public string CarClass { get; set; }
        public int? Conditions { get; set; }
        internal int? Orientation { get; set; }
        internal EventWeather Surface { get; set; }
        internal DrivingSettings DrivingSettings { get; set; }
        internal string DrivingSettingsIdentity { get; set; }
        internal int? FinishRoad { get; set; }
        internal int? EffectiveConditions => Conditions ?? Surface?.Road;
        public bool ReportedAtCentiseconds { get; set; }
        internal IReadOnlyList<string> ArchivedCopies { get; set; }
        internal SavedProfileResult LinkedRanking { get; set; }
        public string ReviewLabel => Label + "  ·  " + ReviewSource;
        internal string ReviewSource =>
            ReportedAtCentiseconds ? "Screenshot result" : SourceKind == "ranking" ? "Saved ranking" :
                ArchivedCopies != null ? "Archived result" : AttemptDate.HasValue
                ? DateTimeOffset.FromUnixTimeSeconds(AttemptDate.Value).ToLocalTime().ToString("g")
                : "Saved attempt";

        internal string SourceLabel => SourceKind == "ranking" ? "Saved ranking" : OriginLabel;

        internal string OriginLabel
        {
            get
            {
                if (ReportedAtCentiseconds || string.Equals(SourceRef, "Screenshot", StringComparison.OrdinalIgnoreCase))
                    return "Screenshot";
                if (SourceRef?.StartsWith("Track Records live save", StringComparison.OrdinalIgnoreCase) == true)
                    return "Live capture";
                if (SourceRef?.IndexOf(@"\TDU2 Event Recorder\", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "Event Recorder";
                if (SourceRef?.IndexOf(".zip!", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    SourceRef?.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) == true ||
                    SourceRef?.EndsWith(".ori", StringComparison.OrdinalIgnoreCase) == true)
                    return "Save backup";
                return "Game save";
            }
        }

        internal DateTime? LocalAttemptTime => AttemptDate.HasValue
            ? (DateTime?)DateTimeOffset.FromUnixTimeSeconds(AttemptDate.Value).LocalDateTime : null;

        public string FormattedValue
        {
            get
            {
                if (Kind == "place")
                    return "Place " + Value.ToString("0", CultureInfo.CurrentCulture);
                if (Kind == "points")
                    return Math.Truncate(Value).ToString("0", CultureInfo.CurrentCulture) + " pts";
                if (Kind == "speed")
                    return EventCatalog.FormatSpeedTrapResult(Value * 3.6 *
                        (MeasurementUnits.IsImperial ? MeasurementUnits.MilesPerKilometer : 1));
                return ReportedAtCentiseconds ? EventCatalog.FormatRaceTime(Convert.ToDecimal(Value)) :
                    EventCatalog.FormatSavedRaceTime(Convert.ToDecimal(Value));
            }
        }

        public string Label => $"{ProfileName}  ·  {FormattedValue}  ·  {CarName ?? "Car unknown"}";
    }

    internal sealed class SavedCarOption
    {
        public int? VehicleId { get; }
        public string Label { get; }

        internal SavedCarOption(int? vehicleId, string label)
        {
            VehicleId = vehicleId;
            Label = label;
        }
    }

    internal static class EventCatalog
    {
        internal const string CasinoTrialCar = @"CASE
            WHEN e.Island='Casino' AND e.RaceType='Time Attack SP' AND e.GameEventCode IN ('CASBACK','CASINO')
            THEN CAST(NULLIF(TRIM(e.RestrictedCar),'') AS INTEGER) END";

        internal static void EnsureSchema(string connectionString)
        {
            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();
                using (var options = new SQLiteCommand("PRAGMA foreign_keys=OFF;", connection))
                    options.ExecuteNonQuery();
                using (var transaction = connection.BeginTransaction())
                {
                    bool hasTracks = TableExists(connection, transaction, "tracks");
                    bool hasEvents = TableExists(connection, transaction, "events");
                    if (hasTracks == hasEvents)
                        throw new InvalidOperationException("Expected exactly one event catalogue table.");
                    if (hasTracks)
                        ExecuteSchema(connection, transaction, "ALTER TABLE tracks RENAME TO events;");
                    SaveGameGarageImport.EnsureColumn(connection, "events", "GameEventCode", "TEXT COLLATE NOCASE", transaction);

                    ExecuteSchema(connection, transaction, @"
                        INSERT INTO events (Name,Island,RaceType,Orientation,RestrictedClass,RestrictedCar,Laps,Runs,GameEventCode)
                        SELECT 'Circuit de Ibiza','Ibiza','Race RMP',0,'A6','402',4,0,'RMI2RA22'
                        WHERE NOT EXISTS (SELECT 1 FROM events WHERE GameEventCode='RMI2RA22' COLLATE NOCASE);");
                    SeedMultiplayerEventCodes(connection, transaction);
                    AddRecordEventName(connection, transaction);
                    ExecuteSchema(connection, transaction, @"
                        CREATE TRIGGER IF NOT EXISTS records_event_name_on_insert AFTER INSERT ON records
                        BEGIN
                            UPDATE records SET eventName=(SELECT Name FROM events WHERE id=NEW.trackId)
                            WHERE id=NEW.id;
                        END;
                        CREATE TRIGGER IF NOT EXISTS records_event_name_on_move AFTER UPDATE OF trackId ON records
                        BEGIN
                            UPDATE records SET eventName=(SELECT Name FROM events WHERE id=NEW.trackId)
                            WHERE id=NEW.id;
                        END;
                        CREATE TRIGGER IF NOT EXISTS records_event_name_on_rename AFTER UPDATE OF Name ON events
                        WHEN OLD.Name IS NOT NEW.Name
                        BEGIN
                            UPDATE records SET eventName=NEW.Name WHERE trackId=NEW.id;
                        END;");
                    LinkCasinoTimeTrials(connection, transaction);
                    transaction.Commit();
                }
            }
        }

        private static void LinkCasinoTimeTrials(SQLiteConnection connection, SQLiteTransaction transaction)
        {
            // Casino progression stores CASBACK as the public best and CASINO as the VIP best.
            const string findTrial = @"
                SELECT trial.id, alias.id
                FROM events trial
                LEFT JOIN events alias ON alias.Island='Casino' AND alias.RaceType='Time Attack SP'
                    AND alias.Name=@Alias COLLATE NOCASE AND alias.GameEventCode=@Code
                WHERE trial.Name=@Name COLLATE NOCASE AND trial.Island='Casino'
                  AND trial.RaceType='Time Attack SP'
                  AND (NULLIF(TRIM(trial.GameEventCode),'') IS NULL OR trial.GameEventCode=@Code)
                  AND NOT EXISTS (
                      SELECT 1 FROM events other
                      WHERE other.id<>trial.id AND other.id IS NOT alias.id
                        AND (other.GameEventCode=@Code OR (other.Name=@Name COLLATE NOCASE
                            AND other.Island=trial.Island AND other.RaceType=trial.RaceType))
                  );";
            const string mergeTrial = @"
                UPDATE events SET GameEventCode=@Code,
                    Runs=COALESCE(Runs,0)+(SELECT COALESCE(Runs,0) FROM events WHERE id=@AliasId)
                WHERE id=@TrialId AND @AliasId IS NOT NULL;
                UPDATE records SET trackId=@TrialId WHERE trackId=@AliasId;
                DELETE FROM events WHERE id=@AliasId;
                UPDATE events SET GameEventCode=@Code WHERE id=@TrialId AND GameEventCode IS NOT @Code;";

            foreach (var (name, code) in new[] { ("Public Casino Time Trial", "CASBACK"), ("VIP Casino Time Trial", "CASINO") })
            {
                using (var command = new SQLiteCommand(findTrial, connection, transaction))
                {
                    command.Parameters.AddWithValue("@Name", name);
                    command.Parameters.AddWithValue("@Code", code);
                    command.Parameters.AddWithValue("@Alias", $"Casino Time Trial ({code})");
                    int trialId;
                    object aliasId;
                    using (var reader = command.ExecuteReader())
                    {
                        if (!reader.Read())
                            continue;
                        trialId = reader.GetInt32(0);
                        aliasId = reader.GetValue(1);
                    }

                    command.CommandText = mergeTrial;
                    command.Parameters.AddWithValue("@TrialId", trialId);
                    command.Parameters.AddWithValue("@AliasId", aliasId);
                    command.ExecuteNonQuery();
                }
            }
        }

        private static void SeedMultiplayerEventCodes(SQLiteConnection connection, SQLiteTransaction transaction)
        {
            using (var command = new SQLiteCommand(@"
                CREATE TABLE IF NOT EXISTS event_catalog_migrations (name TEXT PRIMARY KEY);
                INSERT OR IGNORE INTO event_catalog_migrations (name) VALUES ('multiplayer-event-codes');",
                connection, transaction))
            {
                if (command.ExecuteNonQuery() == 0)
                    return;
            }

            const string sql = @"
                WITH candidates AS (
                    SELECT id FROM events
                    WHERE Name=@Name COLLATE NOCASE AND Island=@Island AND RaceType=@Type
                      AND (@Laps='' OR CAST(Laps AS TEXT)=@Laps)
                )
                UPDATE events
                SET GameEventCode=@Code,
                    RestrictedClass=COALESCE(NULLIF(TRIM(RestrictedClass),''),NULLIF(@Class,'')),
                    RestrictedCar=COALESCE(NULLIF(TRIM(RestrictedCar),''),NULLIF(@Car,''))
                WHERE id=(SELECT MIN(id) FROM candidates HAVING COUNT(*)=1)
                  AND NULLIF(TRIM(GameEventCode),'') IS NULL
                  AND NOT EXISTS (SELECT 1 FROM events WHERE GameEventCode=@Code COLLATE NOCASE);";
            string[] parameters = { "@Code", "@Name", "@Island", "@Type", "@Laps", "@Class", "@Car" };
            using (var source = new StreamReader(typeof(EventCatalog).Assembly
                .GetManifestResourceStream("TDU2_Track_Records.RankedEventCodes.tsv")))
            using (var command = new SQLiteCommand(sql, connection, transaction))
            {
                foreach (string parameter in parameters)
                    command.Parameters.AddWithValue(parameter, "");
                string row;
                while ((row = source.ReadLine()) != null)
                {
                    string[] fields = row.Split('\t');
                    for (int index = 0; index < parameters.Length; index++)
                        command.Parameters[index].Value = fields[index];
                    command.ExecuteNonQuery();
                }
            }
        }

        private static void AddRecordEventName(SQLiteConnection connection, SQLiteTransaction transaction)
        {
            var columns = new List<string>();
            using (var command = new SQLiteCommand("PRAGMA table_xinfo(records);", connection, transaction))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (Convert.ToInt32(reader["hidden"], CultureInfo.InvariantCulture) == 0)
                        columns.Add(reader["name"].ToString());
                }
            }
            if (columns.Contains("eventName", StringComparer.OrdinalIgnoreCase))
                return;

            string definition;
            using (var command = new SQLiteCommand(
                "SELECT sql FROM sqlite_master WHERE type='table' AND name='records';", connection, transaction))
                definition = command.ExecuteScalar() as string;
            // Keep the existing column definitions, including any legacy or VIN fields.
            int firstColumn = definition?.IndexOf('(') ?? -1;
            if (firstColumn < 0)
                throw new InvalidOperationException("The records table has no readable definition.");
            string body = definition.Substring(firstColumn);
            Match trackId = Regex.Match(body, @"(?:\(|,)\s*(?:""trackId""|\[trackId\]|trackId)\s+INTEGER\s+NOT\s+NULL(?=\s*,)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!trackId.Success)
                throw new InvalidOperationException("The records table has an unsupported trackId definition.");
            body = body.Insert(trackId.Index + trackId.Length, ", eventName TEXT");

            var objects = new List<string>();
            using (var command = new SQLiteCommand(@"
                SELECT sql FROM sqlite_master WHERE tbl_name='records' AND type IN ('index','trigger')
                  AND sql IS NOT NULL ORDER BY type, name;", connection, transaction))
            using (var reader = command.ExecuteReader())
                while (reader.Read()) objects.Add(reader.GetString(0));

            object oldSequence;
            using (var command = new SQLiteCommand("SELECT seq FROM sqlite_sequence WHERE name='records';", connection, transaction))
                oldSequence = command.ExecuteScalar();

            string fields = string.Join(", ", columns.Select(QuoteIdentifier));
            string source = string.Join(", ", columns.Select(column => "r." + QuoteIdentifier(column)));
            ExecuteSchema(connection, transaction, "CREATE TABLE records_event_name_migration " + body + ";");
            ExecuteSchema(connection, transaction, $@"
                INSERT INTO records_event_name_migration ({fields}, eventName)
                SELECT {source}, e.Name FROM records r LEFT JOIN events e ON e.id=r.trackId;
                PRAGMA legacy_alter_table=ON;
                DROP TABLE records;
                ALTER TABLE records_event_name_migration RENAME TO records;
                PRAGMA legacy_alter_table=OFF;");
            foreach (string sql in objects)
                ExecuteSchema(connection, transaction, sql);

            if (oldSequence != null && oldSequence != DBNull.Value)
            {
                using (var command = new SQLiteCommand(@"
                    UPDATE sqlite_sequence SET seq=MAX(seq,@Old) WHERE name='records';
                    INSERT INTO sqlite_sequence(name,seq)
                    SELECT 'records',@Old WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name='records');",
                    connection, transaction))
                {
                    command.Parameters.AddWithValue("@Old", oldSequence);
                    command.ExecuteNonQuery();
                }
            }
        }

        private static bool TableExists(SQLiteConnection connection, SQLiteTransaction transaction, string name)
        {
            using (var command = new SQLiteCommand(
                "SELECT 1 FROM sqlite_master WHERE type='table' AND name=@Name COLLATE NOCASE;", connection, transaction))
            {
                command.Parameters.AddWithValue("@Name", name);
                return command.ExecuteScalar() != null;
            }
        }

        private static string QuoteIdentifier(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

        private static void ExecuteSchema(SQLiteConnection connection, SQLiteTransaction transaction, string sql)
        {
            using (var command = new SQLiteCommand(sql, connection, transaction))
                command.ExecuteNonQuery();
        }

        internal static bool IsCrcChallenge(string raceType) =>
            raceType.EndsWith(" PC", StringComparison.Ordinal);

        internal static bool IsTimeAttack(string raceType) =>
            raceType == "Time Attack SP" || raceType == "Time Attack PC";

        internal static bool SupportsOrientation(string raceType, int laps) =>
            laps > 1 && (raceType == "Race SP" || raceType == "Race MP" ||
                         raceType == "Race RMP" || raceType == "Eliminator SP");

        internal static string FormatRaceTime(decimal seconds)
        {
            long hundredths = (long)Math.Round(seconds * 100, MidpointRounding.AwayFromZero);
            return FormattableString.Invariant($"{hundredths / 6000:D2}:{hundredths / 100 % 60:D2}.{hundredths % 100:D2}");
        }

        internal static string FormatSavedRaceTime(decimal seconds)
        {
            long milliseconds = (long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);
            return FormattableString.Invariant(
                $"{milliseconds / 60000:D2}:{milliseconds / 1000 % 60:D2}.{milliseconds % 1000:D3}");
        }

        internal static bool IsSpeedTrap(string raceType) =>
            raceType == "Speed Trap SP" || raceType == "Speed Trap MP" || raceType == "Speed Trap PC";

        internal static bool IsScoreBasedRaceType(string raceType) =>
            !IsSpeedTrap(raceType) && (raceType.IndexOf("Speed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      raceType.IndexOf("Trap", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      raceType.IndexOf("Keep", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      raceType.IndexOf("Follow", StringComparison.OrdinalIgnoreCase) >= 0);

        internal static string AverageSpeedColumn => MeasurementUnits.IsImperial
            ? "Average_Speed_Imperial" : "Average_Speed_Metric";

        internal static string FormatSpeedTrapResult(double value, bool legacy = false) =>
            value.ToString("F2", CultureInfo.CurrentCulture) +
            (legacy ? " (unit unrecorded)" : " " + Properties.Settings.Default.speed);

        internal static string RaceTypeLabel(string raceType, string description)
        {
            switch (raceType)
            {
                case "Time Attack PC": return "CRC Time Attack";
                case "Speed PC": return "CRC Speed";
                case "Speed Trap PC": return "CRC Speed Trap";
                default: return description;
            }
        }

        private const string SameRoute = @"
            candidate.Length IS source.Length AND candidate.Laps IS source.Laps
            AND candidate.Orientation IS source.Orientation";

        private const string SameRestrictions = @"
            TRIM(COALESCE(candidate.RestrictedClass, '')) =
                TRIM(COALESCE(source.RestrictedClass, '')) COLLATE NOCASE
            AND TRIM(COALESCE(candidate.RestrictedCar, '')) =
                TRIM(COALESCE(source.RestrictedCar, ''))";

        private const string SameCourse = SameRoute + @"
            AND candidate.MinSpeed IS source.MinSpeed AND candidate.Checkpoints IS source.Checkpoints
            AND " + SameRestrictions;

        private const string RankedRouteMatch = @"
            FROM events candidate
            WHERE candidate.RaceType = 'Race RMP'
              AND candidate.Name = source.Name COLLATE NOCASE
              AND COALESCE(NULLIF(TRIM(candidate.Island), ''), 'Hawaii') =
                  COALESCE(NULLIF(TRIM(source.Island), ''), 'Hawaii')
              AND candidate.Length IS source.Length AND candidate.Laps IS source.Laps
              AND (COALESCE(source.Laps, 0) <= 1 OR candidate.Orientation IS source.Orientation)";

        // Filter the actual race mode, including its own restrictions, before either dropdown uses it.
        internal const string EligibleTracks = @"
            WITH candidates AS (
                SELECT t.*, t.id AS EventId, t.RaceType AS RaceMode,
                       CASE WHEN t.RaceType <> 'Race MP' THEN t.RestrictedClass END AS ModeClass,
                       CASE WHEN t.RaceType <> 'Race MP' THEN t.RestrictedCar END AS ModeCar
                FROM events t
                UNION ALL
                SELECT source.*, -source.id, 'Race RMP', source.RestrictedClass, source.RestrictedCar
                FROM events source
                WHERE source.RaceType = 'Race MP'
                  AND NOT EXISTS (SELECT 1 " + RankedRouteMatch + @")
            ),
            eligible AS (
                SELECT t.*, v._vehicle_name AS RestrictedVehicleName
                FROM candidates t
                LEFT JOIN vehicles v ON v.id = CAST(t.ModeCar AS INTEGER)
                WHERE (TRIM(t.Island) = @Island
                       OR (@Island = 'Hawaii' AND TRIM(COALESCE(t.Island, '')) = ''))
                  AND (@SelectedClass = '' OR (
                      (UPPER(TRIM(COALESCE(t.ModeClass, ''))) IN ('', 'ALL')
                       OR TRIM(t.ModeClass) = @SelectedClass COLLATE NOCASE
                       OR (LENGTH(TRIM(t.ModeClass)) = 1
                           AND @SelectedClass LIKE TRIM(t.ModeClass) || '%'))
                      AND (TRIM(COALESCE(t.ModeCar, '')) = ''
                           OR v._vehiclecategory_name = @SelectedClass COLLATE NOCASE)
                  ))
            ) ";

        internal const string SelectEvents = EligibleTracks + @"
            SELECT EventId AS id, Name, Length, Laps, Orientation, MinSpeed, Checkpoints,
                   ModeClass AS RestrictedClass, ModeCar AS RestrictedCar, RestrictedVehicleName,
                   CASE WHEN @RaceType = 'Race RMP' AND RestrictedVehicleName IS NOT NULL
                        THEN Name || ' (' || RestrictedVehicleName || ')'
                        ELSE Name END AS DisplayName
            FROM eligible
            WHERE RaceMode = @RaceType
            ORDER BY DisplayName COLLATE NOCASE, id;";

        internal static int GetOrCreateRankedTrack(SQLiteConnection connection, SQLiteTransaction transaction, int sourceId)
        {
            const string sql = @"
                INSERT INTO events (Island, Name, Length, RaceType, Orientation, RestrictedClass,
                                    RestrictedCar, Laps, MinSpeed, Checkpoints, Runs)
                SELECT source.Island, source.Name, source.Length, 'Race RMP', source.Orientation,
                       source.RestrictedClass, source.RestrictedCar, source.Laps, source.MinSpeed, source.Checkpoints, 0
                FROM events source
                WHERE source.id = @Id AND source.RaceType = 'Race MP'
                  AND NOT EXISTS (SELECT 1 " + RankedRouteMatch + @");

                SELECT (SELECT candidate.id " + RankedRouteMatch + " AND " + SameRestrictions + @"
                        ORDER BY candidate.id LIMIT 1)
                FROM events source
                WHERE source.id = @Id AND source.RaceType = 'Race MP';";

            using (var command = new SQLiteCommand(sql, connection, transaction))
            {
                command.Parameters.AddWithValue("@Id", sourceId);
                object result = command.ExecuteScalar();
                if (result == null || result == DBNull.Value)
                    throw new InvalidOperationException("The ranked event changed. Reselect it before saving.");
                return Convert.ToInt32(result, CultureInfo.InvariantCulture);
            }
        }

        internal static bool DeleteTrack(string connectionString, int trackId, int confirmedRunCount)
        {
            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                using (var command = new SQLiteCommand(@"
                    SELECT (SELECT COUNT(*) FROM records WHERE trackId = @TrackId)
                    FROM events WHERE id = @TrackId;", connection, transaction))
                {
                    command.Parameters.AddWithValue("@TrackId", trackId);
                    object count = command.ExecuteScalar();
                    if (count == null || Convert.ToInt32(count) != confirmedRunCount)
                        return false;

                    command.CommandText = "DELETE FROM records WHERE trackId = @TrackId;";
                    command.ExecuteNonQuery();
                    command.CommandText = "DELETE FROM events WHERE id = @TrackId;";
                    if (command.ExecuteNonQuery() != 1)
                        return false;
                    transaction.Commit();
                    return true;
                }
            }
        }

        internal static void RepairLegacyData(string connectionString)
        {
            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                {
                    RepairIbizaCup(connection, transaction);
                    RebuildTimedBests(connection, transaction);
                    transaction.Commit();
                }
            }
        }

        private static void RepairIbizaCup(SQLiteConnection connection, SQLiteTransaction transaction)
        {
            // Apply the catalog correction once so later edits to these events survive a restart.
            using (var command = new SQLiteCommand(@"
                CREATE TABLE IF NOT EXISTS event_catalog_migrations (name TEXT PRIMARY KEY);
                INSERT OR IGNORE INTO event_catalog_migrations (name) VALUES ('ibiza-cup-island');",
                connection, transaction))
            {
                if (command.ExecuteNonQuery() == 0)
                    return;
            }

            // The original catalog placed these Ibiza Cup rounds on Hawaii.
            var rounds = new[]
            {
                (155, "Ibiza tour", "Ibiza tour", "Time Attack SP", "A6"),
                (156, "Sant Antoni fields", "Sant Antoni fields", "Speed SP", "A6"),
                (157, "Sant Miquel course", "Sant Miguel course", "Time Attack SP", "A7"),
                (158, "Sant Antoni loop", "Sant Antoni loop", "Eliminator SP", "A7"),
                (159, "Benirras track", "Benirras track", "Race SP", "B4"),
                (160, "Cala Salada", "Cala Salada", "Time Attack SP", "B4"),
                (161, "Sant Rafael", "Sant Rafael", "Speed Trap SP", "C4"),
                (162, "Cala Corral", "Cala Corral", "Race SP", "C4")
            };

            foreach (var (id, name, alternateName, raceType, carClass) in rounds)
            {
                const string findDuplicate = @"
                    SELECT candidate.id
                    FROM events source
                    LEFT JOIN events candidate ON candidate.Island = 'Ibiza'
                        AND candidate.Name COLLATE NOCASE IN (@Name, @AlternateName)
                        AND candidate.RaceType = source.RaceType AND " + SameCourse + @"
                    WHERE source.id = @Id AND source.Island = 'Hawaii'
                      AND source.Name = @Name COLLATE NOCASE
                      AND source.RaceType = @Type AND source.RestrictedClass = @Class
                    ORDER BY EXISTS (SELECT 1 FROM records WHERE trackId = candidate.id) DESC,
                             candidate.id LIMIT 1;";

                object duplicate;
                using (var command = new SQLiteCommand(findDuplicate, connection, transaction))
                {
                    command.Parameters.AddWithValue("@Id", id);
                    command.Parameters.AddWithValue("@Name", name);
                    command.Parameters.AddWithValue("@AlternateName", alternateName);
                    command.Parameters.AddWithValue("@Type", raceType);
                    command.Parameters.AddWithValue("@Class", carClass);
                    duplicate = command.ExecuteScalar();
                }
                if (duplicate == null)
                    continue;

                int retainedId = id;
                if (duplicate != DBNull.Value)
                {
                    int ibizaId = Convert.ToInt32(duplicate, CultureInfo.InvariantCulture);
                    const string merge = @"
                        UPDATE events
                        SET Island = 'Ibiza',
                            Runs = COALESCE(Runs, 0) +
                                (SELECT COALESCE(Runs, 0) FROM events WHERE id = @Discarded)
                        WHERE id = @Retained;
                        UPDATE records SET trackId = @Retained WHERE trackId = @Discarded;
                        DELETE FROM events WHERE id = @Discarded;";
                    using (var history = new SQLiteCommand(
                        "SELECT EXISTS (SELECT 1 FROM records WHERE trackId = @Id)", connection, transaction))
                    {
                        history.Parameters.AddWithValue("@Id", ibizaId);
                        if (Convert.ToInt32(history.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
                            retainedId = ibizaId;
                    }
                    using (var command = new SQLiteCommand(merge, connection, transaction))
                    {
                        command.Parameters.AddWithValue("@Retained", retainedId);
                        command.Parameters.AddWithValue("@Discarded", retainedId == id ? ibizaId : id);
                        command.ExecuteNonQuery();
                    }
                }
                else
                {
                    using (var command = new SQLiteCommand(
                        "UPDATE events SET Island = 'Ibiza' WHERE id = @Id", connection, transaction))
                    {
                        command.Parameters.AddWithValue("@Id", id);
                        command.ExecuteNonQuery();
                    }
                }

            }
        }

        internal const string TimedRecordFilter = "TRIM(r.Total_Time) COLLATE NOCASE NOT IN ('', 'N/A')";
        internal const string TimedBestOrder = @"
            CAST(r.Total_Time AS INTEGER),
            CAST(SUBSTR(r.Total_Time, INSTR(r.Total_Time, ':') + 1) AS REAL),
            r.id";

        internal const string RecordProfile = "COALESCE(NULLIF(r.recordProfileKey, ''), NULLIF(r.vehicleProfileKey, ''), g.profile_key)";
        internal const string RecordProfileName = "COALESCE(NULLIF(p.profile_name, ''), " + RecordProfile + ")";
        internal const string RecordProfileJoins = @"
            LEFT JOIN garage_vehicles g ON g.id = r.garageVehicleId
            LEFT JOIN save_profiles p ON p.profile_key = " + RecordProfile;
        internal const string ComparisonProfileFilter = "COALESCE(p.exclude_from_comparisons, 0) = 0";
        internal const string ProfileBestsSchema = @"
            CREATE TABLE IF NOT EXISTS saved_event_timed_bests (
                profile_key TEXT NOT NULL, event_code TEXT NOT NULL COLLATE NOCASE,
                ranking_seconds REAL NOT NULL, PRIMARY KEY (profile_key,event_code));
            CREATE TABLE IF NOT EXISTS saved_event_vehicle_evidence (
                profile_key TEXT NOT NULL, event_code TEXT NOT NULL COLLATE NOCASE,
                ranking_seconds REAL NOT NULL, vehicle_id INTEGER NOT NULL, shown_time TEXT NOT NULL,
                source TEXT NOT NULL, PRIMARY KEY (profile_key,event_code,ranking_seconds));
            CREATE TABLE IF NOT EXISTS saved_event_metric_bests (
                profile_key TEXT NOT NULL, event_code TEXT NOT NULL COLLATE NOCASE,
                result_kind TEXT NOT NULL CHECK (result_kind IN ('points','speed')),
                result_value REAL NOT NULL, vehicle_id INTEGER,
                PRIMARY KEY (profile_key,event_code));" + SavedEventHistory.Schema;

        internal static List<string> ReadSavedProfileBests(string connectionString, int eventId) =>
            ReadSavedProfileResults(connectionString, eventId).Select(result => result.Label).ToList();

        internal static List<SavedProfileResult> ReadSavedProfileResults(string connectionString, int eventId)
        {
            const string sql = @"
                WITH bests AS (
                    SELECT b.profile_key, b.event_code COLLATE NOCASE AS event_code,
                        'time' AS kind, b.ranking_seconds AS value, verified.vehicle_id
                    FROM saved_event_timed_bests b
                    LEFT JOIN saved_event_vehicle_evidence verified ON verified.profile_key=b.profile_key
                        AND verified.event_code=b.event_code AND verified.ranking_seconds=b.ranking_seconds
                    UNION ALL
                    SELECT profile_key, event_code, result_kind, result_value, vehicle_id
                    FROM saved_event_metric_bests
                )
                SELECT b.profile_key, COALESCE(NULLIF(p.profile_name, ''), b.profile_key),
                    b.event_code, b.kind, b.value, car.id, car._vehicle_name
                FROM bests b
                JOIN events e ON e.GameEventCode=b.event_code COLLATE NOCASE
                JOIN save_profiles p ON p.profile_key=b.profile_key
                LEFT JOIN saved_event_results h ON h.profile_key=b.profile_key COLLATE NOCASE
                    AND h.event_code=b.event_code COLLATE NOCASE AND h.result_kind=b.kind
                    AND h.result_value=b.value AND h.source_kind='ranking'
                LEFT JOIN vehicles car ON car.id=COALESCE(" + CasinoTrialCar + @",
                    CASE WHEN h.result_key IS NULL THEN b.vehicle_id ELSE h.vehicle_id END)
                WHERE e.id=@Event AND " + ComparisonProfileFilter + @"
                ORDER BY CASE WHEN b.kind='time' THEN b.value ELSE -b.value END,
                    p.profile_name COLLATE NOCASE, b.profile_key;";
            var bests = new List<SavedProfileResult>();
            using (var connection = new SQLiteConnection(connectionString))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                command.Parameters.AddWithValue("@Event", eventId);
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        bests.Add(new SavedProfileResult
                        {
                            ProfileKey = reader.GetString(0), ProfileName = reader.GetString(1),
                            EventCode = reader.GetString(2), Kind = reader.GetString(3), Value = reader.GetDouble(4),
                            VehicleId = reader.IsDBNull(5) ? (int?)null : reader.GetInt32(5),
                            CarName = reader.IsDBNull(6) ? null : reader.GetString(6)
                        });
                    }
                }
            }
            return bests;
        }

        private const string SavedCarAllowed = @"(e.RaceType='Race MP' OR (
            (COALESCE(TRIM(e.RestrictedCar),'')='' OR CAST(e.RestrictedCar AS INTEGER)=v.id)
            AND (UPPER(COALESCE(TRIM(e.RestrictedClass),'')) IN ('','ALL',UPPER(TRIM(v._vehiclecategory_name)))
                OR (LENGTH(TRIM(e.RestrictedClass))=1
                    AND UPPER(TRIM(e.RestrictedClass))=UPPER(SUBSTR(TRIM(v._vehiclecategory_name),1,1))))))";

        internal static List<SavedCarOption> ReadSavedCarOptions(string connectionString, int eventId)
        {
            const string sql = @"
                SELECT v.id, v._vehicle_name, v._vehiclecategory_name
                FROM events e CROSS JOIN vehicles v
                WHERE e.id=@Event AND NULLIF(TRIM(v._vehicle_name),'') IS NOT NULL AND " + SavedCarAllowed + @"
                ORDER BY v._vehicle_name COLLATE NOCASE, v._vehiclecategory_name, v.id;";
            var cars = new List<SavedCarOption> { new SavedCarOption(null, "Car unknown") };
            using (var connection = new SQLiteConnection(connectionString))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                command.Parameters.AddWithValue("@Event", eventId);
                using (var reader = command.ExecuteReader())
                    while (reader.Read())
                        cars.Add(new SavedCarOption(reader.GetInt32(0), $"{reader[1]}  ·  {reader[2]}"));
            }
            return cars;
        }

        internal static string ResultKind(string raceType) =>
            IsSpeedTrap(raceType) ? "speed" : IsScoreBasedRaceType(raceType) ? "points" : "time";

        internal static string ReadVehicleBest(SQLiteConnection connection, int eventId, string raceType,
            int modelId, string carName, long? garageId, int? orientation)
        {
            string profile = null, vin = null;
            bool uniqueCar = !garageId.HasValue;
            if (garageId.HasValue)
            {
                const string garageSql = @"
                    SELECT car.profile_key, car.vin, NOT EXISTS (
                        SELECT 1 FROM garage_vehicles other WHERE other.profile_key=car.profile_key
                            AND other.vehicle_id=car.vehicle_id AND other.is_present=1 AND other.id<>car.id)
                    FROM garage_vehicles car WHERE car.id=@Garage AND car.is_present=1;";
                using (var command = new SQLiteCommand(garageSql, connection))
                {
                    command.Parameters.AddWithValue("@Garage", garageId.Value);
                    using (var reader = command.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            profile = reader.GetString(0);
                            vin = reader[1] as string;
                            uniqueCar = reader.GetInt32(2) != 0;
                        }
                    }
                }
            }

            string kind = ResultKind(raceType);
            var saved = profile == null ? null : SavedEventHistory.Read(connection, eventId)
                .Where(result => result.Kind == kind && result.VehicleId == modelId &&
                    string.Equals(result.ProfileKey, profile, StringComparison.OrdinalIgnoreCase) &&
                    (!orientation.HasValue || result.Orientation == orientation) &&
                    (string.IsNullOrEmpty(result.VehicleVin) ? uniqueCar : result.VehicleVin == vin))
                .OrderBy(result => kind == "time" ? result.Value : -result.Value)
                .FirstOrDefault();

            var rules = ResultRules(raceType);
            string sql = $@"
                SELECT {rules.Value}, r.score FROM records r {RecordProfileJoins}
                WHERE r.trackId=@Event AND (@Orientation IS NULL OR r.orientation=@Orientation)
                  AND {rules.Filter} AND {ComparisonProfileFilter}
                  AND ((r.vehicleVin IS NOT NULL AND r.vehicleVin=@Vin AND r.vehicleProfileKey=@Profile COLLATE NOCASE)
                    OR (r.vehicleVin IS NULL AND (r.garageVehicleId=@Garage
                      OR (r.garageVehicleId IS NULL AND @UniqueCar AND r.carName=@Car COLLATE NOCASE
                        AND ({RecordProfile} IS NULL OR {RecordProfile}=@Profile COLLATE NOCASE)))))
                ORDER BY {rules.Order} LIMIT 1;";
            using (var command = new SQLiteCommand(sql, connection))
            {
                command.Parameters.AddWithValue("@Event", eventId);
                command.Parameters.AddWithValue("@Orientation", (object)orientation ?? DBNull.Value);
                command.Parameters.AddWithValue("@Garage", (object)garageId ?? DBNull.Value);
                command.Parameters.AddWithValue("@UniqueCar", uniqueCar);
                command.Parameters.AddWithValue("@Car", carName);
                command.Parameters.AddWithValue("@Profile", (object)profile ?? DBNull.Value);
                command.Parameters.AddWithValue("@Vin", (object)vin ?? DBNull.Value);
                using (var reader = command.ExecuteReader())
                {
                    if (!reader.Read())
                        return saved?.FormattedValue;
                    bool legacySpeed = kind == "speed" && !reader.IsDBNull(1);
                    if (kind == "time")
                    {
                        string time = reader[0].ToString().Trim();
                        return saved != null && saved.Value < SavedEventHistory.TimedOrder(time) ? saved.FormattedValue : time;
                    }
                    double recordedValue = Convert.ToDouble(reader[0], CultureInfo.InvariantCulture);
                    double savedScale = kind == "speed" ? 3.6 * (MeasurementUnits.IsImperial ? MeasurementUnits.MilesPerKilometer : 1) : 1;
                    if (saved != null && (legacySpeed || saved.Value * savedScale > recordedValue))
                        return saved.FormattedValue;
                    return kind == "speed" ? FormatSpeedTrapResult(recordedValue, legacySpeed)
                        : new SavedProfileResult { Kind = kind, Value = recordedValue }.FormattedValue;
                }
            }
        }

        internal static (int Completed, int Eligible) ReadCarProgress(SQLiteConnection connection, int eventId,
            string raceType, int? orientation, string effectiveClass, string restrictedVehicleName)
        {
            string kind = ResultKind(raceType);
            var savedCars = new HashSet<int>(SavedEventHistory.Read(connection, eventId)
                .Where(result => result.Kind == kind && result.VehicleId.HasValue &&
                    (!orientation.HasValue || result.Orientation == orientation))
                .Select(result => result.VehicleId.Value));
            string resultFilter = ResultRules(raceType).Filter;
            string sql = $@"
                SELECT v.id, EXISTS (
                    SELECT 1 FROM records r {RecordProfileJoins}
                    WHERE r.trackId=@Event AND r.carName=v._vehicle_name COLLATE NOCASE
                        AND (@Orientation IS NULL OR r.orientation=@Orientation)
                        AND {resultFilter} AND {ComparisonProfileFilter}
                        AND COALESCE({RecordProfile},'') COLLATE NOCASE <> 'DevTesting'
                )
                FROM vehicles v JOIN displayed_vehicle_ownership ownership ON ownership.id=v.id
                WHERE v._is_active='true' AND ownership.is_owned='true'
                    AND (@VehicleName='' OR v._vehicle_name=@VehicleName)
                    AND (@Class='' OR UPPER(v._vehiclecategory_name)=UPPER(@Class)
                        OR (LENGTH(@Class)=1 AND UPPER(v._vehiclecategory_name) LIKE UPPER(@Class) || '%'));";
            int eligible = 0, completed = 0;
            using (var command = new SQLiteCommand(sql, connection))
            {
                command.Parameters.AddWithValue("@Event", eventId);
                command.Parameters.AddWithValue("@Orientation", (object)orientation ?? DBNull.Value);
                command.Parameters.AddWithValue("@Class", effectiveClass ?? "");
                command.Parameters.AddWithValue("@VehicleName", restrictedVehicleName ?? "");
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        eligible++;
                        if (reader.GetInt32(1) != 0 || savedCars.Contains(reader.GetInt32(0)))
                            completed++;
                    }
                }
            }
            return (completed, eligible);
        }

        internal static (string Value, string Filter, string Order) ResultRules(string raceType)
        {
            if (IsSpeedTrap(raceType))
            {
                string speed = $"COALESCE(r.score, r.{AverageSpeedColumn})";
                return (speed, speed + " IS NOT NULL", "r.score IS NOT NULL, r.Average_Speed_Metric DESC, r.score DESC, r.id");
            }
            if (IsScoreBasedRaceType(raceType))
                return ("r.score", "r.score IS NOT NULL", "r.score DESC, r.id");
            return ("TRIM(r.Total_Time)", TimedRecordFilter, TimedBestOrder);
        }

        internal static string FormatResult(string raceType, object value, bool hasLegacySpeed)
        {
            if (IsSpeedTrap(raceType))
                return FormatSpeedTrapResult(Convert.ToDouble(value, CultureInfo.InvariantCulture), legacy: hasLegacySpeed);
            if (IsScoreBasedRaceType(raceType))
                return Convert.ToDouble(value, CultureInfo.InvariantCulture).ToString("0.##", CultureInfo.CurrentCulture) + " pts";
            return value.ToString();
        }

        internal static (string Overall, List<string> ByClass, List<string> ByProfile) ReadEventBests(
            string connectionString, int trackId, string raceType)
        {
            var rules = ResultRules(raceType);
            string sql = $@"
                SELECT UPPER(TRIM(r.carClass)), r.carName, {rules.Value}, r.score, {RecordProfile}, {RecordProfileName}
                FROM records r
                {RecordProfileJoins}
                WHERE r.trackId = @TrackId AND {rules.Filter} AND {ComparisonProfileFilter}
                ORDER BY {rules.Order};";

            string overall = null;
            var byClass = new SortedDictionary<string, string>();
            var profiles = new HashSet<string>(StringComparer.Ordinal);
            var byProfile = new List<string>();
            using (var connection = new SQLiteConnection(connectionString))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                command.Parameters.AddWithValue("@TrackId", trackId);
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        string carClass = reader[0].ToString();
                        string value = FormatResult(raceType, reader[2], !reader.IsDBNull(3));
                        string profile = reader.IsDBNull(5) ? "Profile unknown" : reader[5].ToString();
                        string entry = $"{reader[1]}  ·  {value}  ·  {profile}";
                        if (overall == null)
                            overall = entry;
                        if (carClass.Length != 0 && !byClass.ContainsKey(carClass))
                            byClass.Add(carClass, $"{carClass}  ·  {entry}");
                        if (!reader.IsDBNull(4) && profiles.Add(reader[4].ToString()))
                            byProfile.Add($"{profile}  ·  {value}  ·  {reader[1]}");
                    }
                }
            }
            return (overall, new List<string>(byClass.Values), byProfile);
        }

        private static void RebuildTimedBests(SQLiteConnection connection, SQLiteTransaction transaction)
        {
            const string sql = @"
                SELECT r.trackId, UPPER(TRIM(r.carClass)), r.carName || ' - ' || TRIM(r.Total_Time)
                FROM records r
                JOIN events t ON t.id = r.trackId
                WHERE " + TimedRecordFilter + @"
                ORDER BY r.trackId, " + TimedBestOrder;
            var bests = new Dictionary<(int TrackId, string Column), string>();
            using (var command = new SQLiteCommand(sql, connection, transaction))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    int trackId = reader.GetInt32(0);
                    string record = reader[2].ToString();
                    var overall = (trackId, "Track_Lap_Record");
                    if (!bests.ContainsKey(overall))
                        bests.Add(overall, record);

                    string column = GetClassRecordColumn(reader[1].ToString());
                    var perClass = (trackId, column);
                    if (column != null && !bests.ContainsKey(perClass))
                        bests.Add(perClass, record);
                }
            }
            foreach (var best in bests)
                WriteTimedBest(connection, transaction, best.Key.TrackId, best.Key.Column, best.Value);
        }

        internal static (string Car, string Result, int? Weather, int? Orientation, string Profile)? ReadTrackBest(
            SQLiteConnection connection, int trackId, string carClass, bool speedTrap)
        {
            string kind = speedTrap ? "speed" : "time";
            var saved = SavedEventHistory.Read(connection, trackId)
                .Where(result => result.Kind == kind && result.Value > 0 &&
                    (carClass.Length == 0 || string.Equals(result.CarClass?.Trim(), carClass, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(result => speedTrap ? -result.Value : result.Value)
                .ThenByDescending(result => result.CarName != null)
                .ThenByDescending(result => result.EffectiveConditions.HasValue)
                .ThenByDescending(result => result.Orientation.HasValue)
                .FirstOrDefault();

            if (speedTrap)
            {
                var speed = ReadSpeedTrapBest(connection, trackId, carClass);
                double speedScale = 3.6 * (MeasurementUnits.IsImperial ? MeasurementUnits.MilesPerKilometer : 1);
                if (speed.HasValue && (saved == null || (!speed.Value.Legacy && speed.Value.Speed >= saved.Value * speedScale)))
                    return (speed.Value.Car, FormatSpeedTrapResult(speed.Value.Speed, speed.Value.Legacy),
                        speed.Value.Weather, null, speed.Value.Profile);
            }
            else
            {
                var timed = ReadTimedBest(connection, trackId, carClass);
                if (timed.HasValue && (saved == null || SavedEventHistory.TimedOrder(timed.Value.Time) <= saved.Value))
                    return (timed.Value.Car, timed.Value.Time, timed.Value.Weather, timed.Value.Orientation, timed.Value.Profile);
            }

            if (saved == null)
                return null;
            return (saved.CarName ?? "Car unknown", saved.FormattedValue, saved.EffectiveConditions,
                saved.Orientation, saved.ProfileName);
        }

        internal static int ReadRunCount(SQLiteConnection connection, int trackId)
        {
            using (var transaction = connection.BeginTransaction(System.Data.IsolationLevel.ReadCommitted))
            {
                int recordedCount;
                using (var command = new SQLiteCommand("SELECT COUNT(*) FROM records WHERE trackId=@TrackId;", connection, transaction))
                {
                    command.Parameters.AddWithValue("@TrackId", trackId);
                    recordedCount = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
                }

                // A live attempt can be saved in both records and event history.
                var recordedAttempts = new HashSet<(string Profile, long Date)>();
                if (TableExists(connection, transaction, "recorder_imports"))
                {
                    const string sql = @"
                        WITH imported AS (
                            SELECT CASE WHEN json_valid(i.source_result) THEN json_extract(i.source_result,'$.profile_key') END AS profile,
                                   CASE WHEN json_valid(i.source_result) THEN json_extract(i.source_result,'$.after.attempt_date') END AS attempted
                            FROM recorder_imports i JOIN records r ON r.id=i.record_id
                            WHERE r.trackId=@TrackId
                        )
                        SELECT profile, attempted FROM imported WHERE profile IS NOT NULL AND attempted > 0;";
                    using (var command = new SQLiteCommand(sql, connection, transaction))
                    {
                        command.Parameters.AddWithValue("@TrackId", trackId);
                        using (var reader = command.ExecuteReader())
                            while (reader.Read())
                                recordedAttempts.Add((reader.GetString(0).ToUpperInvariant(), reader.GetInt64(1)));
                    }
                }

                // A ranking is a best-result snapshot. A round and its capture describe one attempt.
                int savedCount = SavedEventHistory.Read(connection, trackId, transaction)
                    .Where(result => result.SourceKind != "ranking" && result.AttemptDate > 0)
                    .Select(result => (result.ProfileKey.ToUpperInvariant(), result.AttemptDate.Value))
                    .Distinct().Count(attempt => !recordedAttempts.Contains(attempt));
                transaction.Commit();
                return recordedCount + savedCount;
            }
        }

        private static (string Car, double Speed, bool Legacy, int Weather, string Profile)? ReadSpeedTrapBest(
            SQLiteConnection connection, int trackId, string carClass)
        {
            string result = $"COALESCE(r.score, r.{AverageSpeedColumn})";
            string sql = $@"
                SELECT r.carName, {result}, COALESCE(r.conditions, 0), r.score, {RecordProfileName}
                FROM records r
                {RecordProfileJoins}
                WHERE r.trackId = @TrackId AND (@Class = '' OR TRIM(r.carClass) = @Class COLLATE NOCASE)
                  AND {ComparisonProfileFilter}
                  AND {result} IS NOT NULL
                ORDER BY r.score IS NOT NULL, r.Average_Speed_Metric DESC, r.score DESC, r.id
                LIMIT 1;";
            using (var command = new SQLiteCommand(sql, connection))
            {
                command.Parameters.AddWithValue("@TrackId", trackId);
                command.Parameters.AddWithValue("@Class", carClass);
                using (var reader = command.ExecuteReader())
                {
                    if (!reader.Read())
                        return null;
                    return (reader[0].ToString(), Convert.ToDouble(reader[1], CultureInfo.InvariantCulture), !reader.IsDBNull(3),
                            Convert.ToInt32(reader[2]), reader.IsDBNull(4) ? "Profile unknown" : reader[4].ToString());
                }
            }
        }

        internal static (string Car, string Time, int Weather, int Orientation, string Profile)? ReadTimedBest(
            SQLiteConnection connection, int trackId, string carClass = "", SQLiteTransaction transaction = null)
        {
            const string sql = @"
                SELECT r.carName, TRIM(r.Total_Time), COALESCE(r.conditions, 0), COALESCE(r.orientation, 0), " + RecordProfileName + @"
                FROM records r
                " + RecordProfileJoins + @"
                WHERE r.trackId = @TrackId AND (@Class = '' OR TRIM(r.carClass) = @Class COLLATE NOCASE)
                  AND " + ComparisonProfileFilter + @"
                  AND " + TimedRecordFilter + @"
                ORDER BY " + TimedBestOrder + " LIMIT 1;";
            using (var command = new SQLiteCommand(sql, connection, transaction))
            {
                command.Parameters.AddWithValue("@TrackId", trackId);
                command.Parameters.AddWithValue("@Class", carClass);
                using (var reader = command.ExecuteReader())
                {
                    if (!reader.Read())
                        return null;
                    return (reader[0].ToString(), reader[1].ToString(),
                            Convert.ToInt32(reader[2]), Convert.ToInt32(reader[3]),
                            reader.IsDBNull(4) ? "Profile unknown" : reader[4].ToString());
                }
            }
        }

        internal static void RefreshTimedBests(SQLiteConnection connection, SQLiteTransaction transaction,
            int trackId, string carClass)
        {
            var best = ReadTimedBest(connection, trackId, "", transaction);
            if (best.HasValue)
                WriteTimedBest(connection, transaction, trackId, "Track_Lap_Record", $"{best.Value.Car} - {best.Value.Time}");

            carClass = carClass.Trim().ToUpperInvariant();
            string column = GetClassRecordColumn(carClass);
            if (column == null)
                return;

            best = ReadTimedBest(connection, trackId, carClass, transaction);
            if (best.HasValue)
                WriteTimedBest(connection, transaction, trackId, column, $"{best.Value.Car} - {best.Value.Time}");
        }

        private static string GetClassRecordColumn(string normalized)
        {
            switch (normalized)
            {
                case "A1": case "A2": case "A3": case "A4": case "A5": case "A6": case "A7":
                case "B1": case "B2": case "B3": case "B4":
                case "C1": case "C2": case "C3": case "C4":
                case "MA1": case "MA2":
                    return "Record_" + normalized;
                default:
                    return null;
            }
        }

        private static void WriteTimedBest(SQLiteConnection connection, SQLiteTransaction transaction,
            int trackId, string column, string record)
        {
            using (var command = new SQLiteCommand(
                $"UPDATE events SET {column} = @Record WHERE id = @TrackId AND {column} IS NOT @Record",
                connection, transaction))
            {
                command.Parameters.AddWithValue("@Record", record);
                command.Parameters.AddWithValue("@TrackId", trackId);
                command.ExecuteNonQuery();
            }
        }
    }
}
