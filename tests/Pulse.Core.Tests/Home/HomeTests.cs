using System.Text.Json;
using System.Text.Json.Nodes;
using Pulse.Core.Home;
using Pulse.Core.Settings;

namespace Pulse.Core.Tests.Home;

public class HaApiClientTests
{
    [Theory]
    [InlineData("http://192.0.2.10:8123", "ws://192.0.2.10:8123/api/websocket")]
    [InlineData("http://192.0.2.10:8123/", "ws://192.0.2.10:8123/api/websocket")]
    [InlineData("https://home.example.org", "wss://home.example.org/api/websocket")]
    [InlineData("homeassistant.local:8123", "ws://homeassistant.local:8123/api/websocket")]
    [InlineData("http://192.0.2.10:8123/api/websocket", "ws://192.0.2.10:8123/api/websocket")]
    public void WebSocket_address_from_the_address_the_user_knows(string url, string expected) =>
        Assert.Equal(expected, HaApiClient.WebSocketUri(url).ToString());

    [Fact]
    public async Task Connects_authenticates_and_runs_commands()
    {
        await using var ha = new FakeHomeAssistant();
        ha.Set("light.kitchen", "on", new { friendly_name = "Konyha" });
        await using var client = await HaApiClient.ConnectAsync(HaApiClient.WebSocketUri(ha.Url), ha.Token, TimeSpan.FromSeconds(5), default);
        Assert.Equal("2026.11.0", client.HaVersion);

        var states = await client.CommandAsync("get_states");
        Assert.Equal("light.kitchen", states[0].GetProperty("entity_id").GetString());

        var error = await Assert.ThrowsAsync<HaApiException>(() => client.CommandAsync("no_such_command"));
        Assert.Equal("unknown_command", error.Code);
        Assert.False(error.AuthFailed);
    }

    [Fact]
    public async Task A_refused_token_says_so()
    {
        await using var ha = new FakeHomeAssistant();
        var ex = await Assert.ThrowsAsync<HaApiException>(() =>
            HaApiClient.ConnectAsync(HaApiClient.WebSocketUri(ha.Url), "wrong", TimeSpan.FromSeconds(5), default));
        Assert.True(ex.AuthFailed);
    }

