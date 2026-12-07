using AirQuality.Geocoding.Contracts;
using AirQuality.OpenAQ.Contracts;
using FastEndpoints;
using System.Globalization;


namespace AirQuality.Api.Endpoints
{
    public class GetLocations : Endpoint<LocationsRequest, LocationsResponse>
    {
        public override void Configure()
        {
            Get("/locations");
            AllowAnonymous();
        }

        public override async Task HandleAsync(LocationsRequest req, CancellationToken ct)
        {
            var validation = new LocationsRequestValidation();
            var validationResult = await validation.ValidateAsync(req, ct);

            if (!validationResult.IsValid)
            {
                foreach (var error in validationResult.Errors)
                {
                    AddError(error.ErrorMessage);
                }
                ThrowIfAnyErrors();
                return;
            }

            var geo = await new GetCoordinatesByLocationCommand() { City = req.CityPurged!, Country = req.CountryPurged! }.ExecuteAsync(ct);
            if (geo is null)
            {
                await Send.NotFoundAsync(ct);
                return;
            }

            await PublishAsync(new UpdateGeoCodingInfoEvent()
            {
                City = req.CityPurged,
                Country = req.CountryPurged,
                GeoLocation = geo
            });

            if (!double.TryParse(geo.Lat, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
             !double.TryParse(geo.Lon, NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
            {
                AddError("Could not parse Coordinates");
                ThrowIfAnyErrors();
                return;
            }

            var locations = await new GetLocationsByCoordinatesCommand() { latitude = lat, longuitude = lon, radius = 10000, limit = 10, name = geo.Name }.ExecuteAsync(ct);

            if (locations is null || locations.Count == 0)
            {
                await Send.NotFoundAsync(ct);
                return;
            }
            await PublishAsync(new UpdateLocationsEvent()
            {
                Locations = locations
            }, cancellation: ct);

            await Send.OkAsync(new LocationsResponse() { Locations = locations }, ct);
        }
    }
}
