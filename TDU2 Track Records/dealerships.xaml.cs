using System;
using System.Data.SQLite;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using TDU2_Track_Records.Properties;
using System.Windows.Input;
using System.Collections.Generic;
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
            var locations = LocationMenu.ReadLocations(connectionString, $@"
                WITH locations AS (
                    SELECT Name, Island FROM dealerships
                    WHERE Island IN ('Ibiza', 'Hawaii') AND NOT {DealershipStock.CasinoLocation}
                    UNION ALL
                    SELECT 'Casino', 'Casino'
                    WHERE EXISTS (SELECT 1 FROM dealerships WHERE {DealershipStock.CasinoLocation})
                )
                SELECT Name, Island FROM locations
                ORDER BY CASE Island WHEN 'Ibiza' THEN 0 WHEN 'Hawaii' THEN 1 ELSE 2 END, Name COLLATE NOCASE;");
            locationMenu = new LocationMenu(LocationMenus, LocationSearchBox, LocationCountText,
                locations, "LOCATIONS", ShowLocation, includeCasino: true);
            LocationSearchBox.TextChanged += (sender, args) => UpdateDealershipNavigation();
            VehiclesStackPanel.Columns = VehicleListingCard.ColumnCount(0);
            VehiclesScrollViewer.SizeChanged += (sender, args) =>
            {
                if (args.WidthChanged && args.NewSize.Width > 0)
                    VehiclesStackPanel.Columns = VehicleListingCard.ColumnCount(args.NewSize.Width);
            };
            locationMenu.SelectFirst();
        }



        private void ShowLocation(LocationMenu.Location location)
        {
            VehicleSearchBox.Clear();
            LoadVehicles(location.Name);
            SetSearchView(false);
            UpdateDealershipNavigation();
            VehiclesScrollViewer.ScrollToTop();
        }

        private void UpdateDealershipNavigation()
        {
            bool enabled = locationMenu.CanMoveSelection;
            PreviousDealershipButton.IsEnabled = enabled;
            NextDealershipButton.IsEnabled = enabled;
        }

        private void PreviousDealership_Click(object sender, RoutedEventArgs e) => locationMenu.MoveSelection(-1);

        private void NextDealership_Click(object sender, RoutedEventArgs e) => locationMenu.MoveSelection(1);

        private void DealershipsRoot_Loaded(object sender, RoutedEventArgs e)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (DealershipsRoot.IsVisible && !DealershipsRoot.IsKeyboardFocusWithin)
                    DealershipsRoot.Focus();
            }));
        }

        private void DealershipsRoot_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if ((e.Key != Key.Left && e.Key != Key.Right) || Keyboard.Modifiers != ModifierKeys.None ||
                Dealership.Visibility != Visibility.Visible || LocationMenus.IsKeyboardFocusWithin ||
                e.OriginalSource is TextBoxBase || e.OriginalSource is ComboBox || e.OriginalSource is MenuItem)
                return;

            e.Handled = locationMenu.MoveSelection(e.Key == Key.Left ? -1 : 1);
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
            bool casino = island == "Casino";

            using (SQLiteConnection conn = new SQLiteConnection(connectionString))
            {
                conn.Open();
                string query = casino
                    ? "SELECT * FROM dealerships WHERE " + DealershipStock.CasinoLocation + " ORDER BY id"
                    : "SELECT * FROM dealerships WHERE Island = @Island AND Name = @Name";
                using (SQLiteCommand cmd = new SQLiteCommand(query, conn))
                {
                    if (!casino)
                    {
                        cmd.Parameters.AddWithValue("@Name", dealershipName);
                        cmd.Parameters.AddWithValue("@Island", island);
                    }
                    using (SQLiteDataReader reader = cmd.ExecuteReader())
                    {
                        if (!reader.Read())
                            return;

                        DealershipTitleText.Text = dealershipName.ToUpperInvariant();
                        DealershipIslandLabel.Text = casino ? "ACCESS" : "ISLAND";
                        DealershipIslandText.Text = casino ? "IBIZA / HAWAII" : island.ToUpperInvariant();
                        DealershipSubtitleText.Text = casino ? "Accessible from both islands." :
                            $"Selected showroom on {island}. Browse the vehicles currently assigned to this location.";

                        try
                        {
                            string imageIsland = casino ? "Ibiza" : island;
                            DealershipImage.Source = new BitmapImage(
                                new Uri($"/Images/dealerships/{imageIsland}/{dealershipName}.png", UriKind.Relative));
                        }
                        catch (Exception)
                        {
                            DealershipImage.Source = new BitmapImage(new Uri("/Images/dealerships/default.png", UriKind.Relative));
                        }

                        int inStockCount = 0;
                        var casinoVehicles = casino ? new HashSet<string>(StringComparer.Ordinal) : null;
                        do
                        {
                            foreach (string slot in stock.SlotColumns)
                            {
                                string vehicleId = reader[slot].ToString();
                                if (string.IsNullOrWhiteSpace(vehicleId))
                                    continue;
                                if (casino && !casinoVehicles.Add(vehicleId))
                                    continue;
                                inStockCount++;
                                VehicleDetails vehicle = VehicleCatalogue.Read(connectionString, vehicleId, useSaveOwnership: true);
                                if (vehicle != null)
                                    AddVehicleToUI(vehicle);
                            }
                        } while (casino && reader.Read());

                        DealershipStockText.Text = $"{inStockCount} CARS";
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

        // Event handler for the Delete button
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
