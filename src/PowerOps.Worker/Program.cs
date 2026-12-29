using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PowerOps.Application;
using PowerOps.Infrastructure;
using PowerOps.Infrastructure.Messaging;

// Processes telemetry from RabbitMQ, sends the outbox and expires reservations.
// It has no business routes. The web server is only here to answer health checks.
var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;

if (!services.AddPowerOpsCore(builder.Configuration).Enabled)
    throw new InvalidOperationException("RabbitMq:Host is not set. Without a broker, the API does this work itself and no worker is needed.");
services.AddSingleton<ILiveNotifier, RabbitLiveNotifier>();
services.AddBackgroundWork();
services.AddSingleton<TelemetryConsumer>();
services.AddHostedService(sp => sp.GetRequiredService<TelemetryConsumer>());
services.AddHealthChecks().AddDbContextCheck<PowerOpsDb>().AddCheck<ConsumerHealth>("telemetry-consumer");

var app = builder.Build();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready");
app.Run();

internal class ConsumerHealth(TelemetryConsumer consumer) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default) =>
        Task.FromResult(consumer.Subscribed ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Not subscribed to the telemetry queue."));
}
