using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;

namespace TDU2_Track_Records
{
    internal sealed class SavedCarReview : Window
    {
        private readonly int eventId;
        private readonly string connectionString;
        private readonly DataGrid results;
        private readonly TextBlock status;
        private readonly Button save;
        private readonly HashSet<SavedResultEdit> pending = new HashSet<SavedResultEdit>();
        private List<SavedResultEdit> rows;
        private ILookup<string, SavedResultEdit> rowsByAttempt;

        internal bool HasChanges { get; private set; }

        internal SavedCarReview(Window owner, string eventName, int eventId, string connectionString,
            List<SavedResultEdit> rows, bool supportsOrientation, int? defaultOrientation)
        {
            this.eventId = eventId;
            this.connectionString = connectionString;
            if (owner?.IsVisible == true)
                Owner = owner;
            Title = eventName + " · Saved results";
            WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            Width = Math.Min(1470, SystemParameters.WorkArea.Width);
            Height = Math.Min(640, SystemParameters.WorkArea.Height);
            MinWidth = 620;
            MinHeight = 330;
            ShowInTaskbar = false;

            var layout = new DockPanel { Margin = new Thickness(16) };
            Content = layout;
            ThemeManager.ApplyScopedControlStyles(layout);
            SetResourceReference(BackgroundProperty, "AppToolbarBackgroundBrush");
            layout.SetResourceReference(TextElement.ForegroundProperty, "AppTitleForegroundBrush");
            layout.SetResourceReference(TextElement.FontFamilyProperty, "AppMainFontFamily");
            layout.SetValue(TextElement.FontSizeProperty, 16d);

            var choiceDisplay = ChoiceTemplate();
            var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(toolbar, Dock.Top);
            layout.Children.Add(toolbar);
            var surface = AddBatchSelector(toolbar, "Road surface", SavedResultEdit.BatchSurfaces, 175, choiceDisplay);
            ComboBox direction = supportsOrientation
                ? AddBatchSelector(toolbar, "Orientation", SavedResultEdit.BatchDirections, 150, choiceDisplay) : null;
            var gearbox = AddBatchSelector(toolbar, "Gearbox", SavedResultEdit.BatchGearboxes, 174, choiceDisplay);
            var assist = AddBatchSelector(toolbar, "Driver aids", SavedResultEdit.BatchAssists, 160, choiceDisplay);
            var apply = new Button
            {
                Content = "Apply to all", VerticalAlignment = VerticalAlignment.Bottom, IsEnabled = false,
                Margin = new Thickness(0, 0, 0, 4)
            };
            apply.SetResourceReference(StyleProperty, "AppScopedButtonStyle");
            toolbar.Children.Add(apply);

            var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            layout.Children.Add(footer);
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(actions, Dock.Right);
            footer.Children.Add(actions);
            save = new Button { Content = "Save changes", Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
            save.SetResourceReference(StyleProperty, "AppPrimaryButtonStyle");
            actions.Children.Add(save);
            var close = new Button { Content = "Close", IsCancel = true };
            close.SetResourceReference(StyleProperty, "AppScopedButtonStyle");
            actions.Children.Add(close);
            status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            footer.Children.Add(status);

            results = new DataGrid
            {
                AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
                HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                MinRowHeight = 42, SelectionMode = DataGridSelectionMode.Single
            };
            results.SetResourceReference(DataGrid.BackgroundProperty, "AppSectionBodyBrush");
            results.SetResourceReference(DataGrid.RowBackgroundProperty, "AppSectionBodyBrush");
            results.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "AppToolbarBackgroundBrush");
            results.SetResourceReference(DataGrid.ForegroundProperty, "AppTitleForegroundBrush");
            results.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty, "AppSectionBorderBrush");
            results.SetResourceReference(DataGrid.BorderBrushProperty, "AppSectionBorderBrush");
            ScrollViewer.SetHorizontalScrollBarVisibility(results, ScrollBarVisibility.Auto);
            ScrollViewer.SetVerticalScrollBarVisibility(results, ScrollBarVisibility.Auto);
            var headers = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
            headers.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension("AppSectionHeaderBrush")));
            headers.Setters.Add(new Setter(ForegroundProperty, new DynamicResourceExtension("AppTitleForegroundBrush")));
            headers.Setters.Add(new Setter(PaddingProperty, new Thickness(8, 6, 4, 6)));
            results.ColumnHeaderStyle = headers;
            var cellText = new Style(typeof(TextBlock), DataGridTextColumn.DefaultElementStyle);
            cellText.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center));
            results.Columns.Add(TextColumn("Profile", "Profile", 120, cellText));
            results.Columns.Add(TextColumn("Result", "Value", 92, cellText));
            var source = TextColumn("Source", "Source", 150, cellText);
            var sourceStyle = new Style(typeof(TextBlock), cellText);
            sourceStyle.Setters.Add(new Setter(ToolTipProperty, new Binding("SourceDetails")));
            source.ElementStyle = sourceStyle;
            results.Columns.Add(source);
            results.Columns.Add(new DataGridTextColumn
            {
                Header = "Timestamp", Width = 155, IsReadOnly = true, SortMemberPath = "Timestamp", ElementStyle = cellText,
                Binding = new Binding("Timestamp")
                {
                    ConverterCulture = CultureInfo.CurrentCulture, StringFormat = "{0:g}", TargetNullValue = "—"
                }
            });
            var carColumn = EditColumn("Car", "Car", "Cars", new DataGridLength(1, DataGridLengthUnitType.Star),
                enabledPath: "CanEditCar");
            carColumn.MinWidth = 240;
            results.Columns.Add(carColumn);
            results.Columns.Add(EditColumn("Road surface", "Surface", "Surfaces", 138));
            if (supportsOrientation)
                results.Columns.Add(EditColumn("Orientation", "Direction", "Directions", 112, choiceDisplay));
            results.Columns.Add(EditColumn("Gearbox", "Gearbox", "Gearboxes", 155));
            results.Columns.Add(EditColumn("Driver aids", "Assist", "Assists", 150));
            layout.Children.Add(results);

            void UpdateApply()
            {
                apply.IsEnabled = surface.SelectedIndex > 0 || direction?.SelectedIndex > 0 ||
                    gearbox.SelectedIndex > 0 || assist.SelectedIndex > 0;
            }
            surface.SelectionChanged += (sender, args) => UpdateApply();
            gearbox.SelectionChanged += (sender, args) => UpdateApply();
            assist.SelectionChanged += (sender, args) => UpdateApply();
            if (direction != null)
                direction.SelectionChanged += (sender, args) => UpdateApply();
            int defaultDirectionIndex = defaultOrientation == 0 || defaultOrientation == 1
                ? defaultOrientation.Value + 1 : 0;
            apply.Click += (sender, args) =>
            {
                var surfaceValue = (ResultChoice)surface.SelectedItem;
                var directionValue = direction?.SelectedItem as ResultChoice;
                foreach (var row in this.rows)
                {
                    if (surface.SelectedIndex > 0)
                        row.Surface = row.Surfaces.First(choice => choice.Value == surfaceValue.Value);
                    if (direction?.SelectedIndex > 0)
                        row.Direction = row.Directions.First(choice => choice.Value == directionValue.Value);
                    if (gearbox.SelectedIndex > 0)
                        row.Gearbox = (ResultChoice)gearbox.SelectedItem;
                    if (assist.SelectedIndex > 0)
                        row.Assist = (ResultChoice)assist.SelectedItem;
                }
                surface.SelectedIndex = 0;
                gearbox.SelectedIndex = 0;
                assist.SelectedIndex = 0;
                if (direction != null)
                    direction.SelectedIndex = 0;
            };
            save.Click += SaveChanges;
            SetRows(rows);
            surface.SelectedIndex = 0;
            gearbox.SelectedIndex = 0;
            assist.SelectedIndex = 0;
            if (direction != null)
                direction.SelectedIndex = defaultDirectionIndex;
            layout.Loaded += (sender, args) =>
            {
                if (surface.SelectedIndex < 0)
                    surface.SelectedIndex = 0;
                if (gearbox.SelectedIndex < 0)
                    gearbox.SelectedIndex = 0;
                if (assist.SelectedIndex < 0)
                    assist.SelectedIndex = 0;
                if (direction?.SelectedIndex < 0)
                    direction.SelectedIndex = defaultDirectionIndex;
            };
        }

        private void SetRows(List<SavedResultEdit> loaded)
        {
            if (rows != null)
                foreach (var row in rows)
                    row.PropertyChanged -= RowChanged;
            rows = loaded;
            rowsByAttempt = loaded.ToLookup(row => row.DrivingSettingsIdentity);
            pending.Clear();
            foreach (var row in rows)
                row.PropertyChanged += RowChanged;
            results.ItemsSource = rows;
            UpdateStatus();
        }

        private void RowChanged(object sender, PropertyChangedEventArgs e)
        {
            var row = (SavedResultEdit)sender;
            if (row.DrivingSettingsIdentity != null)
            {
                if (e.PropertyName == nameof(SavedResultEdit.Gearbox))
                    foreach (var copy in rowsByAttempt[row.DrivingSettingsIdentity])
                        copy.Gearbox = row.Gearbox;
                if (e.PropertyName == nameof(SavedResultEdit.Assist))
                    foreach (var copy in rowsByAttempt[row.DrivingSettingsIdentity])
                        copy.Assist = row.Assist;
            }
            if (row.IsChanged)
                pending.Add(row);
            else
                pending.Remove(row);
            UpdateStatus();
        }

        private void UpdateStatus()
        {
            save.IsEnabled = pending.Count > 0;
            status.Text = pending.Count == 0 ? $"{rows.Count} results for this event"
                : $"{pending.Count} of {rows.Count} results will be updated";
        }

        private void SaveChanges(object sender, RoutedEventArgs args)
        {
            var edits = pending.ToList();
            if (edits.Count == 0)
                return;
            try
            {
                if (!SavedEventHistory.SaveMetadata(connectionString, eventId, edits))
                {
                    status.Text = "A result changed. Reopen Saved results to refresh the list.";
                    return;
                }
                HasChanges = true;
                SetRows(SavedEventHistory.ReadForReview(connectionString, eventId));
                status.Text = $"Saved changes to {edits.Count} result{(edits.Count == 1 ? "" : "s")}.";
            }
            catch (SQLiteException ex)
            {
                status.Text = ex.Message;
            }
        }

        private static ComboBox AddBatchSelector(Panel toolbar, string label, ResultChoice[] choices, double width,
            DataTemplate template)
        {
            var field = new StackPanel { Width = width, Margin = new Thickness(0, 0, 10, 4) };
            field.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 4) });
            var selector = new ComboBox { IsSynchronizedWithCurrentItem = false, ItemsSource = choices, ItemTemplate = template };
            AutomationProperties.SetName(selector, "Batch " + label.ToLowerInvariant());
            field.Children.Add(selector);
            toolbar.Children.Add(field);
            return selector;
        }

        private static DataGridTextColumn TextColumn(string header, string path, double width, Style style) =>
            new DataGridTextColumn { Header = header, Width = width, Binding = new Binding(path), IsReadOnly = true, ElementStyle = style };

        private static DataGridTemplateColumn EditColumn(string header, string selectedPath, string optionsPath,
            DataGridLength width, DataTemplate choiceTemplate = null, string enabledPath = null)
        {
            var selector = new FrameworkElementFactory(typeof(ComboBox));
            selector.SetValue(FrameworkElement.MarginProperty, new Thickness(3, 2, 3, 2));
            selector.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            selector.SetValue(ComboBox.IsSynchronizedWithCurrentItemProperty, false);
            selector.SetValue(AutomationProperties.NameProperty, header);
            selector.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(optionsPath));
            selector.SetBinding(ComboBox.SelectedItemProperty,
                new Binding(selectedPath) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            if (choiceTemplate == null)
                selector.SetValue(ItemsControl.DisplayMemberPathProperty, "Label");
            else
                selector.SetValue(ItemsControl.ItemTemplateProperty, choiceTemplate);
            if (enabledPath != null)
                selector.SetBinding(UIElement.IsEnabledProperty, new Binding(enabledPath));
            return new DataGridTemplateColumn
            {
                Header = header, Width = width, MinWidth = 100, IsReadOnly = true,
                CellTemplate = new DataTemplate { VisualTree = selector }
            };
        }

        private static DataTemplate ChoiceTemplate()
        {
            var grid = new FrameworkElementFactory(typeof(Grid));
            grid.SetBinding(AutomationProperties.NameProperty, new Binding("Label"));
            grid.SetBinding(ToolTipProperty, new Binding("Label"));
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding("DisplayText"));
            grid.AppendChild(text);
            var icon = new FrameworkElementFactory(typeof(Image));
            icon.SetValue(WidthProperty, 20d);
            icon.SetValue(HeightProperty, 20d);
            icon.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
            icon.SetBinding(Image.SourceProperty, new Binding("Icon"));
            grid.AppendChild(icon);
            return new DataTemplate { VisualTree = grid };
        }
    }

    internal sealed class ResultChoice
    {
        public int? Value { get; }
        public string Label { get; }
        public string Icon { get; }
        public string DisplayText => Icon == null ? Label : "";

        internal ResultChoice(int? value, string label, string icon = null)
        {
            Value = value;
            Label = label;
            Icon = icon;
        }
    }

    internal sealed class SavedResultEdit : INotifyPropertyChanged
    {
        private static readonly ResultChoice keep = new ResultChoice(null, "Keep current");
        private static readonly ResultChoice unverified = new ResultChoice(null, "Unverified");
        private static readonly ResultChoice dry = new ResultChoice(0, "Dry");
        private static readonly ResultChoice wet = new ResultChoice(1, "Wet");
        private static readonly ResultChoice clockwise = new ResultChoice(0, "Clockwise", "pack://application:,,,/Images/clockwise.png");
        private static readonly ResultChoice anticlockwise = new ResultChoice(1, "Anticlockwise", "pack://application:,,,/Images/anticlockwise.png");
        internal static readonly ResultChoice[] BatchSurfaces = { keep, dry, wet, new ResultChoice(null, "Saved or unverified") };
        internal static readonly ResultChoice[] BatchDirections = { keep, clockwise, anticlockwise, unverified };

        private static readonly ResultChoice unknown = new ResultChoice(-1, "Unknown");
        private static readonly ResultChoice[] gearboxes = new[] { unknown }.Concat(
            Enumerable.Range(0, 4).Select(value => new ResultChoice(value, new DrivingSettings { shift_type = value }.GearboxName))).ToArray();
        private static readonly ResultChoice[] assists = new[] { unknown }.Concat(
            Enumerable.Range(0, 3).Select(value => new ResultChoice(value, new DrivingSettings { driving_mode = value }.AssistName))).ToArray();
        internal static readonly ResultChoice[] BatchGearboxes = new[] { keep }.Concat(gearboxes).ToArray();
        internal static readonly ResultChoice[] BatchAssists = new[] { keep }.Concat(assists).ToArray();

        internal SavedProfileResult Saved { get; }
        internal string DrivingSettingsIdentity { get; }
        internal DrivingSettings DrivingSettings { get; }
        internal long? RecordId { get; }
        public string Profile { get; }
        public string Value { get; }
        public string Source { get; }
        public string SourceDetails { get; }
        public DateTime? Timestamp { get; }
        public IReadOnlyList<SavedCarOption> Cars { get; }
        public IReadOnlyList<ResultChoice> Surfaces { get; }
        public IReadOnlyList<ResultChoice> Directions { get; } = new[] { unverified, clockwise, anticlockwise };
        public IReadOnlyList<ResultChoice> Gearboxes => gearboxes;
        public IReadOnlyList<ResultChoice> Assists => assists;
        public bool CanEditCar => Saved != null && !RecordId.HasValue && !Saved.HasFixedCar;

        private SavedCarOption car, originalCar;
        private ResultChoice surface, originalSurface, direction, originalDirection, gearbox, assist;
        private readonly ResultChoice originalGearbox, originalAssist;

        internal SavedResultEdit(SavedProfileResult saved, IReadOnlyList<SavedCarOption> cars)
            : this(saved, null, saved.ProfileName, saved.FormattedValue, saved.SourceLabel, saved.LocalAttemptTime,
                saved.CarName ?? "Car unknown", saved.Conditions, saved.Orientation, cars,
                saved.DrivingSettings, saved.DrivingSettingsIdentity) { }

        internal SavedResultEdit(SavedProfileResult saved, SavedResultEdit record)
            : this(saved, record.RecordId, saved.ProfileName, saved.FormattedValue, record.Source,
                saved.LocalAttemptTime ?? record.Timestamp, record.Car.Label,
                record.Surface.Value ?? saved.Conditions, record.Direction.Value ?? saved.Orientation,
                drivingSettings: DrivingSettings.WithManualSettings(saved.DrivingSettings,
                    record.DrivingSettings?.shift_type, record.DrivingSettings?.driving_mode),
                drivingSettingsIdentity: record.DrivingSettingsIdentity) { }

        internal SavedResultEdit(SavedProfileResult saved, long? recordId, string profile, string value, string source,
            DateTime? timestamp, string carName, int? conditions, int? orientation, IReadOnlyList<SavedCarOption> cars = null,
            DrivingSettings drivingSettings = null, string drivingSettingsIdentity = null)
        {
            Saved = saved;
            RecordId = recordId;
            DrivingSettingsIdentity = drivingSettingsIdentity;
            DrivingSettings = drivingSettings;
            Profile = profile;
            Value = value;
            Source = source;
            SourceDetails = string.Join(" · ", new[] { source, saved?.SourceLabel, saved?.OriginLabel, saved?.LinkedRanking?.SourceLabel,
                saved?.LinkedRanking?.OriginLabel }
                .Where(label => label != null).Distinct());
            Timestamp = timestamp;
            car = cars?.FirstOrDefault(option => option.VehicleId == saved?.VehicleId) ??
                new SavedCarOption(saved?.VehicleId, carName);
            Cars = cars == null ? new[] { car } : cars.Contains(car) ? cars : cars.Concat(new[] { car }).ToArray();
            var automatic = saved?.Surface != null
                ? new ResultChoice(null, EventWeather.SurfaceName(saved.Surface.Road) + " (saved)")
                : saved?.FinishRoad != null
                    ? new ResultChoice(null, EventWeather.SurfaceName(saved.FinishRoad) + " at finish")
                    : unverified;
            Surfaces = conditions == EventWeather.MixedRoad
                ? new[] { automatic, dry, wet, new ResultChoice(conditions, "Mixed") }
                : new[] { automatic, dry, wet };
            surface = Surfaces.FirstOrDefault(choice => choice.Value == conditions) ?? automatic;
            direction = Directions.FirstOrDefault(choice => choice.Value == orientation) ?? unverified;
            originalCar = car;
            originalSurface = surface;
            originalDirection = direction;
            originalGearbox = gearbox = gearboxes.FirstOrDefault(choice => choice.Value == drivingSettings?.shift_type) ?? unknown;
            originalAssist = assist = assists.FirstOrDefault(choice => choice.Value == drivingSettings?.driving_mode) ?? unknown;
        }

        public SavedCarOption Car { get => car; set => Set(ref car, value, nameof(Car)); }
        public ResultChoice Surface { get => surface; set => Set(ref surface, value, nameof(Surface)); }
        public ResultChoice Direction { get => direction; set => Set(ref direction, value, nameof(Direction)); }
        public ResultChoice Gearbox { get => gearbox; set => Set(ref gearbox, value, nameof(Gearbox)); }
        public ResultChoice Assist { get => assist; set => Set(ref assist, value, nameof(Assist)); }
        internal bool ChangesCar => Car.VehicleId != originalCar.VehicleId;
        internal bool ChangesSurface => Surface.Value != originalSurface.Value;
        internal bool ChangesDirection => Direction.Value != originalDirection.Value;
        internal bool ChangesGearbox => Gearbox.Value != originalGearbox.Value;
        internal bool ChangesAssist => Assist.Value != originalAssist.Value;
        internal bool ChangesDrivingSettings => ChangesGearbox || ChangesAssist;
        internal bool IsChanged => ChangesCar || ChangesSurface || ChangesDirection || ChangesDrivingSettings;

        public event PropertyChangedEventHandler PropertyChanged;

        private void Set<T>(ref T field, T value, string name) where T : class
        {
            if (value == null || ReferenceEquals(value, field))
                return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
