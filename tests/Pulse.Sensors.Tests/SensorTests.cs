using System.Buffers.Binary;
using System.Globalization;
using Pulse.Sensors;
using Pulse.Sensors.History;
using Pulse.Sensors.Model;
using Pulse.Sensors.Providers;

namespace Pulse.Sensors.Tests;

public class GpuEngineTests
{
    private const string Engine3D = "pid_10568_luid_0x00000000_0x00011B8F_phys_0_eng_0_engtype_3D";

    [Fact]
    public void Parses_engine_instance_name()
    {
        Assert.True(GpuEngineAggregator.TryParseEngine(Engine3D, out var key, out var type));
        Assert.Equal(new EngineKey(0x11B8F, 0, 0), key);
        Assert.Equal("3D", type.ToString());
    }

    [Fact]
    public void Parses_lowercase_adapter_memory_luid()
    {
        Assert.True(GpuEngineAggregator.TryParseLuid("luid_0x00000000_0x00011b8f_phys_0", out var luid, out _));
        Assert.Equal(0x11B8FUL, luid);
    }

    [Fact]
    public void High_luid_part_is_kept()
    {
        Assert.True(GpuEngineAggregator.TryParseLuid("luid_0x00000001_0x0000ABCD_phys_0", out var luid, out _));
        Assert.Equal(0x1_0000_ABCDUL, luid);
    }

    [Theory]
    [InlineData("_Total")]
    [InlineData("pid_1_luid_0xZZ_0x1_phys_0_eng_0_engtype_3D")]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_engtype_3D")]
    public void Rejects_malformed_names(string name)
    {
        Assert.False(GpuEngineAggregator.TryParseEngine(name, out _, out _));
    }

    [Fact]
    public void Busiest_engine_is_the_max_of_per_engine_sums()
    {
        var agg = new GpuEngineAggregator();
        // Two processes on the 3D engine (sum 30), one on video decode (45), other adapter ignored.
        agg.Add("pid_1_luid_0x00000000_0x00011B8F_phys_0_eng_0_engtype_3D", 10);
        agg.Add("pid_2_luid_0x00000000_0x00011B8F_phys_0_eng_0_engtype_3D", 20);
        agg.Add("pid_2_luid_0x00000000_0x00011B8F_phys_0_eng_5_engtype_VideoDecode", 45);
        agg.Add("pid_3_luid_0x00000000_0x00014B97_phys_0_eng_0_engtype_3D", 99);

        var busiest = agg.BusiestFor(0x11B8F);

        Assert.Equal((45.0, "VideoDecode"), busiest);
        Assert.Equal(4, agg.InstanceCount);
    }

    [Fact]
    public void Busiest_engine_is_capped_at_100()
    {
        var agg = new GpuEngineAggregator();
        agg.Add("pid_1_luid_0x00000000_0x00000001_phys_0_eng_0_engtype_3D", 70);
        agg.Add("pid_2_luid_0x00000000_0x00000001_phys_0_eng_0_engtype_3D", 60);

        Assert.Equal(100, agg.BusiestFor(1)!.Value.Percent);
    }

    [Fact]
    public void Reset_clears_previous_tick()
    {
        var agg = new GpuEngineAggregator();
        agg.Add(Engine3D, 50);
        agg.Reset();

        Assert.Null(agg.BusiestFor(0x11B8F));
        Assert.Equal(0, agg.InstanceCount);
    }
}

public class CpuTests
{
    [Theory]
    [InlineData("0,0", 0)]
    [InlineData("0,31", 31)]
    [InlineData("1,3", 67)]
    public void Parses_processor_instances(string name, int expected)
    {
        Assert.True(CpuProvider.TryParseInstance(name, out var index));
        Assert.Equal(expected, index);
    }

    [Theory]
    [InlineData("_Total")]
    [InlineData("0,_Total")]
    public void Rejects_total_instances(string name)
    {
        Assert.False(CpuProvider.TryParseInstance(name, out _));
    }

    [Fact]
    public void Hybrid_topology_marks_performance_and_efficiency_cores()
    {
        // One P-core with 2 threads (EfficiencyClass 1), two E-cores with 1 thread each (class 0).
        var buffer = Records(Core(1, 0b0011), Core(0, 0b0100), Core(0, 0b1000));

        var cores = CpuTopology.Parse(buffer);

        Assert.Equal(
            new[]
            {
                new LogicalCore(0, 0, CoreKind.Performance),
                new LogicalCore(1, 0, CoreKind.Performance),
                new LogicalCore(2, 1, CoreKind.Efficiency),
                new LogicalCore(3, 2, CoreKind.Efficiency),
            },
            cores);
    }

    [Fact]
    public void Non_hybrid_topology_is_uniform()
    {
        var cores = CpuTopology.Parse(Records(Core(0, 0b01), Core(0, 0b10)));

        Assert.All(cores, c => Assert.Equal(CoreKind.Uniform, c.Kind));
    }

