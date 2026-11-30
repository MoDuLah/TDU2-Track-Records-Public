using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using TDU2_Track_Records.Properties;

namespace TDU2_Track_Records
{
    public partial class powerlap : UserControl
    {
        private readonly string connectionString = Settings.Default.connectionString;
        private readonly PowerLapGarageMatches garageMatches = new PowerLapGarageMatches();
        private readonly Dictionary<long, string> garageSuggestions = new Dictionary<long, string>();
        private readonly List<ComboBoxItem> classOptions;
        private string classFilter = "All";
        private string eventTypeFilter = "";
        private bool updatingSelectors;
        private List<Lap> shownLaps;
        private bool checkingGarages;
        private bool HasResults => shownLaps?.Count > 0;
        private PowerLapSurface SelectedSurface => (PowerLapSurface?)SurfaceSelector.SelectedItem ?? PowerLapSurface.Any;
        private PowerLapDirection SelectedDirection => (PowerLapDirection?)DirectionSelector.SelectedItem ?? PowerLapDirection.Any;
        private DataRowView SelectedTrack => TrackSelector.SelectedItem is DataRowView track &&
            Convert.ToInt32(track["id"], CultureInfo.InvariantCulture) > 0 ? track : null;

        public powerlap()
        {
            InitializeComponent();
            // Keep selector styles stable when navigation detaches the page.
            ThemeManager.ApplyScopedControlStyles(this);
            classOptions = new List<ComboBoxItem>
            {
                new ComboBoxItem { ImagePath = "Images/carClasses/SC.png", Description = "All", Value = "All" },
                new ComboBoxItem { ImagePath = "Images/carClasses/A1.png", Description = "Asphalt 1", Value = "A1" },
                new ComboBoxItem { ImagePath = "Images/carClasses/A2.png", Description = "Asphalt 2", Value = "A2" },
                new ComboBoxItem { ImagePath = "Images/carClasses/A3.png", Description = "Asphalt 3", Value = "A3" },
                new ComboBoxItem { ImagePath = "Images/carClasses/A4.png", Description = "Asphalt 4", Value = "A4" },
                new ComboBoxItem { ImagePath = "Images/carClasses/A5.png", Description = "Asphalt 5", Value = "A5" },
                new ComboBoxItem { ImagePath = "Images/carClasses/A6.png", Description = "Asphalt 6", Value = "A6" },
                new ComboBoxItem { ImagePath = "Images/carClasses/A7.png", Description = "Asphalt 7", Value = "A7" },
                new ComboBoxItem { ImagePath = "Images/carClasses/B1.png", Description = "Rally 1", Value = "B1" },
                new ComboBoxItem { ImagePath = "Images/carClasses/B2.png", Description = "Rally 2", Value = "B2" },
                new ComboBoxItem { ImagePath = "Images/carClasses/B3.png", Description = "Rally 3", Value = "B3" },
                new ComboBoxItem { ImagePath = "Images/carClasses/B4.png", Description = "Rally 4", Value = "B4" },
                new ComboBoxItem { ImagePath = "Images/carClasses/C1.png", Description = "Classic 1", Value = "C1" },
                new ComboBoxItem { ImagePath = "Images/carClasses/C2.png", Description = "Classic 2", Value = "C2" },
                new ComboBoxItem { ImagePath = "Images/carClasses/C3.png", Description = "Classic 3", Value = "C3" },
                new ComboBoxItem { ImagePath = "Images/carClasses/C4.png", Description = "Classic 4", Value = "C4" },
                new ComboBoxItem { ImagePath = "Images/carClasses/MA1.png", Description = "Motorcycles 1", Value = "mA1" },
                new ComboBoxItem { ImagePath = "Images/carClasses/MA2.png", Description = "Motorcycles 2", Value = "mA2" }
            };
            ClassSelector.ItemsSource = classOptions;
            ClassSelector.SelectedIndex = 0;
            IslandSelector.ItemsSource = new[] { "All", "Ibiza", "Hawaii", "Casino" };
            IslandSelector.SelectedIndex = 0;
            SurfaceSelector.ItemsSource = new[] { PowerLapSurface.Any, PowerLapSurface.Dry, PowerLapSurface.Wet,
                PowerLapSurface.Mixed, PowerLapSurface.Unverified };
            SurfaceSelector.SelectedItem = PowerLapSurface.Any;
            DirectionSelector.ItemsSource = new[] { PowerLapDirection.Any, PowerLapDirection.Clockwise, PowerLapDirection.Anticlockwise };
            DirectionSelector.SelectedItem = PowerLapDirection.Any;

            IslandSelector.SelectionChanged += (sender, args) => RefreshRecordedTracks();
            EventTypeSelector.SelectionChanged += (sender, args) =>
            {
                if (!updatingSelectors && EventTypeSelector.SelectedItem is ComboBoxItem selection)
                {
                    eventTypeFilter = selection.Value;
                    RefreshRecordedTracks();
                }
            };
            TrackSelector.SelectionChanged += (sender, args) =>
            {
                if (!updatingSelectors)
                {
                    RefreshAllowedClasses();
                    ResetResults();
                }
            };
            ClassSelector.SelectionChanged += (sender, args) =>
            {
                if (!updatingSelectors && ClassSelector.SelectedItem is ComboBoxItem selection)
                {
                    classFilter = selection.Value;
                    RefreshRecordedTracks();
                }
            };
            SurfaceSelector.SelectionChanged += (sender, args) => ResetResults();
            DirectionSelector.SelectionChanged += (sender, args) => ResetResults();
            ShowLapsButton.Click += (sender, args) => LoadFastestLaps();
            ProfileBestsButton.Click += ShowProfileBests;
            SavedCarsButton.Click += ShowSavedCars;
            GarageMatchesButton.Click += ShowGarageMatches;
            ScreenshotButton.Click += SaveScreenshot;
            CopyScreenshotButton.Click += CopyScreenshot;
            Loaded += (sender, args) =>
            {
                bool reloadResults = shownLaps != null;
                RefreshRecordedTracks();
                if (reloadResults)
                    LoadFastestLaps();
            };
        }

