using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TDU2_Track_Records
{
    public partial class PowerLapBoard : UserControl
    {
        internal event Action<Lap> ReportRequested;

        internal PowerLapBoard(string trackName, string restriction, string classImagePath,
            PowerLapSurface surface, PowerLapDirection? direction, IReadOnlyList<Lap> laps)
        {
            InitializeComponent();
            TrackTitle.Text = trackName;
            RestrictionText.Text = restriction;
            RestrictionBadge.Visibility = classImagePath == null ? Visibility.Visible : Visibility.Collapsed;
            RestrictionIcon.Visibility = classImagePath == null ? Visibility.Collapsed : Visibility.Visible;
            if (classImagePath != null)
            {
                RestrictionIcon.Source = LoadIcon(classImagePath);
                RestrictionIcon.ToolTip = restriction;
            }
            var dryIcon = LoadIcon("Images/sun.png");
            var wetIcon = LoadIcon("Images/rain.png");
            bool unverifiedFilter = surface == PowerLapSurface.Unverified;
            SurfaceFilterText.Visibility = unverifiedFilter ? Visibility.Visible : Visibility.Collapsed;
            SurfaceFilterIcons.Visibility = unverifiedFilter ? Visibility.Collapsed : Visibility.Visible;
            DryFilterIcon.Source = dryIcon;
            WetFilterIcon.Source = wetIcon;
            DryFilterIcon.Visibility = surface == PowerLapSurface.Wet ? Visibility.Collapsed : Visibility.Visible;
            WetFilterIcon.Visibility = surface == PowerLapSurface.Dry ? Visibility.Collapsed : Visibility.Visible;
            WetFilterIcon.Margin = DryFilterIcon.Visibility == Visibility.Visible ? new Thickness(4, 0, 0, 0) : new Thickness(0);
            string filterLabel = surface == PowerLapSurface.Any ? "Any road surface" : surface.ToString();
            SurfaceFilterIcons.ToolTip = filterLabel;
            AutomationProperties.SetName(SurfaceFilterIcons, filterLabel);
            bool allDirections = direction == PowerLapDirection.Any;
            var clockwiseIcon = allDirections || direction == PowerLapDirection.Clockwise
                ? LoadIcon("Images/clockwise.png") : null;
            var anticlockwiseIcon = allDirections || direction == PowerLapDirection.Anticlockwise
                ? LoadIcon("Images/anticlockwise.png") : null;
            DirectionFilterIcons.Visibility = direction.HasValue ? Visibility.Visible : Visibility.Collapsed;
            if (direction.HasValue)
            {
                ClockwiseFilterIcon.Source = clockwiseIcon;
                AnticlockwiseFilterIcon.Source = anticlockwiseIcon;
                ClockwiseFilterIcon.Visibility = clockwiseIcon != null ? Visibility.Visible : Visibility.Collapsed;
                AnticlockwiseFilterIcon.Visibility = anticlockwiseIcon != null ? Visibility.Visible : Visibility.Collapsed;
                AnticlockwiseFilterIcon.Margin = allDirections ? new Thickness(4, 0, 0, 0) : new Thickness(0);
                string directionFilterLabel = allDirections ? "Any orientation" : direction.ToString();
                DirectionFilterIcons.ToolTip = directionFilterLabel;
                AutomationProperties.SetName(DirectionFilterIcons, directionFilterLabel);
            }

            RecordRows.ItemsSource = laps.Select(lap =>
            {
                string result = $"{lap.LapTime}  ·  {lap.Profile}";
                string entry = $"{lap.carName}  {lap.carClass}  {result}";
                bool classShownInHeader = classImagePath != null &&
                    string.Equals(lap.carClass?.Trim(), restriction, StringComparison.OrdinalIgnoreCase);
                string directionLabel = lap.Orientation == "0" ? "Clockwise" :
                    lap.Orientation == "1" ? "Anticlockwise" : "Unverified orientation";
                var rowDirection = lap.Orientation == "0" ? clockwiseIcon : lap.Orientation == "1" ? anticlockwiseIcon : null;
                int? road = lap.RoadCondition;
                bool mixed = road == EventWeather.MixedRoad;
                bool showSurface = surface == PowerLapSurface.Any || !road.HasValue || mixed;
                bool finishOnly = !road.HasValue && lap.FinishRoad.HasValue;
                int? displayedRoad = road ?? lap.FinishRoad;
                int? dryPercent = mixed ? lap.VerifiedSurface?.DryPercent : null;
                var indicators = new[]
                {
                    new { Icon = showSurface && (displayedRoad == 0 || mixed) ? dryIcon : null,
                        Percentage = finishOnly ? "Finish" : dryPercent.HasValue ? $"{dryPercent}%" : null },
                    new { Icon = showSurface && (displayedRoad == 1 || mixed) ? wetIcon : null,
                        Percentage = finishOnly ? "Finish" : dryPercent.HasValue ? $"{100 - dryPercent.Value}%" : null }
                }.Where(indicator => indicator.Icon != null).ToArray();
                return new
                {
                    Text = classShownInHeader ? $"{lap.carName}  {result}" : entry,
                    AccessibleName = entry + (allDirections ? "  ·  " + directionLabel : "") + "  ·  " + lap.SurfaceDetails +
                        (lap.DrivingSettings == null ? "" : "  ·  " + lap.DrivingSettings.Description),
                    lap.DrivingSettings,
                    ShowDirection = allDirections,
                    DirectionIcon = rowDirection,
                    DirectionLabel = directionLabel,
                    Lap = lap,
                    SurfaceIndicators = indicators,
                    SurfaceUnverified = !displayedRoad.HasValue,
                    lap.SurfaceDetails
                };
            }).ToList();
        }

        private void ShowRowReport(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is Lap lap)
                ReportRequested?.Invoke(lap);
        }

        internal BitmapSource RenderBitmap()
        {
            Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Arrange(new Rect(DesiredSize));
            UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(ActualWidth), (int)Math.Ceiling(ActualHeight),
                96, 96, PixelFormats.Pbgra32);
            bitmap.Render(this);
            bitmap.Freeze();
            return bitmap;
        }

        internal static BitmapImage LoadIcon(string imagePath)
        {
            return new BitmapImage(new Uri("pack://application:,,,/" + imagePath));
        }
    }
}
