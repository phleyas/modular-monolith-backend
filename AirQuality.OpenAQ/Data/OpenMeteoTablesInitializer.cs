using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AirQuality.OpenAQ.Data
{
    // There are no migrations and EnsureCreated skips an existing database, so add the table to databases created before it.
    internal sealed class OpenMeteoTablesInitializer(IServiceProvider services) : IHostedService
    {
        public async Task StartAsync(CancellationToken cancellationToken)
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OpenAQDbContext>();
            if (!db.Database.IsNpgsql())
                return;
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "CapitalPm25" (
                    "Name" text NOT NULL, "Country" text NOT NULL,
                    "Latitude" double precision NOT NULL, "Longitude" double precision NOT NULL,
                    "Value" double precision NOT NULL, "FetchedAt" timestamp with time zone NOT NULL,
                    PRIMARY KEY ("Name", "Country"))
                """, cancellationToken);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS "OpenMeteoHourlyCache" (
                    "Key" text PRIMARY KEY, "Json" text NOT NULL, "FetchedAt" timestamp with time zone NOT NULL)
                """, cancellationToken);
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
