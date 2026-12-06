using System.Text.Json.Serialization;

namespace AirQuality.OpenAQ.Contracts
{
    public class HourlyMeasurementDTO
    {
        [JsonPropertyName("value")]
        public double? Value { get; set; }

        [JsonPropertyName("parameter")]
        public ParameterDTO? Parameter { get; set; }

        [JsonPropertyName("period")]
        public PeriodDTO? Period { get; set; }
    }

    public class PeriodDTO
    {
        [JsonPropertyName("label")]
        public string? Label { get; set; }

        [JsonPropertyName("interval")]
        public string? Interval { get; set; }

        [JsonPropertyName("datetimeFrom")]
        public DateDTO? DatetimeFrom { get; set; }

        [JsonPropertyName("datetimeTo")]
        public DateDTO? DatetimeTo { get; set; }
    }
}
