using AirQuality.OpenAQ.Contracts;
using System.Globalization;
using System.Text.Json;

namespace AirQuality.OpenAQ
{
    // Backup source for when OpenAQ is down or has no stations nearby.
    // Open-Meteo is a model grid, not stations, so locations and sensors get synthetic negative ids
    // that encode the 0.1° grid cell (and the parameter); they never collide with OpenAQ's positive ids in the database.
    internal class OpenMeteoService
    {
        private const int LatCells = 1801; // -90..90 in 0.1° steps
        private const int LonCells = 3601; // -180..180 in 0.1° steps
        private const int ParamSlots = 8;

        // Ids and names match OpenAQ's parameters so the frontend and the Parameters table treat them the same.
        private static readonly (string Key, int Id, string Name, string DisplayName)[] Parameters =
        [
            ("pm10", 1, "pm10", "PM10"),
            ("pm2_5", 2, "pm25", "PM2.5"),
            ("ozone", 3, "o3", "O₃ mass"),
            ("nitrogen_dioxide", 5, "no2", "NO₂ mass"),
            ("sulphur_dioxide", 6, "so2", "SO₂ mass"),
            ("carbon_monoxide", 4, "co", "CO mass"),
        ];

        private readonly HttpClient _httpClient;

        public OpenMeteoService(HttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        public static bool IsOpenMeteoId(int id) => id < 0;

        public static LocationDTO GetLocation(double latitude, double longitude, string? placeName = null)
        {
            var id = LocationId(latitude, longitude);
            var (lat, lon) = DecodeLocation(id)!.Value;
            return new LocationDTO
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(placeName) ? $"{Fmt(lat)}, {Fmt(lon)}" : placeName,
                Locality = "",
                Timezone = "UTC",
                Provider = new IdNameDTO { Name = "Open-Meteo" },
                IsMonitor = false,
                Coordinates = new CoordinatesDTO { Latitude = lat, Longitude = lon },
                LastUpdate = DateTime.UtcNow,
                // The model has a value for the current hour, which is what the "Last measurement" column shows.
                DatetimeLast = CurrentHour(),
                // No LastUpdate, so the sensor cache treats these as stale and fetches current values on selection.
                Sensors = Parameters.Select((_, i) => Sensor(id, i)).ToList(),
            };
        }

        private static DateDTO CurrentHour()
        {
            var now = DateTime.UtcNow;
            var hour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);
            return new DateDTO { Utc = hour, Local = hour };
        }

        public async Task<List<SensorDTO>> GetSensorsAsync(int locationId, CancellationToken ct)
        {
            if (DecodeLocation(locationId) is not var (lat, lon))
                return [];

            var keys = string.Join(',', Parameters.Select(p => p.Key));
            var root = await GetAsync($"air-quality?latitude={Fmt(lat)}&longitude={Fmt(lon)}&current={keys}&timezone=GMT", ct);
            var current = root.GetProperty("current");
            var time = ParseTime(current.GetProperty("time").GetString()!);

            return Parameters.Select((p, i) =>
            {
                var sensor = Sensor(locationId, i);
                sensor.Latest = new LatestDTO
                {
                    Value = Number(current, p.Key),
                    Datetime = new DateDTO { Utc = time },
                    Coordinates = new CoordinatesDTO { Latitude = lat, Longitude = lon },
                };
                sensor.LastUpdate = DateTime.UtcNow;
                return sensor;
            }).ToList();
        }

        // One request for many points; Open-Meteo answers with an array in request order (a bare object for a single point).
        public async Task<List<double?>> GetCurrentPm25Async(IReadOnlyList<(double Lat, double Lon)> points, CancellationToken ct)
        {
            if (points.Count == 0)
                return [];
            var lats = string.Join(',', points.Select(p => Fmt(p.Lat)));
            var lons = string.Join(',', points.Select(p => Fmt(p.Lon)));
            var root = await GetAsync($"air-quality?latitude={lats}&longitude={lons}&current=pm2_5&timezone=GMT", ct);
            var items = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToList() : [root];
            return items.Select(i => Number(i.GetProperty("current"), "pm2_5")).ToList();
        }

        private static SensorDTO Sensor(int locationId, int i) => new()
        {
            Id = SensorId(locationId, i),
            LocationId = locationId,
            Name = $"{Parameters[i].Name} µg/m³",
            Parameter = Parameter(i),
        };

        public async Task<List<HourlyMeasurementDTO>> GetHourlyMeasurementsAsync(int sensorId, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
        {
            if (DecodeSensor(sensorId) is not var (locationId, p) || DecodeLocation(locationId) is not var (lat, lon))
                return [];

            var key = Parameters[p].Key;
            var root = await GetAsync(
                $"air-quality?latitude={Fmt(lat)}&longitude={Fmt(lon)}&hourly={key}&timezone=GMT" +
                $"&start_hour={fromUtc.ToUniversalTime():yyyy-MM-ddTHH}:00&end_hour={toUtc.ToUniversalTime():yyyy-MM-ddTHH}:00", ct);
            var hourly = root.GetProperty("hourly");
            var times = hourly.GetProperty("time").EnumerateArray().ToList();
            var values = hourly.GetProperty(key).EnumerateArray().ToList();

            var result = new List<HourlyMeasurementDTO>();
            for (var i = 0; i < times.Count && i < values.Count; i++)
            {
                if (values[i].ValueKind != JsonValueKind.Number)
                    continue;
                var t = ParseTime(times[i].GetString()!);
                result.Add(new HourlyMeasurementDTO
                {
                    Value = values[i].GetDouble(),
                    Parameter = Parameter(p),
                    Period = new PeriodDTO
                    {
                        Label = "1hour",
                        Interval = "01:00:00",
                        DatetimeFrom = new DateDTO { Utc = t.AddHours(-1) },
                        DatetimeTo = new DateDTO { Utc = t },
                    },
                });
            }
            return result;
        }

        internal static int LocationId(double latitude, double longitude)
        {
            var latIdx = (int)Math.Round((Math.Clamp(latitude, -90, 90) + 90) * 10);
            var lonIdx = (int)Math.Round((Math.Clamp(longitude, -180, 180) + 180) * 10);
            return -(1 + latIdx * LonCells + lonIdx);
        }

        internal static (double Lat, double Lon)? DecodeLocation(int locationId)
        {
            var n = -(long)locationId - 1;
            if (n < 0 || n >= (long)LatCells * LonCells)
                return null;
            return (Math.Round(n / LonCells / 10.0 - 90, 1), Math.Round(n % LonCells / 10.0 - 180, 1));
        }

        internal static int SensorId(int locationId, int parameterIndex) => -(-locationId * ParamSlots + parameterIndex);

        internal static (int LocationId, int ParameterIndex)? DecodeSensor(int sensorId)
        {
            if (sensorId >= 0)
                return null;
            var n = -(long)sensorId;
            var p = (int)(n % ParamSlots);
            return p < Parameters.Length ? (-(int)(n / ParamSlots), p) : null;
        }

        private static ParameterDTO Parameter(int i) => new()
        {
            Id = Parameters[i].Id,
            Name = Parameters[i].Name,
            Units = "µg/m³",
            DisplayName = Parameters[i].DisplayName,
        };

        private async Task<JsonElement> GetAsync(string url, CancellationToken ct)
        {
            using var response = await _httpClient.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return doc.RootElement.Clone();
        }

        private static string Fmt(double v) => v.ToString(CultureInfo.InvariantCulture);

        private static double? Number(JsonElement obj, string key) =>
            obj.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

        private static DateTime ParseTime(string s) =>
            DateTime.ParseExact(s, "yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    }
}