    [Fact]
    public async Task Subscriptions_get_their_events_and_a_dropped_connection_completes()
    {
        await using var ha = new FakeHomeAssistant();
        ha.Set("switch.desk", "off");
        await using var client = await HaApiClient.ConnectAsync(HaApiClient.WebSocketUri(ha.Url), ha.Token, TimeSpan.FromSeconds(5), default);
        var states = new Dictionary<string, HaState>();
        await client.SubscribeAsync("subscribe_entities", w =>
        {
            w.WriteStartArray("entity_ids");
            w.WriteStringValue("switch.desk");
            w.WriteEndArray();
        }, ev => { lock (states) HaCompressedStates.Apply(states, ev); });
        await Wait.Until(() => { lock (states) return states.ContainsKey("switch.desk"); }, "first state");

        ha.Set("switch.desk", "on");
        await Wait.Until(() => { lock (states) return states["switch.desk"].State == "on"; }, "change");

        ha.DropAll();
        Assert.NotNull(await client.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(client.IsConnected);
        await Assert.ThrowsAsync<IOException>(() => client.CommandAsync("ping"));
    }
}

public class HaCompressedStatesTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Adds_changes_and_removes()
    {
        var states = new Dictionary<string, HaState>();
        Assert.True(HaCompressedStates.Apply(states, Json("""
            {"a":{"light.kitchen":{"s":"on","a":{"friendly_name":"Konyha","brightness":128},"c":"x","lc":1764957600.5}}}
            """)));
        var light = states["light.kitchen"];
        Assert.Equal("on", light.State);
        Assert.Equal("Konyha", light.Name);
        Assert.Equal(128, light.Number("brightness"));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1764957600500), light.LastChanged);

        Assert.True(HaCompressedStates.Apply(states, Json("""
            {"c":{"light.kitchen":{"+":{"s":"off","lc":1764957700},"-":{"a":["brightness"]}}}}
            """)));
        light = states["light.kitchen"];
        Assert.Equal("off", light.State);
        Assert.Null(light.Number("brightness"));
        Assert.Equal("Konyha", light.Name);

        Assert.True(HaCompressedStates.Apply(states, Json("""{"c":{"light.kitchen":{"+":{"a":{"brightness":255}}}}}""")));
        Assert.Equal(255, states["light.kitchen"].Number("brightness"));
        Assert.Equal("off", states["light.kitchen"].State);

        Assert.False(HaCompressedStates.Apply(states, Json("""{"c":{"light.unknown":{"+":{"s":"on"}}}}""")));
        Assert.True(HaCompressedStates.Apply(states, Json("""{"r":["light.kitchen"]}""")));
        Assert.Empty(states);
    }

    [Fact]
    public void Reads_a_whole_state()
    {
        var state = HaCompressedStates.FromFull(Json("""
            {"entity_id":"sensor.outside","state":"4.25","attributes":{"unit_of_measurement":"°C","friendly_name":"Kint"},"last_changed":"2026-12-05T18:00:00+00:00"}
            """))!;
        Assert.Equal("sensor", state.Domain);
        Assert.Equal(4.25, state.StateNumber);
        Assert.Equal("°C", state.Text("unit_of_measurement"));
        Assert.Null(HaCompressedStates.FromFull(Json("""{"state":"on"}""")));
    }

    [Theory]
    [InlineData("light.kitchen", true)]
    [InlineData("sensor.temp_2", true)]
    [InlineData("Light.Kitchen", false)]
    [InlineData("kitchen", false)]
    [InlineData("light.", false)]
    [InlineData("a.b.c", false)]
    [InlineData("", false)]
    public void Entity_ids(string id, bool valid) => Assert.Equal(valid, HaState.IsEntityId(id));
}

public class HomeActionsTests
{
    [Theory]
    [InlineData("eloszoba", true)]
    [InlineData("ELŐSZOBA lámpa", true)]
    [InlineData("lampa hall", true)]
    [InlineData("light.h", true)]
    [InlineData("  ", true)]
    [InlineData("eloszoba konyha", false)]
    [InlineData("kert", false)]
    public void The_picker_search_ignores_case_and_accents(string search, bool found) =>
        Assert.Equal(found, new HaEntityInfo("light.hall", "Előszoba lámpa", "Földszint", "off").Matches(search));

    [Theory]
    [InlineData("light.kitchen", HomeAction.Toggle, "light", "toggle")]
    [InlineData("switch.plug", HomeAction.TurnOff, "switch", "turn_off")]
    [InlineData("media_player.tv", HomeAction.TurnOn, "media_player", "turn_on")]
    [InlineData("cover.blind", HomeAction.Open, "cover", "open_cover")]
    [InlineData("cover.blind", HomeAction.Close, "cover", "close_cover")]
    [InlineData("cover.blind", HomeAction.Stop, "cover", "stop_cover")]
    [InlineData("cover.blind", HomeAction.Toggle, "cover", "toggle")]
    [InlineData("scene.evening", HomeAction.Run, "scene", "turn_on")]
    [InlineData("script.good_night", HomeAction.Run, "script", "turn_on")]
    [InlineData("button.restart", HomeAction.Run, "button", "press")]
    public void Service_calls(string entity, HomeAction action, string domain, string service)
    {
        var call = HomeActions.Call(entity, action)!;
        Assert.Equal((domain, service, entity), (call.Domain, call.Service, call.EntityId));
    }

    [Theory]
    [InlineData("lock.front_door", HomeAction.Toggle)]
    [InlineData("sensor.temp", HomeAction.Toggle)]
    [InlineData("light.kitchen", HomeAction.Open)]
    [InlineData("cover.blind", HomeAction.TurnOn)]
    public void No_call_for_what_the_entity_cannot_do(string entity, HomeAction action) =>
        Assert.Null(HomeActions.Call(entity, action));

