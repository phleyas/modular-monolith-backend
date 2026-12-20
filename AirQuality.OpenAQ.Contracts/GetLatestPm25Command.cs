using FastEndpoints;

namespace AirQuality.OpenAQ.Contracts
{
    public class GetLatestPm25Command : ICommand<List<MapPointDTO>>
    {
    }
}
