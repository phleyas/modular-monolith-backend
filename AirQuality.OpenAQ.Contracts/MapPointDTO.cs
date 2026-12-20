namespace AirQuality.OpenAQ.Contracts
{
    public class MapPointDTO
    {
        public string Name { get; set; } = "";
        public string Country { get; set; } = "";
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public double Value { get; set; }
    }
}