        internal void RefreshLiveResults()
        {
            if (IsLoaded && IsVisible && shownLaps != null)
                LoadFastestLaps();
        }

        private void LoadFastestLaps()
        {
            var track = SelectedTrack;
            if (track == null || ClassSelector.SelectedItem == null)
                return;

            int trackId = Convert.ToInt32(track["id"]);
            string carClass = (ClassSelector.SelectedItem as ComboBoxItem)?.Value ?? "All";
            var owner = Window.GetWindow(this);
            try
            {
                var reader = new LapDataAccess(connectionString);
                var recorded = reader.ReadLeaderboards(trackId, (int)SelectedSurface, (int)SelectedDirection, carClass, owner);
                shownLaps = ReadCombinedResults(track, (int)SelectedSurface, (int)SelectedDirection, carClass, owner, recorded).Board;
            }
            catch (SQLiteException ex)
            {
                AppNotice.Show(owner, ex.Message, "Saved results could not be loaded");
                shownLaps = new List<Lap>();
            }
            foreach (var lap in shownLaps.Where(lap => !lap.HasProfile))
            {
                if (garageSuggestions.TryGetValue(lap.RecordId, out string suggested))
                    lap.SuggestedProfile = suggested;
            }
            BoardHost.Visibility = HasResults ? Visibility.Visible : Visibility.Collapsed;
            BoardHost.Content = HasResults ? CreateBoard(track) : null;
            ScreenshotButton.IsEnabled = HasResults;
            CopyScreenshotButton.IsEnabled = HasResults;
            PowerLapStatus.Text = shownLaps.Count == 0 ? "No recorded results match these filters." : string.Empty;
        }

        private void ShowProfileBests(object sender, RoutedEventArgs e)
        {
            var track = SelectedTrack;
            if (track == null)
                return;

            var owner = Window.GetWindow(this);
            string carClass = (ClassSelector.SelectedItem as ComboBoxItem)?.Value ?? "All";
            ShowProfileBests(owner, track, (int)SelectedSurface, (int)SelectedDirection, carClass);
        }

        private void ShowProfileBests(Window owner, DataRowView track, int surface, int direction, string carClass)
        {
            int trackId = Convert.ToInt32(track["id"]);
            string eventName = track["Name"].ToString();
            try
            {
                var bests = new LapDataAccess(connectionString).ReadLeaderboards(trackId, surface, direction, carClass, owner);
                var profileBests = ReadCombinedResults(track, surface, direction, carClass, owner, bests).ByProfile;
                var lines = profileBests.Select(lap =>
                    $"{lap.Profile}  ·  {lap.LapTime}  ·  {lap.carName}  ·  {lap.SurfaceDetails}").ToList();
                Action review = null;
                if (bests.ByCar.Count > 0)
                {
                    review = () =>
                    {
                        try
                        {
                            var profiles = SaveGameGarageImport.GetProfiles(connectionString)
                                .Where(profile => !profile.ExcludeFromComparisons)
                                .Select(profile => new GarageProfileCandidate
                                {
                                    ProfileKey = profile.ProfileKey,
                                    ProfileName = profile.ProfileName,
                                    Label = profile.ProfileName
                                }).ToList();
                            var laps = bests.Unlinked.Concat(bests.ByProfileCar).GroupBy(lap => lap.RecordId)
                                .Select(group => new GarageLapMatch { Lap = group.First(), Candidates = profiles }).ToList();
                            if (ReviewLapProfiles(owner, eventName, trackId, laps, reviewExisting: true))
                                ShowProfileBests(owner, track, surface, direction, carClass);
                        }
                        catch (SQLiteException ex)
                        {
                            AppNotice.Show(owner, ex.Message, "Profiles could not be loaded");
                        }
                    };
                }
                AppNotice.Show(owner, lines.Count > 0 ? string.Join("\n", lines) : "No profile bests match these filters.",
                    $"{eventName} · Profile bests", persistent: true, copyable: true,
                    actionText: "Review profiles", action: review);
            }
            catch (SQLiteException ex)
            {
                AppNotice.Show(owner, ex.Message, "Profile bests could not be loaded");
            }
        }

