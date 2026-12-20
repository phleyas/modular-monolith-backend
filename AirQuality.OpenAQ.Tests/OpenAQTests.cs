using System.Net;
using System.Text;
using AirQuality.OpenAQ.Contracts;
using AirQuality.OpenAQ.Data;
using AirQuality.OpenAQ.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AirQuality.OpenAQ.Tests;

public class OpenAQTests
{
    // --- OpenAQService (HTTP client) ---

    [Fact]
    public async Task LocationById_accepts_null_distance()
    {
        // OpenAQ sends "distance": null for lookups by id.
        var http = new RecordingHandler(HttpStatusCode.OK, """{"results":[{"id":21,"name":"Beijing US Embassy","distance":null,"licenses":null}]}""");

        var result = await Client(http).GetLocationsByIdAsync(21);

        Assert.Equal("Beijing US Embassy", result!.Results.Single().Name);
    }

    [Fact]
    public async Task Locations_request_uses_invariant_culture_coordinates()
    {
        var http = new RecordingHandler(HttpStatusCode.OK, """{"results":[{"id":7,"name":"Station"}]}""");
        var previous = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        try
        {
            var result = await Client(http).GetLocationsByCoordinatesAsync(50.94, 6.96, 5000, 3);
            Assert.Equal(7, result!.Results.Single().Id);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }

        Assert.Equal("/v3/locations?limit=3&coordinates=50.94,6.96&radius=5000", http.LastPathAndQuery);
    }

    [Fact]
    public async Task Hourly_request_formats_window_in_utc()
    {
        var http = new RecordingHandler(HttpStatusCode.OK, """{"results":[]}""");
        var from = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);

        await Client(http).GetHourlyMeasurementsBySensorIdAsync(42, from, from.AddHours(8));

