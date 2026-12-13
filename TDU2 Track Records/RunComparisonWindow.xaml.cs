using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TDU2_Track_Records
{
    public partial class RunComparisonWindow : Window
    {
        private readonly RunReportData selected;
        private readonly IReadOnlyList<RunChoice> otherRuns;
        private readonly bool speedTrap;
        private readonly bool pointsEvent;
        private readonly bool directional;
        private string reportText;

        internal RunComparisonWindow(Window owner, string eventName, string raceType, bool directional,
            RunReportData selected, IEnumerable<RunReportData> boardRuns)
        {
            this.selected = selected;
            this.directional = directional;
            speedTrap = EventCatalog.IsSpeedTrap(raceType);
            pointsEvent = EventCatalog.IsScoreBasedRaceType(raceType);
            otherRuns = boardRuns.Where(run => run.Lap != selected.Lap)
                .OrderBy(run => run.Lap.OrderValue).Select(run => new RunChoice(run)).ToList();

            InitializeComponent();
            if (owner?.IsVisible == true)
                Owner = owner;
            WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            ThemeManager.ApplyScopedControlStyles(this);
            string reportName = speedTrap ? "Camera comparison" : pointsEvent ? "Score comparison" : "Checkpoint comparison";
            Title = $"{eventName} · {reportName}";
            EventHeading.Text = Title;
            SelectedRun.Text = Describe(selected.Lap);
            SelectedSource.Text = DescribeConditions(selected);
            SelectedDrivingSettings.Content = selected.Lap.DrivingSettings;
            if (speedTrap)
            {
                MarkerColumn.Header = "Camera";
                SelectedSplitColumn.Header = "Selected speed";
                ReferenceSplitColumn.Header = "Reference speed";
                SplitDeltaColumn.Header = "Δ speed";
            }

            var options = new List<ComparisonMode>();
            var bestWithReadings = otherRuns.FirstOrDefault(choice => CanCompareReadings(choice.Report));
            if (bestWithReadings != null)
                options.Add(new ComparisonMode(speedTrap ? "Best with cameras" : "Best with checkpoints", bestWithReadings.Report));
            if (otherRuns.Count > 0 && otherRuns[0] != bestWithReadings)
                options.Add(new ComparisonMode("Best other result", otherRuns[0].Report));
            var sameCar = otherRuns.FirstOrDefault(choice => SameCarDifferentProfile(choice.Report.Lap));
            if (sameCar != null && !options.Any(option => option.Reference == sameCar.Report))
                options.Add(new ComparisonMode("Same-car best · other profile", sameCar.Report));
            if (otherRuns.Count > options.Count)
                options.Add(new ComparisonMode("Choose a run", manual: true));
            if (selected.EarlierCheckpoints != null)
                options.Add(new ComparisonMode("Earlier checkpoint reference",
                    new RunReportData(null, selected.EarlierCheckpoints, selected.EarlierLabel)));
            options.Add(new ComparisonMode("Selected run only"));

            RunSelector.ItemsSource = otherRuns;
            if (otherRuns.Count > 0)
                RunSelector.SelectedIndex = 0;
            ModeSelector.ItemsSource = options;
            ModeSelector.SelectionChanged += (sender, args) => UpdateComparison();
            RunSelector.SelectionChanged += (sender, args) => UpdateComparison();
            ModeSelector.SelectedIndex = 0;
            CopyReportButton.Click += (sender, args) =>
            {
                try
                {
                    Clipboard.SetText(reportText);
                    CopyReportButton.Content = "Copied";
                }
                catch (ExternalException)
                {
                    CopyReportButton.Content = "Retry copy";
                }
            };
        }

        private bool SameCarDifferentProfile(Lap other) =>
            selected.Lap.HasCar && other.HasCar && other.HasProfile &&
            string.Equals(selected.Lap.carName, other.carName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(selected.Lap.carClass, other.carClass, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(selected.Lap.ProfileKey, other.ProfileKey, StringComparison.OrdinalIgnoreCase);

        private bool MatchingOrientation(RunReportData reference) =>
            !directional || reference.Lap == null ||
            ((selected.Lap.Orientation == "0" || selected.Lap.Orientation == "1") &&
             selected.Lap.Orientation == reference.Lap.Orientation);

        private bool CanCompareReadings(RunReportData reference) =>
            selected.Readings != null && reference?.Readings != null &&
            selected.Readings.Length == reference.Readings.Length && MatchingOrientation(reference);

        private void UpdateComparison()
        {
            var mode = (ComparisonMode)ModeSelector.SelectedItem;
            if (mode == null)
                return;

            RunSelector.Visibility = mode.Manual ? Visibility.Visible : Visibility.Collapsed;
            RunReportData reference = mode.Manual ? (RunSelector.SelectedItem as RunChoice)?.Report : mode.Reference;
            ReferenceCard.Visibility = reference == null ? Visibility.Collapsed : Visibility.Visible;
            ReferenceRun.Text = reference?.Lap == null ? reference?.Source : Describe(reference.Lap);
            ReferenceSource.Text = reference?.Lap == null ? "" : DescribeConditions(reference);
            ReferenceDrivingSettings.Content = reference?.Lap?.DrivingSettings;
            FinishGap.Text = FinishComparison(reference?.Lap);

            bool compareReadings = CanCompareReadings(reference);
            ComparisonStatus.Text = ReadingStatus(reference, compareReadings);
            ReadingGrid.ItemsSource = MakeRows(compareReadings ? reference.Readings : null);
            ReadingGrid.Visibility = selected.Readings == null ? Visibility.Collapsed : Visibility.Visible;
            ReferenceSplitColumn.Visibility = compareReadings ? Visibility.Visible : Visibility.Collapsed;
            SplitDeltaColumn.Visibility = ReferenceSplitColumn.Visibility;
            SelectedElapsedColumn.Visibility = speedTrap ? Visibility.Collapsed : Visibility.Visible;
            ReferenceElapsedColumn.Visibility = compareReadings && !speedTrap ? Visibility.Visible : Visibility.Collapsed;
            ElapsedDeltaColumn.Visibility = ReferenceElapsedColumn.Visibility;

            reportText = BuildReportText(mode, reference, compareReadings);
            CopyReportButton.Content = "Copy text";
        }

        private string ReadingStatus(RunReportData reference, bool compareReadings)
        {
            if (pointsEvent)
                return "This event has a final score.";
            string readings = speedTrap ? "camera readings" : "checkpoint times";
            if (selected.Readings == null)
            {
                var saved = selected.Lap.SavedResult;
                if (!speedTrap && (saved?.SourceKind == "ranking" || saved?.LinkedRanking != null))
                    return "The saved ranking has no usable checkpoint times for this run.";
                return $"This run has a finish result only. No {readings} were available for this attempt.";
            }
            if (reference == null)
                return "";
            if (reference.Readings == null)
                return $"No {readings} are linked to the reference result.";
            if (!MatchingOrientation(reference))
                return "Checkpoint comparison requires the same verified orientation.";
            if (!compareReadings)
                return speedTrap ? "The runs have different camera counts." : "The runs have different checkpoint counts.";
            return speedTrap ? "Δ speed is selected minus reference, in saved camera order." :
                "Δ split compares a section. Δ elapsed is the running gap. Negative values mean faster.";
        }

        private string FinishComparison(Lap reference)
        {
            if (reference == null)
                return "";
            if (selected.Lap.OrderValue == double.MaxValue || reference.OrderValue == double.MaxValue)
                return "The selected results use different speed units or lack a comparable finish value.";

            double gap = selected.Lap.OrderValue - reference.OrderValue;
            if (pointsEvent)
                gap = Math.Truncate(-reference.OrderValue) - Math.Truncate(-selected.Lap.OrderValue);
            bool centiseconds = !speedTrap && !pointsEvent &&
                (UsesCentiseconds(selected.Lap) || UsesCentiseconds(reference));
            double halfDisplayUnit = speedTrap && MeasurementUnits.IsImperial ? .005 / MeasurementUnits.MilesPerKilometer :
                speedTrap || centiseconds ? .005 : .0005;
            if (Math.Abs(gap) < halfDisplayUnit)
                return "The selected and reference results are tied at displayed precision.";
            if (speedTrap)
            {
                double speed = MeasurementUnits.IsImperial ? Math.Abs(gap) * MeasurementUnits.MilesPerKilometer : Math.Abs(gap);
                return "Average speed · selected " + EventCatalog.FormatSpeedTrapResult(speed) +
                    (gap > 0 ? " lower" : " higher");
            }
            if (pointsEvent)
                return $"Final score · selected {Math.Abs(gap):0} pts {(gap > 0 ? "lower" : "higher")}";
            string elapsed = Math.Abs(gap).ToString(centiseconds ? "0.00" : "0.000", CultureInfo.CurrentCulture);
            return $"Finish gap · selected {elapsed} s {(gap > 0 ? "slower" : "faster")}";
        }

        private static bool UsesCentiseconds(Lap lap)
        {
            if (lap.SavedResult != null)
                return lap.SavedResult.ReportedAtCentiseconds;
            string time = lap.StoredTime ?? "";
            int point = time.IndexOf('.');
            return point >= 0 && time.Length - point == 3;
        }

        private List<ReadingRow> MakeRows(long[] reference)
        {
            var rows = new List<ReadingRow>();
            if (selected.Readings == null)
                return rows;
            long selectedPrevious = 0, referencePrevious = 0;
            for (int i = 0; i < selected.Readings.Length; i++)
            {
                long current = selected.Readings[i];
                long other = reference == null ? 0 : reference[i];
                if (speedTrap)
                {
                    rows.Add(new ReadingRow
                    {
                        Marker = "Camera " + (i + 1),
                        SelectedSplit = CameraSpeed(current),
                        ReferenceSplit = reference == null ? "" : CameraSpeed(other),
                        SplitDelta = reference == null ? "" : CameraSpeed(current - other, signed: true),
                        SplitDeltaBrush = DeltaBrush(current - other, true)
                    });
                }
                else
                {
                    long split = current - selectedPrevious, referenceSplit = other - referencePrevious;
                    rows.Add(new ReadingRow
                    {
                        Marker = i == 0 ? "Start checkpoint" : "Checkpoint " + i,
                        SelectedSplit = Seconds(split),
                        ReferenceSplit = reference == null ? "" : Seconds(referenceSplit),
                        SplitDelta = reference == null ? "" : Seconds(split - referenceSplit, signed: true),
                        SplitDeltaBrush = DeltaBrush(split - referenceSplit, false),
                        SelectedElapsed = Seconds(current),
                        ReferenceElapsed = reference == null ? "" : Seconds(other),
                        ElapsedDelta = reference == null ? "" : Seconds(current - other, signed: true),
                        ElapsedDeltaBrush = DeltaBrush(current - other, false)
                    });
                }
                selectedPrevious = current;
                referencePrevious = other;
            }
            return rows;
        }

        private static string Describe(Lap lap) => $"{lap.Profile} · {lap.carName} · {lap.LapTime}";

        private string DescribeConditions(RunReportData run)
        {
            var details = new List<string>();
            if (!string.IsNullOrEmpty(run.Source))
                details.Add(run.Source);
            details.Add("Road surface · " + run.Lap.SurfaceDetails);
            if (directional)
                details.Add(run.Lap.Orientation == "0" ? "Clockwise" : run.Lap.Orientation == "1" ? "Anticlockwise" : "Orientation unverified");
            return string.Join(" · ", details);
        }

        private static string Seconds(long ms, bool signed = false) =>
            (ms / 1000d).ToString(signed ? "+0.000;-0.000;0.000" : "0.000", CultureInfo.CurrentCulture) + " s";

        private static string CameraSpeed(long mmPerSecond, bool signed = false)
        {
            double speed = mmPerSecond * .0036 * (MeasurementUnits.IsImperial ? MeasurementUnits.MilesPerKilometer : 1);
            return speed.ToString(signed ? "+0.00;-0.00;0.00" : "0.00", CultureInfo.CurrentCulture) +
                " " + Properties.Settings.Default.speed;
        }

        private static readonly Brush Gain = new SolidColorBrush(Color.FromRgb(136, 216, 169));
        private static readonly Brush Loss = new SolidColorBrush(Color.FromRgb(255, 155, 131));
        private static Brush DeltaBrush(long delta, bool higherIsBetter) =>
            delta == 0 ? Brushes.White : (delta > 0) == higherIsBetter ? Gain : Loss;

        private string BuildReportText(ComparisonMode mode, RunReportData reference, bool compareReadings)
        {
            var lines = new List<string> { Title, "", "Selected · " + SelectedRun.Text, SelectedSource.Text };
            if (selected.Lap.DrivingSettings != null)
                lines.Add(selected.Lap.DrivingSettings.Description);
            if (reference != null)
            {
                lines.Add("");
                lines.Add(mode.Label + " · " + ReferenceRun.Text);
                if (!string.IsNullOrEmpty(ReferenceSource.Text))
                    lines.Add(ReferenceSource.Text);
                if (reference.Lap?.DrivingSettings != null)
                    lines.Add(reference.Lap.DrivingSettings.Description);
            }
            if (!string.IsNullOrEmpty(FinishGap.Text))
                lines.Add(FinishGap.Text);
            if (!string.IsNullOrEmpty(ComparisonStatus.Text))
                lines.Add(ComparisonStatus.Text);
            if (selected.Readings != null)
            {
                lines.Add("");
                lines.Add(ReadingColumns(new ReadingRow
                {
                    Marker = MarkerColumn.Header.ToString(), SelectedSplit = SelectedSplitColumn.Header.ToString(),
                    ReferenceSplit = ReferenceSplitColumn.Header.ToString(), SplitDelta = SplitDeltaColumn.Header.ToString(),
                    SelectedElapsed = SelectedElapsedColumn.Header.ToString(), ReferenceElapsed = ReferenceElapsedColumn.Header.ToString(),
                    ElapsedDelta = ElapsedDeltaColumn.Header.ToString()
                }, compareReadings));
                lines.AddRange(ReadingGrid.Items.Cast<ReadingRow>().Select(row => ReadingColumns(row, compareReadings)));
            }
            return string.Join(Environment.NewLine, lines);
        }

        private string ReadingColumns(ReadingRow row, bool compareReadings)
        {
            var columns = new List<string> { row.Marker, row.SelectedSplit };
            if (compareReadings)
                columns.AddRange(new[] { row.ReferenceSplit, row.SplitDelta });
            if (!speedTrap)
            {
                columns.Add(row.SelectedElapsed);
                if (compareReadings)
                    columns.AddRange(new[] { row.ReferenceElapsed, row.ElapsedDelta });
            }
            return string.Join("\t", columns);
        }

        private sealed class RunChoice
        {
            internal RunChoice(RunReportData report) { Report = report; }
            internal RunReportData Report { get; }
            public string Label => Describe(Report.Lap);
        }

        private sealed class ComparisonMode
        {
            internal ComparisonMode(string label, RunReportData reference = null, bool manual = false)
            {
                Label = label;
                Reference = reference;
                Manual = manual;
            }

            public string Label { get; }
            internal RunReportData Reference { get; }
            internal bool Manual { get; }
        }

        private sealed class ReadingRow
        {
            public string Marker { get; set; }
            public string SelectedSplit { get; set; }
            public string ReferenceSplit { get; set; }
            public string SplitDelta { get; set; }
            public Brush SplitDeltaBrush { get; set; }
            public string SelectedElapsed { get; set; }
            public string ReferenceElapsed { get; set; }
            public string ElapsedDelta { get; set; }
            public Brush ElapsedDeltaBrush { get; set; }
        }
    }
}
