using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using PowerOps.Api;
using PowerOps.Application;
using PowerOps.Infrastructure;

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

services.AddDbContext<PowerOpsDb>(o => o.UseSqlServer(
    builder.Configuration.GetConnectionString("PowerOps") ?? throw new InvalidOperationException("ConnectionStrings:PowerOps is not set.")));
services.AddScoped<IPowerOpsDb>(sp => sp.GetRequiredService<PowerOpsDb>());
services.AddSingleton(TimeProvider.System);
services.AddHttpContextAccessor();
services.AddScoped<ICurrentUser, HttpCurrentUser>();
services.AddScoped<SitePower>();
services.AddScoped<CapacityQueries>();
services.AddScoped<ReservationService>();
services.AddScoped<ReservationExpiry>();
services.AddScoped<AuditQueries>();
services.AddScoped<SiteScope>();
services.AddScoped<PowerQueries>();
services.AddScoped<InventoryQueries>();
services.AddScoped<AlertService>();
services.AddScoped<TelemetryIngestion>();
services.AddScoped<ScenarioService>();
services.AddSingleton<SimulatorControl>();
services.AddSingleton<PowerOps.Api.Controllers.DemoOnlyFilter>();
services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
services.AddSingleton<ILiveNotifier, SignalRNotifier>();
services.AddHostedService<OutboxDispatcher>();
services.AddHostedService<ReservationSweeper>();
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
services.AddHealthChecks().AddDbContextCheck<PowerOpsDb>();

var app = builder.Build();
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
