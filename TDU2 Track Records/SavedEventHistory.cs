using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;

namespace TDU2_Track_Records
{
    internal static class SavedEventHistory
    {
        internal const string OrientationColumn = "INTEGER CHECK (orientation IN (0,1))";
        internal const string Schema = @"
            CREATE TABLE IF NOT EXISTS saved_event_results (
                result_key TEXT PRIMARY KEY,
                profile_key TEXT NOT NULL COLLATE NOCASE,
                event_code TEXT NOT NULL COLLATE NOCASE,
                result_kind TEXT NOT NULL CHECK (result_kind IN ('time','points','speed','place','unclassified')),
                result_value REAL NOT NULL,
                source_kind TEXT NOT NULL CHECK (source_kind IN ('ranking','round','capture')),
                source_ref TEXT NOT NULL,
                attempt_date INTEGER,
                vehicle_id INTEGER,
                conditions INTEGER CHECK (conditions IN (0,1)),
                raw_data TEXT,
                orientation " + OrientationColumn + @"
            );
            CREATE INDEX IF NOT EXISTS saved_event_results_by_event ON saved_event_results(event_code,profile_key);
            CREATE UNIQUE INDEX IF NOT EXISTS saved_event_results_rank_value
                ON saved_event_results(profile_key,event_code,result_kind,result_value) WHERE source_kind='ranking';" + SavedRunReport.CameraSchema + DrivingSettings.ManualSchema + AutoEventTracker.RecorderImportsSchema;

        internal static void NormalizeFinishObservations(SQLiteConnection connection)
        {
            // Older builds copied a finish observation into the whole-run conditions column.
            string Legacy(string column) => $@"CASE WHEN json_valid({column}) THEN
                json_type({column},'$.road_sample_at_finish_utc')='text'
                AND json_type({column},'$.road_at_finish') IS NULL
                AND json_extract({column},'$.road_condition') IN (0,1) END";
            using (var transaction = connection.BeginTransaction())
            using (var command = new SQLiteCommand(connection) { Transaction = transaction })
            {
                command.CommandText = $@"
                    UPDATE saved_event_results
                    SET conditions=CASE WHEN conditions=json_extract(raw_data,'$.road_condition') THEN NULL ELSE conditions END,
                        raw_data=json_set(raw_data,'$.road_at_finish',json_extract(raw_data,'$.road_condition'))
                    WHERE {Legacy("raw_data")};";
                command.ExecuteNonQuery();
                command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='recorder_imports';";
                if (command.ExecuteScalar() != null)
                {
                    command.CommandText = $@"
                        UPDATE records SET conditions=-1
                        WHERE EXISTS (
                            SELECT 1 FROM recorder_imports ri WHERE ri.record_id=records.id
                            AND CASE WHEN {Legacy("ri.source_result")} THEN
                                records.conditions=json_extract(ri.source_result,'$.road_condition') ELSE 0 END
                        );
                        UPDATE recorder_imports
                        SET source_result=json_set(source_result,'$.road_at_finish',json_extract(source_result,'$.road_condition'))
                        WHERE {Legacy("source_result")};";
                    command.ExecuteNonQuery();
                }
                transaction.Commit();
            }
        }

        internal static List<SavedProfileResult> Read(string connectionString, int eventId)
        {
            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();
                return Read(connection, eventId);
            }
        }

