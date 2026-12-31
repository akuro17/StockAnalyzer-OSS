using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.Execution;

/// <summary>
/// Registers the sandboxed execution gateway. A separate call from <see cref="ReadOnlyCoreServiceCollectionExtensions.AddStockAnalyzerReadOnlyCore"/>,
/// which stays as it is: the read-only composition never gains the ability to run anything. Call it after the read-only composition (the orchestrator
/// needs its market-data source and indicator factory). The gateway is created only when something asks for it, so a host that never does
/// never touches the sandbox folder.
/// </summary>
public static class SandboxedExecutionServiceCollectionExtensions
{
    /// <exception cref="ExecutionLimitsException">A configured execution setting is outside its band.</exception>
    public static IServiceCollection AddStockAnalyzerSandboxedExecution(
        this IServiceCollection services,
        IConfiguration configuration,
        bool enableExecution = false,
        bool allowUnisolatedExecution = false)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        SandboxedExecutionSettings settings = configuration.GetSection(SandboxedExecutionSettings.SectionName).Get<SandboxedExecutionSettings>()
            ?? new SandboxedExecutionSettings();
        ExecutionLimits.Validate(settings);
        services.TryAddSingleton(settings);

        if (enableExecution)
        {
            services.TryAddSingleton<IExecutionAdmissionAuditLog>(_ => new ExecutionAdmissionAuditLog(settings.AuditLogPath));
            services.TryAddSingleton<IExecutionPrincipalProvider, ExecutionPrincipalProvider>();
            services.TryAddSingleton<INetworkIsolationProbe, DefaultNetworkIsolationProbe>();
            services.TryAddSingleton<IExecutionAdmissionGate>(sp => new ExecutionAdmissionGate(
                enableExecution: true,
                allowUnisolatedExecution: allowUnisolatedExecution,
                sp.GetRequiredService<IExecutionAdmissionAuditLog>(),
                sp.GetRequiredService<IExecutionPrincipalProvider>(),
                sp.GetRequiredService<INetworkIsolationProbe>()));
        }

        services.TryAddSingleton<IPythonExecutableResolver>(sp => new ConfiguredPythonExecutableResolver(
            sp.GetService<IOptions<PythonSettings>>() ?? Options.Create(new PythonSettings()),
            new EmbeddedPythonExecutableResolver()));
        services.TryAddSingleton<ITrainingOrchestrator>(sp => new TrainingOrchestrator(
            UnavailablePythonService.Instance,
            new IndicatorChannelExporter(
                new ReadOnlyMetadataMarketDataProvider(sp.GetRequiredService<IReadOnlyMarketDataSource>()),
                sp.GetRequiredService<IIndicatorFactory>()),
            sp.GetService<ILogger<TrainingOrchestrator>>(),
            executableResolver: sp.GetRequiredService<IPythonExecutableResolver>(),
            limitSource: sp.GetService<ITrainingLimitSource>(),
            trainingBudgetCoordinator: SandboxTrainingBudget(sp.GetService<ITrainingLimitSource>()),
            quarantineStore: sp.GetService<IOhlcQuarantineStore>(),
            admissionGate: sp.GetService<IExecutionAdmissionGate>()));
        services.TryAddSingleton<ISandboxedExecutionGateway>(sp => new SandboxedExecutionGateway(
            sp.GetRequiredService<ITrainingOrchestrator>(),
            sp.GetRequiredService<IPythonExecutableResolver>(),
            sp.GetRequiredService<SandboxedExecutionSettings>(),
            sp.GetService<ILogger<SandboxedExecutionGateway>>(),
            sp.GetRequiredService<IOptions<MarketDataSettings>>().Value,
            modelRegistry: sp.GetService<IModelGenerationRegistry>(),
            portfolioSettings: sp.GetService<RlPortfolioSettings>(),
            limitSource: sp.GetService<ITrainingLimitSource>(),
            quarantineStore: sp.GetService<IOhlcQuarantineStore>(),
            admissionGate: sp.GetService<IExecutionAdmissionGate>()));
        return services;
    }

    // One coordinator for the orchestrator's life, so for every job of the server; it is not the container's shared coordinator.
    private static TrainingBudgetCoordinator? SandboxTrainingBudget(ITrainingLimitSource? source)
    {
        if (source is null)
        {
            return null;
        }

        TrainingLimitSnapshot snapshot = source.Capture();
        long ceiling = ResourceBudgetCoordinator.CeilingFor(Math.Min(snapshot.BudgetBytes, snapshot.HardBudgetBytes));
        return new TrainingBudgetCoordinator(new ResourceBudgetCoordinator(explicitCeilingBytes: ceiling));
    }
}
