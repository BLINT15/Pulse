using System.Text;
using System.Text.Json;
using Pulse.Core.Home;
using Pulse.Core.Security;
using Pulse.Core.Settings;

namespace Pulse.Core.Tests.Home;

public class HaDiscoveryTests
{
    private static readonly HaTopics Topics = new("homeassistant", "DESKTOP-1");
    private static readonly HaDevice Device = new("DESKTOP-1", "hass.agent-DESKTOP-1", "Pulse", "Windows", "0.11.0");

    [Fact]
    public void Topics_follow_hass_agents_scheme()
    {
        var sleep = new HaEntity { Domain = HaDomain.Button, ObjectId = "DESKTOP-1_sleep", UniqueId = "u", Name = "DESKTOP-1_sleep" };
        Assert.Equal("homeassistant/button/DESKTOP-1/DESKTOP-1_sleep/config", Topics.Config(sleep));
        Assert.Equal("homeassistant/button/DESKTOP-1/DESKTOP-1_sleep/set", Topics.Command(sleep));
        Assert.Equal("homeassistant/sensor/DESKTOP-1/availability", Topics.Availability);
        Assert.Equal("hass.agent/devices/DESKTOP-1", Topics.Announcement);
        Assert.Equal("hass.agent/notifications/DESKTOP-1", Topics.Notifications);
        Assert.Equal("hass.agent/notifications/DESKTOP-1/actions", Topics.NotificationActions);
        Assert.True(MqttTopic.Matches(Topics.ConfigFilter, Topics.Config(sleep)));
        Assert.Equal(("button", "DESKTOP-1_sleep"), Topics.ParseConfig(Topics.Config(sleep)));
        Assert.Null(Topics.ParseConfig("homeassistant/button/OTHER/x/config"));
        Assert.Null(Topics.ParseConfig(Topics.Command(sleep)));
    }

    [Theory]
    [InlineData("DESKTOP-1", "DESKTOP-1")]
    [InlineData("My PC (2)", "MyPC_2_")]
    [InlineData("Gép", "G_p")]
    public void Device_names_are_made_safe_like_hass_agent_does(string name, string safe) =>
        Assert.Equal(safe, HaDiscovery.SafeDeviceName(name));

    [Fact]
    public void Object_ids_keep_letters_digits_dash_and_underscore() =>
        Assert.Equal("PC-1_sleep_now_", HaDiscovery.ObjectId("PC-1_sleep now!"));

    [Fact]
    public void A_button_config()
    {
        var e = new HaEntity { Domain = HaDomain.Button, ObjectId = "pulse_sleep", UniqueId = "id-1", Name = "Alvó mód", Icon = "mdi:sleep" };
        using var doc = JsonDocument.Parse(HaDiscovery.Config(e, Device, Topics, "https://example.org"));
        var r = doc.RootElement;
        Assert.Equal("Alvó mód", r.GetProperty("name").GetString());
        Assert.Equal("id-1", r.GetProperty("unique_id").GetString());
        Assert.Equal("homeassistant/button/DESKTOP-1/pulse_sleep/set", r.GetProperty("command_topic").GetString());
        Assert.Equal("PRESS", r.GetProperty("payload_press").GetString());
        Assert.Equal(Topics.Availability, r.GetProperty("availability_topic").GetString());
        Assert.False(r.TryGetProperty("state_topic", out _));
        Assert.Equal("hass.agent-DESKTOP-1", r.GetProperty("device").GetProperty("identifiers")[0].GetString());
        Assert.Equal("Pulse", r.GetProperty("origin").GetProperty("name").GetString());
        Assert.Contains("Alvó mód", HaDiscovery.Config(e, Device, Topics, "")); // readable, not \u-escaped
    }

