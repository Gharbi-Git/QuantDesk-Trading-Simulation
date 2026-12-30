using System.Net;
using Microsoft.Extensions.Logging;
using QuantDesk.Modules.MarketData.Application.Abstractions;
using QuantDesk.Modules.MarketData.Application.Catalog;
using QuantDesk.Modules.MarketData.Application.Datasets;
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
        var catalog = new MarketCatalogSettings();
        config.GetSection("MarketCatalog").Bind(catalog);
        catalog.Validate();
        services.AddSingleton(catalog);
        services.AddMarketExplorer(config, settings, catalog);
        services.AddSingleton(new PostgresReferenceSyncStore(connectionString));
        var datasets = new MarketDatasetSettings();
        config.GetSection("MarketDatasets").Bind(datasets);
        datasets.Validate(settings,catalog);
        services.AddSingleton(datasets);
        var sdk = new MarketSdkSettings();
        config.GetSection("MarketSdk").Bind(sdk);
        sdk.Validate(datasets);
        services.AddSingleton(sdk);
        services.AddSingleton<MarketDatasetPreparation>();
        services.AddSingleton<IMarketDatasetStore>(_=>new PostgresMarketDatasetStore(connectionString,datasets));
        services.AddSingleton<MarketDatasetBuilder>();
        services.AddSingleton<MarketDatasetRuntime>();
        services.AddHostedService<MarketIngestionService>();
        services.AddSingleton<CatalogImportGate>();
        services.AddSingleton<IMarketCatalogStore>(_ => new PostgresMarketCatalogStore(connectionString));
        services.AddSingleton<MarketTradeReader>();
        services.AddSingleton<IMarketTradeReader>(sp =>
        {
            var reader = sp.GetRequiredService<MarketTradeReader>();
            if (!settings.Enabled || !catalog.Enabled) return reader;
            return new CatalogObservingTradeReader(reader, sp.GetRequiredService<IMarketCatalogStore>(),
                sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<CatalogObservingTradeReader>>());
        });
    }
}
