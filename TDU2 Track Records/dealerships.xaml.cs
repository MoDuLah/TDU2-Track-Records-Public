using System;
using System.Data.SQLite;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using TDU2_Track_Records.Properties;
using System.Windows.Input;
using System.IO;
using System.Windows.Threading;
using System.Threading.Tasks;
using TDU2_Track_Records.Classes;

namespace TDU2_Track_Records
{
    public partial class dealerships : Window
    {
        readonly string connectionString = Settings.Default.connectionString;
        public string distance, speed;
        readonly string SI = Settings.Default.system;
        public int dealershipColumn = Settings.Default.dealershipColumns;
        private static double lastcardLeft;
        private static double lastcardTop;
        private readonly LocationMenu locationMenu;
        private readonly DealershipStock stock;
        private readonly DispatcherTimer searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        private int searchRevision;

        public dealerships()
        {
            InitializeComponent();
            stock = new DealershipStock(connectionString);
            searchTimer.Tick += async (sender, args) =>
            {
                searchTimer.Stop();
                await UpdateVehicleSearchAsync();
            };
            var locations = LocationMenu.ReadLocations(connectionString,
                "SELECT Name, Island FROM dealerships ORDER BY id", separateCasinoShowrooms: true);
            locationMenu = new LocationMenu(LocationMenus, LocationSearchBox, LocationCountText,
                locations, "LOCATIONS", ShowLocation, includeCasino: true);
            VehiclesStackPanel.Columns = VehicleListingCard.ColumnCount(0, dealershipColumn);
            VehiclesScrollViewer.SizeChanged += (sender, args) =>
            {
                if (args.WidthChanged && args.NewSize.Width > 0)
                    VehiclesStackPanel.Columns = VehicleListingCard.ColumnCount(args.NewSize.Width, dealershipColumn);
            };
            locationMenu.SelectFirst();
        }



        private void ShowLocation(LocationMenu.Location location)
        {
            VehicleSearchBox.Clear();
            LoadVehicles(location.Name);
            SetSearchView(false);
            VehiclesScrollViewer.ScrollToTop();
        }

        internal void RefreshSaveOwnership()
        {
            if (locationMenu.Selected == null)
                return;

            double offset = VehiclesScrollViewer.VerticalOffset;
            LoadVehicles(locationMenu.Selected.Name);
            VehiclesScrollViewer.ScrollToVerticalOffset(offset);
        }

        private void LoadVehicles(string dealershipName)
        {
            VehiclesStackPanel.Children.Clear();
            string island = locationMenu.Selected.Island;

            using (SQLiteConnection conn = new SQLiteConnection(connectionString))
            {
                conn.Open();
                string query = "SELECT * FROM dealerships WHERE Island = @Island AND Name = @Name";
                using (SQLiteCommand cmd = new SQLiteCommand(query, conn))
                {
                    cmd.Parameters.AddWithValue("@Name", dealershipName);
                    cmd.Parameters.AddWithValue("@Island", island);
                    using (SQLiteDataReader reader = cmd.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            DealershipTitleText.Text = dealershipName.ToUpperInvariant();
                            DealershipIslandText.Text = island.ToUpperInvariant();
                            DealershipSubtitleText.Text = $"Selected showroom on {island}. Browse the vehicles currently assigned to this location.";

                            try
                            {
                                BitmapImage imagePath = new BitmapImage(new Uri($"/Images/dealerships/{island}/{dealershipName}.png", UriKind.Relative));
                                DealershipImage.Source = imagePath;
                            }
                            catch (Exception)
                            {
                                // Handle case where image is not found
                                BitmapImage fallbackImage = new BitmapImage(new Uri("/Images/dealerships/default.png", UriKind.Relative)); // Fallback image
                                DealershipImage.Source = fallbackImage;
                            }

                            int inStockCount = 0;
                            foreach (string slot in stock.SlotColumns)
                            {
                                string vehicleId = reader[slot].ToString();
                                if (string.IsNullOrWhiteSpace(vehicleId))
                                    continue;
                                inStockCount++;
                                VehicleDetails vehicle = VehicleCatalogue.Read(connectionString, vehicleId, useSaveOwnership: true);
                                if (vehicle != null)
                                    AddVehicleToUI(vehicle);
                            }
                            DealershipStockText.Text = $"{inStockCount} CARS";
                        }
                    }
                }
            }
        }