    [Fact]
    public void Locks_have_no_actions_and_tiles_click_only_what_switches_or_runs()
    {
        Assert.Empty(HomeActions.For("lock"));
        Assert.Equal(HomeAction.Toggle, HomeActions.Primary("light"));
        Assert.Equal(HomeAction.Run, HomeActions.Primary("scene"));
        Assert.Null(HomeActions.Primary("cover"));
        Assert.Null(HomeActions.Primary("climate"));
        Assert.Null(HomeActions.Primary("lock"));
    }

    [Fact]
    public void Thermostat_steps_within_its_limits()
    {
        var climate = new HaState("climate.living", "heat", Attrs(new { temperature = 21.5, target_temp_step = 0.5, min_temp = 7, max_temp = 22 }), default);
        Assert.Equal(22, HomeActions.StepTemperature(climate, +1)!.Temperature);
        Assert.Equal(21, HomeActions.StepTemperature(climate, -1)!.Temperature);
        var top = climate with { Attributes = Attrs(new { temperature = 22, min_temp = 7, max_temp = 22 }) };
        Assert.Null(HomeActions.StepTemperature(top, +1));
        Assert.Null(HomeActions.StepTemperature(climate with { Attributes = HaState.NoAttributes }, +1));
    }

    internal static IReadOnlyDictionary<string, JsonElement> Attrs(object o)
    {
        var root = JsonSerializer.SerializeToElement(o);
        return root.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
    }
}

public class HomeTextTests
{
    private static HaState S(string id, string state, object? attrs = null) =>
        new(id, state, attrs is null ? HaState.NoAttributes : HomeActionsTests.Attrs(attrs), default);

    [Fact]
    public void States_in_hungarian()
    {
        Assert.Equal("Ég · 50%", HomeText.State(S("light.a", "on", new { brightness = 128 })));
        Assert.Equal("Ég", HomeText.State(S("light.a", "on")));
        Assert.Equal("Nem ég", HomeText.State(S("light.a", "off")));
        Assert.Equal("Be", HomeText.State(S("switch.a", "on")));
        Assert.Equal("Nyitva · 40%", HomeText.State(S("cover.a", "open", new { current_position = 40 })));
        Assert.Equal("Nyitva", HomeText.State(S("cover.a", "open", new { current_position = 100 })));
        Assert.Equal("Zárva", HomeText.State(S("cover.a", "closed")));
        Assert.Equal("21,5 °C · cél 22 °C · fűt", HomeText.State(S("climate.a", "heat", new { current_temperature = 21.5, temperature = 22, hvac_action = "heating" })));
        Assert.Equal("21,5 °C · fűt", HomeText.ClimateNow(S("climate.a", "heat", new { current_temperature = 21.5, temperature = 22, hvac_action = "heating" })));
        Assert.Equal("Nem elérhető", HomeText.ClimateNow(S("climate.a", "unavailable", new { })));
        Assert.Equal("4,3 °C", HomeText.State(S("sensor.a", "4.25", new { unit_of_measurement = "°C" })));
        Assert.Equal("1234 W", HomeText.State(S("sensor.a", "1234.4", new { unit_of_measurement = "W" })));
        Assert.Equal("Nyitva", HomeText.State(S("binary_sensor.a", "on", new { device_class = "door" })));
        Assert.Equal("Lejátszás · Hírek", HomeText.State(S("media_player.tv", "playing", new { media_title = "Hírek" })));
        Assert.Equal("Nem elérhető", HomeText.State(S("light.a", "unavailable")));
        Assert.Equal("Nem található", HomeText.State(null));
    }

