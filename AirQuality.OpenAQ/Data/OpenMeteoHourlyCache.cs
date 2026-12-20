namespace AirQuality.OpenAQ.Data
{
    // One cached Open-Meteo hourly response, keyed by sensor and hour range; Json is the serialized List<HourlyMeasurementDTO>.
    internal class OpenMeteoHourlyCache
    {
        public string Key { get; set; } = "";
        public string Json { get; set; } = "";
        public DateTime FetchedAt { get; set; }
    }
}
