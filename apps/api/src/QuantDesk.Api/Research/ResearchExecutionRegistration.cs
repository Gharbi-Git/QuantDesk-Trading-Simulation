using QuantDesk.Modules.StrategyRegistry.Application.Execution;
using QuantDesk.Modules.StrategyRegistry.Infrastructure.Persistence;

namespace QuantDesk.Api.Research;

public static class ResearchExecutionRegistration
{
    public static IServiceCollection AddResearchExecutionAdmission(this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment host)
    {
        // Administrator-supplied actual verified digests. Nothing is implicitly approved.
        var environments = configuration.GetSection("ResearchExecution:ApprovedEnvironments").Get<ApprovedExecutionEnvironment[]>() ?? [];
        if (environments.Any(e => e is null || !ExecutionWire.Identifier(e.ProfileId) || !ExecutionWire.Identifier(e.EnvironmentId) ||
            !ExecutionWire.Identifier(e.Version) || !ExecutionWire.Digest(e.Digest) || e.PythonVersion is null ||
            !System.Text.RegularExpressions.Regex.IsMatch(e.PythonVersion, @"\A[0-9]+\.[0-9]+\.[0-9]+(?:[A-Za-z0-9.+-]+)?\z") || e.PythonVersion.Length > 64) ||
            environments.Select(e => e.ProfileId).Distinct(StringComparer.Ordinal).Count() != environments.Length)
            throw new InvalidOperationException("Invalid approved execution environment configuration.");
        services.AddSingleton<IReadOnlyList<ApprovedExecutionEnvironment>>(Array.AsReadOnly(environments));
        services.AddScoped<IResearchExecutionService, ResearchExecutionService>();
        services.AddScoped<IMarketExecutionDatasetResolver, QuantDesk.Api.MarketData.MarketExecutionDatasetResolver>();
        services.AddScoped<IResearchWorkerRegistry, ResearchWorkerRegistry>();
        services.AddScoped<IResearchWorkerDeliveryIntake, ResearchWorkerDeliveryIntake>();
        var section = configuration.GetSection("ResearchExecution:AssignmentAcceptance");
        var enabled = section.GetValue<bool>("Enabled");
        var acceptance = enabled ? new ResearchAssignmentAcceptanceOptions(true, section["WorkerId"] ?? "",
            section.GetValue<Guid>("ProjectId"), section["EnvironmentDigest"] ?? "",
            section.GetValue<bool>("EnableObservedRuns"), section["RuntimeImageId"], section.GetValue<bool>("EnableRecovery"),
            section.GetValue<bool>("EnableEnvironmentCoordination"), section.GetValue<bool>("EnableAllProjects"), section.GetValue<bool>("EnableNativeWorkspace"), section.GetValue<bool>("EnableMarketDatasets")) : ResearchAssignmentAcceptanceOptions.Disabled;
        if (enabled && (!host.IsDevelopment() || !configuration.GetValue<bool>("ResearchExecution:EnableAdmissionAcceptance") ||
            !acceptance.Valid || !environments.Any(e => e.Digest == acceptance.EnvironmentDigest) ||
            (acceptance.EnableAllProjects && environments.Count(e => e.Digest == acceptance.EnvironmentDigest) != 1)))
            throw new InvalidOperationException("Assignment acceptance requires explicit local Development configuration and an approved environment.");
        services.AddSingleton(acceptance);
        services.AddScoped<IResearchAssignmentAcceptance, ResearchAssignmentAcceptance>();
        if (host.IsDevelopment() && configuration.GetValue<bool>("ResearchExecution:EnableAdmissionAcceptance"))
            services.AddHostedService<ResearchQueueExpiryService>();
        return services;
    }
}

public sealed class ResearchQueueExpiryService(IServiceScopeFactory scopes, ILogger<ResearchQueueExpiryService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IResearchExecutionService>().ExpireAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception) { logger.LogWarning("Research queue expiration unavailable; no dispatch is enabled."); }
        }
    }
}
