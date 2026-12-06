using AirQuality.OpenAQ.Contracts;
using FastEndpoints;

namespace AirQuality.Api.Endpoints
{
    public class GetMeasurements : Endpoint<MeasurementsRequest, MeasurementsResponse>
    {
        public override void Configure()
        {
            Get("/measurements");
            AllowAnonymous();
        }

        public override async Task HandleAsync(MeasurementsRequest req, CancellationToken ct)
        {
            if (req.SensorId is null)
            {
                AddError("sensorId is required");
                ThrowIfAnyErrors();
                return;
            }

            if (req.Hours is < 1 or > 72)
            {
                AddError("hours must be between 1 and 72");
                ThrowIfAnyErrors();
                return;
            }

            var measurements = await new GetHourlyMeasurementsBySensorIdCommand()
            {
                SensorId = req.SensorId.Value,
                Hours = req.Hours,
                To = req.To
            }.ExecuteAsync(ct);

            await Send.OkAsync(new MeasurementsResponse() { Measurements = measurements }, ct);
        }
    }
}
