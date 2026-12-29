using PowerOps.Infrastructure.Messaging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PowerOps.Application;
using PowerOps.Domain;
using PowerOps.Infrastructure;

namespace PowerOps.Api.Controllers;

[ApiController, Route("api/v1/sites")]
public class SitesController(InventoryQueries inventory, PowerQueries power, CapacityQueries capacity, ForecastQueries forecast) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<SiteDto>> List(CancellationToken ct) => inventory.SitesAsync(ct);

    [HttpGet("{siteId:guid}/overview")]
    public Task<OverviewDto> Overview(Guid siteId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct) =>
        power.OverviewAsync(siteId, from?.UtcDateTime, to?.UtcDateTime, ct);

    [HttpGet("{siteId:guid}/energy")]
    public Task<EnergySeriesDto> Energy(Guid siteId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct) =>
        power.EnergySeriesAsync(siteId, from?.UtcDateTime, to?.UtcDateTime, ct);

    [HttpGet("{siteId:guid}/racks")]
    public Task<Page<RackDto>> Racks(Guid siteId, CancellationToken ct, int page = 1, int pageSize = 25) =>
        inventory.RacksAsync(siteId, page, pageSize, ct);

    [HttpGet("{siteId:guid}/sensors")]
    public Task<IReadOnlyList<SensorDto>> Sensors(Guid siteId, CancellationToken ct) => power.SensorsAsync(siteId, ct);

    [HttpGet("{siteId:guid}/power-topology")]
    public Task<TopologyDto> Topology(Guid siteId, CancellationToken ct) => capacity.TopologyAsync(siteId, ct);

    [HttpGet("{siteId:guid}/capacity-forecast")]
    public Task<ForecastDto> Forecast(Guid siteId, CancellationToken ct) => forecast.ForSiteAsync(siteId, ct);
}

[ApiController, Route("api/v1/racks")]
public class RacksController(CapacityQueries capacity, ReservationService reservations) : ControllerBase
{
    [HttpGet("{rackId:guid}")]
    public Task<RackDetailDto> Get(Guid rackId, CancellationToken ct) => capacity.RackAsync(rackId, ct);

    [HttpGet("{rackId:guid}/capacity")]
    public async Task<RackCapacityDto> Capacity(Guid rackId, CancellationToken ct) => (await capacity.RackAsync(rackId, ct)).Capacity;

    /// <summary>201 when created, 200 when the same key and request are sent again, 409 when the equipment does not fit.</summary>
    [HttpPost("{rackId:guid}/reservations"), Authorize(Policy = Policies.Plan)]
    [ProducesResponseType<ReservationDto>(201), ProducesResponseType<ReservationDto>(200), ProducesResponseType(409)]
    public async Task<ActionResult<ReservationDto>> Reserve(Guid rackId, ReserveRequest request, CancellationToken ct)
    {
        var (reservation, created) = await reservations.ReserveAsync(rackId, Request.Headers["Idempotency-Key"], request, ct);
        return StatusCode(created ? 201 : 200, reservation);
    }
}

[ApiController, Route("api/v1/reservations")]
public class ReservationsController(ReservationService reservations) : ControllerBase
{
    [HttpDelete("{id:guid}"), Authorize(Policy = Policies.Plan)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        await reservations.CancelAsync(id, ct);
        return NoContent();
    }
}

[ApiController, Route("api/v1/audit"), Authorize(Policy = Policies.Administer)]
public class AuditController(AuditQueries audit) : ControllerBase
{
    [HttpGet]
    public Task<Page<AuditDto>> List(Guid siteId, string? action, CancellationToken ct, int page = 1, int pageSize = 25) =>
        audit.ListAsync(siteId, action, page, pageSize, ct);
}

[ApiController, Route("api/v1/assets")]
public class AssetsController(InventoryQueries inventory) : ControllerBase
{
    [HttpGet]
    public Task<CursorPage<AssetDto>> List(Guid siteId, string? cursor, string? search, AssetType? type, AssetStatus? status, CancellationToken ct, int limit = 25) =>
        inventory.AssetsAsync(siteId, cursor, limit, search, type, status, ct);
}

[ApiController, Route("api/v1/sensors")]
public class SensorsController(PowerQueries power) : ControllerBase
{
    [HttpGet("{id:guid}/telemetry")]
    public Task<TelemetrySeriesDto> Telemetry(Guid id, DateTimeOffset? from, DateTimeOffset? to, int? resolution, CancellationToken ct) =>
        power.TelemetryAsync(id, from?.UtcDateTime, to?.UtcDateTime, resolution, ct);
}

