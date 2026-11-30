using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data.SQLite;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using TDU2_Track_Records.Classes;

namespace TDU2_Track_Records
{
    internal sealed class DealershipStock
    {
        internal const string CasinoLocation = "(Name = 'Casino' COLLATE NOCASE OR Island = 'Casino')";

        private readonly string connectionString;
        private readonly string searchSql;
        private readonly Dictionary<int, Task<ImageSource>> thumbnails = new Dictionary<int, Task<ImageSource>>();
        private readonly SemaphoreSlim thumbnailWorkers = new SemaphoreSlim(2);
        internal IReadOnlyList<string> SlotColumns { get; }

        internal DealershipStock(string connectionString)
        {
            this.connectionString = connectionString;
            using (var connection = new SQLiteConnection(connectionString))
            using (var command = new SQLiteCommand("SELECT * FROM dealerships LIMIT 0", connection))
            {
                connection.Open();
                using (var reader = command.ExecuteReader())
                {
                    SlotColumns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName)
                        .Where(name => Regex.IsMatch(name, @"\ASlot[1-9][0-9]*_VehicleId\z")).ToArray();
                }
            }

            string sources = string.Join(" UNION ALL ", SlotColumns.Select(slot =>
                $"SELECT Island, Name, {slot} AS VehicleId FROM dealerships WHERE {slot} IS NOT NULL AND {slot} <> ''"));
            searchSql = $@"
                WITH stock AS ({sources}), locations AS (
                    SELECT DISTINCT CASE WHEN {CasinoLocation} THEN 'Casino' ELSE Island END AS Island,
                        CASE WHEN {CasinoLocation} THEN 'Casino' ELSE Name END AS Name,
                        CAST(VehicleId AS INTEGER) AS VehicleId
                    FROM stock WHERE Island IN ('Ibiza', 'Hawaii', 'Casino') AND TRIM(Name) <> ''
                )
                SELECT v.id, v._vehicle_name, v._vehiclecategory_name, v._price, l.Name, l.Island
                FROM locations l JOIN vehicles v ON v.id = l.VehicleId
                WHERE INSTR(LOWER(v._vehicle_name), LOWER(@Search)) > 0
                   OR INSTR(LOWER(v._brand_name), LOWER(@Search)) > 0
                   OR INSTR(LOWER(v._modelfull_name), LOWER(@Search)) > 0
                ORDER BY v._vehicle_name COLLATE NOCASE, l.Island, l.Name COLLATE NOCASE;";
        }

        internal List<DealershipSearchResult> Search(string search)
        {
            var results = new List<DealershipSearchResult>();
            if (SlotColumns.Count == 0)
                return results;

            using (var connection = new SQLiteConnection(connectionString))
            using (var command = new SQLiteCommand(searchSql, connection))
            {
                connection.Open();
                command.Parameters.AddWithValue("@Search", search);
                using (var reader = command.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        results.Add(new DealershipSearchResult
                        {
                            VehicleId = Convert.ToInt32(reader["id"]),
                            CarName = reader["_vehicle_name"].ToString(),
                            VehicleClass = reader["_vehiclecategory_name"].ToString(),
                            Price = decimal.TryParse(reader["_price"].ToString(), out decimal price) ? "$" + price.ToString("N0") : "—",
                            DealerName = reader["Name"].ToString(),
                            Island = reader["Island"].ToString()
                        });
                    }
                }
            }
            return results;
        }

        internal Task<ImageSource> LoadThumbnailAsync(int id)
        {
            lock (thumbnails)
            {
                if (!thumbnails.TryGetValue(id, out var thumbnail))
                    thumbnails[id] = thumbnail = DecodeThumbnailAsync(id);
                return thumbnail;
            }
        }

        private async Task<ImageSource> DecodeThumbnailAsync(int id)
        {
            await thumbnailWorkers.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(() => LoadPhoto(id, 192)).ConfigureAwait(false);
            }
            finally
            {
                thumbnailWorkers.Release();
            }
        }

        internal ImageSource LoadPhoto(int id, int pixelWidth = 0)
        {
            var customPhoto = ByteArrayToImageSourceConverter.ReadVehiclePhoto(id, pixelWidth == 0 ? 1024 : pixelWidth);
            if (customPhoto != null)
                return customPhoto;

            const string sql = "SELECT CAST(_vehicle_image AS BLOB) FROM vehicles WHERE id=@Id;";
            using (var connection = new SQLiteConnection(connectionString))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                command.Parameters.AddWithValue("@Id", id);
                return ByteArrayToImageSourceConverter.DecodePhoto(command.ExecuteScalar() as byte[], pixelWidth);
            }
        }
    }

    internal sealed class DealershipSearchResult : INotifyPropertyChanged
    {
        private ImageSource thumbnail;
        public event PropertyChangedEventHandler PropertyChanged;
        public int VehicleId { get; set; }
        public ImageSource Thumbnail
        {
            get => thumbnail;
            set
            {
                if (ReferenceEquals(thumbnail, value))
                    return;
                thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            }
        }
        public string CarName { get; set; }
        public string VehicleClass { get; set; }
        public string Price { get; set; }
        public string DealerName { get; set; }
        public string Island { get; set; }
    }
}
