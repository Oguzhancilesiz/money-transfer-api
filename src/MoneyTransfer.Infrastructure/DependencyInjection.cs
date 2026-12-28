using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MoneyTransfer.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddBanking(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<BankingDbContext>((provider, options) =>
        {
            var connectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString("Banking")
                ?? throw new InvalidOperationException("Connection string 'Banking' is missing.");
            options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure());
        });

        services.AddOptions<TransferLimitOptions>()
            .Bind(configuration.GetSection(TransferLimitOptions.Section))
            .Validate(o => o.IsComplete(), "Every supported currency needs a transfer limit and the time zone must exist.")
            .ValidateOnStart();

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<TransferService>();
        services.AddScoped<ReconciliationService>();
        return services;
    }
}