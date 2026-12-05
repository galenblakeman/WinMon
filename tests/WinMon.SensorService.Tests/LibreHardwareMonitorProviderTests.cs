using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.Hardware.Gpu;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.SensorService.Tests;

[TestFixture]
public sealed class LibreHardwareMonitorProviderTests
{
    [Test]
    public async Task PeripheralReadBeforeOpenIsEmptyAndCancellationStillWins()
    {
        await using var provider = new LibreHardwareMonitorProvider();
        Assert.That(provider.ReadPeripherals(PeripheralCategory.Motherboard, CancellationToken.None),
            Is.EqualTo(default(PeripheralSensorPass)));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.That(() => provider.ReadPeripherals(PeripheralCategory.Gpu, cancellation.Token),
            Throws.InstanceOf<OperationCanceledException>());
    }

    [Test]
    public async Task CpuRequiresExactlyOnePackageAndAnOpenProviderAtTheEntryPoint()
    {
        await using var provider = new LibreHardwareMonitorProvider();
        var cpu = new Hardware(HardwareType.Cpu, [], []);
        Assert.That(() => provider.ReadCpuAsync(CancellationToken.None), Throws.TypeOf<InvalidOperationException>());
        Assert.That(provider.ReadCpu([]), Is.EqualTo(default((SensorReading?, CpuPackagePowerReading?))));
        Assert.That(provider.ReadCpu([cpu, cpu]), Is.EqualTo(default((SensorReading?, CpuPackagePowerReading?))));
    }

    [TestCase("CPU Package")]
    [TestCase("Package")]
    public async Task CpuRefreshesPackagePowerAndKeepsItsSelectedTemperatureChannel(string powerName)
    {
        await using var provider = new LibreHardwareMonitorProvider();
        var temperature = new Sensor(SensorType.Temperature, "CPU Package", 52);
        var fallback = new Sensor(SensorType.Temperature, "Core (Tdie)", 48);
        var power = new Sensor(SensorType.Power, powerName, 44);
        var child = new Hardware(HardwareType.Cpu, [temperature, fallback], []);
        var cpu = new Hardware(HardwareType.Cpu, [power], [child]);

        var first = provider.ReadCpu([cpu]);

        Assert.That(first.Temperature?.Celsius, Is.EqualTo(52));
        Assert.That(first.PackagePower?.Watts, Is.EqualTo(44));
        Assert.That(child.Updates, Is.EqualTo(1));
        temperature.Refreshes = false;
        power.Refreshes = false;

        var second = provider.ReadCpu([cpu]);

        Assert.That(second.Temperature?.SensorId, Is.EqualTo(first.Temperature?.SensorId));
        Assert.That(second.Temperature?.Celsius, Is.Null);
        Assert.That(second.PackagePower, Is.Null);
    }

    [Test]
    public async Task AmbiguousPackagePowerLeavesTemperatureAvailable()
    {
        await using var provider = new LibreHardwareMonitorProvider();
        var cpu = new Hardware(HardwareType.Cpu,
        [
            new Sensor(SensorType.Power, "CPU Package", 44), new Sensor(SensorType.Power, "Package", 45),
            new Sensor(SensorType.Temperature, "CPU Package", 46)
        ], []);

        var reading = provider.ReadCpu([cpu]);

        Assert.That(reading.Temperature?.Celsius, Is.EqualTo(46));
        Assert.That(reading.PackagePower, Is.Null);
    }

    [Test]
    public void BoardRefreshesVisibleTemperaturesVoltagesAndHiddenFansAndRejectsStaleReadings()
    {
        var board = new Hardware(HardwareType.Motherboard,
        [
            new Sensor(SensorType.Temperature, "Board", 45),
            new Sensor(SensorType.Temperature, "Hidden", 96) { IsDefaultHidden = true },
            new Sensor(SensorType.Temperature, "Stale", 95) { Refreshes = false },
            new Sensor(SensorType.Fan, "cpu fan", 1520) { IsDefaultHidden = true },
            new Sensor(SensorType.Fan, "Overspeed", 30001),
            new Sensor(SensorType.Fan, " ", 1000),
            new Sensor(SensorType.Voltage, "Rail", 1.5f)
        ], []);
        List<HardwareFanReading> fans = [];
        List<HardwareSensorReading> readings = [];

        LibreHardwareMonitorProvider.ReadMotherboards([board], fans, readings, CancellationToken.None);

        Assert.That(fans.Single().Name, Is.EqualTo("cpu fan"));
        Assert.That(fans.Single().IsCpu, Is.True);
        Assert.That(fans.Single().SensorId, Is.Not.Null.And.Not.Empty);
        Assert.That(readings.Select(item => (item.Kind, item.Name, item.Value)), Is.EqualTo(new[]
        {
            (HardwareSensorKind.BoardTemperature, "Board", 45.0),
            (HardwareSensorKind.BoardVoltage, "Rail", 1.5)
        }));
    }

