using AirQuality.OpenAQ.Contracts;
using FastEndpoints;

namespace AirQuality.Api.Endpoints
{
    public class MapResponse
    {
        public List<MapPointDTO> Points { get; set; } = [];
    }

    public class GetMap : EndpointWithoutRequest<MapResponse>
    {
        public override void Configure()
        {
            Get("/map");
            AllowAnonymous();
        }

        public override async Task HandleAsync(CancellationToken ct)
        {
            var results = await new GetLatestPm25Command().ExecuteAsync(ct);
            await Send.OkAsync(new MapResponse { Points = results }, ct);
        }
    }
}
