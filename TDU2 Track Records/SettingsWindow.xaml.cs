using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using TDU2_Track_Records.Properties;

namespace TDU2_Track_Records
{
    public partial class SettingsWindow : Window
    {
        private readonly string connectionString = Settings.Default.connectionString;
        private bool _profileSelectionChanging;
        private bool _profileSyncInProgress;
        private GitHubRelease availableRelease;
        private string updateFolder;

        public SettingsWindow()
        {
            InitializeComponent();
            LoadSettings();
            LoadSaveProfiles();
            UnitSlider.ValueChanged += UnitSlider_ValueChanged;
        }

        private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
        {
            CheckUpdateButton.IsEnabled = DownloadUpdateButton.IsEnabled = false;
            availableRelease = null;
            UpdateStatus.Text = "Checking GitHub…";
            try
            {
                GitHubRelease release = await GitHubUpdates.CheckAsync();
                Version installed = GitHubUpdates.InstalledVersion;
                Version latest = release.Version;
                string installedText = GitHubUpdates.DescribeVersion(installed);
                string latestText = GitHubUpdates.DescribeVersion(latest);
                if (latest > installed)
                {
                    availableRelease = release;
                    UpdateStatus.Text = $"Version {latestText} is available. Installed version {installedText}.";
                }
                else
                {
                    UpdateStatus.Text = latest == installed
                        ? $"Version {installedText} is up to date."
                        : $"Installed version {installedText} is newer than GitHub's published version {latestText}.";
                }
            }
            catch (Exception ex)
            {
                UpdateStatus.Text = "Update check failed. " + ex.Message;
            }
            finally
            {
                CheckUpdateButton.IsEnabled = true;
                DownloadUpdateButton.IsEnabled = availableRelease != null;
            }
        }

        private async void DownloadUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (availableRelease == null)
                return;
            CheckUpdateButton.IsEnabled = DownloadUpdateButton.IsEnabled = false;
            UpdateStatus.Text = "Downloading and verifying the update…";
            try
            {
                string database = DatabaseMaintenance.ResolvePath(connectionString);
                DownloadedUpdate update = await Task.Run(() => GitHubUpdates.DownloadAsync(availableRelease, database));
                updateFolder = update.Folder;
                OpenUpdateButton.Visibility = Visibility.Visible;
                UpdateStatus.Text = update.Message + "\nOpen the download folder to review the staged update.";
            }
            catch (Exception ex)
            {
                UpdateStatus.Text = "Update download failed. " + ex.Message;
            }
            finally
            {
                CheckUpdateButton.IsEnabled = DownloadUpdateButton.IsEnabled = true;
            }
        }

        private void OpenReleases_Click(object sender, RoutedEventArgs e) => OpenInShell(GitHubUpdates.ReleasesPage);

        private void OpenUpdateFolder_Click(object sender, RoutedEventArgs e) => OpenInShell(updateFolder);

