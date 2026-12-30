using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Campuchia;

internal static class EventConfiguration
{
    internal static void AddEvents(this IServiceCollection services)
    {
        services.TryAddSingleton(new JournalTime(TimeProvider.System));

        services.AddSingleton<Events>();

        services.AddSingleton<ShareUpdates>();

        services.TryAddSingleton<SettlementReader>();
    }
}
