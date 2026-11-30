using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TDU2_Track_Records
{
    public partial class HouseOverview : UserControl
    {
        private sealed class PropertyMedia
        {
            public PropertyMedia() { }

            public string Island { get; set; }
            public string Name { get; set; }
            public string Spot { get; set; }
            public int Area { get; set; }
            public string AreaLabel { get; set; }
            public int Furniture { get; set; }
            public double X { get; set; }
            public double Y { get; set; }
        }

        private static readonly string mediaFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HouseMedia");
        private static readonly Lazy<Dictionary<string, PropertyMedia>> media =
            new Lazy<Dictionary<string, PropertyMedia>>(ReadMediaCatalogue);
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        private readonly List<(string Label, ImageSource Image)> photos = new List<(string, ImageSource)>();
        private string propertyKey;
        private int selectedPhoto;
        private bool paused;

        internal event Action<int> NavigationRequested;

        public HouseOverview()
        {
            InitializeComponent();
            GarageIcon.Source = ReadPhoto("icon-garage.png") ?? GarageIcon.Source;
            FurnitureIcon.Source = ReadPhoto("icon-furniture.png") ?? FurnitureIcon.Source;
            timer.Tick += (sender, args) =>
            {
                if (!GalleryFrame.IsMouseOver)
                    MovePhoto(1);
            };
        }

        internal void SetNavigationAvailable(bool enabled)
        {
            PreviousHouseButton.IsEnabled = enabled;
            NextHouseButton.IsEnabled = enabled;
        }

        private void PreviousHouse_Click(object sender, RoutedEventArgs args) => NavigationRequested?.Invoke(-1);

        private void NextHouse_Click(object sender, RoutedEventArgs args) => NavigationRequested?.Invoke(1);

        internal void ShowHouse(string name, string island, int rating, int price, int spaces)
        {
            HouseTitle.Text = name;
            HousePrice.Text = "$" + price.ToString("N0");
            GarageSpaces.Text = spaces == 1 ? "1 space" : $"{spaces} spaces";
            ShowRating(rating);

            string currentKey = MakeKey(island, name);
            if (string.Equals(propertyKey, currentKey, StringComparison.OrdinalIgnoreCase))
                return;

            propertyKey = currentKey;
            media.Value.TryGetValue(currentKey, out PropertyMedia property);
            FurnitureMetric.Visibility = property == null ? Visibility.Collapsed : Visibility.Visible;
            FurnitureCount.Text = property?.Furniture.ToString("N0");
            AreaName.Text = property?.AreaLabel ?? island;
            AreaBadge.Source = property == null ? null : ReadPhoto($"area-{property.Area}.png");
            AreaBadge.Visibility = AreaBadge.Source == null ? Visibility.Collapsed : Visibility.Visible;
            MapImage.Source = property == null ? null : ReadPhoto($"map-{property.Area}.png");
            MapView.Visibility = MapImage.Source == null ? Visibility.Collapsed : Visibility.Visible;
            if (MapImage.Source != null)
            {
                Canvas.SetLeft(MapMarker, property.X * MapImage.Width - MapMarker.Width / 2);
                Canvas.SetTop(MapMarker, property.Y * MapImage.Height - MapMarker.Height / 2);
                AutomationProperties.SetName(MapView, $"Map location of {name} in {property.AreaLabel}");
            }

            photos.Clear();
            if (property != null)
            {
                AddPhoto(property.Spot, "exterior", "Exterior");
                AddPhoto(property.Spot, "living-room", "Living room");
                AddPhoto(property.Spot, "garage", "Garage");
            }

            if (photos.Count == 0)
            {
                string asset = name.Equals("Yacht", StringComparison.OrdinalIgnoreCase)
                    ? island == "Ibiza" ? "yachtibiza" : "yachthawaii"
                    : name.ToLowerInvariant();
                photos.Add(("Exterior", ReadBundledPhoto(asset)));
            }

            selectedPhoto = 0;
            GalleryControls.Visibility = photos.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            ShowPhoto();
            UpdateTimer();
        }

        private void ShowRating(int rating)
        {
            rating = Math.Max(0, Math.Min(5, rating));
            RatingStars.Inlines.Clear();
            RatingStars.Inlines.Add(new Run(new string('★', rating)) { Foreground = Brushes.Gold });
            RatingStars.Inlines.Add(new Run(new string('☆', 5 - rating)) { Foreground = Brushes.LightSlateGray });
            string description = $"{rating} out of 5 stars";
            RatingStars.ToolTip = description;
            AutomationProperties.SetName(RatingStars, description);
        }

        private static string MakeKey(string island, string name) => $"{island}|{name}";

        internal static int? FindArea(string island, string name) =>
            media.Value.TryGetValue(MakeKey(island, name), out var property) ? (int?)property.Area : null;

        private static Dictionary<string, PropertyMedia> ReadMediaCatalogue()
        {
            var catalogue = new Dictionary<string, PropertyMedia>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string path = Path.Combine(mediaFolder, "houses.json");
                if (!File.Exists(path))
                    return catalogue;

                var entries = new JavaScriptSerializer().Deserialize<PropertyMedia[]>(File.ReadAllText(path));
                foreach (var entry in entries ?? Array.Empty<PropertyMedia>())
                {
                    if (entry?.Island == null || entry.Name == null || entry.Spot == null ||
                        !Regex.IsMatch(entry.Spot, @"\Aeph_[a-z0-9_]+\z") || entry.Area < 0 || entry.Area > 5 ||
                        !(entry.X >= 0 && entry.X <= 1 && entry.Y >= 0 && entry.Y <= 1))
                        continue;
                    catalogue[MakeKey(entry.Island, entry.Name)] = entry;
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                                           error is ArgumentException || error is InvalidOperationException)
            {
                // The original bundled house photo remains available if the optional media pack cannot be read.
            }
            return catalogue;
        }

        private void AddPhoto(string spot, string fileName, string label)
        {
            ImageSource image = ReadPhoto(spot, fileName + ".jpg");
            if (image != null)
                photos.Add((label, image));
        }

        private static ImageSource ReadPhoto(params string[] parts)
        {
            string path = Path.Combine(mediaFolder, Path.Combine(parts));
            try
            {
                if (!File.Exists(path))
                    return null;
                using (var stream = File.OpenRead(path))
                {
                    return BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                                           error is NotSupportedException || error is InvalidOperationException)
            {
                return null;
            }
        }

        private static ImageSource ReadBundledPhoto(string asset)
        {
            try
            {
                return new BitmapImage(new Uri($"pack://application:,,,/Images/houses/{asset}.png"));
            }
            catch (Exception error) when (error is IOException || error is ArgumentException)
            {
                return new BitmapImage(new Uri("pack://application:,,,/Images/houses/placeholder.png"));
            }
        }

        private void UpdateTimer()
        {
            timer.Stop();
            if (!paused && IsLoaded && IsVisible && photos.Count > 1)
                timer.Start();
        }

        private void MovePhoto(int step)
        {
            if (photos.Count > 1)
            {
                selectedPhoto = (selectedPhoto + step + photos.Count) % photos.Count;
                ShowPhoto();
            }
        }

        private void ShowPhoto()
        {
            var photo = photos[selectedPhoto];
            HousePhoto.Source = photo.Image;
            PhotoLabel.Text = photos.Count > 1 ? $"{photo.Label}  ·  {selectedPhoto + 1} / {photos.Count}" : photo.Label;
            AutomationProperties.SetName(EnlargePhotoButton, $"Enlarge {photo.Label.ToLowerInvariant()} photo of {HouseTitle.Text}");
        }

        private void PreviousPhoto_Click(object sender, RoutedEventArgs args)
        {
            MovePhoto(-1);
            UpdateTimer();
        }

        private void NextPhoto_Click(object sender, RoutedEventArgs args)
        {
            MovePhoto(1);
            UpdateTimer();
        }

        private void TogglePlayback_Click(object sender, RoutedEventArgs args)
        {
            paused = !paused;
            PlaybackButton.Content = paused ? "Play" : "Pause";
            PlaybackButton.ToolTip = paused ? "Resume the slideshow" : "Pause the slideshow";
            UpdateTimer();
        }

        private void EnlargePhoto_Click(object sender, RoutedEventArgs args)
        {
            if (photos.Count == 0)
                return;
            var photo = photos[selectedPhoto];
            VehicleImagePreview.Show(Window.GetWindow(this), photo.Image, $"{HouseTitle.Text} · {photo.Label}");
        }

        private void Overview_Loaded(object sender, RoutedEventArgs args) => UpdateTimer();
        private void Overview_Unloaded(object sender, RoutedEventArgs args) => timer.Stop();
        private void Overview_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs args) => UpdateTimer();
    }
}

