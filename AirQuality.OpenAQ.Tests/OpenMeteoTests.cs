using System.Net;
using System.Text;
using AirQuality.OpenAQ.Contracts;
using AirQuality.OpenAQ.Data;
using AirQuality.OpenAQ.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AirQuality.OpenAQ.Tests;

public class OpenMeteoTests
{
    private const string CurrentJson = """
        {"current":{"time":"2026-12-07T22:00","pm10":27.6,"pm2_5":23.2,"ozone":3.0,"nitrogen_dioxide":56.4,"sulphur_dioxide":9.3,"carbon_monoxide":null}}
        """;

    private const string HourlyJson = """
        {"hourly":{"time":["2026-12-07T20:00","2026-12-07T21:00","2026-12-07T22:00"],"pm10":[29.3,null,27.6]}}
        """;

    [Theory]
    [InlineData(50.94, 6.96)]
    [InlineData(-90, -180)]
    [InlineData(90, 180)]
    [InlineData(-33.87, 151.21)]
    public void Location_and_sensor_ids_round_trip(double lat, double lon)
    {
        var id = OpenMeteoService.LocationId(lat, lon);
        Assert.True(OpenMeteoService.IsOpenMeteoId(id));

        var decoded = OpenMeteoService.DecodeLocation(id)!.Value;
        Assert.Equal(Math.Round(lat, 1), decoded.Lat, 6);
        Assert.Equal(Math.Round(lon, 1), decoded.Lon, 6);

        var sensorId = OpenMeteoService.SensorId(id, 5);
        Assert.True(OpenMeteoService.IsOpenMeteoId(sensorId));
        Assert.Equal((id, 5), OpenMeteoService.DecodeSensor(sensorId));
    }

    [Fact]
    public void Positive_ids_are_not_open_meteo()
    {
        Assert.False(OpenMeteoService.IsOpenMeteoId(42));
        Assert.Null(OpenMeteoService.DecodeLocation(42));
        Assert.Null(OpenMeteoService.DecodeSensor(42));
    }

    [Fact]
    public void Location_is_named_after_the_searched_place()
    {
        Assert.Equal("Köln", OpenMeteoService.GetLocation(50.94, 6.96, "Köln").Name);
        Assert.Equal("50.9, 7", OpenMeteoService.GetLocation(50.94, 6.96).Name);
        Assert.Equal(6, OpenMeteoService.GetLocation(50.94, 6.96).Sensors!.Count);
    }

    [Fact]
    public async Task Sensors_map_current_values_to_openaq_parameters()
    {
        var locationId = OpenMeteoService.LocationId(50.94, 6.96);
        var sensors = await Service(CurrentJson).GetSensorsAsync(locationId, default);

        Assert.Equal(["pm10", "pm25", "o3", "no2", "so2", "co"], sensors.Select(s => s.Parameter!.Name));
        Assert.All(sensors, s => Assert.Equal(locationId, s.LocationId));
        Assert.Equal(23.2, sensors[1].Latest!.Value);
        Assert.Null(sensors[5].Latest!.Value);
        Assert.Equal(new DateTime(2026, 12, 7, 22, 0, 0, DateTimeKind.Utc), sensors[0].Latest!.Datetime!.Utc);
    }

    [Fact]
    public async Task Hourly_measurements_skip_missing_values()
    {
        var sensorId = OpenMeteoService.SensorId(OpenMeteoService.LocationId(50.94, 6.96), 0);
        var measurements = await Service(HourlyJson).GetHourlyMeasurementsAsync(sensorId, DateTime.UtcNow.AddHours(-3), DateTime.UtcNow, default);

        Assert.Equal([29.3, 27.6], measurements.Select(m => m.Value!.Value));
        Assert.Equal(new DateTime(2026, 12, 7, 20, 0, 0, DateTimeKind.Utc), measurements[0].Period!.DatetimeTo!.Utc);
    }

    [Fact]
    public async Task Locations_aggregate_openaq_and_open_meteo()
    {
        var openAQ = new FakeOpenAQ { Locations = [new LocationDTO { Id = 7, Name = "Station" }] };
        var result = await Handler(Db(), openAQ).ExecuteAsync(Command(), default);

        Assert.Equal([7, OpenMeteoService.LocationId(50.94, 6.96)], result.Select(l => l.Id));
        Assert.Equal("Köln", result[1].Name);
    }

    [Fact]
    public async Task Locations_still_return_open_meteo_when_openaq_is_down()
    {
        var result = await Handler(Db(), new FakeOpenAQ { Fail = true }).ExecuteAsync(Command(), default);

        Assert.Equal([OpenMeteoService.LocationId(50.94, 6.96)], result.Select(l => l.Id));
    }