        private async void CheckDatabase_Click(object sender, RoutedEventArgs e)
        {
            string seed = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "database.seed.db");
            await RunDatabaseTask(path => DatabaseMaintenance.Check(path, seed));
        }

        private async void BackUpDatabase_Click(object sender, RoutedEventArgs e)
        {
            await RunDatabaseTask(path => "Verified backup created.\n" + DatabaseMaintenance.CreateBackup(path));
        }

        private async void OptimiseDatabase_Click(object sender, RoutedEventArgs e)
        {
            await RunDatabaseTask(path => "SQLite optimisation complete. Verified backup:\n" + DatabaseMaintenance.Optimize(path));
        }

        private void OpenDatabaseBackups_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string folder = Path.Combine(Path.GetDirectoryName(DatabaseMaintenance.ResolvePath(connectionString)), "backups");
                Directory.CreateDirectory(folder);
                OpenInShell(folder);
            }
            catch (Exception ex)
            {
                AppNotice.Show(this, ex.Message, "Could not open backups");
            }
        }

        private async Task RunDatabaseTask(Func<string, string> operation)
        {
            DatabaseActions.IsEnabled = false;
            DatabaseStatus.Visibility = Visibility.Visible;
            DatabaseStatus.Text = "Working on the database…";
            try
            {
                string path = DatabaseMaintenance.ResolvePath(connectionString);
                DatabaseStatus.Text = await Task.Run(() => operation(path));
            }
            catch (Exception ex)
            {
                DatabaseStatus.Text = "Database operation failed. " + ex.Message;
            }
            finally
            {
                DatabaseActions.IsEnabled = true;
            }
        }

        private void OpenInShell(string target)
        {
            try
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppNotice.Show(this, ex.Message, "Could not open location");
            }
        }

        private void LoadSettings()
        {
            SaveCheckIntervalComboBox.ItemsSource = MainWindow.SaveCheckIntervals;
            SaveCheckIntervalComboBox.SelectedItem = MainWindow.SaveCheckIntervalSeconds;
            SaveCheckIntervalComboBox.SelectionChanged += SaveCheckInterval_SelectionChanged;
            HouseRatingOrderComboBox.ItemsSource = new[] { "Lowest to highest", "Highest to lowest" };
            HouseRatingOrderComboBox.SelectedIndex = Settings.Default.houseRatingDescending ? 1 : 0;
            HouseRatingOrderComboBox.SelectionChanged += HouseRatingOrder_SelectionChanged;
        }

        private void HouseRatingOrder_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (HouseRatingOrderComboBox.SelectedIndex < 0)
                return;

            Settings.Default.houseRatingDescending = HouseRatingOrderComboBox.SelectedIndex == 1;
            Settings.Default.Save();
            (Application.Current?.MainWindow as MainWindow)?.RefreshHouseRatingOrder();
        }

        private void SaveCheckInterval_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!(SaveCheckIntervalComboBox.SelectedItem is int seconds))
                return;

            Settings.Default.saveCheckIntervalSeconds = seconds;
            Settings.Default.Save();
            (Application.Current.MainWindow as MainWindow)?.RefreshSaveCheckInterval();
        }

        private void LoadSaveProfiles(string selectedProfileKey = null)
        {
            try
            {
                List<SaveProfileInfo> profiles = SaveGameGarageImport.RefreshDiscoveredProfiles(connectionString);
                string key = selectedProfileKey ?? profiles.FirstOrDefault(profile => profile.IsActive)?.ProfileKey;
                _profileSelectionChanging = true;
                ProfileComboBox.ItemsSource = profiles;
                ProfileComboBox.DisplayMemberPath = nameof(SaveProfileInfo.DisplayName);
                ProfileComboBox.SelectedValuePath = nameof(SaveProfileInfo.ProfileKey);
                ProfileComboBox.SelectedValue = key;
                if (ProfileComboBox.SelectedIndex < 0 && profiles.Count > 0)
                    ProfileComboBox.SelectedIndex = 0;
                _profileSelectionChanging = false;
                SyncSelectedProfileButton.IsEnabled = !_profileSyncInProgress &&
                    ProfileComboBox.SelectedItem is SaveProfileInfo selectedProfile && selectedProfile.SourceAvailable;
            }
            catch (Exception ex)
            {
                _profileSelectionChanging = false;
                AppNotice.Show(this, $"Save profiles could not be discovered.\n\n{ex.Message}",
                    "Profile discovery failed");
            }
        }

        private void ProfileComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_profileSelectionChanging || _profileSyncInProgress || !(ProfileComboBox.SelectedItem is SaveProfileInfo profile))
                return;
            try
            {
                SaveGameGarageImport.ActivateProfile(connectionString, profile.ProfileKey);
                SyncSelectedProfileButton.IsEnabled = profile.SourceAvailable;
                if (profile.SourceAvailable)
                {
                    Settings.Default.liveSavePath = profile.DataPath;
                    Settings.Default.Save();
                }
                (Application.Current.MainWindow as MainWindow)?.RefreshActiveSaveProfile();
            }
            catch (Exception ex)
            {
                AppNotice.Show(this, $"The profile could not be selected.\n\n{ex.Message}",
                    "Profile selection failed", persistent: true);
            }
        }

        private async void SyncSelectedProfile_Click(object sender, RoutedEventArgs e)
        {
            if (_profileSyncInProgress || !(ProfileComboBox.SelectedItem is SaveProfileInfo profile))
                return;
            if (!profile.SourceAvailable || string.IsNullOrWhiteSpace(profile.DataPath) || !File.Exists(profile.DataPath))
            {
                AppNotice.Show(this, $"The selected profile's PLAYERSAVE\\DATA file is not available.\n\n{profile.DataPath}",
                    "Save profile unavailable");
                LoadSaveProfiles(profile.ProfileKey);
                return;
            }
            if (!await AppNotice.ConfirmAsync(this, $"Sync {profile.ProfileName}?",
                    "TDU2 may remain open, but wait for its save indicator to finish first. The import is rolled back if DATA changes while it is read.",
                    "Sync Profile"))
                return;

            _profileSyncInProgress = true;
            object originalContent = SyncSelectedProfileButton.Content;
            SyncSelectedProfileButton.Content = $"Syncing {profile.ProfileName}…";
            SyncSelectedProfileButton.IsEnabled = false;
            ProfileComboBox.IsEnabled = false;
            try
            {
                GarageImportResult result = await SaveGameGarageImport.ImportLiveDataAsync(connectionString, profile.DataPath);
                Settings.Default.liveSavePath = Path.GetFullPath(profile.DataPath);
                Settings.Default.Save();
                LoadSaveProfiles(result.ProfileKey);
                (Application.Current.MainWindow as MainWindow)?.RefreshActiveSaveProfile();
                SyncSelectedProfileButton.ToolTip =
                    $"Last synced {result.Profile}: {result.ImportedVehicles} cars from DATA modified {result.SourceModifiedLocal:G}";
                AppNotice.Show(this,
                    $"Imported {result.ImportedVehicles} cars for {result.Profile}.\n" +
                    $"Catalogue matches: {result.CatalogueMatches}\n" +
                    $"Unknown models: {result.UnknownModels}\n" +
                    $"Live DATA modified: {result.SourceModifiedLocal:G}\n" +
                    $"Source SHA-256: {result.SourceHash.Substring(0, 12)}…",
                    "Selected profile synced");
            }
            catch (Exception ex)
            {
                AppNotice.Show(this, $"The selected save profile was not imported.\n\n{ex.Message}",
                    "Mileage sync failed", persistent: true);
            }
            finally
            {
                SyncSelectedProfileButton.Content = originalContent;
                ProfileComboBox.IsEnabled = true;
                SyncSelectedProfileButton.IsEnabled = ProfileComboBox.SelectedItem is SaveProfileInfo selected && selected.SourceAvailable;
                _profileSyncInProgress = false;
            }
        }

        private void UnitSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            bool imperial = e.NewValue == 1;
            if (imperial == MeasurementUnits.IsImperial)
                return;

            Settings.Default.speed = imperial ? "mph" : "km/h";
            Settings.Default.weight = imperial ? "lbs" : "kg";
            Settings.Default.distance = imperial ? "mi" : "km";
            Settings.Default.torque = imperial ? "lb⋅ft" : "N⋅m";
            Settings.Default.system = imperial ? "Imperial" : "Metric";
            Settings.Default.Save();

            foreach (Window window in Application.Current.Windows.Cast<Window>().ToArray())
            {
                switch (window)
                {
                    case MainWindow mainWindow:
                        mainWindow.RefreshMeasurementUnits();
                        break;
#if !PUBLIC_BUILD
                    case Vehicle vehicleEditor:
                        vehicleEditor.RefreshMeasurementUnits();
                        break;
#endif
                    case tracks eventEditor:
                        eventEditor.RefreshMeasurementUnits();
                        break;
                    case houses houseView:
                        houseView.RefreshMeasurementUnits();
                        break;
                }
            }
        }

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (Window.GetWindow(e.OriginalSource as DependencyObject) != this)
                return;

            if (e.ButtonState == MouseButtonState.Pressed)
            {
                this.DragMove();
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            Settings.Default.Save();
        }

    }
}