    [Test]
    public void GpuReportsOnlySupportedFreshChannelsAndKeepsTheFanIdentifier()
    {
        const string deviceId = "PCI\\VEN_10DE&DEV_1234";
        var device = new Hardware(HardwareType.Cpu,
        [
            new Sensor(SensorType.Temperature, "GPU Hot Spot", 70),
            new Sensor(SensorType.Temperature, "GPU Memory Junction", 65),
            new Sensor(SensorType.Temperature, "GPU Memory", 60) { Refreshes = false },
            new Sensor(SensorType.Temperature, "GPU Core", 40),
            new Sensor(SensorType.Power, "GPU Power", 80),
            new Sensor(SensorType.Power, "GPU Chip", 55),
            new Sensor(SensorType.Fan, "GPU Fan", 1750)
        ], []);
        List<HardwareSensorReading> readings = [];

        LibreHardwareMonitorProvider.ReadGpus([device], readings, CancellationToken.None);
        Assert.That(readings, Is.Empty);
        LibreHardwareMonitorProvider.ReadGpu(device, deviceId, readings);

        Assert.That(readings.Select(item => item.Name), Is.EqualTo(new[]
            { "GPU Hot Spot", "GPU Memory Junction", "GPU Power", "GPU Fan" }));
        Assert.That(readings.Select(item => item.Target), Is.All.EqualTo(deviceId));
        Assert.That(readings.Single(item => item.Kind == HardwareSensorKind.GpuFan).SensorId,
            Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public void GpuUpdateFailure_LeavesTheNextAdapterAvailable()
    {
        var failing = new Gpu("PCI\\first", new Sensor(SensorType.Power, "GPU Power", 21)) { FailUpdate = true };
        var healthy = new Gpu("PCI\\second", new Sensor(SensorType.Power, "GPU Power", 85));
        List<HardwareSensorReading> readings = [];

        LibreHardwareMonitorProvider.ReadGpus([failing, healthy], readings, CancellationToken.None);

        Assert.That(readings.Single(), Is.EqualTo(new HardwareSensorReading(HardwareSensorKind.GpuPower,
            healthy.DeviceId, "GPU Power", 85, readings[0].LastReadAt)));
    }

    private sealed class Gpu : GenericGpu
    {
        private readonly Sensor _sensor;

        internal Gpu(string id, Sensor sensor) : base(id, new Identifier("gpu", id), new TestSettings())
        {
            DeviceId = id;
            _sensor = sensor;
        }

        public override string DeviceId { get; }
        public override HardwareType HardwareType => HardwareType.GpuNvidia;
        public override ISensor[] Sensors => [_sensor];
        internal bool FailUpdate { get; init; }

        public override void Update()
        {
            if (FailUpdate) throw new InvalidOperationException("GPU update failed.");
            _sensor.Refresh();
        }
    }

    private sealed class TestSettings : ISettings
    {
        public bool Contains(string name)
        {
            return false;
        }

        public string GetValue(string name, string defaultValue)
        {
            return defaultValue;
        }

        public void SetValue(string name, string value)
        {
        }

        public void Remove(string name)
        {
        }
    }

    private sealed class Hardware(HardwareType kind, Sensor[] sensors, IHardware[] children) : IHardware
    {
        public HardwareType HardwareType => kind;
        public Identifier Identifier { get; } = new("hardware", kind.ToString());
        public string Name { get; set; } = kind.ToString();
        public IHardware Parent => throw new NotSupportedException();
        public ISensor[] Sensors => sensors;
        public IHardware[] SubHardware => children;
        public IDictionary<string, string> Properties => throw new NotSupportedException();

        public event SensorEventHandler SensorAdded
        {
            add { }
            remove { }
        }

        public event SensorEventHandler SensorRemoved
        {
            add { }
            remove { }
        }

        public string GetReport()
        {
            throw new NotSupportedException();
        }

        public void Accept(IVisitor visitor)
        {
            throw new NotSupportedException();
        }

        public void Traverse(IVisitor visitor)
        {
            throw new NotSupportedException();
        }

        internal int Updates { get; private set; }

        public void Update()
        {
            Updates++;
            foreach (var sensor in sensors) sensor.Refresh();
        }
    }

    private sealed class Sensor(SensorType kind, string name, float value) : ISensor
    {
        public IControl Control => throw new NotSupportedException();
        public IHardware Hardware => throw new NotSupportedException();
        public Identifier Identifier { get; } = new("sensor", name.Replace(' ', '-'));
        public int Index => throw new NotSupportedException();
        public bool IsDefaultHidden { get; init; }
        public float? Max { get; private set; } = value;
        public float? Min { get; private set; } = value;
        public string Name { get; set; } = name;
        public IReadOnlyList<IParameter> Parameters => [];
        public SensorType SensorType => kind;
        public float? Value => value;
        public IEnumerable<SensorValue> Values => [];
        public TimeSpan ValuesTimeWindow { get; set; }

        public void ResetMin()
        {
            Min = null;
        }

        public void ResetMax()
        {
            Max = null;
        }

        public void ClearValues()
        {
            throw new NotSupportedException();
        }

        public void Accept(IVisitor visitor)
        {
            throw new NotSupportedException();
        }

        public void Traverse(IVisitor visitor)
        {
            throw new NotSupportedException();
        }

        internal bool Refreshes { get; set; } = true;

        internal void Refresh()
        {
            if (Refreshes) Min = Max = Value;
        }
    }
}
