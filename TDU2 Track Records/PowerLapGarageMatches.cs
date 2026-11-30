using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data.SQLite;
using System.IO;
using System.Linq;

namespace TDU2_Track_Records
{
    internal sealed class GarageProfileCandidate
    {
        internal string ProfileKey { get; set; }
        internal string ProfileName { get; set; }
        internal bool MeetsDistance { get; set; }
        public string Label { get; set; }
    }

    internal sealed class GarageLapMatch
    {
        internal Lap Lap { get; set; }
        internal List<GarageProfileCandidate> Candidates { get; set; }
        internal string SuggestedProfileKey { get; set; }
        public string Label => $"{Lap.carName} · {Lap.LapTime}";
        public string ReviewLabel => $"{Label} · {Lap.Profile}";
    }

    internal sealed class PowerLapGarageMatches
    {
        private readonly Dictionary<string, (DateTime Written, long Length, GarageBridgeSnapshot Snapshot)> saves =
            new Dictionary<string, (DateTime, long, GarageBridgeSnapshot)>(StringComparer.OrdinalIgnoreCase);

        internal (string Text, List<GarageLapMatch> Matches) Find(
            string connectionString, IReadOnlyList<Lap> laps, double distanceKm, bool imperial)
        {
            var matches = new List<GarageLapMatch>();
            if (laps.Count == 0)
                return ("All matching Power Laps already have a profile, or there are no matching results.", matches);

            var readable = new List<(SaveProfileInfo Profile, List<GarageBridgeVehicle> Cars)>();
            var unavailable = new List<string>();
            foreach (var profile in SaveGameGarageImport.GetProfiles(connectionString).Where(profile => !profile.ExcludeFromComparisons))
            {
                if (!profile.SourceAvailable)
                {
                    unavailable.Add(profile.ProfileName);
                    continue;
                }
                try
                {
                    readable.Add((profile, ReadGarage(profile)));
                }
                catch (Exception ex) when (ex is IOException || ex is InvalidOperationException ||
                    ex is TimeoutException || ex is UnauthorizedAccessException || ex is Win32Exception)
                {
                    unavailable.Add(profile.ProfileName);
                }
            }

            var models = ReadModels(connectionString);
            var sections = new List<string>
            {
                (distanceKm > 0 ? $"Event distance {FormatDistance(distanceKm, imperial)}." : "Event distance is unavailable.") +
                    " The odometer shows lifetime distance. Use Review matches to confirm a profile for a run."
            };
            foreach (var lap in laps)
            {
                string key = ModelKey(lap.carName, lap.carClass);
                var candidates = from profile in readable
                                 from car in profile.Cars
                                 where models.ContainsKey(car.vehicle_id) && models[car.vehicle_id] == key
                                 orderby car.mileage_km descending, profile.Profile.ProfileName, car.vin
                                 select new GarageProfileCandidate
                                 {
                                     ProfileKey = profile.Profile.ProfileKey,
                                     ProfileName = profile.Profile.ProfileName,
                                     MeetsDistance = distanceKm > 0 && car.mileage_km >= distanceKm,
                                     Label = FormatCandidate(profile.Profile.ProfileName, car, distanceKm, imperial)
                                 };
                var cars = candidates.ToList();
                var owners = cars.GroupBy(car => car.ProfileKey).Select(copies => copies.First()).ToList();
                var eligible = owners.Where(owner => owner.MeetsDistance).ToList();
                var suggested = unavailable.Count == 0 && eligible.Count == 1 ? eligible[0] : null;
                matches.Add(new GarageLapMatch { Lap = lap, Candidates = owners, SuggestedProfileKey = suggested?.ProfileKey });
                var lines = cars.Select(car => car.Label).ToList();
                if (lines.Count == 0)
                    lines.Add("No owned copy found in the saves read.");
                sections.Add($"{lap.carName} · {lap.LapTime}\n" + string.Join("\n", lines));
            }
            if (unavailable.Count > 0)
                sections.Add("Saves unavailable for " + string.Join(", ", unavailable) + ".");
            return (string.Join("\n\n", sections), matches);
        }

        private static string FormatCandidate(string name, GarageBridgeVehicle car, double distanceKm, bool imperial)
        {
            string distance = distanceKm <= 0 ? "" :
                car.mileage_km >= distanceKm ? " · at least the event distance" : " · below event distance";
            string vin = string.IsNullOrEmpty(car.vin) ? "" : $" · VIN {car.vin}";
            return $"{name} · {FormatDistance(car.mileage_km, imperial)}{distance}{vin}";
        }

        private List<GarageBridgeVehicle> ReadGarage(SaveProfileInfo profile)
        {
            var file = new FileInfo(profile.DataPath);
            DateTime written = file.LastWriteTimeUtc;
            long length = file.Length;
            if (saves.TryGetValue(file.FullName, out var cached) && cached.Written == written && cached.Length == length)
                return cached.Snapshot.vehicles;

            var snapshot = SaveGameGarageImport.ReadProfileSnapshot(profile);
            file.Refresh();
            if (file.LastWriteTimeUtc != written || file.Length != length)
                throw new IOException("The save changed while checking garage ownership.");
            saves[file.FullName] = (written, length, snapshot);
            return snapshot.vehicles;
        }

        private static Dictionary<int, string> ReadModels(string connectionString)
        {
            var models = new Dictionary<int, string>();
            using (var connection = new SQLiteConnection(connectionString))
            using (var command = new SQLiteCommand("SELECT id, _vehicle_name, _vehiclecategory_name FROM vehicles;", connection))
            {
                connection.Open();
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                        models[Convert.ToInt32(reader[0])] = ModelKey(reader[1].ToString(), reader[2].ToString());
                }
            }
            return models;
        }

        private static string ModelKey(string name, string carClass) =>
            name.Trim().ToUpperInvariant() + "\n" + carClass.Trim().ToUpperInvariant();

        private static string FormatDistance(double km, bool imperial) =>
            imperial ? $"{km * MeasurementUnits.MilesPerKilometer:N2} mi" : $"{km:N2} km";
    }
}
