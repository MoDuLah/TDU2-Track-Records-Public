using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;

namespace TDU2_Track_Records
{
    internal sealed class DrivingSettings
    {
        internal const string ManualSchema = @"
            CREATE TABLE IF NOT EXISTS event_driving_settings (
                result_identity TEXT PRIMARY KEY NOT NULL,
                shift_type INTEGER CHECK (shift_type BETWEEN -1 AND 3),
                driving_mode INTEGER CHECK (driving_mode BETWEEN -1 AND 2)
            );";

        internal const string RecordIdentity = "'record:' || r.id";
        internal const string ImportedRecordIdentity = "COALESCE('capture:' || ri.result_id, " + RecordIdentity + ")";
        internal const string SavedResultIdentity = @"COALESCE('capture:' ||
            CASE WHEN json_valid(h.raw_data) THEN NULLIF(json_extract(h.raw_data,'$.after.result_id'),'') END,
            'saved:' || h.result_key)";

        public int? shift_type { get; set; }
        public int? driving_mode { get; set; }
        public long modified_unix_ms { get; set; }

        [ScriptIgnore]
        public string GearboxCode => shift_type == 0 ? "AT" : shift_type == 1 ? "MT" :
            shift_type == 2 || shift_type == 3 ? "HT" : null;

        [ScriptIgnore]
        public string GearboxName => shift_type == 0 ? "Automatic" : shift_type == 1 ? "Sequential" :
            shift_type == 2 ? "H-Shifter" : shift_type == 3 ? "H-Shifter + Clutch" : null;

        [ScriptIgnore]
        public string AssistName => driving_mode == 0 ? "Full Assistance" : driving_mode == 1 ? "Sport" :
            driving_mode == 2 ? "Hardcore" : null;

        [ScriptIgnore]
        public string AssistColor => driving_mode == 0 ? "#49D482" : driving_mode == 1 ? "#FFD450" :
            driving_mode == 2 ? "#FF5F62" : null;

        internal string Description => string.Join(" · ", new[] { GearboxName, AssistName }.Where(name => name != null));

        internal static DrivingSettings ForAttempt(DrivingSettings before, DrivingSettings after, long? finishUnix, double? duration)
        {
            if (after == null || after.modified_unix_ms <= 0 || !(finishUnix > 0))
                return null;

            // The game's finish timestamp has whole-second precision.
            double finishMs = finishUnix.Value * 1000d;
            if (duration > 0)
                return after.modified_unix_ms <= finishMs - duration.Value * 1000 ? after : null;

            // A score or position alone does not tell us when the run started.
            return before != null && before.modified_unix_ms == after.modified_unix_ms &&
                before.shift_type == after.shift_type && before.driving_mode == after.driving_mode &&
                after.modified_unix_ms <= finishMs ? after : null;
        }

        internal static DrivingSettings WithManualSettings(DrivingSettings captured, int? shift, int? assist)
        {
            var settings = new DrivingSettings
            {
                shift_type = shift ?? captured?.shift_type,
                driving_mode = assist ?? captured?.driving_mode
            };
            return settings.GearboxName != null || settings.AssistName != null ? settings : null;
        }

        internal static DrivingSettings FromEvidence(string raw, JavaScriptSerializer serializer)
        {
            if (string.IsNullOrEmpty(raw) || raw.IndexOf("\"driving_settings\"", StringComparison.Ordinal) < 0)
                return null;

            try
            {
                if (!(serializer.DeserializeObject(raw) is Dictionary<string, object> capture) ||
                    !capture.TryGetValue("driving_settings", out object value) ||
                    !(value is Dictionary<string, object> saved))
                    return null;

                saved.TryGetValue("shift_type", out object shift);
                saved.TryGetValue("driving_mode", out object mode);
                var settings = new DrivingSettings { shift_type = shift as int?, driving_mode = mode as int? };
                return settings.GearboxName != null || settings.AssistName != null ? settings : null;
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }
    }
}
