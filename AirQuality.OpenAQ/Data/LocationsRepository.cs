using AirQuality.OpenAQ.Contracts;
using Microsoft.EntityFrameworkCore;

namespace AirQuality.OpenAQ.Data
{
    internal class LocationsRepository : ILocationsRepository
    {
        private readonly OpenAQDbContext _context;

        public LocationsRepository(OpenAQDbContext context)
        {
            _context = context;
        }

        public async Task<List<LocationDTO>> GetAllLocationsAsync()
        {
            return await _context
                .Locations
                .Include(l => l.Sensors)
                .ThenInclude(s => s.Parameter)
                .AsNoTracking()
                .ToListAsync();
        }

        public async Task<LocationDTO?> GetLocationByIdAsync(int id)
        {
            return await _context.Locations
                .Include(l => l.Sensors)
                .ThenInclude(s => s.Parameter)
                .AsNoTracking()
                .FirstOrDefaultAsync(l => l.Id == id);
        }

        public async Task<List<LocationDTO>> GetLocationsByCoordinatesAsync(double latitude, double longitude, double radiusMeters, int? limit)
        {


            var candidates = await _context.Locations
                .Include(l => l.Sensors)
                .ThenInclude(s => s.Parameter)
                .AsNoTracking()
                .Where(l => l.Coordinates != null)
                .Where(l => l.LastUpdate > DateTime.UtcNow.AddHours(-1))
                .ToListAsync();

            var filtered = candidates
                .Select(l => new
                {
                    Location = l,
                    Lat = l.Coordinates?.Latitude,
                    Lon = l.Coordinates?.Longitude
                })
                .Where(x => x.Lat.HasValue && x.Lon.HasValue)
                .Select(x => new
                {
                    x.Location,
                    Distance = GetDistanceInMeters(longitude, latitude, x.Lon!.Value, x.Lat!.Value)
                })
                .Where(x => x.Distance <= radiusMeters)
                .OrderBy(x => x.Distance)
                .AsEnumerable();

            if (limit is > 0)
                filtered = filtered.Take(limit.Value);

            return filtered
                .Select(x => x.Location)
                .ToList();
        }

        public async Task UpdateLocationsAsync(List<LocationDTO> locations)
        {
            foreach (var location in locations)
            {
                await UpdateLocationAsync(location);
            }
        }

        public async Task SaveChangesAsync()
        {
            await _context.SaveChangesAsync();
        }

        public double GetDistanceInMeters(double longitude, double latitude, double otherLongitude, double otherLatitude)
        {
            double oneDegree = Math.PI / 180.0;

            var d1 = latitude * oneDegree;
            var num1 = longitude * oneDegree;

            var d2 = otherLatitude * oneDegree;
            var num2 = otherLongitude * oneDegree - num1;

            var d3 = Math.Pow(Math.Sin((d2 - d1) / 2.0), 2.0) + Math.Cos(d1) * Math.Cos(d2) * Math.Pow(Math.Sin(num2 / 2.0), 2.0);

            return 6376500.0 * (2.0 * Math.Atan2(Math.Sqrt(d3), Math.Sqrt(1.0 - d3)));
        }

        public async Task RemoveLocationAsync(int id)
        {
            var existing = await _context.Locations
                .Include(l => l.Sensors)
                .FirstOrDefaultAsync(l => l.Id == id);

            if (existing is null)
                return;

            if (existing.Sensors is { Count: > 0 })
                _context.RemoveRange(existing.Sensors);

            _context.Locations.Remove(existing);
        }

        private void NormalizeCountryDates(LocationDTO location)
        {
            if (location.Country is null)
                return;

            // Prefer UTC; fall back to Local if UTC is missing
            var locFirst = location.DatetimeFirst?.Utc ?? location.DatetimeFirst?.Local;
            var locLast = location.DatetimeLast?.Utc ?? location.DatetimeLast?.Local;

            if (!location.Country.DatetimeFirst.HasValue && locFirst.HasValue)
                location.Country.DatetimeFirst = locFirst.Value;

            if (!location.Country.DatetimeLast.HasValue && locLast.HasValue)
                location.Country.DatetimeLast = locLast.Value;
        }

        // Ensure that sensors reference a single tracked ParameterDTO instance and that it exists in DB
        private async Task NormalizeSharedReferencesAsync(LocationDTO location)
        {
            if (location.Sensors is null)
                return;

            foreach (var sensor in location.Sensors)
            {
                if (sensor?.Parameter is null)
                    continue;

                var resolved = await ResolveParameterAsync(sensor.Parameter);
                sensor.Parameter = resolved;
            }
        }

