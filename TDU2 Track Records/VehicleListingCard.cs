using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TDU2_Track_Records
{
    internal static class VehicleListingCard
    {
        internal static int ColumnCount(double width)
        {
            const double minimumCardWidth = 280;
            const int maximumColumns = 3;
            return width > 0
                ? Math.Max(1, Math.Min(maximumColumns, (int)(width / minimumCardWidth)))
                : maximumColumns;
        }

        internal static Border Create(string vehicleName, string vehicleClass, ImageSource photo, object specsTag,
            string photoBadge, IReadOnlyList<(string Label, string Value)> metrics, RoutedEventHandler showSpecs,
            FrameworkElement footer = null)
        {
            var layout = new StackPanel();
            layout.Children.Add(CreateHeader(vehicleName, vehicleClass));
            layout.Children.Add(CreatePhoto(vehicleName, photo, specsTag, photoBadge, showSpecs));
            layout.Children.Add(CreateMetrics(metrics));
            if (footer != null)
                layout.Children.Add(footer);

            return new Border
            {
                Margin = new Thickness(6),
                Background = new SolidColorBrush(Color.FromRgb(26, 28, 32)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(59, 62, 69)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Child = layout
            };
        }

        private static Grid CreateHeader(string vehicleName, string vehicleClass)
        {
            var header = new Grid { Background = new SolidColorBrush(Color.FromRgb(37, 39, 44)) };
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new TextBlock
            {
                Text = vehicleName.ToUpperInvariant(),
                Foreground = Brushes.White,
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12, 8, 8, 8)
            });
            var classBadge = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(229, 37, 33)),
                Margin = new Thickness(5),
                Padding = new Thickness(8, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = vehicleClass, Foreground = Brushes.White, FontWeight = FontWeights.Bold }
            };
            Grid.SetColumn(classBadge, 1);
            header.Children.Add(classBadge);
            return header;
        }

        private static Grid CreatePhoto(string vehicleName, ImageSource photo, object specsTag, string badge,
            RoutedEventHandler showSpecs)
        {
            var surface = new PhotoSurface
            {
                Background = Brushes.Black,
                Margin = new Thickness(10, 8, 10, 0),
                ClipToBounds = true
            };
            surface.Children.Add(VehicleImagePreview.CreateButton(photo, vehicleName));
            if (!string.IsNullOrEmpty(badge))
            {
                surface.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(230, 12, 14, 18)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(229, 37, 33)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(8),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    IsHitTestVisible = false,
                    Child = new TextBlock { Text = badge, Foreground = new SolidColorBrush(Color.FromRgb(255, 180, 170)), FontWeight = FontWeights.Bold }
                });
            }
            surface.Children.Add(CreateSpecsButton(vehicleName, specsTag, showSpecs));
            return surface;
        }

        private sealed class PhotoSurface : Grid
        {
            protected override Size MeasureOverride(Size constraint)
            {
                // Size the photo from the column width during measure so scrolling cannot trigger a second layout pass.
                double height = double.IsInfinity(constraint.Width)
                    ? 180
                    : Math.Max(180, Math.Min(440, constraint.Width * 9 / 16));
                Size content = base.MeasureOverride(new Size(constraint.Width, height));
                return new Size(content.Width, height);
            }
        }

        private static Button CreateSpecsButton(string vehicleName, object specsTag, RoutedEventHandler showSpecs)
        {
            var button = new Button
            {
                Tag = specsTag,
                ToolTip = "View specs",
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8),
                Padding = new Thickness(7),
                Cursor = Cursors.Hand,
                Content = new Path
                {
                    Data = Geometry.Parse("M2,1 H14 V17 H2 Z M5,5 H11 M5,9 H11 M5,13 H9"),
                    Stroke = Brushes.White, StrokeThickness = 1.5,
                    Width = 16, Height = 18, Stretch = Stretch.Uniform
                }
            };
            button.SetResourceReference(FrameworkElement.StyleProperty, "AppScopedButtonStyle");
            AutomationProperties.SetName(button, "View specs for " + vehicleName);
            button.Click += showSpecs;
            return button;
        }

        private static Grid CreateMetrics(IReadOnlyList<(string Label, string Value)> metrics)
        {
            var strip = new Grid { Margin = new Thickness(10, 8, 10, 8), Background = new SolidColorBrush(Color.FromRgb(12, 14, 18)) };
            for (int column = 0; column < metrics.Count; column++)
            {
                strip.ColumnDefinitions.Add(new ColumnDefinition());
                var cell = new Border
                {
                    BorderBrush = new SolidColorBrush(Color.FromRgb(59, 62, 69)),
                    BorderThickness = new Thickness(column == 0 ? 0 : 1, 0, 0, 0),
                    Padding = new Thickness(4, 6, 4, 6),
                    Child = new StackPanel
                    {
                        Children =
                        {
                            new TextBlock
                            {
                                Text = metrics[column].Label, Foreground = new SolidColorBrush(Color.FromRgb(170, 174, 183)),
                                FontSize = 10, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap
                            },
                            new TextBlock
                            {
                                Text = metrics[column].Value, Foreground = Brushes.White,
                                FontSize = 14, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center,
                                TextWrapping = TextWrapping.Wrap
                            }
                        }
                    }
                };
                Grid.SetColumn(cell, column);
                strip.Children.Add(cell);
            }
            return strip;
        }
    }
}
