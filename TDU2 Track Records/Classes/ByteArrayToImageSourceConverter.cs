using System;
using System.Data;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace TDU2_Track_Records.Classes
{
    public class ByteArrayToImageSourceConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is DataRowView vehicle)
            {
                if (long.TryParse(vehicle["id"].ToString(), out long id) &&
                    ReadVehiclePhoto(id) is BitmapImage photo)
                    return photo;

                value = vehicle["_vehicle_image"];
            }

            return DecodePhoto(value as byte[]);
        }

        internal static BitmapImage DecodePhoto(byte[] imageBytes, int pixelWidth = 0)
        {
            if (imageBytes == null || imageBytes.Length == 0)
                return null;

            try
            {
                using (var stream = new MemoryStream(imageBytes))
                    return DecodePhoto(stream, pixelWidth);
            }
            catch (Exception ex) when (ex is IOException || ex is NotSupportedException || ex is FileFormatException)
            {
                return null;
            }
        }

        private static BitmapImage DecodePhoto(Stream stream, int pixelWidth)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = pixelWidth;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }

        internal static BitmapImage LoadCataloguePhoto(long id, byte[] storedPhoto, string placeholder, int pixelWidth = 0)
        {
            return ReadVehiclePhoto(id) ?? DecodePhoto(storedPhoto, pixelWidth) ??
                new BitmapImage(new Uri(placeholder, UriKind.Absolute));
        }

        internal static BitmapImage ReadVehiclePhoto(long id, int pixelWidth = 1024)
        {
            string folder = Path.GetDirectoryName(typeof(ByteArrayToImageSourceConverter).Assembly.Location);
            string file = Path.Combine(folder, "VehiclePhotos",
                id.ToString(CultureInfo.InvariantCulture) + ".png");
            if (!File.Exists(file))
                return null;
            try
            {
                using (var stream = File.OpenRead(file))
                    return DecodePhoto(stream, pixelWidth);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is NotSupportedException || ex is FileFormatException)
            {
                return null;
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