    [Fact]
    public void A_sensor_and_a_select_config()
    {
        var battery = new HaEntity
        {
            Domain = HaDomain.Sensor, ObjectId = "pulse_mouse_battery", UniqueId = "id-2", Name = "Egér akkumulátor",
            Unit = "%", DeviceClass = "battery", StateClass = "measurement", HasAttributes = true,
        };
        using var b = JsonDocument.Parse(HaDiscovery.Config(battery, Device, Topics, ""));
        Assert.Equal("%", b.RootElement.GetProperty("unit_of_measurement").GetString());
        Assert.Equal("battery", b.RootElement.GetProperty("device_class").GetString());
        Assert.Equal("homeassistant/sensor/DESKTOP-1/pulse_mouse_battery/state", b.RootElement.GetProperty("state_topic").GetString());
        Assert.Equal("homeassistant/sensor/DESKTOP-1/pulse_mouse_battery/attributes", b.RootElement.GetProperty("json_attributes_topic").GetString());
        Assert.False(b.RootElement.TryGetProperty("command_topic", out _));

        var output = new HaEntity { Domain = HaDomain.Select, ObjectId = "pulse_audio_output", UniqueId = "id-3", Name = "Hangkimenet", Options = ["Hangszórók", "TV"] };
        using var s = JsonDocument.Parse(HaDiscovery.Config(output, Device, Topics, ""));
        Assert.Equal(["Hangszórók", "TV"], s.RootElement.GetProperty("options").EnumerateArray().Select(o => o.GetString()));
        Assert.True(s.RootElement.TryGetProperty("command_topic", out _));
        Assert.True(s.RootElement.TryGetProperty("state_topic", out _));
    }

    [Fact]
    public void The_device_card_for_the_hass_agent_integration()
    {
        using var doc = JsonDocument.Parse(HaDiscovery.Announcement("serial-1", Device, notifications: true));
        var r = doc.RootElement;
        Assert.Equal("serial-1", r.GetProperty("serial_number").GetString());
        Assert.Equal("DESKTOP-1", r.GetProperty("device").GetProperty("name").GetString());
        Assert.True(r.GetProperty("apis").GetProperty("notifications").GetBoolean());
        Assert.False(r.GetProperty("apis").GetProperty("media_player").GetBoolean());
    }

    [Fact]
    public void Configs_found_on_the_broker_are_read_leniently()
    {
        Assert.Equal(("id-9", "PC_tv"), HaDiscovery.ReadConfig("""{"name":"PC_tv","unique_id":"id-9"}"""u8.ToArray()));
        Assert.Equal(((string?)"id-8", (string?)null), HaDiscovery.ReadConfig("""{"uniq_id":"id-8"}"""u8.ToArray()));
        Assert.Equal(((string?)null, (string?)null), HaDiscovery.ReadConfig("not json"u8.ToArray()));
        Assert.Equal(((string?)null, (string?)null), HaDiscovery.ReadConfig([]));
    }

    [Theory]
    [InlineData("PRESS", true)]
    [InlineData("press", true)]
    [InlineData("ON", true)]
    [InlineData("OFF", false)]
    [InlineData("", false)]
    public void Presses(string payload, bool press) => Assert.Equal(press, HaDiscovery.IsPress(payload));

    [Fact]
    public void Long_states_are_cut_and_attributes_are_json()
    {
        Assert.Equal(255, HaDiscovery.State(new string('x', 300)).Length);
        Assert.Equal("rövid", HaDiscovery.State("rövid"));
        Assert.Equal("""{"title":"Dal","online":true,"percent":42,"app":null}""",
            HaDiscovery.Attributes([new("title", "Dal"), new("online", true), new("percent", 42), new("app", null)]));
    }
}

public class HaNotificationTests
{
    [Fact]
    public void A_full_notification()
    {
        var n = HaNotification.Parse(Encoding.UTF8.GetBytes("""
            {"message":"Mozgás az előszobában","title":"Riasztó",
             "data":{"duration":"12","image":"https://example.org/cam.jpg","icon_url":"","actions":[
               {"action":"open_door","title":"Ajtónyitás"},{"action":"","title":"skipped"},{"action":"ignore"}]}}
            """));
        Assert.NotNull(n);
        Assert.Equal(("Riasztó", "Mozgás az előszobában"), (n.Title, n.Message));
        Assert.Equal("https://example.org/cam.jpg", n.Image);
        Assert.Null(n.Icon);
        Assert.Equal(12, n.DurationSeconds);
        Assert.Equal([new HaNotificationAction("open_door", "Ajtónyitás"), new HaNotificationAction("ignore", "ignore")], n.Actions);
    }

