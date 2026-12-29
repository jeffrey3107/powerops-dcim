using Microsoft.Extensions.Logging.Abstractions;
using PowerOps.Application;
using PowerOps.Domain;
using PowerOps.Infrastructure;

namespace PowerOps.UnitTests;

public class CapacityTrendTests
{
    private static readonly DateOnly Start = new(2026, 1, 1);
    private static List<CapacityDay> Days(int count, Func<int, double> kw) =>
        Enumerable.Range(0, count).Select(i => new CapacityDay { Day = Start.AddDays(i), DesignKw = (decimal)kw(i) }).ToList();

    [Fact]
    public void Steady_growth_gives_the_exact_date()
    {
        // 20 kW on day 0, a tenth more each day: 22.9 on day 29, so 30 kW is 71 days later.
        var trend = CapacityTrend.Fit(Days(30, i => 20 + i * 0.1), 30)!;
        Assert.Equal(0.1, trend.KwPerDay, 6);
        Assert.Equal(22.9, trend.LineTodayKw, 6);
        Assert.Equal(1, trend.RSquared, 6);
        Assert.Equal(Start.AddDays(100), trend.FullOn);
    }

    [Fact]
    public void Uneven_growth_widens_the_range_around_the_date()
    {
        var trend = CapacityTrend.Fit(Days(60, i => 20 + i * 0.1 + (i % 2 == 0 ? 0.6 : -0.6)), 35)!;
        Assert.True(trend.RSquared < 1);
        Assert.True(trend.Earliest < trend.FullOn && trend.FullOn < trend.Latest);
    }

    [Fact]
    public void Too_little_history_gives_no_forecast() => Assert.Null(CapacityTrend.Fit(Days(CapacityTrend.MinimumDays - 1, i => i), 100));

    [Theory, InlineData(0), InlineData(-0.1), InlineData(0.001)]
    public void Flat_falling_or_very_slow_growth_gives_no_date(double perDay) =>
        Assert.Null(CapacityTrend.Fit(Days(30, i => 20 + i * perDay), 40)!.FullOn);

    [Fact]
    public void A_site_over_its_limit_is_full_today() => Assert.Equal(Start.AddDays(29), CapacityTrend.Fit(Days(30, _ => 50), 40)!.FullOn);
}

public class ProtocolTests
{
    private static readonly DateTime At = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static Sensor Sensor(DeviceProtocol p, decimal nominal = 23.456m) => new()
        { Id = Guid.NewGuid(), Protocol = p, MetricType = p == DeviceProtocol.Bacnet ? MetricType.InletTemperature : MetricType.ItPower, Unit = p == DeviceProtocol.Bacnet ? "°C" : "kW", DisplayName = "x", NominalValue = nominal, ExpectedIntervalSeconds = 60 };

    [Fact]
    public async Task Every_protocol_returns_the_value_the_device_measured()
    {
        var plant = new SimulatedPlant();
        IDeviceAdapter[] adapters = [new SimulatedModbusAdapter(plant), new SimulatedSnmpAdapter(plant), new SimulatedBacnetAdapter(plant)];
        Assert.Equal(Enum.GetValues<DeviceProtocol>().Order(), adapters.Select(a => a.Protocol).Order());
        var sensors = adapters.Select(a => Sensor(a.Protocol)).ToList();
        var readings = await SimulatedCollector.ReadAllAsync(adapters, sensors, At, NullLogger.Instance, default);
        Assert.Equal(3, readings.Count);
        foreach (var s in sensors) Assert.Equal(plant.Measure(s, At), readings.Single(r => r.SensorId == s.Id));
    }

    [Fact]
    public void Modbus_puts_the_high_word_first()
    {
        Assert.Equal([1, 0x86A0], SimulatedModbusAdapter.ToRegisters(100_000));
        Assert.Equal(100m, SimulatedModbusAdapter.KwFrom([1, 0x86A0]));
        Assert.Equal(-1.5m, SimulatedModbusAdapter.KwFrom(SimulatedModbusAdapter.ToRegisters(-1500)));
    }

    [Fact]
    public void Bacnet_not_a_number_is_refused() => Assert.Throws<FormatException>(() => SimulatedBacnetAdapter.CelsiusFrom([0x7F, 0xC0, 0, 0]));

    private class Broken : IDeviceAdapter
    {
        public DeviceProtocol Protocol => DeviceProtocol.Modbus;
        public Task<IReadOnlyList<Reading>> ReadAsync(IReadOnlyList<Sensor> s, DateTime at, CancellationToken ct) => throw new IOException("no route to device");
    }

    [Fact]
    public async Task One_failing_protocol_does_not_stop_the_others()
    {
        var snmp = Sensor(DeviceProtocol.Snmp);
        var readings = await SimulatedCollector.ReadAllAsync([new Broken(), new SimulatedSnmpAdapter(new())], [Sensor(DeviceProtocol.Modbus), snmp], At, NullLogger.Instance, default);
        Assert.Equal(snmp.Id, Assert.Single(readings).SensorId);
    }

    [Fact]
    public void Ticket_retries_slow_down_to_five_minutes() =>
        Assert.Equal([2, 4, 8, 300, 300], new[] { 1, 2, 3, 9, 1000 }.Select(n => (int)Ticket.DelayAfter(n).TotalSeconds));
}
