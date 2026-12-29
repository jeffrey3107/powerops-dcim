using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using PowerOps.Application;
using PowerOps.Domain;
using PowerOps.Infrastructure;
using PowerOps.Infrastructure.Messaging;
using RabbitMQ.Client;

// Run through scripts/load.sh, which gives it a database and queues of its own.
var config = new ConfigurationBuilder().AddEnvironmentVariables().Build();
var options = new DbContextOptionsBuilder<PowerOpsDb>().UseSqlServer(config.GetConnectionString("Admin")).Options;
await using var db = new PowerOpsDb(options);
var name = db.Database.GetDbConnection().Database;
if (!name.StartsWith("PowerOps_Isolated_")) throw new InvalidOperationException($"Refusing to touch {name}. Use scripts/load.sh.");

var settings = RabbitSettings.From(config);
var topology = new RabbitTopology(settings);
await using var connection = new RabbitConnection(settings, topology, NullLogger<RabbitConnection>.Instance);

if (args.Contains("cleanup"))
{
    await db.Database.EnsureDeletedAsync();
    if (!settings.Enabled) return 0;
    await using var channel = await connection.OpenChannelAsync(null, default);
    foreach (var queue in new[] { topology.Readings, topology.Dead }) await channel.QueueDeleteAsync(queue, false, false);
    foreach (var exchange in new[] { topology.Exchange, topology.DeadExchange, topology.Live }) await channel.ExchangeDeleteAsync(exchange);
    return 0;
}

using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = 100 }) { BaseAddress = new(config["POWEROPS_API"]!) };
http.DefaultRequestHeaders.Add("X-Demo-User", "admin");
var ok = true;
void Report(string what, List<double> ms, int errors, double seconds)
{
    ms.Sort();
    double P(double p) => ms[(int)Math.Min(ms.Count - 1, Math.Ceiling(ms.Count * p) - 1)];
    Console.WriteLine($"{what,-34} {ms.Count / seconds,7:0} per s   p50 {P(.5),6:0.0} ms   p95 {P(.95),6:0.0} ms   p99 {P(.99),6:0.0} ms   errors {errors}");
    ok &= errors == 0;
}

// 1. Page reads: the three heaviest screens.
string[] paths = [$"sites/{DemoSeeder.OttawaId}/overview", $"sites/{DemoSeeder.OttawaId}/racks", $"sites/{DemoSeeder.OttawaId}/power-topology"];
foreach (var path in paths) await http.GetAsync("/api/v1/" + path);
foreach (var users in new[] { 1, 10, 50 })
{
    var (all, errors, clock) = (new List<double>(), 0, Stopwatch.StartNew());
    await Task.WhenAll(Enumerable.Range(0, users).Select(async u =>
    {
        for (var i = u; clock.Elapsed.TotalSeconds < 6; i++)
        {
            var t = Stopwatch.GetTimestamp();
            using var response = await http.GetAsync("/api/v1/" + paths[i % paths.Length]);
            await response.Content.ReadAsByteArrayAsync();
            lock (all) { all.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds); if (!response.IsSuccessStatusCode) errors++; }
        }
    }));
    Report($"Page reads, {users} at once", all, errors, clock.Elapsed.TotalSeconds);
}

// 2. Reservations: everyone wants space at one site, so every request waits for the same lock.
{
    var racks = await db.Racks.Where(r => db.Rooms.Any(m => m.Id == r.RoomId && m.SiteId == DemoSeeder.OttawaId)).Select(r => r.Id).ToListAsync();
    var (all, errors, created, clock) = (new List<double>(), 0, 0, Stopwatch.StartNew());
    var work = new Queue<(Guid Rack, int U)>(Enumerable.Range(0, 300).Select(i => (racks[i % racks.Count], 1 + i / racks.Count % 42)));
    await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
    {
        while (true)
        {
            (Guid Rack, int U) next;
            lock (work) if (!work.TryDequeue(out next)) return;
            var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/racks/{next.Rack}/reservations")
                { Content = JsonContent.Create(new { name = "load", type = "Server", startU = next.U, heightU = 1, ratedPowerKw = 0.01, weightKg = 1, holdDays = 1, reason = "load test" }) };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            var t = Stopwatch.GetTimestamp();
            using var response = await http.SendAsync(request);
            lock (all)
            {
                all.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                if (response.StatusCode == HttpStatusCode.Created) created++;
                else if (response.StatusCode != HttpStatusCode.Conflict) errors++;
            }
        }
    }));
    Report("Reservations, 20 at once, one site", all, errors, clock.Elapsed.TotalSeconds);
    var placements = await db.Placements.AsNoTracking().Where(p => racks.Contains(p.RackId)).ToListAsync();
    var overlaps = placements.GroupBy(p => p.RackId).Sum(g => g.SelectMany(p => Enumerable.Range(p.StartU, p.HeightU)).GroupBy(u => u).Count(u => u.Count() > 1));
    Console.WriteLine($"  {created} booked, {all.Count - created - errors} refused, {overlaps} overlapping units");
    ok &= overlaps == 0 && created > 0;
}

// 3. Telemetry: a backlog through RabbitMQ, one worker, one SQL transaction per reading.
{
    const int total = 5_000;
    var sensors = await db.Sensors.AsNoTracking().ToListAsync();
    var start = DateTime.UtcNow.AddMinutes(-20);
    var before = await db.TelemetrySamples.CountAsync();
    var readings = Enumerable.Range(0, total).Select(i => { var s = sensors[i % sensors.Count]; return new Reading(Guid.NewGuid(), s.Id, s.MetricType, s.Unit, start.AddMilliseconds(i * 100), 20); }).ToList();
    await using var publisher = new RabbitPublisher(connection);
    var clock = Stopwatch.StartNew();
    await new RabbitReadingSink(publisher, topology).SendAsync(readings, default);
    var published = clock.Elapsed.TotalSeconds;
    var stored = 0;
    while (stored < total && clock.Elapsed.TotalSeconds < 90) { await Task.Delay(200); stored = await db.TelemetrySamples.CountAsync() - before; }
    Console.WriteLine($"{"Telemetry, one worker",-34} {stored / clock.Elapsed.TotalSeconds,7:0} per s   {stored} of {total} stored in {clock.Elapsed.TotalSeconds:0.0} s, accepted by the broker in {published:0.0} s");
    ok &= stored == total;
}
return ok ? 0 : 1;