        private (List<Lap> Board, List<Lap> ByProfile) ReadCombinedResults(DataRowView track, int surface, int direction,
            string carClass, Window owner, (List<Lap> ByCar, List<Lap> ByProfile, List<Lap> ByProfileCar, List<Lap> Unlinked) recorded)
        {
            int eventId = Convert.ToInt32(track["id"]);
            var runs = recorded.Unlinked.Concat(recorded.ByProfileCar).ToList();
            var history = SavedEventHistory.Read(connectionString, eventId);
            IReadOnlyList<Lap> matchingRuns = runs;
            if (history.Count > 0 && (surface != (int)PowerLapSurface.Any || direction != (int)PowerLapDirection.Any))
            {
                var all = new LapDataAccess(connectionString).ReadLeaderboards(eventId, (int)PowerLapSurface.Any,
                    (int)PowerLapDirection.Any, carClass, owner);
                matchingRuns = all.Unlinked.Concat(all.ByProfileCar).ToList();
            }
            return SavedEventHistory.Combine(runs, matchingRuns, history, track["RaceType"].ToString(),
                track["RestrictedClass"].ToString().Trim(), surface, direction, carClass, SupportsDirection(track));
        }

        private void ShowSavedCars(object sender, RoutedEventArgs e)
        {
            var track = SelectedTrack;
            if (track == null)
                return;

            var owner = Window.GetWindow(this);
            int eventId = Convert.ToInt32(track["id"]);
            string eventName = track["Name"].ToString();
            try
            {
                var results = SavedEventHistory.ReadForReview(connectionString, eventId);
                if (results.Count == 0)
                {
                    AppNotice.Show(owner, "No imported results have been saved for this event.", eventName);
                    return;
                }

                int? defaultOrientation = track["Orientation"] == DBNull.Value ? (int?)null : Convert.ToInt32(track["Orientation"]);
                var review = new SavedCarReview(owner, eventName, eventId, connectionString, results,
                    SupportsDirection(track), defaultOrientation);
                review.ShowDialog();
                if (review.HasChanges && shownLaps != null)
                    LoadFastestLaps();
            }
            catch (SQLiteException ex)
            {
                AppNotice.Show(owner, ex.Message, "Saved results could not be loaded");
            }
        }

        private async void ShowGarageMatches(object sender, RoutedEventArgs e)
        {
            var track = SelectedTrack;
            if (checkingGarages || track == null)
                return;

            var owner = Window.GetWindow(this);
            string eventName = track["Name"].ToString();
            int trackId = Convert.ToInt32(track["id"]);
            double distanceKm = track["Length"] == DBNull.Value ? 0 : Convert.ToDouble(track["Length"]);
            string carClass = (ClassSelector.SelectedItem as ComboBoxItem)?.Value ?? "All";
            checkingGarages = true;
            GarageMatchesButton.IsEnabled = false;
            GarageMatchesButton.Content = "Checking garages…";
            try
            {
                var laps = new LapDataAccess(connectionString).GetFastestLapForEachCar(trackId,
                    (int)SelectedSurface, (int)SelectedDirection, carClass, owner);
                var unknown = laps.Where(lap => !lap.HasProfile).ToList();
                bool imperial = MeasurementUnits.IsImperial;
                var report = await Task.Run(() => garageMatches.Find(connectionString, unknown, distanceKm, imperial));
                foreach (var match in report.Matches)
                {
                    garageSuggestions.Remove(match.Lap.RecordId);
                    var suggestion = match.Candidates.FirstOrDefault(candidate => candidate.ProfileKey == match.SuggestedProfileKey);
                    if (suggestion != null)
                        garageSuggestions[match.Lap.RecordId] = suggestion.ProfileName;
                }
                if (TrackSelector.SelectedValue != null && Convert.ToInt32(TrackSelector.SelectedValue) == trackId)
                    LoadFastestLaps();

                Action review = null;
                if (report.Matches.Any(match => match.Candidates.Count > 0))
                    review = () => ReviewLapProfiles(owner, eventName, trackId, report.Matches, reviewExisting: false);
                AppNotice.Show(owner, report.Text, $"{eventName} · Garage matches", persistent: true, copyable: true,
                    actionText: "Review matches", action: review);
            }
            catch (Exception ex)
            {
                AppNotice.Show(owner, ex.Message, "Garage matches could not be loaded", persistent: true);
            }
            finally
            {
                checkingGarages = false;
                GarageMatchesButton.IsEnabled = SelectedTrack != null && ClassSelector.SelectedItem != null;
                GarageMatchesButton.Content = "Garage matches";
            }
        }

        private bool ReviewLapProfiles(Window owner, string eventName, int trackId, IReadOnlyList<GarageLapMatch> matches,
            bool reviewExisting)
        {
            if (!matches.Any(match => (reviewExisting || !match.Lap.HasProfile) && match.Candidates.Count > 0))
                return false;

            var reader = new LapDataAccess(connectionString);
            var review = new GarageMatchReview(owner, eventName, matches, (match, candidate, savedTime) =>
            {
                if (!reader.AssignProfile(match.Lap, trackId, candidate.ProfileKey, savedTime))
                    return false;
                match.Lap.HasProfile = true;
                match.Lap.Profile = candidate.ProfileName;
                match.Lap.ProfileKey = candidate.ProfileKey;
                if (savedTime != null)
                {
                    match.Lap.StoredTime = savedTime;
                    match.Lap.LapTime = savedTime;
                }
                garageSuggestions.Remove(match.Lap.RecordId);
                if (TrackSelector.SelectedValue != null && Convert.ToInt32(TrackSelector.SelectedValue) == trackId)
                    LoadFastestLaps();
                return true;
            }, reviewExisting, (match, candidate) => reader.FindSavedTime(trackId, candidate.ProfileKey, match.Lap.StoredTime));
            review.ShowDialog();
            return review.HasChanges;
        }

