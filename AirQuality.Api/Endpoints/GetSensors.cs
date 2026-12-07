using AirQuality.OpenAQ.Contracts;
using FastEndpoints;

namespace AirQuality.Api.Endpoints
{
    public class GetSensors : Endpoint<SensorsRequest, SensorsResponse>
    {
        public override void Configure()
        {
            Get("/sensors");
            AllowAnonymous();
        }
        public override async Task HandleAsync(SensorsRequest req, CancellationToken ct)
        {
            if (req.LocationId is null)
            {
                AddError("location is required");
                ThrowIfAnyErrors();
                return;
            }

            var sensors = await new GetSensorsByLocationIdCommand() { locationId = req.LocationId.Value }.ExecuteAsync(ct);

            if (sensors is null || sensors.Count == 0)
            {
                await Send.NotFoundAsync(ct);
                return;
            }

            await PublishAsync(new UpdateSensorsEvent()
            {
                Sensors = sensors,
                LocationId = req.LocationId.Value
            }, cancellation: ct);

            await Send.OkAsync(new SensorsResponse() { Sensors = sensors }, ct);
        }
    }
}