    [Fact]
    public void Only_a_message_or_a_title_makes_a_notification()
    {
        Assert.NotNull(HaNotification.Parse("""{"message":"Kész a mosás"}"""u8.ToArray()));
        Assert.Null(HaNotification.Parse("""{"data":{"duration":5}}"""u8.ToArray()));
        Assert.Null(HaNotification.Parse("[1,2]"u8.ToArray()));
        Assert.Null(HaNotification.Parse("garbage"u8.ToArray()));
        Assert.Null(HaNotification.Parse([]));
    }

    [Fact]
    public void Field_names_are_case_insensitive_and_actions_are_capped()
    {
        var actions = string.Join(",", Enumerable.Range(1, 8).Select(i => $$"""{"Action":"a{{i}}","Title":"t{{i}}"}"""));
        var n = HaNotification.Parse(Encoding.UTF8.GetBytes($$$"""{"Message":"m","Data":{"Duration":-3,"Actions":[{{{actions}}}]}}"""));
        Assert.NotNull(n);
        Assert.Equal("m", n.Message);
        Assert.Null(n.DurationSeconds);
        Assert.Equal(HaNotification.MaxActions, n.Actions.Count);
    }

    [Fact]
    public void Replies_to_a_pressed_button()
    {
        Assert.Equal("""{"action":"open_door","input":null}""", HaNotification.ActionReply("open_door"));
        Assert.Equal("""{"device_name":"DESKTOP-1","action":"open_door"}""", HaNotification.ActionEvent("DESKTOP-1", "open_door"));
    }
}

public class HassAgentImportTests
{
    // Made-up values in the shape of HASS.Agent's files.
    private const string AppSettings = """
        { "DeviceName": "DESKTOP-1", "MqttEnabled": true, "MqttAddress": "192.0.2.10", "MqttPort": 1884,
          "MqttUsername": "mqtt-user", "MqttPassword": "secret", "MqttDiscoveryPrefix": "homeassistant",
          "HassUri": "http://192.0.2.10:8123/", "HassToken": "token-123", "NotificationsEnabled": true, "LocalApiEnabled": false }
        """;

    private const string Commands = """
        [ { "Id": "11111111-1111-1111-1111-111111111111", "Name": "DESKTOP-1_sleep", "Type": "SleepCommand", "EntityType": "button", "Keys": [] },
          { "Id": "22222222-2222-2222-2222-222222222222", "Name": "DESKTOP-1-keys", "Type": "MultipleKeysCommand", "EntityType": "button", "Keys": ["^{F11}"] },
          { "Id": "33333333-3333-3333-3333-333333333333", "Name": "DESKTOP-1_shutdown", "Type": "ShutdownCommand", "EntityType": "switch" },
          { "Id": "44444444-4444-4444-4444-444444444444", "Name": "DESKTOP-1_sleep2", "Type": "SleepCommand", "EntityType": "button" } ]
        """;

    private const string Sensors = """[ { "Type": "ActiveWindowSensor", "Name": "DESKTOP-1_activewindow" } ]""";

    [Fact]
    public void Reads_the_connection_and_the_entities()
    {
        var c = HassAgentImport.Parse(AppSettings, Commands, Sensors, "IGNORED");
        Assert.Equal("DESKTOP-1", c.DeviceName);
        Assert.Equal(("192.0.2.10", 1884, "mqtt-user", "secret"), (c.MqttAddress, c.MqttPort, c.MqttUsername, c.MqttPassword));
        Assert.Equal(("http://192.0.2.10:8123", "token-123"), (c.HassUri, c.HassToken));
        Assert.True(c.Notifications);
        Assert.Equal(4, c.Commands.Count);
        Assert.Single(c.Sensors);
    }