        private PowerLapBoard CreateBoard(DataRowView track)
        {
            string restriction = track["RestrictedClass"].ToString().Trim();
            string classImage = ClassSelector.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Value != "All" && item.Value.Equals(restriction, StringComparison.OrdinalIgnoreCase))
                ?.ImagePath;
            bool hasRestriction = restriction.Length > 0 && !restriction.Equals("All", StringComparison.OrdinalIgnoreCase);
            PowerLapDirection? direction = SupportsDirection(track) ? SelectedDirection : (PowerLapDirection?)null;
            var runs = shownLaps;
            var board = new PowerLapBoard(track["Name"].ToString(), hasRestriction ? restriction : "Open class", classImage,
                SelectedSurface, direction, runs);
            board.ReportRequested += lap => ShowRunReport(track, runs, lap);
            return board;
        }

        private void ShowRunReport(DataRowView track, IReadOnlyList<Lap> runs, Lap lap)
        {
            string eventName = track["Name"].ToString();
            string raceType = track["RaceType"].ToString();
            var owner = Window.GetWindow(this);
            try
            {
                var reports = SavedRunReport.Read(connectionString, Convert.ToInt32(track["id"]), raceType, runs);
                var selected = reports.Single(report => report.Lap == lap);
                new RunComparisonWindow(owner, eventName, raceType, SupportsDirection(track), selected, reports).ShowDialog();
            }
            catch (Exception ex)
            {
                AppNotice.Show(owner, AppError.Report("TR-RUN-REPORT", eventName, ex),
                    "Run comparison could not be loaded", persistent: true, copyable: true);
            }
        }

        private void SaveScreenshot(object sender, RoutedEventArgs e)
        {
            var track = SelectedTrack;
            if (track == null || !HasResults)
                return;

            string name = string.Join("_", track["Name"].ToString().Split(Path.GetInvalidFileNameChars()));
            var dialog = new SaveFileDialog
            {
                Title = "Save Power Laps Screenshot",
                FileName = "Power Laps - " + name,
                Filter = "PNG image (*.png)|*.png",
                DefaultExt = ".png"
            };
            var owner = Window.GetWindow(this);
            if (dialog.ShowDialog(owner) != true)
                return;

            try
            {
                var screenshot = new PngBitmapEncoder();
                screenshot.Frames.Add(BitmapFrame.Create(CreateBoard(track).RenderBitmap()));
                using (var file = File.Create(dialog.FileName))
                    screenshot.Save(file);
            }
            catch (Exception ex)
            {
                AppNotice.Show(owner, ex.Message, "Could not save screenshot", persistent: true);
            }
        }

        private void CopyScreenshot(object sender, RoutedEventArgs e)
        {
            var track = SelectedTrack;
            if (track == null || !HasResults)
                return;

            var owner = Window.GetWindow(this);
            try
            {
                Clipboard.SetImage(CreateBoard(track).RenderBitmap());
                AppNotice.Show(owner, "Power Laps image copied to the clipboard.");
            }
            catch (Exception ex)
            {
                AppNotice.Show(owner, ex.Message, "Could not copy screenshot", persistent: true);
            }
        }

        private static bool SupportsDirection(DataRowView track)
        {
            return track != null && track["Laps"] != DBNull.Value &&
                   EventCatalog.SupportsOrientation(track["RaceType"].ToString(), Convert.ToInt32(track["Laps"]));
        }

        private void ResetResults()
        {
            var track = SelectedTrack;
            bool canShow = track != null && ClassSelector.SelectedItem != null;
            DirectionFilter.Visibility = SupportsDirection(track) ? Visibility.Visible : Visibility.Collapsed;
            ShowLapsButton.IsEnabled = canShow;
            ProfileBestsButton.IsEnabled = canShow;
            SavedCarsButton.IsEnabled = canShow;
            GarageMatchesButton.IsEnabled = canShow && !checkingGarages;
            shownLaps = null;
            BoardHost.Content = null;
            BoardHost.Visibility = Visibility.Collapsed;
            ScreenshotButton.IsEnabled = false;
            CopyScreenshotButton.IsEnabled = false;
            if (TrackSelector.Items.Count <= 1)
                PowerLapStatus.Text = "No events match these filters.";
            else if (track != null && !canShow)
                PowerLapStatus.Text = "This event has no supported class.";
            else
                PowerLapStatus.Text = "Choose your filters, then select Show Laps.";
        }