    private static byte[] Core(byte efficiency, ulong mask)
    {
        var record = new byte[48];
        BinaryPrimitives.WriteInt32LittleEndian(record, 0);          // RelationProcessorCore
        BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(4), 48);
        record[9] = efficiency;
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(30), 1); // GroupCount
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(32), mask);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(40), 0);  // group 0
        return record;
    }

    private static byte[] Records(params byte[][] records) => records.SelectMany(r => r).ToArray();
}

public class RateAndProcessTests
{
    [Fact]
    public void Rate_counter_returns_deltas_and_survives_reset()
    {
        var rc = new RateCounter();

        Assert.Equal(0, rc.Delta("eth", 1000));   // first sample: no baseline
        Assert.Equal(500, rc.Delta("eth", 1500));
        Assert.Equal(0, rc.Delta("eth", 100));    // counter reset (adapter re-enabled)
        Assert.Equal(50, rc.Delta("eth", 150));
    }

    [Fact]
    public void Processes_are_grouped_by_name_and_idle_is_skipped()
    {
        var samples = new[]
        {
            new ProcessSample(0, "Idle", 0, 0, 0),
            new ProcessSample(10, "chrome.exe", 1, 0, 100),
            new ProcessSample(11, "chrome.exe", 1, 0, 200),
            new ProcessSample(12, "Code.exe", 1, 0, 50),
        };
        var cpu = new Dictionary<int, double> { [0] = 90, [10] = 1.5, [11] = 2.5, [12] = 7 };

        var groups = ProcessProvider.Aggregate(samples, cpu).OrderBy(g => g.Name).ToList();

        Assert.Equal(2, groups.Count);
        Assert.Equal(new ProcessUsage("chrome", 2, 4.0, 300), groups[0]);
        Assert.Equal(new ProcessUsage("Code", 1, 7, 50), groups[1]);
    }

    [Theory]
    [InlineData("Hyper-V Virtual Ethernet Adapter", true)]
    [InlineData("vEthernet (WSL)", true)]
    [InlineData("Bluetooth Device (Personal Area Network)", true)]
    [InlineData("Intel(R) Wi-Fi 6E AX211 160MHz", false)]
    [InlineData("Realtek Gaming 2.5GbE Family Controller", false)]
    public void Virtual_adapters_are_recognized(string description, bool isVirtual)
    {
        Assert.Equal(isVirtual, NetworkProvider.LooksVirtual(description));
    }

    [Theory]
    [InlineData("Ethernet-QoS Packet Scheduler-0000", true)]
    [InlineData("Wi-Fi-Native WiFi Filter Driver-0000", true)]
    [InlineData("Local Area Connection* 9-QoS Packet Scheduler-0001", true)]
    [InlineData("Ethernet", false)]
    [InlineData("Ethernet 2", false)]
    [InlineData("Wi-Fi", false)]
    [InlineData("Local Area Connection* 10", false)]
    [InlineData("Home-Net-2024", false)] // user-named adapter: no "Home" interface exists
    public void Filter_driver_instances_are_skipped(string name, bool isFilter)
    {
        string[] all = ["Ethernet", "Ethernet 2", "Wi-Fi", "Local Area Connection* 9", "Local Area Connection* 10", "Home-Net-2024", name];
        Assert.Equal(isFilter, NetworkProvider.IsFilterInstance(name, all));
    }
}

public class FormatAndHistoryTests
{
    public FormatAndHistoryTests() => Format.Culture = CultureInfo.GetCultureInfo("hu-HU");

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1536, "1,5 KB")]
    [InlineData(34062749696, "31,7 GB")]
    [InlineData(1024L * 1024 * 150, "150 MB")]
    public void Bytes_use_binary_units_and_decimal_comma(long bytes, string expected)
    {
        Assert.Equal(expected, Format.Bytes(bytes));
    }

    [Theory]
    [InlineData(500, "0K")]
    [InlineData(2048, "2,0K")]
    [InlineData(350 * 1024, "350K")]
    [InlineData(1.5 * 1024 * 1024, "1,5M")]
    [InlineData(120.0 * 1024 * 1024, "120M")]
    public void Short_rates_fit_the_taskbar(double bytesPerSecond, string expected)
    {
        Assert.Equal(expected, Format.RateShort(bytesPerSecond));
    }

    [Fact]
    public void Percent_is_rounded_and_clamped()
    {
        Assert.Equal("26%", Format.Percent(25.6));
        Assert.Equal("100%", Format.Percent(130));
        Assert.Equal("–", Format.Percent(null));
    }

    [Fact]
    public void Ring_buffer_returns_latest_oldest_first_and_pads_with_nan()
    {
        var rb = new RingBuffer(3);
        rb.Add(1);
        rb.Add(2);
        rb.Add(3);
        rb.Add(4); // overwrites 1

        var dest = new float[5];
        int copied = rb.CopyLatest(dest);

        Assert.Equal(3, copied);
        Assert.True(float.IsNaN(dest[0]) && float.IsNaN(dest[1]));
        Assert.Equal(new float[] { 2, 3, 4 }, dest[2..]);
        Assert.Equal(4, rb.Max(10));
    }
}