    [Fact]
    public void Without_a_device_name_the_computers_name_is_used()
    {
        var c = HassAgentImport.Parse("""{"DeviceName":""}""", null, null, "Gép 7");
        Assert.Equal("G_p7", c.DeviceName);
        Assert.Empty(c.Commands);
    }

    [Fact]
    public void Taking_over_keeps_the_buttons_ids_and_names()
    {
        var c = HassAgentImport.Parse(AppSettings, Commands, Sensors, "X");
        var t = HassAgentImport.Apply(new HomeAssistantSettings(), c, "serial-1");
        var s = t.Settings;

        Assert.True(s.Enabled);
        Assert.Equal(("192.0.2.10", 1884, "mqtt-user"), (s.Broker, s.Port, s.Username));
        Assert.Equal(("DESKTOP-1", "hass.agent-DESKTOP-1", "serial-1"), (s.DeviceName, s.DeviceIdentifier, s.SerialNumber));
        Assert.Equal("http://192.0.2.10:8123", s.Url);
        Assert.Equal(("secret", "token-123"), (t.MqttPassword, t.Token));

        var sleep = s.Command(HaCommandKind.Sleep);
        Assert.Equal(("11111111-1111-1111-1111-111111111111", "DESKTOP-1_sleep", "button", true), (sleep.Id, sleep.Name, sleep.EntityType, sleep.Enabled));
        var shutdown = s.Command(HaCommandKind.Shutdown);
        Assert.Equal(("33333333-3333-3333-3333-333333333333", "switch"), (shutdown.Id, shutdown.EntityType));
        Assert.False(s.Command(HaCommandKind.Restart).Enabled); // HASS.Agent had none

        Assert.Equal(["DESKTOP-1_sleep", "DESKTOP-1_shutdown"], t.TakenOver);
        Assert.Contains("DESKTOP-1-keys (MultipleKeysCommand)", t.Skipped);
        Assert.Contains("DESKTOP-1_sleep2 (SleepCommand, a second one)", t.Skipped);
        Assert.Contains("DESKTOP-1_activewindow (ActiveWindowSensor)", t.Skipped);
    }

    [Fact]
    public void Without_a_serial_number_the_old_one_stays()
    {
        var c = HassAgentImport.Parse(AppSettings, null, null, "X");
        var t = HassAgentImport.Apply(new HomeAssistantSettings { SerialNumber = "mine" }, c, null);
        Assert.Equal("mine", t.Settings.SerialNumber);
    }

    [Theory]
    [InlineData("SleepCommand", HaCommandKind.Sleep)]
    [InlineData("ShutdownCommand", HaCommandKind.Shutdown)]
    [InlineData("RestartCommand", HaCommandKind.Restart)]
    [InlineData("LockCommand", HaCommandKind.Lock)]
    [InlineData("HibernateCommand", null)]
    public void Command_kinds(string type, HaCommandKind? kind) => Assert.Equal(kind, HassAgentImport.KindOf(type));
}

public class HomeAssistantSettingsTests
{
    [Fact]
    public void Off_by_default_with_sleep_and_shutdown_ready()
    {
        var s = new HomeAssistantSettings();
        Assert.False(s.Enabled);
        Assert.False(s.CanConnect);
        Assert.Equal(1883, s.Port);
        Assert.True(s.Command(HaCommandKind.Sleep).Enabled);
        Assert.True(s.Command(HaCommandKind.Shutdown).Enabled);
        Assert.False(s.Command(HaCommandKind.Restart).Enabled);
        Assert.False(s.Command(HaCommandKind.Lock).Enabled);
        Assert.True(s.AudioOutput && s.Notifications && s.Sensors.Cpu && s.Sensors.HeadsetBattery);
    }