public record AcknowledgeRequest(string? Reason);

[ApiController, Route("api/v1/alerts")]
public class AlertsController(AlertService alerts) : ControllerBase
{
    [HttpGet]
    public Task<Page<AlertDto>> List(Guid siteId, AlertStatus? status, AlertSeverity? severity, CancellationToken ct, int page = 1, int pageSize = 25) =>
        alerts.ListAsync(siteId, status, severity, page, pageSize, ct);

    [HttpGet("{id:guid}/events")]
    public Task<IReadOnlyList<AlertEventDto>> Events(Guid id, CancellationToken ct) => alerts.EventsAsync(id, ct);

    [HttpPost("{id:guid}/acknowledgements"), Authorize(Policy = Policies.Operate)]
    public Task<AlertDto> Acknowledge(Guid id, AcknowledgeRequest request, CancellationToken ct) => alerts.AcknowledgeAsync(id, request.Reason, ct);
}

public record DemoUserDto(string Name, Role Role);
public record ScenarioRequest(Guid SensorId, Scenario Scenario);
public record SimulatorDto(bool Paused);
public record ReplayDto(int Moved);
public record TicketSystemDto(TicketSystemMode Mode);

/// <summary>Demo tools. Every route answers 404 unless DemoMode is on.</summary>
[ApiController, Route("api/v1/demo"), ServiceFilter<DemoOnlyFilter>]
public class DemoController(ScenarioService scenarios, SimulatorControl simulator, DeadLetters pipeline) : ControllerBase
{
    [HttpGet("users"), AllowAnonymous]
    public IEnumerable<DemoUserDto> Users() => DemoAuthentication.Identities.Select(i => new DemoUserDto(i.Name, i.Role));

    [HttpPost("scenarios"), Authorize(Policy = Policies.Administer)]
    public Task<ScenarioResult> Run(ScenarioRequest request, CancellationToken ct) => scenarios.RunAsync(request.SensorId, request.Scenario, ct);

    [HttpGet("simulator"), Authorize(Policy = Policies.Administer)]
    public SimulatorDto Simulator() => new(simulator.Paused);

    [HttpPut("simulator"), Authorize(Policy = Policies.Administer)]
    public SimulatorDto SetSimulator(SimulatorDto request) { simulator.Paused = request.Paused; return request; }

    [HttpGet("ticket-system"), Authorize(Policy = Policies.Administer)]
    public async Task<TicketSystemDto> TicketSystem([FromServices] PowerOpsDb db, CancellationToken ct) => new(await SimulatedTicketSystem.ModeAsync(db, ct));

    [HttpPut("ticket-system"), Authorize(Policy = Policies.Administer)]
    public async Task<TicketSystemDto> SetTicketSystem(TicketSystemDto request, [FromServices] PowerOpsDb db, CancellationToken ct)
    {
        if (!Enum.IsDefined(request.Mode)) throw new InvalidRequestException("mode", "mode is not known.");
        var row = await db.SimulatedTicketSystem.FindAsync([1], ct);
        if (row is null) db.SimulatedTicketSystem.Add(row = new() { Id = 1 });
        row.Mode = request.Mode;
        await db.SaveChangesAsync(ct);
        return request;
    }

    [HttpGet("pipeline"), Authorize(Policy = Policies.Administer)]
    public Task<PipelineDto> Pipeline(CancellationToken ct) => pipeline.StatusAsync(ct);

    [HttpPost("pipeline/invalid-reading"), Authorize(Policy = Policies.Administer)]
    public async Task<IActionResult> SendInvalid(CancellationToken ct) { await pipeline.SendInvalidAsync(ct); return NoContent(); }

    [HttpPost("pipeline/replay"), Authorize(Policy = Policies.Administer)]
    public async Task<ReplayDto> Replay(CancellationToken ct) => new(await pipeline.ReplayAsync(ct));
}

public class DemoOnlyFilter(IConfiguration config) : Microsoft.AspNetCore.Mvc.Filters.IResourceFilter
{
    public void OnResourceExecuting(Microsoft.AspNetCore.Mvc.Filters.ResourceExecutingContext context)
    {
        if (!config.GetValue<bool>("DemoMode")) context.Result = new NotFoundResult();
    }
    public void OnResourceExecuted(Microsoft.AspNetCore.Mvc.Filters.ResourceExecutedContext context) { }
}