        private async Task<ParameterDTO> ResolveParameterAsync(ParameterDTO incoming)
        {
            var id = incoming.Id;

            var tracked = _context.ChangeTracker.Entries<ParameterDTO>()
                                  .FirstOrDefault(e => e.Entity.Id == id)
                                  ?.Entity;
            if (tracked is not null)
                return tracked;

            var local = _context.Parameters.Local.FirstOrDefault(p => p.Id == id);
            if (local is not null)
                return local;

            var fromDb = await _context.Parameters.FindAsync(id);
            if (fromDb is not null)
            {
                fromDb.Name = incoming.Name;
                fromDb.Units = incoming.Units;
                fromDb.DisplayName = incoming.DisplayName;
                fromDb.Description = incoming.Description;
                return fromDb;
            }

            var newParam = new ParameterDTO
            {
                Id = incoming.Id,
                Name = incoming.Name,
                Units = incoming.Units,
                DisplayName = incoming.DisplayName,
                Description = incoming.Description
            };

            await _context.Parameters.AddAsync(newParam);
            return newParam;
        }

        public async Task UpdateLocationAsync(LocationDTO location)
        {
            // Fill missing country dates from the location dates (fallback)
            NormalizeCountryDates(location);

            // Ensure related Parameters exist and are tracked uniquely
            await NormalizeSharedReferencesAsync(location);

            var existing = await _context.Locations
                .Include(l => l.Sensors) // load sensors so EF knows existing ones
                .ThenInclude(s => s.Latest) // include owned latest to avoid duplicate inserts
                .FirstOrDefaultAsync(l => l.Id == location.Id);

            if (existing is not null)
            {
                existing.Name = location.Name;
                existing.Locality = location.Locality;
                existing.Timezone = location.Timezone;
                existing.Country = location.Country;
                existing.Owner = location.Owner;
                existing.Provider = location.Provider;
                existing.IsMobile = location.IsMobile;
                existing.IsMonitor = location.IsMonitor;
                existing.Instruments = location.Instruments;
                // existing.Sensors will be updated individually below
                existing.Coordinates = location.Coordinates;
                existing.Licenses = location.Licenses;
                existing.Bounds = location.Bounds;
                existing.Distance = location.Distance;
                existing.DatetimeFirst = location.DatetimeFirst;
                existing.DatetimeLast = location.DatetimeLast;
                existing.LastUpdate = location.LastUpdate;

                if (location.Sensors is not null)
                {
                    foreach (var incomingSensor in location.Sensors)
                    {
                        if (incomingSensor is null) continue;

                        // Resolve parameter reference again if necessary
                        if (incomingSensor.Parameter is not null)
                            incomingSensor.Parameter = await ResolveParameterAsync(incomingSensor.Parameter);

                        incomingSensor.Latest ??= new LatestDTO { HasValueMarker = true };

                        // Sensors saved via /sensors only set LocationId, not the navigation FK, so they're missing from existing.Sensors.
                        var existingSensor = existing.Sensors?.FirstOrDefault(s => s.Id == incomingSensor.Id)
                            ?? await _context.Sensors.Include(s => s.Latest).FirstOrDefaultAsync(s => s.Id == incomingSensor.Id);
                        if (existingSensor is not null)
                        {
                            existing.Sensors ??= [];
                            if (!existing.Sensors.Contains(existingSensor))
                                existing.Sensors.Add(existingSensor);
                            existingSensor.Name = incomingSensor.Name;
                            existingSensor.Parameter = incomingSensor.Parameter;
                            existingSensor.DatetimeFirst = incomingSensor.DatetimeFirst;
                            existingSensor.DatetimeLast = incomingSensor.DatetimeLast;
                            existingSensor.Coverage = incomingSensor.Coverage;
                            existingSensor.Latest = incomingSensor.Latest;
                            existingSensor.Summary = incomingSensor.Summary;
                            existingSensor.LastUpdate = incomingSensor.LastUpdate;
                            existingSensor.LocationId = existing.Id;
                        }
                        else
                        {
                            incomingSensor.LocationId = existing.Id;
                            await _context.Sensors.AddAsync(incomingSensor);
                        }
                    }
                }
            }
            else
            {
                // New location
                if (location.Sensors is not null)
                {
                    foreach (var sensor in location.Sensors)
                    {
                        if (sensor is null) continue;
                        if (sensor.Parameter is not null)
                            sensor.Parameter = await ResolveParameterAsync(sensor.Parameter);
                        sensor.Latest ??= new LatestDTO { HasValueMarker = true };
                        sensor.LocationId = location.Id; // explicit since PK not generated
                    }
                }
                await _context.Locations.AddAsync(location);
            }
        }
    }
}