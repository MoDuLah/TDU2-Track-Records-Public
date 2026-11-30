using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace TDU2_Track_Records
{
    internal sealed class LocationMenu
    {
        internal sealed class Location
        {
            public string Name { get; }
            public string Island { get; }

            public Location(string name, string island)
            {
                Name = name;
                Island = island;
            }
        }

        private List<Location> locations;
        private readonly Dictionary<string, MenuItem> regions = new Dictionary<string, MenuItem>();
        private readonly TextBox searchBox;
        private readonly TextBlock countText;
        private readonly string noun;
        private readonly Action<Location> showLocation;

        public Location Selected { get; private set; }

        public LocationMenu(Menu menu, TextBox searchBox, TextBlock countText, List<Location> locations,
            string noun, Action<Location> showLocation, bool includeCasino = false)
        {
            this.locations = locations;
            this.searchBox = searchBox;
            this.countText = countText;
            this.noun = noun;
            this.showLocation = showLocation;
            AddRegion(menu, "Ibiza", "IBIZA");
            AddRegion(menu, "Hawaii", "HAWAII / OAHU");
            if (includeCasino)
                AddRegion(menu, "Casino", "CASINO");
            PopulateMenus(searchBox.Text);
            searchBox.TextChanged += (sender, e) => PopulateMenus(searchBox.Text);
        }

        public static List<Location> ReadLocations(string connectionString, string query)
        {
            var locations = new List<Location>();
            using (var connection = new SQLiteConnection(connectionString))
            using (var command = new SQLiteCommand(query, connection))
            {
                connection.Open();
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        string name = reader["Name"].ToString();
                        string island = reader["Island"].ToString();
                        if (!string.IsNullOrWhiteSpace(name) &&
                            (island == "Ibiza" || island == "Hawaii" || island == "Casino"))
                            locations.Add(new Location(name, island));
                    }
                }
            }
            return locations;
        }

        public void SelectFirst()
        {
            Location first = FirstLocation();
            if (first != null)
                Select(first);
        }

        public void Select(string name, string island)
        {
            Location location = locations.FirstOrDefault(item => item.Name == name && item.Island == island);
            if (location != null)
                Select(location);
        }

        public bool CanMoveSelection => AdjacentLocation(1) != null;

        public bool MoveSelection(int direction)
        {
            Location next = AdjacentLocation(direction);
            if (next == null)
                return false;

            Select(next);
            return true;
        }

        private Location AdjacentLocation(int direction)
        {
            string filter = searchBox.Text.Trim();
            var visibleLocations = locations.Where(location => regions.ContainsKey(location.Island) &&
                MatchesSearch(location, filter))
                .ToList();

            if (visibleLocations.Count == 0)
                return null;

            int index = visibleLocations.IndexOf(Selected);
            int next = index < 0 ? (direction < 0 ? visibleLocations.Count - 1 : 0)
                : (index + direction + visibleLocations.Count) % visibleLocations.Count;
            Location target = visibleLocations[next];
            return target == Selected ? null : target;
        }

        public void ClearSelection()
        {
            Selected = null;
            foreach (var region in regions)
            {
                region.Value.Tag = false;
                foreach (MenuItem option in region.Value.Items)
                    option.IsChecked = false;
            }
            showLocation(null);
        }

        public bool ReplaceLocations(List<Location> newLocations)
        {
            Location previous = Selected;
            locations = newLocations;
            Location retained = previous == null ? null : locations.FirstOrDefault(location =>
                location.Name == previous.Name && location.Island == previous.Island);
            PopulateMenus(searchBox.Text);
            Select(retained ?? FirstLocation());
            return retained != null;
        }

        private Location FirstLocation() => locations.FirstOrDefault(location => location.Island == "Ibiza") ??
                                            locations.FirstOrDefault(location => regions.ContainsKey(location.Island));

        private void AddRegion(Menu menu, string region, string label)
        {
            var item = new MenuItem { Header = label };
            item.SetResourceReference(FrameworkElement.StyleProperty, "LocationMenuRegionStyle");
            if (region == "Casino")
                item.Click += (sender, args) => Select("Casino", "Casino");
            regions.Add(region, item);
            menu.Items.Add(item);
        }

        private void PopulateMenus(string search)
        {
            string filter = search.Trim();
            foreach (var region in regions)
            {
                MenuItem header = region.Value;
                header.Items.Clear();
                var matchingLocations = locations.Where(location => location.Island == region.Key &&
                    MatchesSearch(location, filter));
                if (region.Key == "Casino")
                {
                    header.IsEnabled = matchingLocations.Any();
                    continue;
                }

                foreach (Location location in matchingLocations)
                {
                    var option = new MenuItem
                    {
                        Header = location.Name,
                        Tag = location,
                        FocusVisualStyle = null,
                        IsChecked = location == Selected
                    };
                    option.Click += (sender, e) =>
                    {
                        header.IsSubmenuOpen = false;
                        Select(location);
                    };
                    header.Items.Add(option);
                }

                if (header.Items.Count == 0)
                {
                    header.Items.Add(new MenuItem
                    {
                        Header = filter.Length == 0 ? $"No {noun.ToLowerInvariant()} here" : "No matching locations",
                        IsEnabled = false
                    });
                }
            }
        }

        private static bool MatchesSearch(Location location, string filter) =>
            location.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;

        private void Select(Location location)
        {
            Selected = location;
            int count = location == null ? 0 : locations.Count(item => item.Island == location.Island);
            countText.Text = $"{count} {(count == 1 ? noun.TrimEnd('S') : noun)}";
            foreach (var region in regions)
            {
                region.Value.Tag = region.Key == location?.Island;
                foreach (MenuItem option in region.Value.Items)
                    option.IsChecked = location != null && ReferenceEquals(option.Tag, location);
            }
            showLocation(location);
        }
    }
}
