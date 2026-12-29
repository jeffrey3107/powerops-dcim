using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PowerOps.Application;
using PowerOps.Domain;
using PowerOps.Infrastructure;

namespace PowerOps.IntegrationTests;

/// <summary>Runs the real API against a throwaway database on the real SQL Server. The simulator is off, so tests control every reading.</summary>
public class AppFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly string _connection;

    public AppFixture()
    {
        var admin = Environment.GetEnvironmentVariable("ConnectionStrings__Admin")
            ?? throw new InvalidOperationException("These tests need SQL Server. Start it from the infra repo, then run scripts/test.sh.");
        _connection = new SqlConnectionStringBuilder(admin) { InitialCatalog = $"PowerOps_Test_{Guid.NewGuid():N}" }.ConnectionString;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:PowerOps", _connection);
        builder.UseSetting("Simulator:Enabled", "false");
        foreach (var (key, value) in Settings) builder.UseSetting(key, value);
    }

    /// <summary>No broker by default, so these tests run the whole app in one process.</summary>
    protected virtual Dictionary<string, string> Settings { get; } = new() { ["RabbitMq:Host"] = "" };
    protected string Connection => _connection;
    protected virtual Task CleanUpAsync() => Task.CompletedTask;

    public PowerOpsDb NewDb() => new(new DbContextOptionsBuilder<PowerOpsDb>().UseSqlServer(_connection).Options);

    async Task IAsyncLifetime.InitializeAsync()
    {
        await using var db = NewDb();
        await db.Database.MigrateAsync();
        await new DemoSeeder(db, TimeProvider.System).SeedAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await CleanUpAsync();
        await using var db = NewDb();
        await db.Database.EnsureDeletedAsync();
    }

    public HttpClient As(string? user)
    {
        var client = CreateClient();
        if (user is not null) client.DefaultRequestHeaders.Add("X-Demo-User", user);
        return client;
    }

    public async Task<T> GetAsync<T>(string user, string path) => (await As(user).GetFromJsonAsync<T>(path, Json))!;

    public async Task<IngestResult> IngestAsync(Reading reading)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TelemetryIngestion>().IngestAsync(reading, default);
    }

    /// <summary>A sensor of its own for each test, so tests do not disturb one another.</summary>
    public async Task<Sensor> NewSensorAsync(MetricType metric = MetricType.InletTemperature)
    {
        await using var db = NewDb();
        var sensor = new Sensor { Id = Guid.NewGuid(), SiteId = DemoSeeder.WestId, MetricType = metric, Unit = metric == MetricType.InletTemperature ? "°C" : "kW",
            DisplayName = $"Test {Guid.NewGuid():N}", ExpectedIntervalSeconds = 60 };
        db.Sensors.Add(sensor);
        await db.SaveChangesAsync();
        return sensor;
    }

    public static Reading Read(Sensor s, decimal value, DateTime at, Guid? id = null) => new(id ?? Guid.NewGuid(), s.Id, s.MetricType, s.Unit, at, value);
}

[CollectionDefinition("app")]
public class AppCollection : ICollectionFixture<AppFixture>;
