using System.Net;
using Microsoft.Extensions.Logging;
using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Application.UseCases;
using QuantDesk.Modules.MarketData.Infrastructure.Adapters;
using QuantDesk.Modules.MarketData.Infrastructure.Persistence;

namespace QuantDesk.Api.MarketData;

internal static class MarketDataRegistration
{
    public static void AddMarketDataPhase1(this IServiceCollection services, IConfiguration config, string connectionString)
    {
        var settings = new MarketDataSettings();
        config.GetSection("MarketData").Bind(settings);
        settings.Validate();
        services.AddSingleton(settings);
        services.AddHttpClient("market-sparcero", c => c.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                AllowAutoRedirect = false, UseCookies = false
            });
        services.AddHttpClient("market-deutsche-boerse", c => c.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 3, UseCookies = false });
        services.AddSingleton<IArchiveIndex>(_ => new PostgresArchiveIndex(connectionString));
        services.AddSingleton<ITradeArchiveStore, ZipTradeArchiveStore>();
        services.AddSingleton<ITradeDayProvider>(sp => new SparceroTradeProvider(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("market-sparcero"), settings, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ITradeDayProvider>(sp => new DeutscheBoerseTradeProvider(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("market-deutsche-boerse"), settings,
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<DeutscheBoerseTradeProvider>>()));
        services.AddSingleton<IMarketTradeReader, MarketTradeReader>();
    }
}
