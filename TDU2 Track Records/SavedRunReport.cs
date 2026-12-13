using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;

namespace TDU2_Track_Records
{
    internal sealed class RunReportData
    {
        internal RunReportData(Lap lap, long[] readings = null, string source = null,
            long[] earlierCheckpoints = null, string earlierLabel = null)
        {
            Lap = lap;
            Readings = readings;
            Source = source;
            EarlierCheckpoints = earlierCheckpoints;
            EarlierLabel = earlierLabel;
        }

        internal Lap Lap { get; }
        internal long[] Readings { get; }
        internal string Source { get; }
        internal long[] EarlierCheckpoints { get; }
        internal string EarlierLabel { get; }
    }

    internal static class SavedRunReport
    {
        internal const string CameraSchema = @"
            CREATE TABLE IF NOT EXISTS saved_event_camera_readings (
                profile_key TEXT NOT NULL,
                event_code TEXT NOT NULL COLLATE NOCASE,
                ranking_mps REAL NOT NULL,
                readings_mm_s TEXT NOT NULL,
                PRIMARY KEY(profile_key,event_code,ranking_mps,readings_mm_s)
            );";

        internal static List<RunReportData> Read(string connectionString, int eventId, string raceType, IEnumerable<Lap> laps)
        {
            if (EventCatalog.IsScoreBasedRaceType(raceType))
                return laps.Select(lap => new RunReportData(lap)).ToList();

            using (var connection = new SQLiteConnection(connectionString))
            {
                connection.Open();
                var serializer = new JavaScriptSerializer();
                bool speedTrap = EventCatalog.IsSpeedTrap(raceType);
                bool hasRecorderImports = HasTable(connection, "recorder_imports");
                var results = new List<RunReportData>();
                foreach (Lap lap in laps)
                {
                    SavedProfileResult saved = lap.SavedResult;
                    string raw = null;
                    if (saved?.ResultKey != null)
                        raw = Scalar(connection, "SELECT raw_data FROM saved_event_results WHERE result_key=@Key;",
                            ("@Key", saved.ResultKey)) as string;
                    else if (saved == null && hasRecorderImports)
                        raw = Scalar(connection, "SELECT source_result FROM recorder_imports WHERE record_id=@Record;",
                            ("@Record", lap.RecordId)) as string;
                    var evidence = raw == null ? null : serializer.Deserialize<RunEvidence>(raw);
                    results.Add(speedTrap ? ReadCameraReport(connection, eventId, lap, evidence, serializer) :
                        ReadCheckpointReport(connection, eventId, lap, evidence, serializer));
                }
                return results;
            }
        }

        private static RunReportData ReadCheckpointReport(SQLiteConnection connection, int eventId, Lap lap,
            RunEvidence evidence, JavaScriptSerializer serializer)
        {
            SavedProfileResult saved = lap.SavedResult;
            bool ranking = saved?.SourceKind == "ranking";
            double seconds = saved?.Value ?? lap.OrderValue;
            long[] points = ranking ? evidence?.splits_ms : evidence?.checkpoint_elapsed_ms;
            if (points == null && !ranking)
            {
                CheckpointSeries series = evidence?.verified_capture_splits ?? evidence?.checkpoint_series;
                if (series?.kind == "cumulative_time_ms" &&
                    Math.Abs(series.ranking_value - seconds) <= .001)
                    points = series.raw_values;
            }
            if (!ValidElapsed(points, seconds))
            {
                points = FindRankingCheckpoints(connection, eventId, lap, seconds, serializer);
                if (points == null)
                    return new RunReportData(lap);
                ranking = true;
            }

            long[] reference = ranking ? null : evidence?.checkpoint_reference_ms;
            bool hasEarlier = reference?.Length == points.Length && ValidIncreasing(reference) &&
                !string.IsNullOrWhiteSpace(evidence.checkpoint_reference_label);
            return new RunReportData(lap, points,
                ranking ? "Saved ranking checkpoints" : evidence?.live_checkpoint_capture == true
                    ? "Checkpoints captured live" : "Checkpoints captured for this attempt",
                hasEarlier ? reference : null, hasEarlier ? evidence.checkpoint_reference_label : null);
        }

        private static long[] FindRankingCheckpoints(SQLiteConnection connection, int eventId, Lap lap, double seconds,
            JavaScriptSerializer serializer)
        {
            SavedProfileResult saved = lap.SavedResult;
            string profile = saved?.ProfileKey ?? lap.ProfileKey;
            if (string.IsNullOrEmpty(profile) || saved?.ReportedAtCentiseconds == true ||
                seconds <= 0 || double.IsNaN(seconds) || double.IsInfinity(seconds))
                return null;

            // A two-decimal board time can match many different results in the save.
            bool recorded = saved == null;
            if (recorded && !HasMillisecondTime(lap.StoredTime))
                return null;

            string comparison = recorded ? "ROUND(RankingSeconds * 1000)=@Time" : "RankingSeconds=@Time";
            string query = @"
                SELECT raw_data, elapsed_ms FROM (
                    SELECT h.result_value AS RankingSeconds, h.raw_data, NULL AS elapsed_ms
                    FROM saved_event_results h
                    JOIN events e ON e.GameEventCode=h.event_code COLLATE NOCASE
                    WHERE e.id=@Event AND h.profile_key=@Profile COLLATE NOCASE
                        AND h.source_kind='ranking' AND h.result_kind='time'";
            if (HasTable(connection, "saved_event_checkpoint_bests"))
            {
                query += @"
                    UNION ALL
                    SELECT b.ranking_seconds, NULL, b.elapsed_ms
                    FROM saved_event_checkpoint_bests b
                    JOIN events e ON e.GameEventCode=b.event_code COLLATE NOCASE
                    WHERE e.id=@Event AND b.profile_key=@Profile COLLATE NOCASE";
            }
            query += ") WHERE " + comparison + ";";

            using (var command = new SQLiteCommand(query, connection))
            {
                command.Parameters.AddWithValue("@Event", eventId);
                command.Parameters.AddWithValue("@Profile", profile);
                command.Parameters.AddWithValue("@Time",
                    recorded ? Math.Round(seconds * 1000, MidpointRounding.AwayFromZero) : seconds);
                long[] match = null;
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        long[] points = null;
                        if (!reader.IsDBNull(0))
                            points = serializer.Deserialize<RunEvidence>(reader.GetString(0))?.splits_ms;
                        else if (!reader.IsDBNull(1))
                            points = serializer.Deserialize<long[]>(reader.GetString(1));
                        if (!ValidElapsed(points, seconds))
                            continue;
                        if (match != null && !match.SequenceEqual(points))
                            return null;
                        match = points;
                    }
                }
                return match;
            }
        }