    [Fact]
    public void What_counts_as_on()
    {
        Assert.True(HomeText.IsOn(S("light.a", "on")));
        Assert.True(HomeText.IsOn(S("media_player.tv", "playing")));
        Assert.False(HomeText.IsOn(S("media_player.tv", "standby")));
        Assert.False(HomeText.IsOn(S("cover.a", "open")));
        Assert.False(HomeText.IsOn(S("sensor.a", "on")));
        Assert.False(HomeText.IsOn(S("light.a", "unavailable")));
    }
}

public class HomeSettingsTests
{
    [Fact]
    public void Normalizes_tiles_and_hotkeys()
    {
        var s = new HomeSettings
        {
            Tiles =
            [
                new() { EntityId = " Light.Kitchen ", Name = "  Konyha  " },
                new() { EntityId = "light.kitchen" },
                new() { EntityId = "not an id" },
                new() { EntityId = "cover.blind" },
            ],
            Hotkeys =
            [
                new() { Hotkey = "ctrl+alt+numpad1", EntityId = "light.kitchen", Action = HomeAction.Toggle },
                new() { Hotkey = "", EntityId = "", Action = HomeAction.Toggle },
                new() { Hotkey = "nonsense", EntityId = "Bad Id", Action = (HomeAction)99 },
            ],
        }.Normalized();

        Assert.Equal(["light.kitchen", "cover.blind"], s.Tiles.Select(t => t.EntityId));
        Assert.Equal("Konyha", s.Tiles[0].Name);
        Assert.Equal(3, s.Hotkeys.Length);
        Assert.Equal("Ctrl+Alt+NumPad1", s.Hotkeys[0].Hotkey);
        Assert.Equal(("", "", HomeAction.Toggle), (s.Hotkeys[2].Hotkey, s.Hotkeys[2].EntityId, s.Hotkeys[2].Action));
        Assert.Equal(["cover.blind", "light.kitchen"], s.Watched());

        // Already fine: the same arrays, so unchanged settings compare equal.
        var again = s.Normalized();
        Assert.Same(s.Tiles, again.Tiles);
        Assert.Same(s.Hotkeys, again.Hotkeys);
        Assert.Equal(s, again);
    }

    [Fact]
    public void The_widget_shows_once_there_is_an_entity_and_an_address()
    {
        var s = PulseSettings.Default;
        Assert.False(s.ShowsWidget(WidgetIds.Home));
        var tiles = s with { Home = new HomeSettings { Tiles = [new() { EntityId = "light.kitchen" }] } };
        Assert.False(tiles.ShowsWidget(WidgetIds.Home));
        var ready = tiles with { HomeAssistant = tiles.HomeAssistant with { Url = "http://192.0.2.10:8123" } };
        Assert.True(ready.ShowsWidget(WidgetIds.Home));
        Assert.True(ready.AffectsTaskbar(tiles));
        Assert.False((ready with { HomeWidget = ready.HomeWidget with { Enabled = false } }).ShowsWidget(WidgetIds.Home));
    }

    [Fact]
    public void An_older_order_gets_the_home_widget_at_its_end()
    {
        string[] old = ["media", "pomodoro", "timer", "countdown", "tools", "audio", "system", "clipboard", "mouse", "headset"];
        var s = (PulseSettings.Default with { WidgetOrder = old }).Normalized();
        Assert.Equal("home", s.WidgetOrder[^1]);
        Assert.Contains("home", WidgetIds.DefaultOrder);
    }
}

