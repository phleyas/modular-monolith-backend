using AirQuality.OpenAQ.Data;
using AirQuality.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ILogger = Serilog.ILogger;

namespace AirQuality.OpenAQ
{
    public static class OpenAQModuleServiceExtensions
    {
        public static IServiceCollection AddOpenAQModuleServices(this IServiceCollection services,
              ConfigurationManager config, ILogger logger
         )
        {

            services.AddHttpClient<IOpenAQService, OpenAQService>((sp, client) =>
            {
                client.BaseAddress = new Uri("https://api.openaq.org/v3/");
                // Frontend gives up after 10s; fail fast so the Open-Meteo fallback still answers in time.
                client.Timeout = TimeSpan.FromSeconds(4);

                var cfg = sp.GetRequiredService<IConfiguration>();

                var apiKey = cfg["openaq_api_key"];
                if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    client.DefaultRequestHeaders.Add("X-API-Key", apiKey);
                }
            });

            services.AddHttpClient<OpenMeteoService>(client =>
            {
                client.BaseAddress = new Uri(config["open_meteo_base_url"] ?? throw new InvalidOperationException("open_meteo_base_url is not configured"));
                client.Timeout = TimeSpan.FromSeconds(15);
            });

            var defaultConnection = config["connection_strings_open_aq"];
            services.AddDbContext<OpenAQDbContext>(options =>
            {
                options.UseNpgsql(defaultConnection);
                options.EnableDetailedErrors();
                options.EnableSensitiveDataLogging();
            });

            services.AddDatabaseDeveloperPageExceptionFilter();

            services.AddHostedService<DbInitializerHostedService<OpenAQDbContext>>();

            services.AddHostedService<CapitalPm25TableInitializer>();

            services.AddScoped<IParametersRepository, ParametersRepository>();

            services.AddScoped<ILocationsRepository, LocationsRepository>();

            services.AddScoped<ISensorRepository, SensorRepository>();


            logger.Information("{Module} module services registered", "OpenAQ");

            return services;
        }
    }
}
