using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PowerOps.Application;
using PowerOps.Infrastructure.Messaging;

namespace PowerOps.Infrastructure;

/// <summary>Registrations shared by the API and the worker.</summary>
public static class Setup
{
    public static RabbitSettings AddPowerOpsCore(this IServiceCollection services, IConfiguration config)
    {
        var connection = config.GetConnectionString("PowerOps") ?? throw new InvalidOperationException("ConnectionStrings:PowerOps is not set.");
        services.AddDbContext<PowerOpsDb>(o => o.UseSqlServer(connection));
        services.AddScoped<IPowerOpsDb>(sp => sp.GetRequiredService<PowerOpsDb>());
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<TelemetryIngestion>();
        services.AddScoped<ReservationExpiry>();
        services.AddScoped<SitePower>();
        services.AddScoped<CapacityRecorder>();
        services.AddScoped<TicketSync>();
        services.AddSingleton<ITicketSystem, SimulatedTicketSystem>();

        var rabbit = RabbitSettings.From(config);
        services.AddSingleton(rabbit);
        services.AddSingleton<RabbitTopology>();
        services.AddSingleton<RabbitConnection>();
        services.AddSingleton<RabbitPublisher>();
        services.AddSingleton<DeadLetters>();
        return rabbit;
    }

    /// <summary>Work that needs no web request. The worker runs it, or the API when there is no broker.</summary>
    public static IServiceCollection AddBackgroundWork(this IServiceCollection services)
    {
        services.AddSingleton<TelemetryTicker>();
        services.AddHostedService(sp => sp.GetRequiredService<TelemetryTicker>());
        services.AddHostedService<OutboxDispatcher>();
        services.AddHostedService<ReservationSweeper>();
        services.AddHostedService<TicketWorker>();
        services.AddHostedService<CapacityWorker>();
        return services;
    }
}

public class BrokerHealth(RabbitConnection connection) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default) =>
        Task.FromResult(connection.IsOpen ? HealthCheckResult.Healthy() : new HealthCheckResult(context.Registration.FailureStatus, "Not connected to RabbitMQ."));
}
