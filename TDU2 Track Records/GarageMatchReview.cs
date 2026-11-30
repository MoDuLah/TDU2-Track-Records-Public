using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace TDU2_Track_Records
{
    internal sealed class GarageMatchReview : Window
    {
        internal bool HasChanges { get; private set; }

        internal GarageMatchReview(Window owner, string eventName, IReadOnlyList<GarageLapMatch> matches,
            Func<GarageLapMatch, GarageProfileCandidate, string, bool> assign, bool reviewExisting,
            Func<GarageLapMatch, GarageProfileCandidate, string> findSavedTime)
        {
            if (owner?.IsVisible == true)
                Owner = owner;
            Title = eventName + (reviewExisting ? " · Review profiles" : " · Assign profiles");
            WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            Width = 620;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;

            var layout = new StackPanel { Margin = new Thickness(16) };
            Content = layout;
            ThemeManager.ApplyScopedControlStyles(this);
            layout.Children.Add(new TextBlock
            {
                Text = reviewExisting
                    ? "Select a recorded lap and choose the profile that set it."
                    : "Choose the profile that set the lap. Garage mileage is a clue.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });
            var laps = new ComboBox
            {
                DisplayMemberPath = reviewExisting ? "ReviewLabel" : "Label",
                Margin = new Thickness(0, 0, 0, 8)
            };
            AutomationProperties.SetName(laps, "Lap");
            layout.Children.Add(laps);
            var profiles = new ComboBox { DisplayMemberPath = "Label", Margin = new Thickness(0, 0, 0, 10) };
            AutomationProperties.SetName(profiles, "Profile");
            layout.Children.Add(profiles);
            var useSavedTime = new CheckBox { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 10) };
            layout.Children.Add(useSavedTime);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var save = new Button { Content = "Assign profile", IsEnabled = false, Margin = new Thickness(0, 0, 8, 0) };
            save.SetResourceReference(StyleProperty, "AppPrimaryButtonStyle");
            var close = new Button { Content = "Close", IsCancel = true };
            close.SetResourceReference(StyleProperty, "AppScopedButtonStyle");
            actions.Children.Add(save);
            actions.Children.Add(close);
            layout.Children.Add(actions);

            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
            layout.Children.Add(status);
            string savedTime = null;
            void UpdateSaveButton()
            {
                save.IsEnabled = laps.SelectedItem is GarageLapMatch lap &&
                    profiles.SelectedItem is GarageProfileCandidate candidate &&
                    (candidate.ProfileKey != lap.Lap.ProfileKey || useSavedTime.IsChecked == true);
                save.Content = useSavedTime.IsChecked == true ? "Save changes" : "Assign profile";
            }

            void UpdateSavedTime()
            {
                useSavedTime.IsChecked = false;
                savedTime = null;
                try
                {
                    if (reviewExisting && laps.SelectedItem is GarageLapMatch match &&
                        profiles.SelectedItem is GarageProfileCandidate candidate)
                        savedTime = findSavedTime(match, candidate);
                }
                catch (SQLiteException ex)
                {
                    status.Text = ex.Message;
                }
                useSavedTime.Visibility = savedTime == null ? Visibility.Collapsed : Visibility.Visible;
                useSavedTime.Content = savedTime == null ? null : $"Use matching save time {savedTime}";
                UpdateSaveButton();
            }

            void UpdateProfileChoices()
            {
                var match = laps.SelectedItem as GarageLapMatch;
                profiles.ItemsSource = match?.Candidates;
                string key = reviewExisting ? match?.Lap.ProfileKey : match?.SuggestedProfileKey;
                profiles.SelectedItem = match?.Candidates.FirstOrDefault(candidate => candidate.ProfileKey == key);
                UpdateSavedTime();
            }

            void LoadLaps(GarageLapMatch selected = null)
            {
                laps.ItemsSource = matches.Where(lap => (reviewExisting || !lap.Lap.HasProfile) && lap.Candidates.Count > 0).ToList();
                if (selected != null)
                    laps.SelectedItem = selected;
                else
                    laps.SelectedIndex = 0;
                UpdateProfileChoices();
            }

            laps.SelectionChanged += (sender, args) => UpdateProfileChoices();
            profiles.SelectionChanged += (sender, args) => UpdateSavedTime();
            useSavedTime.Checked += (sender, args) => UpdateSaveButton();
            useSavedTime.Unchecked += (sender, args) => UpdateSaveButton();
            save.Click += (sender, args) =>
            {
                if (!(laps.SelectedItem is GarageLapMatch match) || !(profiles.SelectedItem is GarageProfileCandidate profile))
                    return;
                try
                {
                    if (assign(match, profile, useSavedTime.IsChecked == true ? savedTime : null))
                    {
                        HasChanges = true;
                        status.Text = $"Assigned {match.Label} to {profile.ProfileName}.";
                        LoadLaps(reviewExisting ? match : null);
                    }
                    else
                        status.Text = "This lap or profile changed. Reopen the report to refresh.";
                }
                catch (SQLiteException ex)
                {
                    status.Text = ex.Message;
                }
            };
            LoadLaps();
        }
    }
}
