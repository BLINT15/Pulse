using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Tests.FakeWidgets.Media;
using Pulse.Taskbar.Tests.FakeWidgets.Shared;
using Pulse.Taskbar.Tests.FakeWidgets.Sys;

namespace Pulse.Taskbar.Tests;

public class ModuleHealthTests
{
    private static readonly DateTime T0 = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Faulted_module_pauses_with_growing_backoff_then_turns_off()
    {
        var health = new ModuleHealth();

        var first = health.RecordFault("media", T0);
        Assert.Equal(TimeSpan.FromSeconds(2), first!.RestartAfter);
        Assert.False(health.IsAvailable("media", T0.AddSeconds(1)));
        Assert.True(health.IsAvailable("media", T0.AddSeconds(2)));

        var second = health.RecordFault("media", T0.AddSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(10), second!.RestartAfter);
        var third = health.RecordFault("media", T0.AddSeconds(20));
        Assert.Equal(TimeSpan.FromSeconds(60), third!.RestartAfter);

        var fourth = health.RecordFault("media", T0.AddSeconds(100));
        Assert.True(fourth!.Disabled);
        Assert.Equal(4, fourth.FaultCount);
        Assert.False(health.IsAvailable("media", T0.AddHours(1)));
        Assert.Equal(["media"], health.DisabledModules());
    }

    [Fact]
    public void Repeats_while_paused_are_one_fault()
    {
        var health = new ModuleHealth();
        health.RecordFault("system", T0);

        // The same render bug throws every frame until the widget is gone.
        Assert.Null(health.RecordFault("system", T0.AddMilliseconds(16)));
        Assert.Null(health.RecordFault("system", T0.AddMilliseconds(33)));

        var next = health.RecordFault("system", T0.AddSeconds(3));
        Assert.Equal(2, next!.FaultCount);
    }

    [Fact]
    public void Old_faults_are_forgotten()
    {
        var health = new ModuleHealth();
        health.RecordFault("audio", T0);
        health.RecordFault("audio", T0.AddSeconds(10));
        health.RecordFault("audio", T0.AddSeconds(30));

        var later = health.RecordFault("audio", T0 + ModuleHealth.Window + TimeSpan.FromSeconds(31));

        Assert.False(later!.Disabled);
        Assert.Equal(1, later.FaultCount);
    }

    [Fact]
    public void Other_modules_are_unaffected()
    {
        var health = new ModuleHealth();
        health.RecordFault("media", T0);

        Assert.True(health.IsAvailable("system", T0));
        Assert.True(health.IsAvailable("audio", T0));
    }

    [Fact]
    public void Due_restarts_are_reported_once()
    {
        var health = new ModuleHealth();
        health.RecordFault("media", T0);

        Assert.Empty(health.TakeDueRestarts(T0.AddSeconds(1)));
        Assert.Equal(["media"], health.TakeDueRestarts(T0.AddSeconds(2)));
        Assert.Empty(health.TakeDueRestarts(T0.AddSeconds(3)));
    }

    [Fact]
    public void Reset_brings_a_disabled_module_back()
    {
        var health = new ModuleHealth();
        for (int i = 0; i < ModuleHealth.DisableAt; i++) health.RecordFault("media", T0.AddMinutes(i * 2));
        Assert.False(health.IsAvailable("media", T0.AddMinutes(9)));

        health.Reset();

        Assert.True(health.IsAvailable("media", T0.AddMinutes(9)));
    }

    // ---- attribution ------------------------------------------------------------------------

    private static readonly IReadOnlyDictionary<string, string> Map = FaultAttribution.Map(
    [
        ("media", typeof(FakeMediaView)),
        ("system", typeof(FakeSystemView)),
    ]);

    [Fact]
    public void Exception_is_attributed_to_the_widget_namespace_on_the_stack()
    {
        var ex = Catch(() => new FakeMediaView().Update());

        Assert.Equal("media", FaultAttribution.Find(ex, Map));
    }

    [Fact]
    public void Shared_helpers_are_skipped_to_find_the_calling_widget()
    {
        var ex = Catch(() => new FakeSystemView().Draw());

        Assert.Equal("system", FaultAttribution.Find(ex, Map));
    }

    [Fact]
    public void Inner_exceptions_are_searched_too()
    {
        var inner = Catch(() => new FakeMediaView().Update());
        var outer = new InvalidOperationException("wrapped", inner);

        Assert.Equal("media", FaultAttribution.Find(outer, Map));
    }

    [Fact]
    public void Exception_from_no_widget_is_not_attributed()
    {
        var ex = Catch(() => SharedHelper.Fail());

        Assert.Null(FaultAttribution.Find(ex, Map));
    }

    [Fact]
    public void Injected_fault_names_its_module()
    {
        Assert.Equal("audio", FaultAttribution.Find(new InjectedFaultException("audio", "post"), Map));
    }

    [Fact]
    public void Namespace_shared_by_two_modules_is_ambiguous()
    {
        var map = FaultAttribution.Map([("a", typeof(FakeMediaView)), ("b", typeof(FakeMediaView)), ("system", typeof(FakeSystemView))]);

        Assert.False(map.ContainsKey(typeof(FakeMediaView).Namespace!));
        Assert.Equal("system", map[typeof(FakeSystemView).Namespace!]);
    }

    private static Exception Catch(Action action)
    {
        try { action(); }
        catch (Exception ex) { return ex; }
        throw new InvalidOperationException("expected an exception");
    }
}
