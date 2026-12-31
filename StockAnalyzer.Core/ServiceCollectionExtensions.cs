using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.HistoryCorrection;

namespace StockAnalyzer.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddModelMetadataAnnotationService(this IServiceCollection services)
    {
        services.TryAddSingleton<IModelMetadataAnnotationService, ModelMetadataAnnotationService>();
        return services;
    }

    public static IServiceCollection AddHistoryCorrectionServices(this IServiceCollection services)
    {
        services.TryAddSingleton<IHistorySourceReader, HistorySourceReader>();
        services.TryAddSingleton<StorageAuthorityDetector>();
        services.TryAddSingleton<IStorageBrokerClient, LocalIpcStorageBrokerClient>();
        services.TryAddSingleton<IHistoryTimeFrameRegenerationService, HistoryTimeFrameRegenerationService>();
        services.TryAddSingleton<IHistoryCorrectionTransactionService, HistoryCorrectionTransactionService>();
        return services;
    }
}