    [Fact]
    public async Task Saved_open_meteo_location_does_not_mask_openaq_or_duplicate()
    {
        var db = Db();
        await SaveLocation(db, OpenMeteoService.GetLocation(50.94, 6.96, "Köln"));

        var openAQ = new FakeOpenAQ { Locations = [new LocationDTO { Id = 7 }] };
        var result = await Handler(db, openAQ).ExecuteAsync(Command(), default);

        Assert.Equal([7, OpenMeteoService.LocationId(50.94, 6.96)], result.Select(l => l.Id));
    }

    [Fact]
    public async Task Open_meteo_location_and_sensors_are_saved_and_read_back()
    {
        var db = Db();
        var location = OpenMeteoService.GetLocation(50.94, 6.96, "Köln");
        await SaveLocation(db, location);

        var sensors = await Service(CurrentJson).GetSensorsAsync(location.Id, default);
        var sensorRepo = new SensorRepository(db);
        await sensorRepo.UpdateSensorsAsync(sensors);
        await sensorRepo.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var saved = await new LocationsRepository(db).GetLocationByIdAsync(location.Id);
        Assert.Equal("Köln", saved!.Name);

        // Served from the database: the HTTP stub would fail if Open-Meteo were called.
        var handler = new GetSensorsByLocationIdHandler(new FakeOpenAQ { Fail = true }, new SensorRepository(db), Service(null));
        var fromDb = await handler.ExecuteAsync(new GetSensorsByLocationIdCommand { locationId = location.Id }, default);
        Assert.Equal(6, fromDb.Count);
        Assert.Equal(23.2, fromDb.Single(s => s.Parameter!.Name == "pm25").Latest!.Value);
    }

    [Fact]
    public async Task Location_with_sensors_saved_only_via_sensor_repository_updates_without_duplicates()
    {
        var db = Db();
        var location = OpenMeteoService.GetLocation(50.94, 6.96, "Köln");
        var sensors = location.Sensors!;
        location.Sensors = null;
        await SaveLocation(db, location);
        var sensorRepo = new SensorRepository(db);
        await sensorRepo.UpdateSensorsAsync(sensors);
        await sensorRepo.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await SaveLocation(db, OpenMeteoService.GetLocation(50.94, 6.96, "Köln"));

        Assert.Equal(6, (await new LocationsRepository(db).GetLocationByIdAsync(location.Id))!.Sensors!.Count);
    }

    private static GetLocationsByCoordinatesCommand Command() =>
        new() { latitude = 50.94, longuitude = 6.96, radius = 10000, limit = 10, name = "Köln" };

    private static GetLocationsByCoordinatesHandler Handler(OpenAQDbContext db, IOpenAQService openAQ) =>
        new(openAQ, new LocationsRepository(db), NullLogger<GetLocationsByCoordinatesHandler>.Instance);

    private static async Task SaveLocation(OpenAQDbContext db, LocationDTO location)
    {
        var repo = new LocationsRepository(db);
        await repo.UpdateLocationAsync(location);
        await repo.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static OpenAQDbContext Db() =>
        new(new DbContextOptionsBuilder<OpenAQDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static OpenMeteoService Service(string? json) =>
        new(new HttpClient(new StubHandler(json)) { BaseAddress = new Uri("https://air-quality-api.open-meteo.com/v1/") });

    private sealed class StubHandler(string? json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(json is null
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }

    private sealed class FakeOpenAQ : IOpenAQService
    {
        public List<LocationDTO> Locations { get; init; } = [];
        public bool Fail { get; init; }

        public Task<OpenAQResponse<LocationDTO>?> GetLocationsByCoordinatesAsync(double? latitude, double? longuitude, int? radius, int? limit) =>
            Fail ? throw new HttpRequestException("down") : Task.FromResult<OpenAQResponse<LocationDTO>?>(new() { Results = Locations });

        public Task<OpenAQResponse<SensorDTO>?> GetSensorsByLocationIdAsync(int id) => throw new HttpRequestException("down");
        public Task<OpenAQResponse<ParameterDTO>?> GetParametersAsync(int? id = null) => throw new HttpRequestException("down");
        public Task<OpenAQResponse<HourlyMeasurementDTO>?> GetHourlyMeasurementsBySensorIdAsync(int sensorId, DateTime fromUtc, DateTime toUtc) => throw new HttpRequestException("down");
        public Task<OpenAQResponse<LocationDTO>?> GetLocationsByIdAsync(int id) => throw new HttpRequestException("down");
    }
}