        internal static List<SavedProfileResult> Read(SQLiteConnection connection, int eventId, SQLiteTransaction transaction = null)
        {
            const string sql = @"
                WITH rankings AS (
                    SELECT b.profile_key, b.event_code, 'time' AS kind,
                        b.ranking_seconds AS value, ev.vehicle_id
                    FROM saved_event_timed_bests b
                    LEFT JOIN saved_event_vehicle_evidence ev ON ev.profile_key=b.profile_key
                        AND ev.event_code=b.event_code AND ev.ranking_seconds=b.ranking_seconds
                    UNION ALL
                    SELECT profile_key, event_code, result_kind, result_value, vehicle_id
                    FROM saved_event_metric_bests
                ), results AS (
                    SELECT h.result_key, h.profile_key, h.event_code, h.result_kind AS kind,
                        h.result_value AS value, h.source_kind, h.attempt_date,
                        h.vehicle_id AS vehicle_id, h.conditions, h.source_ref, h.raw_data, h.orientation
                    FROM saved_event_results h
                    WHERE h.result_kind<>'unclassified'
                    UNION ALL
                    SELECT NULL, r.profile_key, r.event_code, r.kind, r.value, 'ranking', NULL, r.vehicle_id, NULL, NULL, NULL, NULL
                    FROM rankings r
                    WHERE NOT EXISTS (
                        SELECT 1 FROM saved_event_results h WHERE h.event_code=r.event_code
                            AND h.profile_key=r.profile_key AND h.result_kind=r.kind
                            AND h.result_value=r.value AND h.source_kind='ranking'
                    )
                )
                SELECT h.result_key, COALESCE(p.profile_key,h.profile_key),
                    COALESCE(NULLIF(p.profile_name,''),h.profile_key), h.event_code, h.kind,
                    h.value, h.source_kind, h.attempt_date, car.id, car._vehicle_name,
                    car._vehiclecategory_name, h.conditions,
                    COALESCE(h.source_ref LIKE 'User screenshot:%',0), h.raw_data, h.orientation,
                    CASE WHEN json_valid(h.raw_data) THEN CASE
                        WHEN json_extract(h.raw_data,'$.vehicle_verified')=1
                            AND json_extract(h.raw_data,'$.vehicle_model')=car.id
                        THEN json_extract(h.raw_data,'$.vehicle_vin') END END, settings.shift_type, settings.driving_mode,
                    " + DrivingSettings.SavedResultIdentity + @", h.source_ref,
                    (" + EventCatalog.CasinoTrialCar + @") IS NOT NULL
                FROM results h
                JOIN events e ON e.GameEventCode=h.event_code COLLATE NOCASE
                LEFT JOIN save_profiles p ON p.profile_key=h.profile_key COLLATE NOCASE
                LEFT JOIN vehicles car ON car.id=COALESCE(" + EventCatalog.CasinoTrialCar + @",h.vehicle_id)
                LEFT JOIN event_driving_settings settings ON settings.result_identity=" + DrivingSettings.SavedResultIdentity + @"
                WHERE e.id=@Event AND " + EventCatalog.ComparisonProfileFilter + @"
                    AND h.profile_key COLLATE NOCASE <> 'DevTesting'
                ORDER BY COALESCE(NULLIF(p.profile_name,''),h.profile_key) COLLATE NOCASE,
                    h.attempt_date DESC, h.kind, CASE WHEN h.kind IN ('time','place') THEN h.value ELSE -h.value END,
                    h.result_key;";
            var results = new List<SavedProfileResult>();
            var archivedScorecards = new Dictionary<SavedProfileResult, string>();
            var evidence = new Dictionary<SavedProfileResult, ResultEvidence>();
            var serializer = new JavaScriptSerializer();
            using (var command = new SQLiteCommand(sql, connection, transaction))
            {
                command.Parameters.AddWithValue("@Event", eventId);
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        var result = new SavedProfileResult
                        {
                            ResultKey = reader.IsDBNull(0) ? null : reader.GetString(0),
                            ProfileKey = reader.GetString(1), ProfileName = reader.GetString(2),
                            EventCode = reader.GetString(3), Kind = reader.GetString(4), Value = reader.GetDouble(5),
                            SourceKind = reader.GetString(6), AttemptDate = reader.IsDBNull(7) ? (long?)null : reader.GetInt64(7),
                            VehicleId = reader.IsDBNull(8) ? (int?)null : reader.GetInt32(8),
                            CarName = reader.IsDBNull(9) ? null : reader.GetString(9),
                            CarClass = reader.IsDBNull(10) ? null : reader.GetString(10),
                            Conditions = reader.IsDBNull(11) ? (int?)null : reader.GetInt32(11),
                            ReportedAtCentiseconds = Convert.ToBoolean(reader.GetValue(12), CultureInfo.InvariantCulture),
                            Orientation = reader.IsDBNull(14) ? (int?)null : reader.GetInt32(14),
                            VehicleVin = reader.GetValue(15) as string,
                            DrivingSettingsIdentity = reader.GetValue(18) as string,
                            SourceRef = reader.GetValue(19) as string,
                            HasFixedCar = reader.GetBoolean(20)
                        };
                        string raw = reader.GetValue(13) as string;
                        result.FinishRoad = EventWeather.FinishRoadFromEvidence(raw);
                        result.DrivingSettings = DrivingSettings.WithManualSettings(DrivingSettings.FromEvidence(raw, serializer),
                            reader.IsDBNull(16) ? (int?)null : reader.GetInt32(16),
                            reader.IsDBNull(17) ? (int?)null : reader.GetInt32(17));
                        var surface = EventWeather.FromEvidence(raw);
                        if (surface != null && (!result.Conditions.HasValue || result.Conditions == surface.Road))
                            result.Surface = surface;
                        results.Add(result);
                        var proof = ReadEvidence(raw, serializer);
                        if (proof != null)
                            evidence.Add(result, proof);
                        string scorecard = ArchivedScorecardKey(result, proof, serializer);
                        if (scorecard != null)
                            archivedScorecards.Add(result, scorecard);
                    }
                }
            }
            var copies = new HashSet<SavedProfileResult>();
            foreach (var group in archivedScorecards.GroupBy(row => row.Value, row => row.Key))
            {
                var rows = group.ToList();
                if (rows.Count < 2 || rows.Where(row => row.VehicleId.HasValue).Select(row => row.VehicleId).Distinct().Count() > 1 ||
                    rows.Where(row => row.Conditions.HasValue).Select(row => row.Conditions).Distinct().Count() > 1 ||
                    rows.Where(row => row.Orientation.HasValue).Select(row => row.Orientation).Distinct().Count() > 1)
                    continue;

                bool hasCar = rows.Any(row => row.VehicleId.HasValue);
                bool hasConditions = rows.Any(row => row.Conditions.HasValue);
                bool hasOrientation = rows.Any(row => row.Orientation.HasValue);
                var representative = rows.Where(row => (!hasCar || row.VehicleId.HasValue) &&
                        (!hasConditions || row.Conditions.HasValue) && (!hasOrientation || row.Orientation.HasValue))
                    .OrderBy(row => row.AttemptDate ?? long.MaxValue).ThenBy(row => row.ResultKey, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (representative == null)
                    continue;

                representative.ArchivedCopies = rows.Select(row => row.ResultKey).ToList();
                copies.UnionWith(rows.Where(row => row != representative));
            }
            results.RemoveAll(copies.Contains);
            LinkRankings(results, evidence);
            return results;
        }

        private static ResultEvidence ReadEvidence(string raw, JavaScriptSerializer serializer)
        {
            if (raw == null)
                return null;
            try
            {
                return serializer.Deserialize<ResultEvidence>(raw);
            }
            catch (ArgumentException)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        private static string ArchivedScorecardKey(SavedProfileResult result, ResultEvidence scorecard, JavaScriptSerializer serializer)
        {
            // Older imports may date rows by snapshot time. Compare the full scorecard.
            if (result.SourceKind != "round" || result.ResultKey == null || result.Surface != null ||
                scorecard?.scores?.Length != 8 || scorecard.scores[7] != result.Value ||
                string.IsNullOrEmpty(scorecard.driver_id) || string.IsNullOrEmpty(scorecard.contest_id) ||
                string.IsNullOrEmpty(scorecard.save_sha256))
                return null;

            return serializer.Serialize(new object[] { result.ProfileKey.ToUpperInvariant(), result.EventCode.ToUpperInvariant(),
                result.Kind, result.Kind == "time" ? null : result.AttemptDate,
                scorecard.driver_id, scorecard.contest_id, scorecard.scores, scorecard.verified_capture_splits });
        }

        private static void LinkRankings(List<SavedProfileResult> results, Dictionary<SavedProfileResult, ResultEvidence> evidence)
        {
            (string Profile, string Event, string Kind, double Value) MatchKey(SavedProfileResult row) =>
                (row.ProfileKey.ToUpperInvariant(), row.EventCode.ToUpperInvariant(), row.Kind, row.Value);
            var attempts = results.Where(row => row.SourceKind == "round" && row.AttemptDate.HasValue).ToLookup(MatchKey);
            var linked = new HashSet<SavedProfileResult>();
            foreach (var ranking in results.Where(row => row.SourceKind == "ranking"))
            {
                evidence.TryGetValue(ranking, out var rankingProof);
                var matches = attempts[MatchKey(ranking)].Where(attempt =>
                    evidence.TryGetValue(attempt, out var proof) &&
                    (ConfirmedRankingUpdate(attempt, proof) ||
                        (!string.IsNullOrEmpty(rankingProof?.save_sha256) && proof.save_sha256 == rankingProof.save_sha256 &&
                            proof.driver_id == rankingProof.driver_id &&
                            proof.scores?.Length == 8 && proof.scores[7] == attempt.Value))).Take(2).ToList();
                if (matches.Count != 1)
                    continue;

                var run = matches[0];
                if ((run.VehicleId.HasValue && ranking.VehicleId.HasValue && run.VehicleId != ranking.VehicleId) ||
                    (run.EffectiveConditions.HasValue && ranking.EffectiveConditions.HasValue &&
                        run.EffectiveConditions != ranking.EffectiveConditions) ||
                    (run.Orientation.HasValue && ranking.Orientation.HasValue && run.Orientation != ranking.Orientation))
                    continue;

                run.LinkedRanking = ranking;
                run.VehicleId = run.VehicleId ?? ranking.VehicleId;
                run.CarName = run.CarName ?? ranking.CarName;
                run.CarClass = run.CarClass ?? ranking.CarClass;
                run.Conditions = run.Conditions ?? ranking.Conditions;
                run.Orientation = run.Orientation ?? ranking.Orientation;
                run.Surface = run.Surface ?? ranking.Surface;
                run.DrivingSettings = DrivingSettings.WithManualSettings(ranking.DrivingSettings,
                    run.DrivingSettings?.shift_type, run.DrivingSettings?.driving_mode);
                linked.Add(ranking);
            }
            results.RemoveAll(linked.Contains);
        }

        private static bool ConfirmedRankingUpdate(SavedProfileResult attempt, ResultEvidence proof) =>
            proof.before != null && proof.after != null && proof.before.ranking_value != attempt.Value &&
            proof.after.ranking_value == attempt.Value && proof.after.attempt_date == attempt.AttemptDate &&
            string.Equals(proof.after.event_file, attempt.EventCode, StringComparison.OrdinalIgnoreCase) &&
            proof.after.scores?.Length == 8 && proof.after.scores[7] == attempt.Value;

        private sealed class ResultEvidence
        {
            public string driver_id { get; set; }
            public string contest_id { get; set; }
            public string save_sha256 { get; set; }
            public double[] scores { get; set; }
            public object verified_capture_splits { get; set; }
            public SavedEventRound before { get; set; }
            public SavedEventRound after { get; set; }
        }

        private sealed class RecordedReviewResult
        {
            internal SavedResultEdit Row { get; set; }
            internal string ProfileKey { get; set; }
            internal string VehicleVin { get; set; }
            internal long? Timestamp { get; set; }
            internal string Time { get; set; }
            internal double? Score { get; set; }
            internal double? SpeedKmh { get; set; }
        }

        internal static List<SavedResultEdit> ReadForReview(string connectionString, int eventId)
        {
            var cars = EventCatalog.ReadSavedCarOptions(connectionString, eventId);
            using (var connection = new SQLiteConnection(connectionString))
            using (var command = new SQLiteCommand(connection))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction(System.Data.IsolationLevel.ReadCommitted))
                {
                    command.Transaction = transaction;
                    var history = Read(connection, eventId, transaction);
                    command.Parameters.AddWithValue("@Event", eventId);
                    command.CommandText = "SELECT RaceType, Laps FROM events WHERE id=@Event;";
                    string raceType;
                    int laps;
                    using (var evt = command.ExecuteReader())
                    {
                        if (!evt.Read() || evt.IsDBNull(0))
                            return history.Select(row => new SavedResultEdit(row, cars)).ToList();
                        raceType = evt.GetString(0);
                        laps = evt.IsDBNull(1) ? 0 : evt.GetInt32(1);
                    }

                    var rules = EventCatalog.ResultRules(raceType);
                    var serializer = new JavaScriptSerializer();
                    var recorded = new List<RecordedReviewResult>();
                    command.CommandText = $@"
                        SELECT r.id, COALESCE({EventCatalog.RecordProfileName},'Profile unknown'), {rules.Value},
                            r.score, r.carName, r.conditions, r.orientation, r.timestamp,
                            ri.source_result, settings.shift_type, settings.driving_mode, {DrivingSettings.ImportedRecordIdentity},
                            {EventCatalog.RecordProfile}, r.vehicleVin, ri.result_id, r.Average_Speed_Metric
                        FROM records r {EventCatalog.RecordProfileJoins}
                        LEFT JOIN recorder_imports ri ON ri.record_id=r.id
                        LEFT JOIN event_driving_settings settings ON settings.result_identity={DrivingSettings.ImportedRecordIdentity}
                        WHERE r.trackId=@Event AND {EventCatalog.ComparisonProfileFilter}
                            AND COALESCE({EventCatalog.RecordProfile},'') COLLATE NOCASE <> 'DevTesting'
                        ORDER BY r.timestamp DESC, r.id DESC;";
                    using (var rows = command.ExecuteReader())
                    {
                        while (rows.Read())
                        {
                            bool dated = DateTimeOffset.TryParse(rows[7].ToString(), CultureInfo.InvariantCulture,
                                DateTimeStyles.AssumeUniversal, out var date);
                            bool captured = !rows.IsDBNull(14);
                            string value = rows.IsDBNull(2) ? "—" : EventCatalog.FormatResult(raceType, rows[2], !rows.IsDBNull(3));
                            int? surface = rows.IsDBNull(5) ? (int?)null : rows.GetInt32(5);
                            int? direction = rows.IsDBNull(6) ? (int?)null : rows.GetInt32(6);
                            var settings = DrivingSettings.WithManualSettings(DrivingSettings.FromEvidence(rows[8] as string, serializer),
                                rows.IsDBNull(9) ? (int?)null : rows.GetInt32(9), rows.IsDBNull(10) ? (int?)null : rows.GetInt32(10));
                            recorded.Add(new RecordedReviewResult
                            {
                                Row = new SavedResultEdit(null, rows.GetInt64(0), rows.GetString(1), value,
                                    captured ? "Live capture" : "Track Records record", dated ? date.LocalDateTime : (DateTime?)null,
                                    rows.GetString(4), surface == 0 || surface == 1 || surface == EventWeather.MixedRoad ? surface : null,
                                    direction == 0 || direction == 1 ? direction : null,
                                    drivingSettings: settings, drivingSettingsIdentity: rows.GetString(11)),
                                ProfileKey = rows.GetValue(12) as string,
                                VehicleVin = rows.GetValue(13) as string,
                                Timestamp = dated ? date.ToUnixTimeSeconds() : (long?)null,
                                Time = rows.GetValue(2) as string,
                                Score = rows.IsDBNull(3) ? (double?)null : rows.GetDouble(3),
                                SpeedKmh = rows.IsDBNull(15) ? (double?)null : rows.GetDouble(15)
                            });
                        }
                    }

                    return MergeReviewResults(history, recorded, cars, EventCatalog.ResultKind(raceType),
                        EventCatalog.SupportsOrientation(raceType, laps));
                }
            }
        }

        private static List<SavedResultEdit> MergeReviewResults(List<SavedProfileResult> history, List<RecordedReviewResult> recorded,
            IReadOnlyList<SavedCarOption> cars, string kind, bool hasOrientation)
        {
            var dated = history.Where(run => run.Kind == kind && run.AttemptDate.HasValue && run.SourceKind != "ranking").ToList();
            var linked = new Dictionary<SavedProfileResult, RecordedReviewResult>();
            var matchedRecords = new HashSet<RecordedReviewResult>();

            void MatchUnique(Func<RecordedReviewResult, SavedProfileResult, bool> sameRun)
            {
                var possibilities = (from record in recorded
                                     where !matchedRecords.Contains(record)
                                     from run in dated
                                     where !linked.ContainsKey(run) && sameRun(record, run)
                                     select new { Record = record, Run = run }).ToList();
                var byRun = possibilities.ToLookup(pair => pair.Run);
                foreach (var group in possibilities.GroupBy(pair => pair.Record).Where(group => group.Count() == 1))
                {
                    var pair = group.Single();
                    if (byRun[pair.Run].Count() != 1)
                        continue;
                    linked.Add(pair.Run, pair.Record);
                    matchedRecords.Add(pair.Record);
                }
            }

            // The recorder's result ID identifies the same attempt even if dates or display precision differ.
            MatchUnique((record, run) => record.Row.DrivingSettingsIdentity.StartsWith("capture:", StringComparison.Ordinal) &&
                record.Row.DrivingSettingsIdentity == run.DrivingSettingsIdentity &&
                string.Equals(record.ProfileKey, run.ProfileKey, StringComparison.OrdinalIgnoreCase));

            // Older manually recorded runs have no capture ID. Require compatible evidence and a unique
            // result in both directions, within 60 seconds of the saved finish.
            MatchUnique((record, run) => record.Row.DrivingSettingsIdentity.StartsWith("record:", StringComparison.Ordinal) &&
                SameLegacyResult(record, run, hasOrientation));
            return history.Select(run => linked.TryGetValue(run, out var record)
                    ? new SavedResultEdit(run, record.Row) : new SavedResultEdit(run, cars))
                .Concat(recorded.Where(record => !matchedRecords.Contains(record)).Select(record => record.Row)).ToList();
        }

        private static bool SameLegacyResult(RecordedReviewResult record, SavedProfileResult run, bool hasOrientation)
        {
            if (!record.Timestamp.HasValue || Math.Abs(record.Timestamp.Value - run.AttemptDate.Value) > 60 ||
                string.IsNullOrEmpty(record.ProfileKey) ||
                !string.Equals(record.ProfileKey, run.ProfileKey, StringComparison.OrdinalIgnoreCase) ||
                (run.CarName != null && !string.Equals(run.CarName, record.Row.Car.Label, StringComparison.OrdinalIgnoreCase)) ||
                (run.VehicleVin != null && record.VehicleVin != null && run.VehicleVin != record.VehicleVin) ||
                (run.EffectiveConditions.HasValue && record.Row.Surface.Value.HasValue &&
                    run.EffectiveConditions != record.Row.Surface.Value) ||
                (hasOrientation && run.Orientation.HasValue && record.Row.Direction.Value.HasValue &&
                    run.Orientation != record.Row.Direction.Value))
                return false;

            if (run.Kind == "points")
                return record.Score == Math.Truncate(run.Value) || Math.Abs((record.Score ?? double.NaN) - run.Value) < .005;
            if (run.Kind == "speed")
                return !record.Score.HasValue && Math.Abs((record.SpeedKmh ?? double.NaN) - run.Value * 3.6) < .015;
            if (record.Time == null)
                return false;

            double timed = TimedOrder(record.Time);
            int point = record.Time.IndexOf('.');
            return point >= 0 && record.Time.Length - point - 1 == 2 ? DisplayedHundredths(timed) == DisplayedHundredths(run.Value)
                : Math.Abs(timed - run.Value) < .0005;
        }

        internal static bool SaveMetadata(string connectionString, int eventId, IReadOnlyList<SavedResultEdit> edits)
        {
            var carIds = edits.Where(edit => edit.ChangesCar && edit.Car.VehicleId.HasValue)
                .Select(edit => edit.Car.VehicleId).Distinct().ToList();
            if (carIds.Count != 0)
            {
                var allowed = EventCatalog.ReadSavedCarOptions(connectionString, eventId);
                if (carIds.Any(id => !allowed.Any(option => option.VehicleId == id)))
                    return false;
            }
            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                {
                    foreach (var edit in edits)
                        if (!WriteMetadata(connection, transaction, eventId, edit))
                            return false;
                    transaction.Commit();
                    return true;
                }
            }
        }

        private static bool WriteMetadata(SQLiteConnection connection, SQLiteTransaction transaction, int eventId, SavedResultEdit edit)
        {
            using (var command = new SQLiteCommand(connection) { Transaction = transaction })
            {
                command.Parameters.AddWithValue("@Event", eventId);
                command.Parameters.AddWithValue("@ChangeSurface", edit.ChangesSurface);
                command.Parameters.AddWithValue("@ChangeDirection", edit.ChangesDirection);
                command.Parameters.AddWithValue("@Conditions", (object)edit.Surface.Value ?? DBNull.Value);
                command.Parameters.AddWithValue("@Orientation", (object)edit.Direction.Value ?? DBNull.Value);
                if (edit.ChangesDrivingSettings)
                {
                    command.Parameters.AddWithValue("@ChangeShift", edit.ChangesGearbox);
                    command.Parameters.AddWithValue("@ChangeAssist", edit.ChangesAssist);
                    command.Parameters.AddWithValue("@Shift", (object)edit.Gearbox.Value ?? DBNull.Value);
                    command.Parameters.AddWithValue("@Assist", (object)edit.Assist.Value ?? DBNull.Value);
                }
                if (edit.RecordId.HasValue)
                {
                    command.Parameters.AddWithValue("@Record", edit.RecordId.Value);
                    command.CommandText = @"
                        UPDATE records
                        SET conditions=CASE WHEN @ChangeSurface THEN COALESCE(@Conditions,-1) ELSE conditions END,
                            orientation=CASE WHEN @ChangeDirection THEN COALESCE(@Orientation,-1) ELSE orientation END
                        WHERE id=@Record AND trackId=@Event;";
                    if (command.ExecuteNonQuery() != 1)
                        return false;
                    if (edit.ChangesDrivingSettings && !WriteDrivingSettings(command, DrivingSettings.ImportedRecordIdentity, @"
                        FROM records r LEFT JOIN recorder_imports ri ON ri.record_id=r.id
                        WHERE r.id=@Record AND r.trackId=@Event"))
                        return false;
                }

                var result = edit.Saved;
                if (result == null)
                    return true;
                command.Parameters.AddWithValue("@Profile", result.ProfileKey);
                command.Parameters.AddWithValue("@Code", result.EventCode);
                command.Parameters.AddWithValue("@Kind", result.Kind);
                command.Parameters.AddWithValue("@Value", result.Value);
                command.Parameters.AddWithValue("@ChangeCar", edit.ChangesCar);
                command.Parameters.AddWithValue("@Car", (object)edit.Car.VehicleId ?? DBNull.Value);
                var keys = result.ArchivedCopies ?? new[] { result.ResultKey };
                if (result.LinkedRanking != null)
                    keys = keys.Concat(new[] { result.LinkedRanking.ResultKey }).ToList();
                if (keys.Contains(null))
                {
                    command.Parameters.AddWithValue("@NewKey", "review-" + Guid.NewGuid().ToString("N"));
                    var implicitRanking = result.LinkedRanking ?? result;
                    command.Parameters.AddWithValue("@SavedCar", (object)implicitRanking.VehicleId ?? DBNull.Value);
                    command.CommandText = @"
                        INSERT OR IGNORE INTO saved_event_results
                            (result_key,profile_key,event_code,result_kind,result_value,source_kind,source_ref,vehicle_id)
                        SELECT @NewKey,@Profile,@Code,@Kind,@Value,'ranking','Track Records saved ranking',@SavedCar
                        WHERE EXISTS (SELECT 1 FROM events WHERE id=@Event AND GameEventCode=@Code COLLATE NOCASE);";
                    command.ExecuteNonQuery();
                }
                var keyParameter = command.Parameters.AddWithValue("@Key", DBNull.Value);
                const string match = @"
                    WHERE h.profile_key=@Profile AND h.event_code=@Code AND h.result_kind=@Kind AND h.result_value=@Value
                        AND (h.result_key=@Key OR (@Key IS NULL AND h.source_kind='ranking'))
                        AND EXISTS (SELECT 1 FROM events WHERE id=@Event AND GameEventCode=@Code COLLATE NOCASE)";
                foreach (string key in keys)
                {
                    keyParameter.Value = (object)key ?? DBNull.Value;
                    command.CommandText = @"
                        UPDATE saved_event_results AS h
                        SET vehicle_id=CASE WHEN @ChangeCar THEN @Car ELSE vehicle_id END,
                            conditions=CASE WHEN @ChangeSurface THEN @Conditions ELSE conditions END,
                            orientation=CASE WHEN @ChangeDirection THEN @Orientation ELSE orientation END" + match;
                    if (command.ExecuteNonQuery() != 1)
                        return false;
                    if (edit.ChangesDrivingSettings && !WriteDrivingSettings(command, DrivingSettings.SavedResultIdentity,
                        " FROM saved_event_results h" + match))
                        return false;
                }
                return true;
            }
        }

        private static bool WriteDrivingSettings(SQLiteCommand command, string identity, string source)
        {
            command.CommandText = $@"
                INSERT INTO event_driving_settings (result_identity,shift_type,driving_mode)
                SELECT {identity}, CASE WHEN @ChangeShift THEN @Shift END, CASE WHEN @ChangeAssist THEN @Assist END" + source + @"
                ON CONFLICT(result_identity) DO UPDATE SET
                    shift_type=CASE WHEN @ChangeShift THEN excluded.shift_type ELSE event_driving_settings.shift_type END,
                    driving_mode=CASE WHEN @ChangeAssist THEN excluded.driving_mode ELSE event_driving_settings.driving_mode END;";
            return command.ExecuteNonQuery() == 1;
        }

        internal static (List<Lap> Board, List<Lap> ByProfile) Combine(
            IReadOnlyList<Lap> recorded, IReadOnlyList<Lap> recordedForMatching, IReadOnlyList<SavedProfileResult> history,
            string raceType, string restriction, int conditions, int orientation, string carClass, bool hasOrientation)
        {
            string kind = EventCatalog.ResultKind(raceType);
            var matchingHistory = history.Where(result => result.Kind == kind)
                .Where(result => MatchesWeather(result.EffectiveConditions, result.FinishRoad.HasValue, conditions))
                .Where(result => !hasOrientation || orientation == (int)PowerLapDirection.Any ||
                    result.Orientation == orientation).ToList();
            var candidates = matchingHistory
                .Where(result => !result.ReportedAtCentiseconds || !matchingHistory.Any(saved =>
                    !saved.ReportedAtCentiseconds && saved.VehicleId == result.VehicleId &&
                    (!result.EffectiveConditions.HasValue || result.EffectiveConditions == saved.EffectiveConditions) &&
                    (!hasOrientation || !result.Orientation.HasValue || result.Orientation == saved.Orientation) &&
                    string.Equals(saved.ProfileKey, result.ProfileKey, StringComparison.OrdinalIgnoreCase) &&
                    DisplayedHundredths(saved.Value) == DisplayedHundredths(result.Value)))
                .Select(result =>
                {
                    string vehicleClass = result.CarClass ?? (restriction.Length >= 2 &&
                        char.IsDigit(restriction[restriction.Length - 1]) ? restriction : "");
                    return new Lap
                    {
                        carName = result.CarName ?? "Car unknown", carClass = vehicleClass,
                        LapTime = result.FormattedValue, WeatherConditions = result.EffectiveConditions?.ToString() ?? "",
                        Orientation = hasOrientation ? result.Orientation?.ToString(CultureInfo.InvariantCulture) ?? "" : "",
                        Surface = result.Surface,
                        DrivingSettings = result.DrivingSettings,
                        FinishRoad = result.FinishRoad,
                        ProfileKey = result.ProfileKey, Profile = result.ProfileName, HasProfile = true,
                        IsImported = true, HasCar = result.CarName != null, SavedResult = result,
                        OrderValue = kind == "time" ? result.Value : kind == "speed" ? -result.Value * 3.6 : -result.Value
                    };
                })
                .Where(lap => carClass == "All" || string.Equals(lap.carClass, carClass, StringComparison.OrdinalIgnoreCase))
                .Where(lap => !recordedForMatching.Any(run => SameResult(run, lap, kind)));
            var sorted = recorded.Concat(candidates).OrderBy(lap => lap.OrderValue)
                .ThenBy(lap => lap.IsImported).ThenByDescending(lap => lap.HasCar)
                .ThenByDescending(lap => !string.IsNullOrEmpty(lap.Orientation))
                .ThenByDescending(lap => !string.IsNullOrEmpty(lap.WeatherConditions))
                .ThenByDescending(lap => lap.SavedResult?.SourceKind == "ranking")
                .ThenBy(lap => lap.Profile, StringComparer.OrdinalIgnoreCase).ToList();
            bool anySurface = conditions == (int)PowerLapSurface.Any;
            var byProfile = sorted.Where(lap => lap.HasProfile)
                .GroupBy(lap => lap.ProfileKey, StringComparer.OrdinalIgnoreCase).SelectMany(profile =>
                {
                    var carBests = profile.Where(lap => lap.HasCar)
                        .GroupBy(lap => (Car: lap.carName.ToUpperInvariant(), Class: lap.carClass.ToUpperInvariant(),
                            Road: anySurface ? lap.RoadCondition : null))
                        .Select(group => group.First());
                    Lap overall = profile.First();
                    return overall.HasCar ? carBests : carBests.Concat(new[] { overall });
                }).ToList();
            var unlinked = sorted.Where(lap => !lap.HasProfile && lap.HasCar)
                .GroupBy(lap => (Car: lap.carName.ToUpperInvariant(), Class: lap.carClass.ToUpperInvariant(),
                    Road: anySurface ? lap.RoadCondition : null))
                .Select(group => group.First());
            var board = unlinked.Concat(byProfile).OrderBy(lap => lap.OrderValue)
                .ThenBy(lap => lap.IsImported).ThenBy(lap => lap.Profile, StringComparer.OrdinalIgnoreCase).ToList();
            return (board, byProfile);
        }

        private static bool MatchesWeather(int? observed, bool hasFinishSample, int filter)
        {
            if (filter == (int)PowerLapSurface.Any)
                return true;
            if (filter == (int)PowerLapSurface.Unverified)
                return !observed.HasValue;
            if (!observed.HasValue && hasFinishSample)
                return false;
            return (observed ?? 0) == filter;
        }

        private static double DisplayedHundredths(double value) => Math.Truncate(value * 100 + 0.00001);

        private static bool SameResult(Lap recorded, Lap imported, string kind)
        {
            if (!recorded.HasProfile || !string.Equals(recorded.ProfileKey, imported.ProfileKey, StringComparison.OrdinalIgnoreCase) ||
                (imported.HasCar && !string.Equals(recorded.carName, imported.carName, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(imported.Orientation) && imported.Orientation != recorded.Orientation) ||
                (imported.WeatherConditions.Length > 0 && imported.WeatherConditions != recorded.WeatherConditions))
                return false;
            double a = Math.Abs(recorded.OrderValue), b = Math.Abs(imported.OrderValue);
            if (kind == "points")
                return Math.Truncate(a) == Math.Truncate(b);
            if (kind == "speed")
                return Math.Round(a, 2) == Math.Round(b, 2);
            return recorded.StoredTime.Substring(recorded.StoredTime.IndexOf('.') + 1).Length == 2
                ? DisplayedHundredths(a) == DisplayedHundredths(b)
                : Math.Abs(a - b) < 0.0005;
        }

        internal static double TimedOrder(string time)
        {
            string[] parts = time.Split(':');
            if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
                return minutes * 60 + seconds;
            return double.MaxValue;
        }
    }
}
