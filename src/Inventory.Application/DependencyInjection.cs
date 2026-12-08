using Inventory.Application.Abstractions;
using Inventory.Application.Commands;
using Inventory.Application.Queries;
using Inventory.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddScoped(sp => new ConcurrencyRetryPolicy(sp.GetRequiredService<IUnitOfWork>()));

        services.AddScoped<CreateItemHandler>();
        services.AddScoped<RestockItemHandler>();
        services.AddScoped<AdjustStockHandler>();
        services.AddScoped<CreateReservationHandler>();
        services.AddScoped<ConfirmReservationHandler>();
        services.AddScoped<ReleaseReservationHandler>();

        services.AddScoped<GetItemBySkuHandler>();
        services.AddScoped<ListItemsHandler>();
        services.AddScoped<ListMovementsHandler>();
        services.AddScoped<GetReservationByIdHandler>();

        return services;
    }
}
