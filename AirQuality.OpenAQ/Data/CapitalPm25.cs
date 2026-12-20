namespace AirQuality.OpenAQ.Data
{
    internal class CapitalPm25
    {
        public string Name { get; set; } = "";
        public string Country { get; set; } = "";
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public double Value { get; set; }
        public DateTime FetchedAt { get; set; }
    }
}
