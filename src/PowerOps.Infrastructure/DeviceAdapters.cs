using System.Buffers.Binary;
using PowerOps.Application;
using PowerOps.Domain;

namespace PowerOps.Infrastructure;

/// <summary>
/// Reads devices that speak one protocol and returns values in standard units. Everything after this point,
/// from the queue to the alerts, is the same for every protocol. The adapters here are simulated and open no connections.
/// </summary>
public interface IDeviceAdapter
{
    DeviceProtocol Protocol { get; }
    /// <summary>Leaves out devices that do not answer or answer nonsense, so a silent sensor becomes stale instead of getting a made-up value.</summary>
    Task<IReadOnlyList<Reading>> ReadAsync(IReadOnlyList<Sensor> sensors, DateTime atUtc, CancellationToken ct);
}

/// <summary>The pretend equipment behind every simulated adapter.</summary>
public class SimulatedPlant
{
    public IReadOnlyList<AlertRule> Rules { get; set; } = [];

    public Reading? Measure(Sensor s, DateTime atUtc) =>
        SimulatedSignal.ReadingAt(s, Rules.FirstOrDefault(r => r.SiteId == s.SiteId && r.MetricType == s.MetricType), atUtc);
}

/// <summary>Encodes each value as the device would send it, then decodes it as a real adapter would.</summary>
public abstract class SimulatedAdapter<TRaw>(SimulatedPlant plant) : IDeviceAdapter
{
    public abstract DeviceProtocol Protocol { get; }
    protected abstract TRaw Encode(decimal value);
    protected abstract decimal Decode(TRaw raw);

    public Task<IReadOnlyList<Reading>> ReadAsync(IReadOnlyList<Sensor> sensors, DateTime atUtc, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Reading>>(sensors.Select(s => plant.Measure(s, atUtc)).OfType<Reading>().Select(ThroughDevice).OfType<Reading>().ToList());

    private Reading? ThroughDevice(Reading r)
    {
        // One device sending nonsense must not cost the others their readings.
        try { return r with { Value = Decode(Encode(r.Value)) }; }
        catch (FormatException) { return null; }
    }
}

/// <summary>Power meters: watts as a signed 32-bit number across two 16-bit registers, high word first.</summary>
public class SimulatedModbusAdapter(SimulatedPlant plant) : SimulatedAdapter<ushort[]>(plant)
{
    public override DeviceProtocol Protocol => DeviceProtocol.Modbus;
    protected override ushort[] Encode(decimal kw) => ToRegisters((int)Math.Round(kw * 1000));
    protected override decimal Decode(ushort[] registers) => KwFrom(registers);

    public static ushort[] ToRegisters(int watts) => [(ushort)(watts >> 16), (ushort)watts];
    public static decimal KwFrom(ushort[] r) => r.Length == 2 ? ((r[0] << 16) | r[1]) / 1000m : throw new FormatException("Expected two registers.");
}

/// <summary>PDUs and rack power strips: whole watts as an integer.</summary>
public class SimulatedSnmpAdapter(SimulatedPlant plant) : SimulatedAdapter<int>(plant)
{
    public override DeviceProtocol Protocol => DeviceProtocol.Snmp;
    protected override int Encode(decimal kw) => (int)Math.Round(kw * 1000);
    protected override decimal Decode(int watts) => watts / 1000m;
}

/// <summary>Building sensors: a big-endian 32-bit float in °C.</summary>
public class SimulatedBacnetAdapter(SimulatedPlant plant) : SimulatedAdapter<byte[]>(plant)
{
    public override DeviceProtocol Protocol => DeviceProtocol.Bacnet;
    protected override byte[] Encode(decimal celsius) { var b = new byte[4]; BinaryPrimitives.WriteSingleBigEndian(b, (float)celsius); return b; }
    protected override decimal Decode(byte[] real) => CelsiusFrom(real);

    /// <summary>A sensor with a broken probe often sends "not a number", which must never be stored as a temperature.</summary>
    public static decimal CelsiusFrom(byte[] real) =>
        BinaryPrimitives.ReadSingleBigEndian(real) is var v && float.IsFinite(v) ? Math.Round((decimal)v, 3) : throw new FormatException("The device sent no usable number.");
}