public class HassAgentQuickActionsTests
{
    [Fact]
    public void Takes_over_the_hotkeys()
    {
        const string json = """
            [
              {"Id":"1","Domain":"Light","Entity":"kitchen_light","Action":"Toggle","HotKeyEnabled":true,"HotKey":"Control, Alt + NumPad1","Description":""},
              {"Id":"2","Domain":"Cover","Entity":"test_blind","Action":"Open","HotKeyEnabled":true,"HotKey":"Control, Alt + Up","Description":""},
              {"Id":"3","Domain":"Switch","Entity":"desk_plug","Action":"Toggle","HotKeyEnabled":true,"HotKey":"Control, Alt + Return","Description":""},
              {"Id":"4","Domain":"InputBoolean","Entity":"guest_mode","Action":"On","HotKeyEnabled":true,"HotKey":"Control, Shift + D5","Description":""},
              {"Id":"5","Domain":"Light","Entity":"hall","Action":"Toggle","HotKeyEnabled":false,"HotKey":"","Description":""},
              {"Id":"6","Domain":"MediaPlayer","Entity":"tv","Action":"VolumeUp","HotKeyEnabled":true,"HotKey":"Control, Alt + NumPad8","Description":""}
            ]
            """;
        var q = HassAgentImport.ParseQuickActions(json);
        Assert.Equal(
        [
            ("Ctrl+Alt+NumPad1", "light.kitchen_light", HomeAction.Toggle),
            ("Ctrl+Alt+Up", "cover.test_blind", HomeAction.Open),
            ("Ctrl+Alt+Enter", "switch.desk_plug", HomeAction.Toggle),
            ("Ctrl+Shift+5", "input_boolean.guest_mode", HomeAction.TurnOn),
        ], q.Hotkeys.Select(h => (h.Hotkey, h.EntityId, h.Action)));
        Assert.Equal(2, q.Skipped.Count);
        Assert.Contains(q.Skipped, s => s.StartsWith("light.hall"));
        Assert.Contains(q.Skipped, s => s.StartsWith("media_player.tv"));
    }
}

public class HomeConnectionTests
{
    private static HomeConnectionOptions Options(FakeHomeAssistant ha, string? token = null) =>
        new(HaApiClient.WebSocketUri(ha.Url), token ?? ha.Token);

    [Fact]
    public async Task Follows_the_watched_entities_and_calls_services()
    {
        await using var ha = new FakeHomeAssistant();
        ha.Set("light.kitchen", "off", new { friendly_name = "Konyha" });
        ha.Set("switch.desk", "on");
        await using var home = new HomeConnection();
        home.Configure(Options(ha), ["light.kitchen"]);
        await Wait.Until(() => home.State == HomeConnectionState.Connected && home.States.ContainsKey("light.kitchen"), "connected with the light");
        Assert.False(home.States.ContainsKey("switch.desk"));

        Assert.Null(await home.CallAsync(HomeActions.Call("light.kitchen", HomeAction.Toggle)!));
        Assert.Contains(ha.Calls, c => c is { Domain: "light", Service: "toggle", EntityId: "light.kitchen" });
        await Wait.Until(() => home.States["light.kitchen"].State == "on", "the light on");

        // Another set of entities: the same connection, a new subscription.
        home.Configure(Options(ha), ["switch.desk"]);
        await Wait.Until(() => home.States.ContainsKey("switch.desk") && !home.States.ContainsKey("light.kitchen"), "the switch only");
        Assert.Equal(1, ha.Accepted);

        Assert.NotNull(await home.CallAsync(new HomeCall("light", "toggle", "light.none")));
    }

    [Fact]
    public async Task Reconnects_after_a_drop_and_stops_with_nothing_to_follow()
    {
        await using var ha = new FakeHomeAssistant();
        ha.Set("switch.desk", "on");
        await using var home = new HomeConnection();
        home.Configure(Options(ha), ["switch.desk"]);
        await Wait.Until(() => home.States.ContainsKey("switch.desk"), "first connection");

        ha.DropAll();
        await Wait.Until(() => ha.Accepted == 2 && home.States.ContainsKey("switch.desk"), "reconnected", 8000);

        home.Configure(Options(ha), []);
        await Wait.Until(() => home.State == HomeConnectionState.Off && home.States.Count == 0, "off");
    }

