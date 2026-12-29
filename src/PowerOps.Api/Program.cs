using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PowerOps.Api;
using PowerOps.Application;
using PowerOps.Infrastructure;
using PowerOps.Infrastructure.Messaging;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;
var demoMode = builder.Configuration.GetValue<bool>("DemoMode");

// The only sign-in so far is a list of demo identities, which must never reach a real environment.
if (!builder.Environment.IsDevelopment())
    throw new InvalidOperationException("PowerOps only has demo sign-in and will not start outside Development. Configure OIDC first.");

if (args.Contains("migrate"))
{
    // Uses the admin login, which the running API never sees.
    var options = new DbContextOptionsBuilder<PowerOpsDb>().UseSqlServer(
        builder.Configuration.GetConnectionString("Admin") ?? throw new InvalidOperationException("ConnectionStrings:Admin is not set."),
        sql => sql.CommandTimeout(120)).Options;
    await using var db = new PowerOpsDb(options);
    await db.Database.MigrateAsync();
    Console.WriteLine("Migrations applied.");
    if (demoMode)
    {
        await new DemoSeeder(db, TimeProvider.System).SeedAsync();
        Console.WriteLine("Demo data ready.");
    }
    return;
}

var rabbit = services.AddPowerOpsCore(builder.Configuration);
services.AddHttpContextAccessor();
services.AddScoped<ICurrentUser, HttpCurrentUser>();
services.AddScoped<ForecastQueries>();
services.AddScoped<CapacityQueries>();
services.AddScoped<ReservationService>();
services.AddScoped<AuditQueries>();
services.AddScoped<SiteScope>();
services.AddScoped<PowerQueries>();
services.AddScoped<InventoryQueries>();
services.AddScoped<AlertService>();
services.AddScoped<ScenarioService>();
services.AddSingleton<SimulatorControl>();
services.AddSingleton<SimulatedPlant>();
services.AddSingleton<IDeviceAdapter, SimulatedModbusAdapter>();
services.AddSingleton<IDeviceAdapter, SimulatedSnmpAdapter>();
services.AddSingleton<IDeviceAdapter, SimulatedBacnetAdapter>();
services.AddSingleton<PowerOps.Api.Controllers.DemoOnlyFilter>();
services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
services.AddSingleton<SignalRNotifier>();
services.AddSingleton<LiveFeed>();
var health = services.AddHealthChecks().AddDbContextCheck<PowerOpsDb>();
if (rabbit.Enabled)
{
    // The worker ingests, sends the outbox and expires reservations.
    services.AddSingleton<IReadingSink, RabbitReadingSink>();
    services.AddHostedService<LiveRelay>();
    // Pages still load without the broker, so this only marks the API as degraded.
    health.AddCheck<BrokerHealth>("rabbitmq", HealthStatus.Degraded);
}
else
{
    services.AddSingleton<ILiveNotifier>(sp => sp.GetRequiredService<SignalRNotifier>());
    services.AddSingleton<IReadingSink, DirectReadingSink>();
    services.AddBackgroundWork();
}
if (demoMode && builder.Configuration.GetValue("Simulator:Enabled", true)) services.AddHostedService<SimulatedCollector>();

services.AddAuthentication(DemoAuthentication.Scheme)
    .AddScheme<AuthenticationSchemeOptions, DemoAuthentication>(DemoAuthentication.Scheme, null);
services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
    .AddPolicy(Policies.Operate, p => p.RequireRole(nameof(Role.Operator), nameof(Role.Administrator)))
    .AddPolicy(Policies.Plan, p => p.RequireRole(nameof(Role.CapacityPlanner), nameof(Role.Administrator)))
    .AddPolicy(Policies.Administer, p => p.RequireRole(nameof(Role.Administrator)));

services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
services.AddProblemDetails(o => o.CustomizeProblemDetails = c => c.ProblemDetails.Extensions["correlationId"] = c.HttpContext.TraceIdentifier);
services.AddExceptionHandler<DomainExceptionHandler>();
services.AddOpenApi();

var app = builder.Build();
app.Logger.LogInformation("Telemetry goes {Route}", rabbit.Enabled ? "through RabbitMQ to the worker" : "straight to ingestion in this process, without a broker");
app.UseMiddleware<CorrelationMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapHub<LiveHub>(LiveHub.Path);
app.MapOpenApi().AllowAnonymous();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready").AllowAnonymous();
app.Run();

public partial class Program;
