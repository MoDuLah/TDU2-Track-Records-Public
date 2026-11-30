using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TDU2_Track_Records
{
    internal sealed class EventSaveState
    {
        public string driver_id { get; set; }
        public string selected_vin { get; set; }
        public int? selected_model { get; set; }
        public List<SavedEventRound> rounds { get; set; }
        public List<SavedCheckpointBest> ranked_checkpoints { get; set; }
        public List<SavedCheckpointBest> ranked_times { get; set; }
        public List<SavedCheckpointBest> ranked_metrics { get; set; }
    }

    internal sealed class SavedCheckpointBest
    {
        public string event_file { get; set; }
        public double ranking_value { get; set; }
        public int? ranking_result { get; set; }
        public long[] elapsed_ms { get; set; }
    }

    internal sealed class SavedEventRound
    {
        public string key { get; set; }
        public string event_file { get; set; }
        public string contest_id { get; set; }
        public string result_id { get; set; }
        public long? attempt_date { get; set; }
        public double[] scores { get; set; }
        public double? contest_total { get; set; }
        public double? ranking_value { get; set; }
        public int? ranking_result { get; set; }
        public long[] ranking_checkpoints { get; set; }
    }

    internal sealed class SavedEventEvidence
    {
        public string profile_key { get; set; }
        public string vehicle_vin { get; set; }
        public int? vehicle_model { get; set; }
        public bool vehicle_verified { get; set; }
        public SavedEventRound before { get; set; }
        public SavedEventRound after { get; set; }
        public int? road_condition { get; set; }
        public DateTime? road_sample_at_finish_utc { get; set; }
        public int? road_at_finish { get; set; }
        public EventWeather event_weather { get; set; }
        public long[] checkpoint_elapsed_ms { get; set; }
        public long[] camera_readings_mm_s { get; set; }
        public long[] checkpoint_reference_ms { get; set; }
        public string checkpoint_reference_label { get; set; }
    }

    internal sealed class LiveEventCapture
    {
        internal string Detail { get; set; }
        internal (int Id, string Island, string Type)? Event { get; set; }
        internal long? AttemptDate { get; set; }
        internal string VehicleVin { get; set; }
        internal int? VehicleModel { get; set; }
        internal int? RoadCondition { get; set; }
    }

    internal static class AutoEventTracker
    {
        internal static bool GameRunning()
        {
            foreach (string name in new[] { "TestDrive2", "TestDrive2Dev", "TestDrive2Dev_LAA_Test" })
            {
                Process[] processes = Process.GetProcessesByName(name);
                foreach (Process process in processes)
                    process.Dispose();
                if (processes.Length != 0)
                    return true;
            }
            return false;
        }

        internal static string Recent(string connectionString, string profile)
        {
            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();
                string latest = LatestSavedAttempt(connection, profile);
                if (Read(connection, null, "SELECT 1 FROM sqlite_master WHERE type='table' AND name='live_event_captures';").Count != 0)
                {
                    var rows = Read(connection, null, @"
                        SELECT detail, source_result FROM live_event_captures WHERE profile_key=@Profile
                        ORDER BY captured_utc DESC, rowid DESC LIMIT 10;", ("@Profile", profile));
                    if (rows.Count > 0)
                    {
                        var serializer = new JavaScriptSerializer();
                        return latest + Environment.NewLine + Environment.NewLine + "Recent live captures" +
                            Environment.NewLine + string.Join(Environment.NewLine + Environment.NewLine, rows.Select(row =>
                        {
                            var evidence = serializer.Deserialize<SavedEventEvidence>((string)row[1]);
                            return SurfaceCaptureDetail((string)row[0], evidence?.event_weather) + FormatCheckpoints(evidence?.checkpoint_elapsed_ms,
                                evidence?.checkpoint_reference_ms, evidence?.checkpoint_reference_label);
                        }));
                    }
                }
                return latest;
            }
        }

        private static string SurfaceCaptureDetail(string detail, EventWeather surface)
        {
            if (surface == null || surface.dry_seconds + surface.wet_seconds <= 0)
                return detail;

            const string saved = " · saved ";
            int result = detail.LastIndexOf(saved, StringComparison.Ordinal);
            if (result < 0)
                return detail;

            int suffix = detail.IndexOf(" · ", result + saved.Length, StringComparison.Ordinal);
            return (suffix < 0 ? detail : detail.Substring(0, suffix)) + " · " + surface.Label;
        }

        private static string LatestSavedAttempt(SQLiteConnection connection, string profile)
        {
            var rows = Read(connection, null, @"
                SELECT e.Name,h.result_kind,h.result_value,h.attempt_date,v._vehicle_name,h.vehicle_id,
                    CASE WHEN h.source_ref LIKE 'Track Records live save%' THEN h.raw_data END
                FROM saved_event_results h
                JOIN events e ON e.GameEventCode=h.event_code COLLATE NOCASE
                LEFT JOIN vehicles v ON v.id=h.vehicle_id
                WHERE h.profile_key=@Profile AND h.attempt_date IS NOT NULL AND h.result_kind<>'unclassified'
                ORDER BY h.attempt_date DESC, CASE WHEN h.result_kind='place' THEN 1 ELSE 0 END,
                    h.vehicle_id IS NULL, h.result_key LIMIT 1;", ("@Profile", profile));
            if (rows.Count == 0)
                return "No dated saved attempts for this profile.";
            object[] latest = rows[0];
            var result = new SavedProfileResult
            {
                Kind = (string)latest[1], Value = Convert.ToDouble(latest[2], CultureInfo.InvariantCulture)
            };
            string date = DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(latest[3], CultureInfo.InvariantCulture))
                .ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            string car = latest[4] as string ?? "Car unknown";
            string vin = "";
            if (latest[6] is string raw && latest[5] != DBNull.Value)
            {
                var evidence = new JavaScriptSerializer().Deserialize<SavedEventEvidence>(raw);
                if (evidence?.vehicle_verified == true && !string.IsNullOrEmpty(evidence.vehicle_vin) &&
                    evidence.vehicle_model == Convert.ToInt32(latest[5], CultureInfo.InvariantCulture))
                    vin = "\nVIN " + evidence.vehicle_vin;
            }
            return $"Latest saved attempt · {date}\n{latest[0]} · {result.FormattedValue} · {car}{vin}";
        }

        internal static void ArchiveSavedBests(string connectionString, string profile, EventSaveState snapshot,
            bool activeOnly = true)
        {
            var rankings = snapshot?.ranked_times ?? snapshot?.ranked_checkpoints;
            var metrics = snapshot?.ranked_metrics;
            if ((rankings?.Count ?? 0) == 0 && (metrics?.Count ?? 0) == 0)
                return;

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                {
                    if (Read(connection, transaction, @"SELECT 1 FROM save_profiles
                        WHERE profile_key=@Profile AND (@ActiveOnly=0 OR is_active=1);",
                        ("@Profile", profile), ("@ActiveOnly", activeOnly ? 1 : 0)).Count == 0)
                        return;

                    Execute(connection, transaction, @"
                        CREATE TABLE IF NOT EXISTS saved_event_checkpoint_bests (
                            profile_key TEXT NOT NULL, event_code TEXT NOT NULL COLLATE NOCASE,
                            ranking_seconds REAL NOT NULL, elapsed_ms TEXT NOT NULL,
                            PRIMARY KEY (profile_key,event_code));");
                    var serializer = new JavaScriptSerializer();
                    foreach (SavedCheckpointBest best in rankings ?? Enumerable.Empty<SavedCheckpointBest>())
                    {
                        Execute(connection, transaction, @"
                            INSERT INTO saved_event_timed_bests (profile_key,event_code,ranking_seconds)
                            SELECT @Profile,@Code,@Seconds
                            FROM events WHERE GameEventCode=@Code COLLATE NOCASE
                            GROUP BY GameEventCode COLLATE NOCASE
                            HAVING COUNT(*)=1 AND (
                                (@Result=3 AND MAX(RaceType) IN ('Time Attack SP','Race SP','Race RMP','Eliminator SP'))
                                OR (@Result=-1 AND MAX(RaceType) IN ('Race SP','Race RMP'))
                            )
                            ON CONFLICT(profile_key,event_code) DO UPDATE SET ranking_seconds=excluded.ranking_seconds
                            WHERE excluded.ranking_seconds < saved_event_timed_bests.ranking_seconds;",
                            ("@Profile", profile), ("@Code", best.event_file), ("@Seconds", best.ranking_value),
                            ("@Result", best.ranking_result ?? 3));
                        if (best.elapsed_ms == null)
                            continue;

                        Execute(connection, transaction, @"
                            INSERT INTO saved_event_checkpoint_bests (profile_key,event_code,ranking_seconds,elapsed_ms)
                            SELECT @Profile,@Code,@Seconds,@Elapsed
                            FROM events WHERE GameEventCode=@Code COLLATE NOCASE
                            GROUP BY GameEventCode COLLATE NOCASE
                            HAVING COUNT(*)=1 AND MAX(RaceType) IN ('Time Attack SP','Race SP')
                            ON CONFLICT(profile_key,event_code) DO UPDATE SET
                                ranking_seconds=excluded.ranking_seconds, elapsed_ms=excluded.elapsed_ms
                            WHERE excluded.ranking_seconds < saved_event_checkpoint_bests.ranking_seconds;",
                            ("@Profile", profile), ("@Code", best.event_file), ("@Seconds", best.ranking_value),
                            ("@Elapsed", serializer.Serialize(best.elapsed_ms)));
                    }
                    foreach (SavedCheckpointBest best in metrics ?? Enumerable.Empty<SavedCheckpointBest>())
                    {
                        Execute(connection, transaction, @"
                            INSERT INTO saved_event_metric_bests (profile_key,event_code,result_kind,result_value)
                            SELECT @Profile,@Code,CASE WHEN MAX(RaceType) IN ('Speed SP','Speed MP') THEN 'points' ELSE 'speed' END,@Value
                            FROM events WHERE GameEventCode=@Code COLLATE NOCASE
                            GROUP BY GameEventCode COLLATE NOCASE
                            HAVING COUNT(*)=1 AND ((@Result=0 AND MAX(RaceType)='Speed SP')
                                OR (@Result=-1 AND MAX(RaceType)='Speed Trap SP')
                                OR (@Result=3 AND MAX(RaceType) IN ('Speed MP','Speed Trap MP')))
                            ON CONFLICT(profile_key,event_code) DO UPDATE SET result_kind=excluded.result_kind,
                                result_value=excluded.result_value, vehicle_id=NULL
                            WHERE excluded.result_value > saved_event_metric_bests.result_value;",
                            ("@Profile", profile), ("@Code", best.event_file), ("@Value", best.ranking_value),
                            ("@Result", best.ranking_result));
                    }
                    foreach (SavedEventRound round in snapshot.rounds ?? Enumerable.Empty<SavedEventRound>())
                    {
                        if (round.ranking_result != -1 || !round.ranking_value.HasValue ||
                            !SavedRunReport.ValidCameraReadings(round.ranking_checkpoints, round.ranking_value.Value))
                            continue;
                        Execute(connection, transaction, @"
                            INSERT OR IGNORE INTO saved_event_camera_readings
                                (profile_key,event_code,ranking_mps,readings_mm_s)
                            SELECT @Profile,@Code,@Average,@Readings FROM events
                            WHERE GameEventCode=@Code COLLATE NOCASE
                            GROUP BY GameEventCode COLLATE NOCASE HAVING COUNT(*)=1 AND MAX(RaceType)='Speed Trap SP';",
                            ("@Profile", profile), ("@Code", round.event_file), ("@Average", round.ranking_value),
                            ("@Readings", serializer.Serialize(round.ranking_checkpoints)));
                    }
                    transaction.Commit();
                }
            }
        }

        internal static string SavedBest(string connectionString, string profile, int eventId)
        {
            if (eventId <= 0)
                return "Select an event to view its saved best splits.";

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();
                if (Read(connection, null,
                    "SELECT 1 FROM sqlite_master WHERE type='table' AND name='saved_event_checkpoint_bests';").Count != 0)
                {
                    var rows = Read(connection, null, @"
                        SELECT e.Name,b.ranking_seconds,b.elapsed_ms FROM saved_event_checkpoint_bests b
                        JOIN events e ON e.GameEventCode=b.event_code COLLATE NOCASE
                        WHERE b.profile_key=@Profile AND e.id=@Event;",
                        ("@Profile", profile), ("@Event", eventId));
                    if (rows.Count == 1)
                    {
                        object[] row = rows[0];
                        string time = EventCatalog.FormatSavedRaceTime(Convert.ToDecimal(row[1], CultureInfo.InvariantCulture));
                        long[] points = new JavaScriptSerializer().Deserialize<long[]>((string)row[2]);
                        return $"{row[0]} · {time}\nIn-game ranking best · car and road conditions unknown" +
                            FormatCheckpoints(points);
                    }
                }
                return "This event has no checkpoint times in the game's saved ranking.";
            }
        }

        internal static List<LiveEventCapture> Observe(string connectionString, string profile, EventSaveState previous,
            EventSaveState current, DateTime saveUtc, int? road, IReadOnlyList<LiveEventWeather.Sample> weatherSamples = null)
        {
            var outcomes = new List<LiveEventCapture>();
            if (current?.rounds == null || string.Equals(profile, "DevTesting", StringComparison.OrdinalIgnoreCase))
                return outcomes;
            if (previous?.rounds == null || previous.driver_id != current.driver_id)
            {
                ArchiveBaseline(connectionString, profile, current);
                return outcomes;
            }

            var prior = previous.rounds.ToDictionary(round => round.key, StringComparer.Ordinal);
            long latestPriorDate = previous.rounds.Max(round => round.attempt_date) ?? 0;
            var changes = current.rounds.Where(round => round.scores?.Length > 0 && round.scores.Last() >= 0 &&
                (prior.TryGetValue(round.key, out var old) ? Changed(old, round) : round.attempt_date > latestPriorDate))
                .OrderBy(round => round.attempt_date)
                .ToList();
            if (changes.Count == 0)
                return outcomes;

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                {
                    Execute(connection, transaction, @"
                        CREATE TABLE IF NOT EXISTS recorder_imports (
                            result_id TEXT PRIMARY KEY NOT NULL, record_id INTEGER NOT NULL UNIQUE, source_result TEXT NOT NULL);
                        CREATE TABLE IF NOT EXISTS live_event_captures (
                            result_id TEXT PRIMARY KEY NOT NULL, profile_key TEXT NOT NULL, event_code TEXT NOT NULL,
                            captured_utc TEXT NOT NULL, status TEXT NOT NULL, detail TEXT NOT NULL, source_result TEXT NOT NULL);");
                    if (!IsActiveComparedProfile(connection, transaction, profile))
                        return outcomes;

                    foreach (SavedEventRound round in changes)
                    {
                        using (var command = new SQLiteCommand(
                            "SELECT 1 FROM live_event_captures WHERE result_id=@Id;", connection, transaction))
                        {
                            command.Parameters.AddWithValue("@Id", round.result_id);
                            if (command.ExecuteScalar() != null)
                                continue;
                        }
                        prior.TryGetValue(round.key, out var previousRound);
                        var evidence = new SavedEventEvidence
                        {
                            profile_key = profile, vehicle_vin = current.selected_vin, vehicle_model = current.selected_model,
                                                        vehicle_verified = current.selected_model.HasValue && !string.IsNullOrEmpty(current.selected_vin) &&
                                previous.selected_vin == current.selected_vin && previous.selected_model == current.selected_model,
                            before = previousRound, after = round, road_condition = road
                        };
                        string message = Save(connection, transaction, profile, previous, current, previousRound,
                            round, saveUtc, road, evidence, weatherSamples, out string status, out var detectedEvent);
                        string raw = new JavaScriptSerializer().Serialize(evidence);
                        Execute(connection, transaction, @"
                            INSERT INTO live_event_captures VALUES (@Id,@Profile,@Event,@Utc,@Status,@Detail,@Raw);",
                            ("@Id", round.result_id), ("@Profile", profile), ("@Event", round.event_file),
                            ("@Utc", saveUtc.ToString("O")), ("@Status", status), ("@Detail", message), ("@Raw", raw));
                        outcomes.Add(new LiveEventCapture
                        {
                            Detail = message,
                            Event = detectedEvent,
                            AttemptDate = round.attempt_date,
                            RoadCondition = evidence.road_condition,
                            VehicleVin = evidence.vehicle_verified ? evidence.vehicle_vin : null,
                            VehicleModel = evidence.vehicle_verified ? evidence.vehicle_model : null
                        });
                    }
                    transaction.Commit();
                }
            }
            return outcomes;
        }

        private static bool IsActiveComparedProfile(SQLiteConnection connection, SQLiteTransaction transaction, string profile) =>
            Read(connection, transaction, @"SELECT 1 FROM save_profiles
                WHERE profile_key=@Profile AND is_active=1 AND COALESCE(exclude_from_comparisons,0)=0;",
                ("@Profile", profile)).Count == 1;

        private static void ArchiveBaseline(string connectionString, string profile, EventSaveState current)
        {
            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                {
                    if (!IsActiveComparedProfile(connection, transaction, profile))
                        return;
                    var types = Read(connection, transaction, @"
                        SELECT GameEventCode, MIN(RaceType) FROM events WHERE GameEventCode IS NOT NULL
                        GROUP BY GameEventCode COLLATE NOCASE HAVING COUNT(*)=1;")
                        .ToDictionary(row => (string)row[0], row => row[1] as string, StringComparer.OrdinalIgnoreCase);
                    foreach (SavedEventRound round in current.rounds)
                    {
                        if (types.TryGetValue(round.event_file, out string type))
                        {
                            var result = ClassifyRound(round, type);
                            if (result.HasValue)
                                ArchiveAttempt(connection, transaction, profile, round, result.Value, "round", null, null,
                                    "Track Records save baseline", round);
                        }
                    }
                    transaction.Commit();
                }
            }
        }

        private static (string Kind, double Value)? ClassifyRound(SavedEventRound round, string raceType)
        {
            if (round.scores?.Length != 8 || !round.attempt_date.HasValue || round.attempt_date <= 0 ||
                round.attempt_date >= 253402300799L || string.IsNullOrEmpty(round.result_id) ||
                round.scores.Any(score => double.IsNaN(score) || double.IsInfinity(score)))
                return null;
            double value = round.scores.Last();
            if (value < 0 || value >= int.MaxValue)
                return null;
            switch (raceType)
            {
                case "Time Attack SP":
                case "Race SP":
                    return value > 0 ? ("time", value) : ((string, double)?)null;
                case "Speed SP":
                    return round.scores.Any(score => score > 0) ? ("points", value) : ((string, double)?)null;
                case "Speed Trap SP":
                    return value > 0 ? ("speed", value) : ((string, double)?)null;
                case "Eliminator SP":
                    return round.scores.OrderBy(place => place).SequenceEqual(Enumerable.Range(1, 8).Select(place => (double)place))
                        ? ("place", value) : ((string, double)?)null;
                default:
                    return null;
            }
        }

        private static void ArchiveAttempt(SQLiteConnection connection, SQLiteTransaction transaction, string profile,
            SavedEventRound round, (string Kind, double Value) result, string sourceKind, int? model, int? road,
            string sourceRef, object raw)
        {
            var serializer = new JavaScriptSerializer();
            string code = round.event_file.ToUpperInvariant();
            string identity = serializer.Serialize(new[] { profile.ToLowerInvariant(), code, result.Kind, sourceKind, round.result_id });
            string key;
            using (var hash = SHA256.Create())
                key = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-", "").ToLowerInvariant();
            Execute(connection, transaction, @"
                INSERT OR IGNORE INTO saved_event_results
                    (result_key, profile_key, event_code, result_kind, result_value, source_kind, source_ref,
                     attempt_date, vehicle_id, conditions, raw_data)
                VALUES (@Key,@Profile,@Code,@Kind,@Value,@SourceKind,@SourceRef,@AttemptDate,
                    (SELECT id FROM vehicles WHERE id=@Model),@Road,@Raw);",
                ("@Key", key), ("@Profile", profile), ("@Code", code), ("@Kind", result.Kind), ("@Value", result.Value),
                ("@SourceKind", sourceKind), ("@SourceRef", sourceRef), ("@AttemptDate", round.attempt_date),
                ("@Model", model), ("@Road", road == EventWeather.MixedRoad ? null : road), ("@Raw", serializer.Serialize(raw)));
        }

        private static bool Changed(SavedEventRound previous, SavedEventRound current) =>
            (!current.scores.SequenceEqual(previous.scores) &&
             (current.attempt_date != previous.attempt_date || current.scores.Last() != previous.scores.Last())
             || (current.attempt_date > previous.attempt_date && current.ranking_value < previous.ranking_value &&
                 current.ranking_result == 3));

        private static long[] VerifiedCheckpoints(SavedEventRound previous, SavedEventRound round, double seconds)
        {
            long[] points = round.ranking_checkpoints;
            if (round.ranking_result != 3 || !round.ranking_value.HasValue || seconds <= 0 ||
                Math.Abs(round.ranking_value.Value - seconds) > .001 || points == null || points.Length == 0 ||
                (previous?.ranking_checkpoints != null && points.SequenceEqual(previous.ranking_checkpoints)) ||
                Math.Abs(points.Last() / 1000d - seconds) > Math.Max(.1, seconds * .05))
                return null;

            long elapsed = 0;
            foreach (long point in points)
            {
                if (point <= elapsed || point >= uint.MaxValue)
                    return null;
                elapsed = point;
            }
            return points;
        }

        private static string FormatCheckpoints(long[] points, long[] reference = null, string label = null)
        {
            if (points == null || points.Length == 0)
                return string.Empty;

            bool compare = reference?.Length == points.Length;
            var lines = new List<string>();
            if (compare)
                lines.Add(label);
            lines.Add(compare ? "Checkpoint · Split · Elapsed · Gap" : "Checkpoint · Split · Elapsed");
            long previous = 0;
            for (int i = 0; i < points.Length; i++)
            {
                long elapsed = points[i];
                string line = $"{i + 1} · {FormatMilliseconds(elapsed - previous)} · {FormatMilliseconds(elapsed)}";
                if (compare)
                {
                    long gap = elapsed - reference[i];
                    string sign = gap < 0 ? "−" : gap > 0 ? "+" : "";
                    line += " · " + sign + FormatMilliseconds(Math.Abs(gap));
                }
                lines.Add(line);
                previous = elapsed;
            }
            return Environment.NewLine + string.Join(Environment.NewLine, lines);
        }

        private static string FormatMilliseconds(long value) =>
            FormattableString.Invariant($"{value / 60000}:{value / 1000 % 60:D2}.{value % 1000:D3}");

        private static void FindCheckpointReference(SQLiteConnection connection, SQLiteTransaction transaction,
            EventSaveState before, SavedEventEvidence current)
        {
            int count = current.checkpoint_elapsed_ms.Length;
            var serializer = new JavaScriptSerializer();
            var past = Read(connection, transaction, @"
                SELECT source_result FROM live_event_captures WHERE profile_key=@Profile AND event_code=@Code;",
                ("@Profile", current.profile_key), ("@Code", current.after.event_file))
                .Select(row => serializer.Deserialize<SavedEventEvidence>((string)row[0]))
                .Where(run => run?.checkpoint_elapsed_ms?.Length == count &&
                              current.vehicle_verified && run.vehicle_verified && run.vehicle_vin == current.vehicle_vin &&
                              (run.event_weather?.Road ?? run.road_condition) == current.road_condition)
                .OrderBy(run => run.after.scores.Last())
                .FirstOrDefault();
            if (past != null)
            {
                current.checkpoint_reference_ms = past.checkpoint_elapsed_ms;
                string time = EventCatalog.FormatSavedRaceTime((decimal)past.after.scores.Last());
                string roads = current.road_condition.HasValue ? "" : " · roads unknown";
                current.checkpoint_reference_label = $"Best earlier capture · {time}{roads}";
                return;
            }

            SavedCheckpointBest ranking = before.ranked_checkpoints?.FirstOrDefault(
                best => best.event_file == current.after.event_file && best.elapsed_ms?.Length == count);
            if (ranking != null)
            {
                current.checkpoint_reference_ms = ranking.elapsed_ms;
                string time = EventCatalog.FormatSavedRaceTime((decimal)ranking.ranking_value);
                current.checkpoint_reference_label = $"Previous in-game best · {time} · car and roads unknown";
            }
        }

        private static string Save(SQLiteConnection connection, SQLiteTransaction transaction, string profile,
            EventSaveState before, EventSaveState after, SavedEventRound previous, SavedEventRound round,
            DateTime saveUtc, int? road, SavedEventEvidence evidence,
            IReadOnlyList<LiveEventWeather.Sample> weatherSamples, out string status, out (int Id, string Island, string Type)? detectedEvent)
        {
            status = "review";
            detectedEvent = null;
            var events = Read(connection, transaction, @"
                SELECT id, Name, RaceType, Length, Laps, Orientation, Island FROM events
                WHERE GameEventCode=@Code COLLATE NOCASE LIMIT 2;", ("@Code", round.event_file));
            if (events.Count != 1)
                return round.event_file + " · review: event mapping";
            object[] evt = events[0];
            int id = Convert.ToInt32(evt[0], CultureInfo.InvariantCulture);
            string name = (string)evt[1], type = (string)evt[2];
            var island = (evt[6] as string)?.Trim();
            detectedEvent = (id, string.IsNullOrEmpty(island) ? "Hawaii" : island, type);
            string review = name + " · review: ";
            double value = round.scores.Last();
            double? time = null;
            int? points = null;
            double kmh = 0;
            if (type == "Time Attack SP" || type == "Race SP")
                evidence.checkpoint_elapsed_ms = VerifiedCheckpoints(previous, round, value);

            if (type == "Speed Trap SP" && round.ranking_result == -1 && round.ranking_value.HasValue &&
                Math.Abs(round.ranking_value.Value - value) <= .001 &&
                SavedRunReport.ValidCameraReadings(round.ranking_checkpoints, value) &&
                (previous?.ranking_checkpoints == null || !round.ranking_checkpoints.SequenceEqual(previous.ranking_checkpoints)))
                evidence.camera_readings_mm_s = round.ranking_checkpoints;

            if ((evidence.checkpoint_elapsed_ms != null ||
                 (round.event_file == "CHA6A06T" && type == "Time Attack SP") ||
                 (round.event_file == "CHA1B09R" && type == "Race SP")) && value > 0 && value < int.MaxValue)
                time = value;
            else if (round.event_file == "CHA6B05S" && type == "Speed SP" && value <= int.MaxValue)
                points = (int)value;
            else if (round.event_file == "CHA6B04A" && type == "Speed Trap SP" && value > 0 && value < int.MaxValue)
                kmh = value * 3.6;
            else if (type == "Eliminator SP" && previous != null && value == 1 && round.scores.OrderBy(place => place)
                         .SequenceEqual(Enumerable.Range(1, 8).Select(place => (double)place)) &&
                     round.ranking_result == 3 && round.ranking_value > 0 &&
                     (!previous.ranking_value.HasValue || round.ranking_value < previous.ranking_value) &&
                     round.attempt_date > previous.attempt_date && round.contest_total > previous.contest_total &&
                     Math.Abs(round.ranking_value.Value - (round.contest_total.Value - previous.contest_total.Value)) <= .25 &&
                     OtherRoundsUnchanged(before, after, round))
                time = round.ranking_value;
            var history = ClassifyRound(round, type);
            int islandCode = island == "Ibiza" ? 0 : island == "Hawaii" ? 1 : -1;
            double? duration = time ?? (history?.Kind == "time" ? (double?)history.Value.Value : null);
            if (!road.HasValue && islandCode >= 0)
            {
                if (duration.HasValue)
                {
                    evidence.event_weather = LiveEventWeather.Summarize(weatherSamples, round.attempt_date,
                        saveUtc, duration.Value, islandCode);
                    road = evidence.event_weather?.Road;
                }
                else if (history?.Kind == "points" || history?.Kind == "speed")
                {
                    var sample = LiveEventWeather.AtFinish(weatherSamples, round.attempt_date, saveUtc, islandCode);
                    if (sample != null)
                    {
                        evidence.road_at_finish = sample.Wet ? 1 : 0;
                        evidence.road_sample_at_finish_utc = sample.Utc;
                    }
                }
                evidence.road_condition = road;
            }
            if (type == "Time Attack SP" && evidence.checkpoint_elapsed_ms != null)
                FindCheckpointReference(connection, transaction, before, evidence);
            string weatherLabel = road.HasValue
                ? " · " + (evidence.event_weather?.Label ?? EventWeather.SurfaceName(road))
                : evidence.road_at_finish.HasValue
                    ? " · " + EventWeather.SurfaceName(evidence.road_at_finish) + " at finish" : "";
            int? observedModel = evidence.vehicle_verified ? after.selected_model : null;
            if (history.HasValue)
            {
                ArchiveAttempt(connection, transaction, profile, round, history.Value, "round", observedModel, road,
                    "Track Records live save", evidence);
                if (type == "Eliminator SP" && time.HasValue)
                    ArchiveAttempt(connection, transaction, profile, round, ("time", time.Value), "capture", observedModel, road,
                        "Track Records live save · updated ranking", evidence);
            }

            if (!time.HasValue && !points.HasValue && kmh <= 0)
            {
                if (!history.HasValue)
                    return review + "result format or exact time unverified";
                status = "history";
                var displayResult = new SavedProfileResult { Kind = history.Value.Kind, Value = history.Value.Value };
                return $"{name} · {displayResult.FormattedValue} · saved to event history{weatherLabel}";
            }

            string total = time.HasValue ? EventCatalog.FormatSavedRaceTime((decimal)time.Value) : "N/A";
            string display = time.HasValue ? total : points.HasValue ? $"{points} pts" : $"{kmh:F2} km/h";
            if (Read(connection, transaction, "SELECT record_id FROM recorder_imports WHERE result_id=@Id;",
                    ("@Id", round.result_id)).Count != 0)
            {
                status = "existing";
                return name + " · already recorded";
            }
            review = name + " · " + display + " · review: ";
            if (!road.HasValue || !evidence.vehicle_verified)
            {
                if (!history.HasValue)
                    return review + (!road.HasValue ? "select dry or wet road" : "car VIN unverified");
                status = "history";
                return name + " · " + display + " · saved to event history" + weatherLabel;
            }

            var cars = Read(connection, transaction, @"
                SELECT g.id, g.vehicle_id, v._vehicle_name, v._vehiclecategory_name
                FROM garage_vehicles g JOIN save_profiles p ON p.profile_key=g.profile_key AND p.is_active=1
                JOIN vehicles v ON v.id=g.vehicle_id WHERE g.profile_key=@Profile AND g.vin=@Vin
                  AND g.is_present=1 LIMIT 2;", ("@Profile", profile), ("@Vin", after.selected_vin));
            if (cars.Count != 1 || Convert.ToInt32(cars[0][1], CultureInfo.InvariantCulture) != after.selected_model)
            {
                if (!history.HasValue)
                    return review + "VIN missing or ambiguous in the active garage";
                status = "history";
                return name + " · " + display + " · saved to event history" + weatherLabel;
            }
            object[] car = cars[0];
            string carName = Convert.ToString(car[2]), carClass = Convert.ToString(car[3]);
            if (string.IsNullOrWhiteSpace(carName) || string.IsNullOrWhiteSpace(carClass))
                return review + "car catalogue entry incomplete";
            int laps = evt[4] == DBNull.Value ? 0 : Convert.ToInt32(evt[4], CultureInfo.InvariantCulture);
            int orientation = evt[5] == DBNull.Value ? 0 : Convert.ToInt32(evt[5], CultureInfo.InvariantCulture);
            if (time.HasValue && evt[3] != DBNull.Value)
                kmh = Convert.ToDouble(evt[3], CultureInfo.InvariantCulture) * 3600 / time.Value;
            string average = time.HasValue && laps > 1 ? EventCatalog.FormatSavedRaceTime((decimal)time.Value / laps) : "N/A";
            Execute(connection, transaction, @"
                INSERT INTO records (trackId,eventName,raceType,carName,carClass,conditions,orientation,Total_Time,
                    Average_Lap,Average_Speed_Metric,Average_Speed_Imperial,score,garageVehicleId,vehicleVin,
                    vehicleProfileKey,recordProfileKey,timestamp)
                VALUES (@Event,@EventName,@Type,@Name,@Class,@Road,@Orientation,@Time,@Average,@Kmh,@Mph,
                    @Points,@Garage,@Vin,@Profile,@Profile,@Utc);",
                ("@Event", id), ("@EventName", name), ("@Type", type), ("@Name", carName), ("@Class", carClass),
                ("@Road", road.Value), ("@Orientation", orientation), ("@Time", total), ("@Average", average),
                ("@Kmh", Math.Round(kmh, 2)), ("@Mph", Math.Round(kmh * MeasurementUnits.MilesPerKilometer, 2)),
                ("@Points", points), ("@Garage", car[0]), ("@Vin", after.selected_vin), ("@Profile", profile),
                ("@Utc", saveUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
            long record = connection.LastInsertRowId;
            Execute(connection, transaction, "INSERT INTO recorder_imports VALUES (@Id,@Record,@Raw);",
                ("@Id", round.result_id), ("@Record", record), ("@Raw", new JavaScriptSerializer().Serialize(evidence)));
            Execute(connection, transaction, "UPDATE events SET Runs=COALESCE(Runs,0)+1 WHERE id=@Id;", ("@Id", id));
            Execute(connection, transaction, "UPDATE vehicles SET _races_ran=COALESCE(_races_ran,0)+1 WHERE id=@Id;",
                ("@Id", car[1]));
            if (time.HasValue)
                EventCatalog.RefreshTimedBests(connection, transaction, id, carClass);
            status = "saved";
            return $"{name} · {display} · saved #{record}{weatherLabel}";
        }

        private static bool OtherRoundsUnchanged(EventSaveState before, EventSaveState after, SavedEventRound round)
        {
            var earlier = before.rounds.Where(r => r.contest_id == round.contest_id && r.key != round.key)
                .ToDictionary(r => r.key, r => r.result_id, StringComparer.Ordinal);
            var later = after.rounds.Where(r => r.contest_id == round.contest_id && r.key != round.key).ToList();
            return earlier.Count == later.Count && later.All(r =>
                earlier.TryGetValue(r.key, out string id) && id == r.result_id);
        }

        private static void Execute(SQLiteConnection connection, SQLiteTransaction transaction, string sql,
            params (string, object)[] values)
        {
            using (var command = new SQLiteCommand(sql, connection, transaction))
            {
                foreach (var (name, value) in values)
                    command.Parameters.AddWithValue(name, value ?? DBNull.Value);
                command.ExecuteNonQuery();
            }
        }

        private static List<object[]> Read(SQLiteConnection connection, SQLiteTransaction transaction, string sql,
            params (string, object)[] values)
        {
            var rows = new List<object[]>();
            using (var command = new SQLiteCommand(sql, connection, transaction))
            {
                foreach (var (name, value) in values)
                    command.Parameters.AddWithValue(name, value ?? DBNull.Value);
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        var row = new object[reader.FieldCount];
                        reader.GetValues(row);
                        rows.Add(row);
                    }
                }
            }
            return rows;
        }
    }
}