        private void VehicleSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (stock == null)
                return;
            searchRevision++;
            searchTimer.Stop();
            if (string.IsNullOrWhiteSpace(VehicleSearchBox.Text))
            {
                DealershipSearchTable.ItemsSource = null;
                SetSearchView(false);
            }
            else
            {
                searchTimer.Start();
            }
        }

        private async Task UpdateVehicleSearchAsync()
        {
            string search = VehicleSearchBox.Text.Trim();
            int revision = searchRevision;
            if (search.Length == 0)
                return;
            try
            {
                var results = await Task.Run(() => stock.Search(search));
                if (revision != searchRevision)
                    return;
                DealershipSearchTable.ItemsSource = results;
                VehicleSearchEmptyText.Visibility = results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                VehicleSearchHeading.Text = $"{results.Count} {(results.Count == 1 ? "match" : "matches")} for “{search}”";
                SetSearchView(true);
            }
            catch (Exception ex)
            {
                if (revision == searchRevision)
                    AppNotice.Show(Window.GetWindow(VehicleSearchBox), ex.Message, "Dealership search failed", persistent: true);
            }
        }

        private void SetSearchView(bool searching)
        {
            VehicleSearchResultsPanel.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
            Dealership.Visibility = VehiclesScrollViewer.Visibility = !searching && locationMenu?.Selected != null
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SearchDealer_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is DealershipSearchResult result)
                locationMenu.Select(result.DealerName, result.Island);
        }

        private async void DealershipSearchTable_LoadingRow(object sender, DataGridRowEventArgs e)
        {
            if (!(e.Row.Item is DealershipSearchResult result) || result.Thumbnail != null)
                return;
            try
            {
                result.Thumbnail = await stock.LoadThumbnailAsync(result.VehicleId);
            }
            catch (SQLiteException)
            {
                // The listing remains usable if its thumbnail cannot be loaded.
            }
        }

        private async void SearchThumbnail_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.Tag is DealershipSearchResult result))
                return;
            Window owner = Window.GetWindow(button);
            int revision = searchRevision;
            try
            {
                ImageSource photo = await Task.Run(() => stock.LoadPhoto(result.VehicleId));
                if (revision == searchRevision && ReferenceEquals(button.Tag, result) && button.IsVisible)
                    VehicleImagePreview.Show(owner, photo, result.CarName);
            }
            catch (SQLiteException ex)
            {
                AppNotice.Show(owner, ex.Message, "Could not load the vehicle photo");
            }
        }

        private void AddVehicleToUI(VehicleDetails vehicle)
        {
            string price = decimal.TryParse(vehicle.VehiclePrice, out decimal amount) ? "$" + amount.ToString("N0") : null;
            var metrics = new[]
            {
                ("VALUE", price ?? "—"),
                ("TUNE", "STAGE " + vehicle.VehicleLevel),
                ("STATUS", GetVehicleStatus(vehicle))
            };
            VehiclesStackPanel.Children.Add(VehicleListingCard.Create(vehicle.VehicleName, vehicle.VehicleCategory,
                ByteArrayToImageSourceConverter.LoadCataloguePhoto(vehicle.id, vehicle.VehicleImage,
                    "pack://application:,,,/Images/vehicles/placeholder.png"), vehicle, price, metrics,
                ViewDetailsButton_Click, FactoryPaintPreview.Create(vehicle.id)));
        }

        private static string GetVehicleStatus(VehicleDetails vehicle)
        {
            if (vehicle.IsOwned)
                return "OWNED";
            return vehicle.IsPurchasable || vehicle.IsReward ? "AVAILABLE" : "UNAVAILABLE";
        }

        private void ViewDetailsButton_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as Button)?.Tag is VehicleDetails vehicle))
                return;

            var vehicleWindow = new vehicleCard(vehicle.id);
            double left = lastcardLeft != 0 ? lastcardLeft : Left - 10;
            double top = lastcardTop != 0 ? lastcardTop : Top + (Height - vehicleWindow.Height) / 2;
            vehicleWindow.Left = Math.Max(0, Math.Min(left, SystemParameters.PrimaryScreenWidth - vehicleWindow.Width));
            vehicleWindow.Top = Math.Max(0, Math.Min(top, SystemParameters.PrimaryScreenHeight - vehicleWindow.Height));
            vehicleWindow.Closed += cardWindow_Closed;
            vehicleWindow.Show();
        }

        private void cardWindow_Closed(object sender, EventArgs e)
        {
            var cardWindow = sender as Window;
            // Refresh the UI after deletion
            if (cardWindow != null)
            {
                lastcardLeft = cardWindow.Left;
                lastcardTop = cardWindow.Top;
            }
            LoadVehicles(locationMenu.Selected.Name);
        }
        private void dealerships_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (Window.GetWindow(e.OriginalSource as DependencyObject) != this)
                return;

            if (e.ButtonState == MouseButtonState.Pressed)
            {
                this.DragMove();
            }
        }
        private void Settings_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
                var settingsWindow = new SettingsWindow();

                settingsWindow.Left = this.Left + this.Width + 10;
                settingsWindow.Top = this.Top;
                settingsWindow.ShowDialog();
        }

        private void Minimize_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Window.GetWindow(this).WindowState = WindowState.Minimized;
        }
        private void Close_Button_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Window.GetWindow(this)?.Close();
        }

    }
}