    [Fact]
    public void Normalizing_cleans_up_but_invents_nothing()
    {
        var s = new HomeAssistantSettings
        {
            Enabled = true, Broker = " 192.0.2.1 ", Port = 0, DiscoveryPrefix = "a/#", Url = "http://x:8123/",
            Commands = [new() { Kind = HaCommandKind.Lock, EntityType = "weird" }, new() { Kind = HaCommandKind.Lock, Name = "second" }],
        }.Normalized();
        Assert.Equal(("192.0.2.1", 1883, "homeassistant", "http://x:8123"), (s.Broker, s.Port, s.DiscoveryPrefix, s.Url));
        Assert.Equal(4, s.Commands.Length);
        Assert.Equal("button", s.Command(HaCommandKind.Lock).EntityType);
        Assert.Equal("", s.Command(HaCommandKind.Lock).Name); // the first of a kind wins
        Assert.False(s.Command(HaCommandKind.Sleep).Enabled); // a missing one comes back turned off
        Assert.All(s.Commands, c => Assert.Equal("", c.Id));
        Assert.Equal("", s.SerialNumber);
        Assert.True(s.CanConnect);
    }

    [Fact]
    public void Identity_is_made_up_once_and_then_kept()
    {
        var first = new HomeAssistantSettings().WithIdentity();
        Assert.NotEqual("", first.SerialNumber);
        Assert.StartsWith("pulse-", first.ClientId);
        Assert.All(first.Commands, c => Assert.True(Guid.TryParse(c.Id, out _)));
        Assert.Same(first.Commands, first.WithIdentity().Commands);
        Assert.Equal(first, first.WithIdentity());
    }

    [Fact]
    public void Saved_with_the_other_settings()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pulse-ha-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(Path.Combine(dir, "settings.json"));
            store.Update(s => s with { HomeAssistant = (s.HomeAssistant with { Enabled = true, Broker = "broker.local" }).WithIdentity() });
            var saved = store.Current.HomeAssistant;
            var again = new SettingsStore(Path.Combine(dir, "settings.json")).Current.HomeAssistant;
            Assert.Equal((saved.Enabled, saved.Broker, saved.SerialNumber, saved.ClientId), (again.Enabled, again.Broker, again.SerialNumber, again.ClientId));
            Assert.Equal(saved.Commands, again.Commands);
            Assert.Equal(saved.Sensors, again.Sensors);
            Assert.DoesNotContain("password", File.ReadAllText(Path.Combine(dir, "settings.json")), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* temp */ }
        }
    }
}

public class SecretStoreTests
{
    [Fact]
    public void Secrets_survive_a_restart_and_are_not_readable_in_the_file()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pulse-secrets-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "secrets.dat");
        try
        {
            var store = new SecretStore(path);
            string? changed = null;
            store.Changed += name => changed = name;
            store.Set(SecretStore.MqttPassword, "jelszó-123");
            Assert.Equal(SecretStore.MqttPassword, changed);
            Assert.True(store.Has(SecretStore.MqttPassword));
            Assert.False(store.Has(SecretStore.HomeAssistantToken));

            Assert.Equal("jelszó-123", new SecretStore(path).Get(SecretStore.MqttPassword));
            var bytes = File.ReadAllBytes(path);
            Assert.DoesNotContain("jelsz", Encoding.UTF8.GetString(bytes));
            Assert.DoesNotContain("mqttPassword", Encoding.UTF8.GetString(bytes));

            store.Set(SecretStore.MqttPassword, "");
            Assert.Null(new SecretStore(path).Get(SecretStore.MqttPassword));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* temp */ }
        }
    }

    [Fact]
    public void A_damaged_file_starts_empty()
    {
        string path = Path.Combine(Path.GetTempPath(), "pulse-secrets-" + Guid.NewGuid().ToString("N") + ".dat");
        try
        {
            File.WriteAllBytes(path, [1, 2, 3]);
            Assert.Null(new SecretStore(path).Get("x"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