        Assert.Equal("/v3/sensors/42/hours?datetime_from=2026-12-07T10%3A00%3A00Z&datetime_to=2026-12-07T18%3A00%3A00Z&limit=100", http.LastPathAndQuery);
    }

    [Theory]
    [InlineData(null, "/v3/parameters")]
    [InlineData(2, "/v3/parameters/2")]
    public async Task Parameters_request_path(int? id, string expected)
    {
        var http = new RecordingHandler(HttpStatusCode.OK, """{"results":[]}""");
        await Client(http).GetParametersAsync(id);
        Assert.Equal(expected, http.LastPathAndQuery);
    }

    [Fact]
    public async Task Not_found_returns_null()
    {
        Assert.Null(await Client(new RecordingHandler(HttpStatusCode.NotFound, "")).GetSensorsByLocationIdAsync(1));
    }

    [Fact]
    public async Task Server_error_throws_so_outage_is_not_reported_as_empty()
    {
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Client(new RecordingHandler(HttpStatusCode.ServiceUnavailable, "")).GetSensorsByLocationIdAsync(1));
    }

    [Fact]
    public async Task Malformed_json_returns_null()
    {
        Assert.Null(await Client(new RecordingHandler(HttpStatusCode.OK, "<html>oops</html>")).GetLocationsByIdAsync(1));
    }

    // --- LocationsRepository coordinate cache ---

    [Fact]
    public async Task Cached_locations_are_filtered_by_radius_freshness_and_sorted_by_distance()
    {
        var db = Db();
        var repo = new LocationsRepository(db);
        await repo.UpdateLocationAsync(Location(1, 50.95, 6.96));                                    // ~1 km
        await repo.UpdateLocationAsync(Location(2, 50.94, 6.96));                                    // ~0 km
        await repo.UpdateLocationAsync(Location(3, 51.50, 6.96));                                    // ~62 km, outside
        await repo.UpdateLocationAsync(Location(4, 50.94, 6.97, DateTime.UtcNow.AddHours(-2)));      // stale
        await repo.SaveChangesAsync();

        var result = await repo.GetLocationsByCoordinatesAsync(50.94, 6.96, 10000, null);
        Assert.Equal([2, 1], result.Select(l => l.Id));

        var limited = await repo.GetLocationsByCoordinatesAsync(50.94, 6.96, 10000, 1);
        Assert.Equal([2], limited.Select(l => l.Id));
    }

    [Fact]
    public void Distance_between_cologne_and_bonn_is_about_25_km()
    {
        var d = new LocationsRepository(Db()).GetDistanceInMeters(6.96, 50.94, 7.10, 50.73);
        Assert.InRange(d, 24000, 27000);
    }

    [Fact]
    public async Task Updating_a_location_overwrites_fields_instead_of_duplicating()
    {
        var db = Db();
        var repo = new LocationsRepository(db);
        await repo.UpdateLocationAsync(Location(1, 50.94, 6.96));
        await repo.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var updated = Location(1, 50.94, 6.96);
        updated.Name = "Renamed";
        await repo.UpdateLocationAsync(updated);
        await repo.SaveChangesAsync();

        var all = await repo.GetAllLocationsAsync();
        Assert.Equal("Renamed", Assert.Single(all).Name);
    }

    // --- GetLocationsByCoordinatesHandler ---

    [Fact]
    public async Task Locations_without_coordinates_return_empty()
    {
        var handler = new GetLocationsByCoordinatesHandler(new FakeOpenAQ(), new LocationsRepository(Db()), NullLogger<GetLocationsByCoordinatesHandler>.Instance);
        Assert.Empty(await handler.ExecuteAsync(new GetLocationsByCoordinatesCommand { latitude = 50.94 }, default));
    }

    [Fact]
    public async Task Fresh_cached_locations_skip_the_openaq_call()
    {
        var db = Db();
        var repo = new LocationsRepository(db);
        await repo.UpdateLocationAsync(Location(1, 50.94, 6.96));
        await repo.SaveChangesAsync();

        // FakeOpenAQ throws on every call unless configured, so a hit would fail the test.
        var handler = new GetLocationsByCoordinatesHandler(new FakeOpenAQ(), repo, NullLogger<GetLocationsByCoordinatesHandler>.Instance);
        var result = await handler.ExecuteAsync(new GetLocationsByCoordinatesCommand { latitude = 50.94, longuitude = 6.96 }, default);

        Assert.Equal([1, OpenMeteoService.LocationId(50.94, 6.96)], result.Select(l => l.Id));
    }

    // --- GetSensorsByLocationIdHandler ---

    [Fact]
    public async Task Openaq_sensors_get_location_id_and_timestamp()
    {
        var openAQ = new FakeOpenAQ { Sensors = [new SensorDTO { Id = 10, Name = "pm25" }] };
        var handler = new GetSensorsByLocationIdHandler(openAQ, new SensorRepository(Db()), MeteoUnused());

        var sensor = Assert.Single(await handler.ExecuteAsync(new GetSensorsByLocationIdCommand { locationId = 7 }, default));
        Assert.Equal(7, sensor.LocationId);
        Assert.NotNull(sensor.LastUpdate);
    }

    [Fact]
    public async Task Unknown_openaq_location_returns_no_sensors()
    {
        var openAQ = new FakeOpenAQ { Sensors = null };
        var handler = new GetSensorsByLocationIdHandler(openAQ, new SensorRepository(Db()), MeteoUnused());
        Assert.Empty(await handler.ExecuteAsync(new GetSensorsByLocationIdCommand { locationId = 7 }, default));
    }

    // --- GetHourlyMeasurementsBySensorIdHandler ---

    [Fact]
    public async Task Openaq_measurements_are_sorted_and_window_ends_at_to()
    {
        var t = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var openAQ = new FakeOpenAQ { Measurements = [Measurement(t.AddHours(-1), 2), Measurement(t.AddHours(-3), 1)] };
        var handler = new GetHourlyMeasurementsBySensorIdHandler(openAQ, MeteoUnused(), Db());

        var result = await handler.ExecuteAsync(new GetHourlyMeasurementsBySensorIdCommand { SensorId = 5, Hours = 8, To = t }, default);

        Assert.Equal([1d, 2d], result.Select(m => m.Value!.Value));
        Assert.Equal((5, t.AddHours(-8), t), openAQ.LastHourlyRequest);
    }

    [Fact]
    public async Task Negative_sensor_ids_go_to_open_meteo()
    {
        var json = """{"hourly":{"time":["2026-12-07T20:00"],"pm10":[12.5]}}""";
        var meteo = new OpenMeteoService(new HttpClient(new RecordingHandler(HttpStatusCode.OK, json)) { BaseAddress = new Uri("https://example.test/") });
        var handler = new GetHourlyMeasurementsBySensorIdHandler(new FakeOpenAQ(), meteo, Db());
        var sensorId = OpenMeteoService.SensorId(OpenMeteoService.LocationId(50.94, 6.96), 0);

        var result = await handler.ExecuteAsync(new GetHourlyMeasurementsBySensorIdCommand { SensorId = sensorId, Hours = 1 }, default);

        Assert.Equal(12.5, Assert.Single(result).Value);
    }

    [Fact]
    public async Task Open_meteo_hourly_is_stored_and_served_stale_when_upstream_fails()
    {
        var json = """{"hourly":{"time":["2026-12-07T20:00"],"pm10":[12.5]}}""";
        var db = Db();
        var sensorId = OpenMeteoService.SensorId(OpenMeteoService.LocationId(50.94, 6.96), 0);
        var command = new GetHourlyMeasurementsBySensorIdCommand { SensorId = sensorId, Hours = 1, To = new DateTime(2026, 12, 7, 21, 0, 0, DateTimeKind.Utc) };
        var counting = new RecordingHandler(HttpStatusCode.OK, json);
        OpenMeteoService Meteo(HttpMessageHandler h) => new(new HttpClient(h) { BaseAddress = new Uri("https://example.test/") });

        await new GetHourlyMeasurementsBySensorIdHandler(new FakeOpenAQ(), Meteo(counting), db).ExecuteAsync(command, default);
        var cached = await new GetHourlyMeasurementsBySensorIdHandler(new FakeOpenAQ(), Meteo(new RecordingHandler(HttpStatusCode.InternalServerError, "")), db).ExecuteAsync(command, default);
        Assert.Equal(12.5, Assert.Single(cached).Value);

        foreach (var row in db.OpenMeteoHourlyCache) row.FetchedAt = DateTime.UtcNow.AddHours(-1);
        await db.SaveChangesAsync();
        var stale = await new GetHourlyMeasurementsBySensorIdHandler(new FakeOpenAQ(), Meteo(new RecordingHandler(HttpStatusCode.InternalServerError, "")), db).ExecuteAsync(command, default);

        Assert.Equal(12.5, Assert.Single(stale).Value);
    }

    [Fact]
    public void Open_meteo_location_has_a_last_measurement()
    {
        Assert.NotNull(OpenMeteoService.GetLocation(50.94, 6.96, "Köln").DatetimeLast?.Local);
    }

    // --- GetParametersByIdHandler ---

    [Fact]
    public async Task Parameters_are_fetched_once_then_served_from_db()
    {
        var db = Db();
        var openAQ = new FakeOpenAQ { Parameters = [new ParameterDTO { Id = 2, Name = "pm25", Units = "µg/m³" }] };
        Assert.Single(await new GetParametersByIdHandler(openAQ, new ParametersRepository(db)).ExecuteAsync(new GetParameterByIdCommand(), default));

        var offline = new GetParametersByIdHandler(new FakeOpenAQ(), new ParametersRepository(db));
        Assert.Equal("pm25", Assert.Single(await offline.ExecuteAsync(new GetParameterByIdCommand(), default)).Name);
        Assert.Equal("pm25", Assert.Single(await offline.ExecuteAsync(new GetParameterByIdCommand { id = 2 }, default)).Name);
    }

    [Fact]
    public async Task Unknown_parameter_id_returns_empty()
    {
        var handler = new GetParametersByIdHandler(new FakeOpenAQ { Parameters = [] }, new ParametersRepository(Db()));
        Assert.Empty(await handler.ExecuteAsync(new GetParameterByIdCommand { id = 99 }, default));
    }

    // --- helpers ---

    private static OpenAQService Client(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.openaq.org/v3/") }, NullLogger<OpenAQService>.Instance);

    private static OpenMeteoService MeteoUnused() =>
        new(new HttpClient(new RecordingHandler(HttpStatusCode.InternalServerError, "")) { BaseAddress = new Uri("https://example.test/") });

    private static OpenAQDbContext Db() =>
        new(new DbContextOptionsBuilder<OpenAQDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static LocationDTO Location(int id, double lat, double lon, DateTime? lastUpdate = null) => new()
    {
        Id = id,
        Name = $"Station {id}",
        Coordinates = new CoordinatesDTO { Latitude = lat, Longitude = lon },
        LastUpdate = lastUpdate ?? DateTime.UtcNow,
    };

    private static HourlyMeasurementDTO Measurement(DateTime from, double value) => new()
    {
        Value = value,
        Period = new PeriodDTO { DatetimeFrom = new DateDTO { Utc = from } },
    };

    private sealed class RecordingHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? LastPathAndQuery { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastPathAndQuery = request.RequestUri!.PathAndQuery;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public async Task CapitalsPm25_AreStoredNamedAndServedStaleWhenUpstreamFails()
    {
        var calls = 0;
        var db = Db();
        var meteo = new OpenMeteoService(new HttpClient(new CountingHandler(() => calls++)) { BaseAddress = new Uri("https://example.test/") });

        var first = await new GetLatestPm25Handler(meteo, db).ExecuteAsync(new GetLatestPm25Command(), default);
        var second = await new GetLatestPm25Handler(meteo, db).ExecuteAsync(new GetLatestPm25Command(), default);

        Assert.Equal(1, calls);
        Assert.Equal(first.Count, second.Count);
        Assert.Contains(first, p => p.Name == "Berlin" && p.Country == "Germany" && p.Value == 12.5);

        foreach (var row in db.CapitalPm25) row.FetchedAt = DateTime.UtcNow.AddHours(-1);
        await db.SaveChangesAsync();
        var down = new OpenMeteoService(new HttpClient(new RecordingHandler(HttpStatusCode.InternalServerError, "")) { BaseAddress = new Uri("https://example.test/") });

        var stale = await new GetLatestPm25Handler(down, db).ExecuteAsync(new GetLatestPm25Command(), default);

        Assert.Equal(first.Count, stale.Count);
    }

    // Answers any Open-Meteo batch request with 12.5 for every point, in request order.
    private sealed class CountingHandler(Action onCall) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            onCall();
            var count = request.RequestUri!.Query.Split("latitude=")[1].Split('&')[0].Split(',').Length;
            var items = string.Join(',', Enumerable.Repeat("""{"current":{"time":"2026-01-01T00:00","pm2_5":12.5}}""", count));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"[{items}]", Encoding.UTF8, "application/json") });
        }
    }

    // Unset collections make the matching call throw, so tests fail loudly on unexpected OpenAQ traffic.
    private sealed class FakeOpenAQ : IOpenAQService
    {
        public List<SensorDTO>? Sensors { get; init; } = [];
        public List<HourlyMeasurementDTO>? Measurements { get; init; }
        public List<ParameterDTO>? Parameters { get; init; }
        public (int, DateTime, DateTime)? LastHourlyRequest { get; private set; }

        public Task<OpenAQResponse<LocationDTO>?> GetLocationsByCoordinatesAsync(double? latitude, double? longuitude, int? radius, int? limit) =>
            throw new InvalidOperationException("unexpected OpenAQ call");

        public Task<OpenAQResponse<SensorDTO>?> GetSensorsByLocationIdAsync(int id) =>
            Task.FromResult(Sensors is null ? null : new OpenAQResponse<SensorDTO> { Results = Sensors });

        public Task<OpenAQResponse<ParameterDTO>?> GetParametersAsync(int? id = null) =>
            Parameters is null ? throw new InvalidOperationException("unexpected OpenAQ call")
                : Task.FromResult<OpenAQResponse<ParameterDTO>?>(new() { Results = Parameters });

        public Task<OpenAQResponse<HourlyMeasurementDTO>?> GetHourlyMeasurementsBySensorIdAsync(int sensorId, DateTime fromUtc, DateTime toUtc)
        {
            if (Measurements is null)
                throw new InvalidOperationException("unexpected OpenAQ call");
            LastHourlyRequest = (sensorId, fromUtc, toUtc);
            return Task.FromResult<OpenAQResponse<HourlyMeasurementDTO>?>(new() { Results = Measurements });
        }

        public Task<OpenAQResponse<LocationDTO>?> GetLocationsByIdAsync(int id) =>
            throw new InvalidOperationException("unexpected OpenAQ call");

    }
}
