using System;
using System.Data.SQLite;
using System.Globalization;

namespace TDU2_Track_Records
{
    internal static class VehicleCatalogue
    {
        internal static VehicleDetails Read(string connectionString, object vehicleId, bool useSaveOwnership = false)
        {
            const string sql = @"
                SELECT v.*, CAST(v._vehicle_image AS BLOB) AS photo,
                       COALESCE(o.is_owned, v._is_owned) AS ownership_flag
                FROM vehicles v
                LEFT JOIN displayed_vehicle_ownership o ON @UseSaveOwnership=1 AND o.id=v.id
                WHERE v.id=@Id;";
            using (var connection = new SQLiteConnection(connectionString))
            using (var command = new SQLiteCommand(sql, connection))
            {
                connection.Open();
                command.Parameters.AddWithValue("@Id", vehicleId);
                command.Parameters.AddWithValue("@UseSaveOwnership", useSaveOwnership ? 1 : 0);
                using (var reader = command.ExecuteReader())
                    return reader.Read() ? ReadDetails(reader) : null;
            }
        }

        private static VehicleDetails ReadDetails(SQLiteDataReader row)
        {
            return new VehicleDetails
            {
                id = Convert.ToInt32(row["id"], CultureInfo.InvariantCulture),
                VehicleName = row["_vehicle_name"].ToString(),
                VehicleBrand = row["_brand_name"].ToString(),
                VehicleModel = row["_modelfull_name"].ToString(),
                VehicleImage = row["photo"] as byte[],
                VehicleCategory = row["_vehiclecategory_name"].ToString(),
                VehicleLevel = row["_upgrade_level"].ToString(),
                StatAcc = row["_stat_acc"].ToString(),
                StatSpeed = row["_stat_speed"].ToString(),
                StatBrake = row["_stat_break"].ToString(),
                Difficulty = row["_difficulty"].ToString(),
                CanPaint = ReadFlag(row["_vehicle_can_paint"]),
                CanSticker = ReadFlag(row["_vehicle_can_sticker"]),
                CanUpgrade = ReadFlag(row["_vehicle_can_upgrade"]),
                EnginePosition = row["_engine_position_name"].ToString(),
                DriveName = row["_drive_name"].ToString(),
                Length = row["_length"] + "mm",
                Width = row["_width"] + "mm",
                VehicleFrontTires = row["_tires_front"] == DBNull.Value ? "N/A" : row["_tires_front"].ToString(),
                VehicleRearTires = row["_tires_rear"] == DBNull.Value ? "N/A" : row["_tires_rear"].ToString(),
                BrakesCharacteristicsFront = row["_brakes_characteristics_front"] + " " + row["_brakes_dim_front"] + "mm",
                BrakesCharacteristicsRear = row["_brakes_characteristics_rear"] + " " + row["_brakes_dim_rear"] + "mm",
                Displacement = row["_displacement"].ToString(),
                EngineTypeName = row["_engine_type_name"].ToString(),
                TorqueNm = row["_torque_nm"].ToString(),
                TorqueRpm = row["_torque_rpm"].ToString(),
                PowerBhp = row["_power_bhp"].ToString(),
                PowerRpm = row["_power_rpm"].ToString(),
                NbGears = row["_nb_gears"] + " Gears",
                GearboxName = row["_gearbox_name"].ToString(),
                MaxTheoreticalSpeed = row["_max_theorical_speed"].ToString(),
                VehicleTopSpeed = row["_max_theorical_speed"].ToString(),
                Acceleration0To100Kph = row["_acceleration_0_100_kph"].ToString(),
                Acceleration0To60Mph = row["_acceleration_0_60_mph"].ToString(),
                Braking100To0 = row["_braking_100_0"].ToString(),
                Mass = row["_mass"].ToString(),
                PowerWeightRatio = row["_masspower_ratio"].ToString(),
                DealershipNameInIbiza = row["_dealership_name_in_ibiza"].ToString(),
                DealershipNameInHawaii = row["_dealership_name_in_hawaii"].ToString(),
                VehiclePrice = row["_price"].ToString(),
                IsOwned = ReadFlag(row["ownership_flag"]),
                IsPurchasable = ReadFlag(row["_is_purchasable"]),
                IsReward = ReadFlag(row["_is_reward"]),
                HouseStoredNameIbiza = row["_house_name_in_ibiza"].ToString(),
                HouseStoredNameHawaii = row["_house_name_in_hawaii"].ToString(),
                VehicleUpgradeLevel = row["_upgrade_level"].ToString()
            };
        }

        private static bool ReadFlag(object value)
        {
            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (bool.TryParse(text, out bool flag))
                return flag;
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) && number != 0;
        }
    }
}
