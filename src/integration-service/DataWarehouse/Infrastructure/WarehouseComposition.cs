using DataWarehouse.Configuration;
using DataWarehouse.Controllers;
using DataWarehouse.Services;
using Microsoft.Extensions.DependencyInjection;
using shared.Logging;

namespace DataWarehouse.Infrastructure
{
    // Wiring of the warehouse node, in one place, so the running node and the tests
    // compose exactly the same services.
    public static class WarehouseComposition
    {
        public static IServiceCollection AddWarehouse(
            this IServiceCollection services,
            WarehouseSettings settings,
            FileLogger logger,
            TimeProvider clock,
            Func<double> faultSampler)
        {
            ArgumentNullException.ThrowIfNull(services);
            services.AddSingleton(settings);
            services.AddSingleton(logger);
            services.AddSingleton(clock);
            services.AddSingleton(new FaultState(FaultSettings.None));
            services.AddSingleton(provider => new FaultInjectionMiddleware(
                provider.GetRequiredService<FaultState>(), faultSampler));

            services.AddSingleton<MessagePublishService>();
            services.AddSingleton<SubscriptionService>();
            services.AddSingleton<DeliveryLeaseService>();
            services.AddSingleton<DeliveryStateService>();
            return AddWarehouseControllers(services);
        }

        // Content negotiation: the format follows the Accept header, and ?format=json|xml
        // overrides it, so a client can pick the representation it wants.
        private static IServiceCollection AddWarehouseControllers(IServiceCollection services)
        {
            services.AddControllers(options =>
                {
                    options.Filters.Add<BoundaryExceptionFilter>();
                    options.RespectBrowserAcceptHeader = true;
                    options.ReturnHttpNotAcceptable = true;
                    options.FormatterMappings.SetMediaTypeMappingForFormat("json", "application/json");
                    options.FormatterMappings.SetMediaTypeMappingForFormat("xml", "application/xml");
                })
                .AddXmlSerializerFormatters()
                .AddApplicationPart(typeof(MessagesController).Assembly);
            return services;
        }
    }
}