        private static bool HasMillisecondTime(string time)
        {
            if (string.IsNullOrEmpty(time))
                return false;
            int decimalPoint = time.IndexOf('.');
            return decimalPoint >= 0 && time.Length - decimalPoint == 4 &&
                time.Skip(decimalPoint + 1).All(char.IsDigit);
        }

        private static RunReportData ReadCameraReport(SQLiteConnection connection, int eventId, Lap lap,
            RunEvidence evidence, JavaScriptSerializer serializer)
        {
            SavedProfileResult saved = lap.SavedResult;
            bool ranking = saved?.SourceKind == "ranking";
            long[] readings = evidence?.camera_readings_mm_s;
            double average = saved?.Value ?? -lap.OrderValue / 3.6;
            if (saved == null && evidence?.after?.scores?.Length > 0)
            {
                double rawAverage = evidence.after.scores.Last();
                if (Math.Abs(rawAverage - average) <= .00501 / 3.6)
                    average = rawAverage;
            }
            if (readings == null && !ranking)
            {
                CheckpointSeries series = evidence?.verified_capture_splits ?? evidence?.checkpoint_series;
                if (series?.kind == "camera_speed_estimate" && Math.Abs(series.ranking_value - average) <= .001)
                    readings = series.raw_values;
            }

            if (ranking)
            {
                using (var command = new SQLiteCommand(@"
                    SELECT b.readings_mm_s FROM saved_event_camera_readings b
                    JOIN events e ON e.GameEventCode=b.event_code COLLATE NOCASE
                    WHERE e.id=@Event AND b.profile_key=@Profile COLLATE NOCASE AND b.ranking_mps=@Value LIMIT 2;",
                    connection))
                {
                    command.Parameters.AddWithValue("@Event", eventId);
                    command.Parameters.AddWithValue("@Profile", saved.ProfileKey);
                    command.Parameters.AddWithValue("@Value", saved.Value);
                    using (var reader = command.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            readings = serializer.Deserialize<long[]>(reader.GetString(0));
                            if (reader.Read())
                                readings = null;
                        }
                    }
                }
            }
            if (!ValidCameraReadings(readings, average))
                return new RunReportData(lap);
            return new RunReportData(lap, readings,
                ranking ? "Saved ranking camera readings" : "Camera readings captured for this attempt");
        }

        internal static bool ValidCameraReadings(long[] readings, double averageMps) =>
            readings?.Length >= 2 && readings.All(value => value > 0 && value < 200000) &&
            Math.Abs(readings.Average() / 1000d - averageMps) <= .001;

        private static bool ValidElapsed(long[] points, double seconds) =>
            seconds > 0 && !double.IsNaN(seconds) && !double.IsInfinity(seconds) && ValidIncreasing(points) &&
            Math.Abs(points.Last() / 1000d - seconds) <= Math.Max(.1, seconds * .05);

        private static bool ValidIncreasing(long[] points)
        {
            if (points == null || points.Length == 0)
                return false;
            long previous = 0;
            foreach (long point in points)
            {
                if (point <= previous || point >= uint.MaxValue)
                    return false;
                previous = point;
            }
            return true;
        }

        private static bool HasTable(SQLiteConnection connection, string name) =>
            Scalar(connection, "SELECT 1 FROM sqlite_master WHERE type='table' AND name=@Name;",
                ("@Name", name)) != null;

        private static object Scalar(SQLiteConnection connection, string sql, params (string Name, object Value)[] parameters)
        {
            using (var command = new SQLiteCommand(sql, connection))
            {
                foreach (var parameter in parameters)
                    command.Parameters.AddWithValue(parameter.Name, parameter.Value);
                return command.ExecuteScalar();
            }
        }

        private sealed class RunEvidence
        {
            public long[] splits_ms { get; set; }
            public long[] checkpoint_elapsed_ms { get; set; }
            public bool live_checkpoint_capture { get; set; }
            public long[] checkpoint_reference_ms { get; set; }
            public string checkpoint_reference_label { get; set; }
            public long[] camera_readings_mm_s { get; set; }
            public SavedEventRound after { get; set; }
            public CheckpointSeries verified_capture_splits { get; set; }
            public CheckpointSeries checkpoint_series { get; set; }
        }

        private sealed class CheckpointSeries
        {
            public string kind { get; set; }
            public double ranking_value { get; set; }
            public long[] raw_values { get; set; }
        }
    }
}
