using FastEndpoints;

namespace AirQuality.OpenAQ.Contracts
{
    public class GetHourlyMeasurementsBySensorIdCommand : ICommand<List<HourlyMeasurementDTO>>
    {
        public int SensorId;
        public int Hours;
        public DateTime? To;
    }
}