        private void RefreshAllowedClasses()
        {
            bool wasUpdating = updatingSelectors;
            updatingSelectors = true;
            try
            {
                var track = SelectedTrack;
                var allowed = track == null ? classOptions : classOptions.Skip(1)
                    .Where(option => AllowsClass(track.Row, option.Value)).ToList();
                if (track != null && allowed.Count > 1)
                    allowed.Insert(0, classOptions[0]);
                ClassSelector.ItemsSource = allowed;
                ClassSelector.SelectedItem = allowed.FirstOrDefault(option =>
                    option.Value.Equals(classFilter, StringComparison.OrdinalIgnoreCase)) ?? allowed.FirstOrDefault();
            }
            finally
            {
                updatingSelectors = wasUpdating;
            }
        }

        private static bool AllowsClass(DataRow track, string carClass)
        {
            string restriction = track["RestrictedClass"].ToString().Trim();
            bool classAllowed = restriction.Length == 0 || restriction.Equals("All", StringComparison.OrdinalIgnoreCase) ||
                restriction.Equals(carClass, StringComparison.OrdinalIgnoreCase) ||
                (restriction.Length == 1 && carClass.StartsWith(restriction, StringComparison.OrdinalIgnoreCase));
            string carRestriction = track["RestrictedCar"].ToString().Trim();
            return classAllowed && (carRestriction.Length == 0 ||
                carClass.Equals(track["RestrictedVehicleClass"].ToString().Trim(), StringComparison.OrdinalIgnoreCase));
        }