    [Fact]
    public async Task A_refused_token_waits()
    {
        await using var ha = new FakeHomeAssistant();
        await using var home = new HomeConnection();
        home.Configure(Options(ha, "wrong"), ["switch.desk"]);
        await Wait.Until(() => home.State == HomeConnectionState.AuthFailed, "auth failed");
        Assert.Equal(0, ha.Accepted);

        // A new token tries at once.
        home.Configure(Options(ha), ["switch.desk"]);
        await Wait.Until(() => home.State == HomeConnectionState.Connected, "connected with the new token");
    }

    [Fact]
    public async Task Lists_entities_with_their_areas()
    {
        await using var ha = new FakeHomeAssistant();
        ha.Set("light.kitchen", "on", new { friendly_name = "Konyha lámpa" });
        ha.Set("cover.blind", "open", new { friendly_name = "Redőny" });
        ha.Set("sensor.cpu_temp", "40", new { friendly_name = "CPU" });
        ha.Set("switch.hidden", "on", new { friendly_name = "Rejtett" });
        ha.Areas.Add(new JsonObject { ["area_id"] = "kitchen", ["name"] = "Konyha" });
        ha.Areas.Add(new JsonObject { ["area_id"] = "living", ["name"] = "Nappali" });
        ha.Devices.Add(new JsonObject { ["id"] = "dev1", ["area_id"] = "living" });
        ha.Registry.Add(new JsonObject { ["ei"] = "light.kitchen", ["ai"] = "kitchen" });
        ha.Registry.Add(new JsonObject { ["ei"] = "cover.blind", ["di"] = "dev1" });
        ha.Registry.Add(new JsonObject { ["ei"] = "sensor.cpu_temp", ["ec"] = 1 });
        ha.Registry.Add(new JsonObject { ["ei"] = "switch.hidden", ["hb"] = true });

        await using var home = new HomeConnection();
        home.Configure(Options(ha), ["light.kitchen"]); // not needed for the list: a connection of its own otherwise
        var list = await home.ListEntitiesAsync();
        Assert.Equal(
        [
            ("light.kitchen", "Konyha lámpa", "Konyha"),
            ("cover.blind", "Redőny", "Nappali"),
        ], list.Select(e => (e.EntityId, e.Name, e.Area)));
    }
}

public class HomeServiceTests
{
    [Fact]
    public async Task Snapshot_of_the_panel()
    {
        await using var ha = new FakeHomeAssistant();
        ha.Set("light.kitchen", "on", new { friendly_name = "Konyha" });
        ha.Set("switch.desk", "off", new { friendly_name = "Asztal" });
        ha.Set("sensor.outside", "3.5", new { friendly_name = "Kint", unit_of_measurement = "°C" });
        await using var service = new HomeService();
        var home = new HomeSettings
        {
            Tiles = [new() { EntityId = "light.kitchen", Name = "Lámpa" }, new() { EntityId = "switch.desk" }, new() { EntityId = "sensor.outside" }, new() { EntityId = "light.gone" }],
            Hotkeys = [new() { Hotkey = "Ctrl+Alt+NumPad5", EntityId = "switch.desk", Action = HomeAction.Toggle }],
        };
        service.Configure(home, ha.Url, ha.Token);
        await Wait.Until(() => service.Snapshot.Connected && service.Snapshot.Tiles.Count(t => t.State is not null) == 3, "states");

        var s = service.Snapshot;
        Assert.Equal(["Lámpa", "Asztal", "Kint", "light.gone"], s.Tiles.Select(t => t.Name));
        Assert.Equal((1, 2), (s.OnCount, s.SwitchableCount));
        Assert.Equal("3,5 °C", HomeText.State(s.Tiles[2].State));

        Assert.Null(await service.RunAsync("switch.desk", HomeAction.Toggle));
        await Wait.Until(() => service.Snapshot.OnCount == 2, "the switch on");
        Assert.NotNull(await service.RunAsync("sensor.outside", HomeAction.Toggle));

        // No token: no connection.
        service.Configure(home, ha.Url, null);
        await Wait.Until(() => service.Snapshot.Connection == HomeConnectionState.Off, "off without a token");
    }
}