        private void RefreshRecordedTracks()
        {
            const string query = @"
                SELECT t.id, t.Name, t.RaceType, t.Laps, t.Length, t.Orientation,
                       COALESCE(rt.type_Description,t.RaceType) AS TypeDescription,
                       CASE WHEN t.RaceType <> 'Race MP' THEN t.RestrictedClass END AS RestrictedClass,
                       CASE WHEN t.RaceType <> 'Race MP' THEN t.RestrictedCar END AS RestrictedCar,
                       v._vehiclecategory_name AS RestrictedVehicleClass
                FROM events t
                LEFT JOIN race_types rt ON rt.type_Value=t.RaceType
                LEFT JOIN vehicles v ON t.RaceType <> 'Race MP' AND v.id=CAST(t.RestrictedCar AS INTEGER)
                WHERE (@Island = 'All' OR COALESCE(NULLIF(TRIM(t.Island), ''), 'Hawaii') = @Island)
                  AND (t.RaceType='Race RMP' OR t.GameEventCode IS NOT NULL OR EXISTS (
                    SELECT 1 FROM records r
                    " + EventCatalog.RecordProfileJoins + @"
                    WHERE r.trackId = t.id AND (" + EventCatalog.TimedRecordFilter + @"
                      OR r.score IS NOT NULL OR (t.RaceType LIKE 'Speed Trap%' AND r.Average_Speed_Metric > 0))
                      AND " + EventCatalog.ComparisonProfileFilter + @"
                ) OR EXISTS (
                    SELECT 1 FROM saved_event_timed_bests b
                    JOIN save_profiles p ON p.profile_key=b.profile_key
                    WHERE t.GameEventCode=b.event_code COLLATE NOCASE AND " + EventCatalog.ComparisonProfileFilter + @"
                ))
                ORDER BY t.Name COLLATE NOCASE, t.id;";

            updatingSelectors = true;
            try
            {
                object selectedTrackId = TrackSelector.SelectedValue;
                using (var connection = new SQLiteConnection(connectionString))
                using (var command = new SQLiteCommand(query, connection))
                using (var adapter = new SQLiteDataAdapter(command))
                {
                    command.Parameters.AddWithValue("@Island", IslandSelector.SelectedItem ?? "All");
                    connection.Open();
                    var tracks = new DataTable();
                    adapter.Fill(tracks);
                    if (classFilter != "All")
                    {
                        foreach (var row in tracks.Rows.Cast<DataRow>().Where(row => !AllowsClass(row, classFilter)).ToList())
                            tracks.Rows.Remove(row);
                    }
                    var types = tracks.Rows.Cast<DataRow>().GroupBy(row => row["RaceType"].ToString())
                        .Select(group => new ComboBoxItem
                        {
                            Value = group.Key,
                            Description = EventCatalog.RaceTypeLabel(group.Key, group.First()["TypeDescription"].ToString())
                        }).OrderBy(option => option.Description).ToList();
                    types.Insert(0, new ComboBoxItem { Value = "", Description = "All event types" });
                    if (!types.Any(option => option.Value == eventTypeFilter))
                        eventTypeFilter = "";
                    EventTypeSelector.ItemsSource = types;
                    EventTypeSelector.SelectedValue = eventTypeFilter;
                    if (eventTypeFilter.Length > 0)
                    {
                        foreach (var row in tracks.Rows.Cast<DataRow>().Where(row => row["RaceType"].ToString() != eventTypeFilter).ToList())
                            tracks.Rows.Remove(row);
                    }
                    var prompt = tracks.NewRow();
                    prompt["id"] = 0;
                    prompt["Name"] = "Choose an event";
                    tracks.Rows.InsertAt(prompt, 0);
                    TrackSelector.ItemsSource = tracks.DefaultView;
                    TrackSelector.SelectedValue = selectedTrackId;
                    if (TrackSelector.SelectedIndex < 0)
                        TrackSelector.SelectedIndex = 0;
                    RefreshAllowedClasses();
                    ResetResults();
                }
            }
            catch (Exception ex)
            {
                AppNotice.Show(Window.GetWindow(this), $"An error occurred while loading events:\n{ex.Message}",
                    "Power Laps", persistent: true);
            }
            finally
            {
                updatingSelectors = false;
            }
        }
    }

    public class ComboBoxItem
    {
        public string ImagePath { get; set; }
        public string Description { get; set; }
        public string Value { get; set; }
    }
    public class Lap
    {
        public string carName { get; set; }
        public string LapTime { get; set; }
        public string carClass { get; set; }
        public string WeatherConditions { get; set; }
        internal EventWeather Surface { get; set; }
        internal int? FinishRoad { get; set; }
        internal int? RoadCondition => int.TryParse(WeatherConditions, out int code) &&
            (code == 0 || code == 1 || code == EventWeather.MixedRoad) ? (int?)code : null;
        internal EventWeather VerifiedSurface => Surface?.Road == RoadCondition ? Surface : null;
        internal string SurfaceDetails => VerifiedSurface?.Label ??
            (!RoadCondition.HasValue && FinishRoad.HasValue
                ? EventWeather.SurfaceName(FinishRoad) + " at finish · run surface unverified"
                : EventWeather.SurfaceName(RoadCondition));
        public string Orientation { get; set; }
        public string Profile { get; set; }
        internal bool HasProfile { get; set; }
        internal bool HasCar { get; set; }
        internal bool IsImported { get; set; }
        internal SavedProfileResult SavedResult { get; set; }
        internal double OrderValue { get; set; }
        internal long RecordId { get; set; }
        internal string ProfileKey { get; set; }
        internal string StoredTime { get; set; }
        internal string SuggestedProfile { get; set; }
        internal string DisplayProfile => !HasProfile && SuggestedProfile != null ? $"{SuggestedProfile} (suggested)" : Profile;
 
    }

    internal enum PowerLapSurface
    {
        Dry,
        Wet,
        Any,
        Unverified,
        Mixed = EventWeather.MixedRoad
    }

    internal enum PowerLapDirection
    {
        Clockwise,
        Anticlockwise,
        Any
    }

    public class LapDataAccess
    {
        private readonly string _connectionString;

        public LapDataAccess(string connectionString)
        {
            _connectionString = connectionString;
        }

        public List<Lap> GetFastestLapForEachCar(int trackId, int conditions, int orientation, string carClass, Window owner = null)
            => ReadLeaderboards(trackId, conditions, orientation, carClass, owner).ByCar;

        internal (List<Lap> ByCar, List<Lap> ByProfile, List<Lap> ByProfileCar, List<Lap> Unlinked) ReadLeaderboards(
            int trackId, int conditions, int orientation, string carClass, Window owner)
        {
            List<Lap> laps = new List<Lap>();
            List<Lap> profileBests = new List<Lap>();
            List<Lap> profileCarBests = new List<Lap>();
            List<Lap> unlinkedCarBests = new List<Lap>();
            try
            {
                using (var connection = new SQLiteConnection(_connectionString))
                {
                    connection.Open();
                    string raceType;
                    using (var typeCommand = new SQLiteCommand("SELECT RaceType FROM events WHERE id=@TrackId;", connection))
                    {
                        typeCommand.Parameters.AddWithValue("@TrackId", trackId);
                        raceType = typeCommand.ExecuteScalar() as string;
                    }
                    if (string.IsNullOrEmpty(raceType))
                        return (laps, profileBests, profileCarBests, unlinkedCarBests);

                    var rules = EventCatalog.ResultRules(raceType);
                    bool speedTrap = EventCatalog.IsSpeedTrap(raceType);
                    bool timed = !speedTrap && !EventCatalog.IsScoreBasedRaceType(raceType);
                    bool hasRecorderImports;
                    using (var table = new SQLiteCommand(
                        "SELECT 1 FROM sqlite_master WHERE type='table' AND name='recorder_imports';", connection))
                        hasRecorderImports = table.ExecuteScalar() != null;
                    string evidenceColumn = hasRecorderImports ? "ri.source_result" : "NULL";
                    string evidenceJoin = hasRecorderImports ? "LEFT JOIN recorder_imports ri ON ri.record_id=r.id" : "";
                    string finishRoad = hasRecorderImports ? @"CASE WHEN json_valid(ri.source_result)
                        THEN json_extract(ri.source_result,'$.road_at_finish') END" : "NULL";
                    // Older captures could be labelled mixed when only the rainfall changed.
                    string surfaceCondition = hasRecorderImports ? @"
                        CASE WHEN r.conditions=4 AND json_valid(ri.source_result) THEN
                            CASE WHEN json_extract(ri.source_result,'$.event_weather.dry_seconds')>0
                                   AND json_extract(ri.source_result,'$.event_weather.wet_seconds')=0 THEN 0
                                 WHEN json_extract(ri.source_result,'$.event_weather.wet_seconds')>0
                                   AND json_extract(ri.source_result,'$.event_weather.dry_seconds')=0 THEN 1
                                 ELSE r.conditions END
                        ELSE r.conditions END" : "r.conditions";
                    const string hasOrientation = "COALESCE(t.Laps, 0) > 1 AND t.RaceType IN ('Race SP', 'Race MP', 'Race RMP', 'Eliminator SP')";
                    string query = @"
                    WITH surfaced AS (
                        SELECT r.*, " + surfaceCondition + @" AS SurfaceCode, " + evidenceColumn + @" AS SurfaceEvidence, " + finishRoad + @" AS FinishRoad
                        FROM records r " + evidenceJoin + @" WHERE r.trackId=@TrackId
                    ), ranked AS (
                        SELECT r.id, r.carName, r.Total_Time, r.carClass, r.SurfaceCode AS conditions, r.SurfaceEvidence, r.FinishRoad,
                               r.score, r.Average_Speed_Metric, " + rules.Value + @" AS Result,
                               " + EventCatalog.RecordProfile + @" AS profile_key,
                               " + EventCatalog.RecordProfileName + @" AS profile_name,
                               CASE WHEN " + hasOrientation + @" THEN r.orientation END AS orientation,
                               ROW_NUMBER() OVER (
                                   PARTITION BY r.carName, r.carClass
                                   ORDER BY " + rules.Order + @"
                               ) AS car_position,
                               ROW_NUMBER() OVER (
                                   PARTITION BY " + EventCatalog.RecordProfile + @"
                                   ORDER BY " + rules.Order + @"
                               ) AS profile_position,
                               ROW_NUMBER() OVER (
                                   PARTITION BY " + EventCatalog.RecordProfile + @", r.carName COLLATE NOCASE, r.carClass COLLATE NOCASE
                                   ORDER BY " + rules.Order + @"
                               ) AS profile_car_position
                        FROM surfaced r
                        JOIN events t ON t.id = r.trackId
                        " + EventCatalog.RecordProfileJoins + @"
                        WHERE r.trackId = @TrackId
                          AND " + EventCatalog.ComparisonProfileFilter + @"
                          AND (@AnySurface=1
                               OR (@UnverifiedSurface=1 AND (r.SurfaceCode IS NULL OR r.SurfaceCode NOT IN (0,1,4)))
                               OR (@UnverifiedSurface=0 AND CASE WHEN r.SurfaceCode IN (0,1,4) THEN r.SurfaceCode
                                    WHEN r.FinishRoad IS NULL THEN 0 END=@Conditions))
                          AND (@AnyOrientation=1 OR NOT (" + hasOrientation + @") OR r.orientation = @Orientation)
                          AND (@CarClass = 'All' OR r.carClass = @CarClass)
                          AND " + rules.Filter + @"
                    )
                    SELECT r.id, r.carName, TRIM(r.Total_Time) AS StoredTime, r.Result, r.score, r.Average_Speed_Metric, r.carClass, r.conditions, r.orientation,
                           COALESCE(r.profile_name, 'Profile unknown') AS profile_name, r.car_position,
                           r.profile_key, r.profile_key IS NOT NULL AS has_profile,
                           r.profile_key IS NOT NULL AND r.profile_position=1 AS is_profile_best,
                           r.profile_car_position, r.SurfaceEvidence, r.FinishRoad
                    FROM ranked r
                    WHERE r.car_position=1 OR r.profile_car_position=1 OR (r.profile_key IS NOT NULL AND r.profile_position=1)
                    ORDER BY " + rules.Order + ";";

                    using (var command = new SQLiteCommand(query, connection))
                    {
                        command.Parameters.AddWithValue("@TrackId", trackId);
                        command.Parameters.AddWithValue("@CarClass", carClass);
                        command.Parameters.AddWithValue("@Conditions", conditions);
                        command.Parameters.AddWithValue("@AnySurface", conditions == (int)PowerLapSurface.Any ? 1 : 0);
                        command.Parameters.AddWithValue("@UnverifiedSurface", conditions == (int)PowerLapSurface.Unverified ? 1 : 0);
                        command.Parameters.AddWithValue("@AnyOrientation", orientation == (int)PowerLapDirection.Any ? 1 : 0);
                        command.Parameters.AddWithValue("@Orientation", orientation);

                        using (SQLiteDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string time = reader["StoredTime"].ToString();
                                Lap lap = new Lap
                                {
                                    RecordId = Convert.ToInt64(reader["id"]),
                                    carName = reader["carName"].ToString(),
                                    carClass = reader["carClass"].ToString(),
                                    LapTime = timed ? FormatLapTime(time) :
                                        EventCatalog.FormatResult(raceType, reader["Result"], reader["score"] != DBNull.Value),
                                    StoredTime = time,
                                    WeatherConditions = reader["conditions"].ToString(),
                                    Surface = EventWeather.FromEvidence(reader["SurfaceEvidence"] as string),
                                    FinishRoad = reader["FinishRoad"] == DBNull.Value ? (int?)null : Convert.ToInt32(reader["FinishRoad"]),
                                    Orientation = reader["orientation"].ToString(),
                                    Profile = reader["profile_name"].ToString(),
                                    ProfileKey = reader["profile_key"] as string,
                                    HasProfile = Convert.ToBoolean(reader["has_profile"]),
                                    HasCar = true,
                                    OrderValue = timed ? SavedEventHistory.TimedOrder(time) : speedTrap
                                        ? (reader["score"] == DBNull.Value && reader["Average_Speed_Metric"] != DBNull.Value
                                            ? -Convert.ToDouble(reader["Average_Speed_Metric"], CultureInfo.InvariantCulture)
                                            : double.MaxValue)
                                        : -Convert.ToDouble(reader["Result"], CultureInfo.InvariantCulture)
                                };
                                if (Convert.ToInt64(reader["car_position"]) == 1)
                                    laps.Add(lap);
                                if (Convert.ToBoolean(reader["is_profile_best"]))
                                    profileBests.Add(lap);
                                if (Convert.ToInt64(reader["profile_car_position"]) == 1)
                                {
                                    if (lap.HasProfile)
                                        profileCarBests.Add(lap);
                                    else
                                        unlinkedCarBests.Add(lap);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppNotice.Show(owner, $"An error occurred: {ex.Message}", "Power Laps", persistent: true);
            }

            return (laps, profileBests, profileCarBests, unlinkedCarBests);
        }

        internal string FindSavedTime(int eventId, string profileKey, string recordedTime)
        {
            using (var connection = new SQLiteConnection(_connectionString))
            {
                connection.Open();
                return FindSavedTime(connection, null, eventId, profileKey, recordedTime);
            }
        }

        private static string FindSavedTime(SQLiteConnection connection, SQLiteTransaction transaction, int eventId,
            string profileKey, string recordedTime)
        {
            // Compare at the game's truncated hundredth-second display precision.
            string[] parts = recordedTime.Split(':');
            if (parts.Length != 2 || parts[1].Length < 4 || parts[1].IndexOf('.') != parts[1].Length - 3 ||
                !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) ||
                !decimal.TryParse(parts[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal seconds) ||
                seconds >= 60)
                return null;

            const string sql = @"
                SELECT b.ranking_seconds
                FROM saved_event_timed_bests b
                JOIN save_profiles p ON p.profile_key=b.profile_key
                JOIN events e ON e.GameEventCode=b.event_code COLLATE NOCASE
                WHERE e.id=@Event AND b.profile_key=@Profile AND p.exclude_from_comparisons=0
                    AND b.ranking_seconds>0 AND b.ranking_seconds<2147483647;";
            using (var command = new SQLiteCommand(sql, connection, transaction))
            {
                command.Parameters.AddWithValue("@Event", eventId);
                command.Parameters.AddWithValue("@Profile", profileKey);
                object value = command.ExecuteScalar();
                if (value == null || value == DBNull.Value)
                    return null;

                decimal recorded = minutes * 60m + seconds;
                decimal saved = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                if (decimal.Truncate(saved * 100) != recorded * 100)
                    return null;
                string exact = EventCatalog.FormatSavedRaceTime(saved);
                return exact == EventCatalog.FormatSavedRaceTime(recorded) ? null : exact;
            }
        }

        internal bool AssignProfile(Lap lap, int eventId, string profileKey, string savedTime)
        {
            const string sql = @"
                UPDATE records
                SET recordProfileKey=@Profile, Total_Time=COALESCE(@SavedTime,Total_Time)
                WHERE id=@Id AND trackId=@Event AND COALESCE(TRIM(Total_Time),'')=@PreviousTime
                  AND COALESCE(NULLIF(recordProfileKey,''), NULLIF(vehicleProfileKey,''),
                      (SELECT g.profile_key FROM garage_vehicles g WHERE g.id=records.garageVehicleId)) IS @Previous
                  AND (@Profile IS NOT @Previous OR @SavedTime IS NOT NULL)
                  AND EXISTS (SELECT 1 FROM save_profiles p WHERE p.profile_key=@Profile AND p.exclude_from_comparisons=0);";
            using (var connection = new SQLiteConnection(_connectionString))
            {
                connection.Open();
                using (var transaction = connection.BeginTransaction())
                using (var command = new SQLiteCommand(sql, connection, transaction))
                {
                    if (savedTime != null && FindSavedTime(connection, transaction, eventId, profileKey, lap.StoredTime) != savedTime)
                        return false;

                    command.Parameters.AddWithValue("@Id", lap.RecordId);
                    command.Parameters.AddWithValue("@Event", eventId);
                    command.Parameters.AddWithValue("@Profile", profileKey);
                    command.Parameters.AddWithValue("@Previous", (object)lap.ProfileKey ?? DBNull.Value);
                    command.Parameters.AddWithValue("@PreviousTime", lap.StoredTime);
                    command.Parameters.AddWithValue("@SavedTime", (object)savedTime ?? DBNull.Value);
                    if (command.ExecuteNonQuery() != 1)
                        return false;

                    if (savedTime != null)
                        EventCatalog.RefreshTimedBests(connection, transaction, eventId, lap.carClass);
                    transaction.Commit();
                    return true;
                }
            }
        }

        private static string FormatLapTime(string time)
        {
            int point = time.IndexOf('.');
            return point < 0 ? time + ".000" : time.PadRight(point + 4, '0');
        }

    }
}
