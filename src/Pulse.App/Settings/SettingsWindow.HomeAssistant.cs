using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pulse.App.Services;
using Pulse.Core;
using Pulse.Core.Home;
using Pulse.Core.Security;
using Pulse.Core.Settings;

namespace Pulse.App.Settings;

/// <summary>The "Home Assistant" page: the connection, taking over from HASS.Agent, what shows in Home Assistant.</summary>
internal sealed partial class SettingsWindow
{
    /// <summary>What the last take-over did; shown until the window closes.</summary>
    private string? _takeOverReport;

    private void ChangeHa(Func<HomeAssistantSettings, HomeAssistantSettings> change) =>
        Change(s => s with { HomeAssistant = change(s.HomeAssistant) });

    private UIElement BuildHomeAssistant()
    {
        var panel = new StackPanel();
        var ha = Current.HomeAssistant;
        var bridge = _services.HomeAssistant;

        var status = Secondary("");
        void Refresh() => status.Text = HaStatusText(bridge, Current.HomeAssistant);
        Refresh();
        if (bridge is not null)
        {
            // Changes come from the connection's thread; the card lives until the page or the window changes.
            Action changed = () => Dispatcher.BeginInvoke(Refresh);
            bridge.Changed += changed;
            status.Unloaded += (_, _) => bridge.Changed -= changed;
        }
        panel.Children.Add(Card("\uE80F", "Kapcsolat a Home Assistanttel",
            "A broker (MQTT) útján: a gép gombjai és adatai megjelennek a Home Assistantben, onnan pedig értesítések jöhetnek.",
            Switch(ha.Enabled, on => ChangeHa(h => h with { Enabled = on })), below: status));

        if (ReadHassAgent() is { } hassAgent) panel.Children.Add(TakeOverCard(hassAgent));
        if (_takeOverReport is not null) panel.Children.Add(Note(_takeOverReport));

        panel.Children.Add(Group("Broker és eszköz"));
        panel.Children.Add(BrokerCard(ha));
        panel.Children.Add(Group("Home Assistant API (nem kötelező)"));
        panel.Children.Add(ApiCard(ha));

        panel.Children.Add(Group("A Home Assistantben"));
        foreach (var kind in Enum.GetValues<HaCommandKind>()) panel.Children.Add(CommandCard(ha.Command(kind)));
        panel.Children.Add(Card("\uE767", "Hangkimenet",
            "Lenyíló lista a gép hangkimeneteivel; amit ott kiválasztasz, arra vált a Pulse. A hangpanelen elrejtett kimenetek itt sem jelennek meg.",
            Switch(ha.AudioOutput, on => ChangeHa(h => h with { AudioOutput = on }))));
        panel.Children.Add(ValuesCard(ha.Sensors));
        var test = Button("Próbaértesítés", _services.TestNotification);
        test.ToolTip = "Egy minta itt a gépen; a Home Assistantbe nem megy semmi";
        panel.Children.Add(Card("\uEA8F", "Értesítések",
            "A Home Assistantből küldött értesítések Windows-értesítésként jelennek meg, képpel és gombokkal.",
            Switch(ha.Notifications, on => ChangeHa(h => h with { Notifications = on })), below: test));
        if (bridge is { Leftovers.Count: > 0 }) panel.Children.Add(LeftoversCard(bridge));
        panel.Children.Add(Note("A jelszót és a tokent a Pulse titkosítva, a beállításoktól külön tárolja: csak ezen a gépen, a te felhasználóddal olvashatók vissza."));
        return panel;
    }

    private static string HaStatusText(HomeAssistantBridge? bridge, HomeAssistantSettings s)
    {
        if (bridge is null) return "A Home Assistant-kapcsolat nem indult el (a részletek a naplóban).";
        if (!s.Enabled) return "Ki van kapcsolva.";
        if (s.Broker.Length == 0) return "Add meg lent a broker címét, vagy vedd át a HASS.Agent beállításait.";
        return bridge.State switch
        {
            MqttSessionState.Connected =>
                $"Kapcsolódva: {s.Broker}, eszköz: {HomeAssistantBridge.DeviceName(s)}, {bridge.EntityCount} entitás, {bridge.ConnectedSince:HH:mm} óta.",
            MqttSessionState.Connecting => "Kapcsolódás…",
            MqttSessionState.Waiting when bridge.Problem?.Contains("HASS.Agent") == true =>
                "Várakozás: a HASS.Agent még fut ugyanezzel az eszközzel. Lépj ki belőle (a tálcaikonján: Exit), és a Pulse magától átveszi a helyét.",
            MqttSessionState.Waiting => "Várakozás…",
            MqttSessionState.Retrying when bridge.BadCredentials =>
                "A broker nem fogadta el a felhasználónevet vagy a jelszót. Javítsd lent; addig 5 percenként újrapróbálja.",
            MqttSessionState.Retrying => $"Nem sikerült kapcsolódni ({bridge.Problem}). Hamarosan újrapróbálja.",
            _ => "Szünetel.",
        };
    }

    private static HassAgentConfig? ReadHassAgent()
    {
        try { return HassAgentImport.Read(HassAgentImport.ConfigFolder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Log.Warn($"Settings: HASS.Agent's settings could not be read ({ex.Message})");
            return null;
        }
    }

    private Border TakeOverCard(HassAgentConfig hassAgent)
    {
        var ha = Current.HomeAssistant;
        bool done = ha.Broker.Length > 0 &&
                    string.Equals(ha.DeviceIdentifier, HassAgentImport.DeviceIdentifierPrefix + hassAgent.DeviceName, StringComparison.OrdinalIgnoreCase);
        var button = Button(done ? "Újra" : "Átvétel", () => TakeOver(hassAgent));
        if (done)
        {
            button.ToolTip = "A broker, a jelszó és a token újraolvasása a HASS.Agent fájljaiból";
            return Card("\uE8B5", "Átvéve a HASS.Agentből",
                $"A Pulse a HASS.Agent helyén, ugyanazzal az eszközzel ({hassAgent.DeviceName}) jelenik meg a Home Assistantben. " +
                (HassAgentImport.IsRunning()
                    ? "A HASS.Agent még fut: lépj ki belőle, utána a Pulse veszi át a kapcsolatot. Később el is távolíthatod (a Satellite Service-szel együtt)."
                    : "A HASS.Agent már nem fut; ha nem kell, eltávolíthatod (a Satellite Service-szel együtt)."),
                button);
        }
        button.SetResourceReference(StyleProperty, "AccentButtonStyle");
        return Card("\uE8B5", "Átvétel a HASS.Agentből",
            $"Megvannak a HASS.Agent beállításai (eszköz: {hassAgent.DeviceName}). Átvételkor a Pulse ugyanazzal a névvel és azonosítókkal " +
            "jelenik meg a Home Assistantben: a gombok (alvás, leállítás) és az értesítések úgy maradnak, ahogy eddig. A HASS.Agent fájljai nem változnak.",
            button);
    }

    private void TakeOver(HassAgentConfig hassAgent)
    {
        var secrets = _services.Secrets;
        if (secrets is null) return;
        if (Current.HomeAssistant.Broker.Length > 0 &&
            MessageBox.Show(this, "Ez felülírja a mostani Home Assistant-beállításokat. Folytatod?", "Pulse",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        var t = HassAgentImport.Apply(Current.HomeAssistant, hassAgent, HassAgentImport.ReadSerialNumber());
        if (t.MqttPassword is not null) secrets.Set(SecretStore.MqttPassword, t.MqttPassword);
        if (t.Token is not null) secrets.Set(SecretStore.HomeAssistantToken, t.Token);
        ChangeHa(_ => t.Settings);
        _takeOverReport =
            (t.TakenOver.Count > 0 ? $"Átvéve: {string.Join(", ", t.TakenOver)}, a broker, az eszköz és az értesítések." : "Átvéve a broker, az eszköz és az értesítések.") +
            (t.Skipped.Count > 0 ? $" Nem vettem át (ilyet a Pulse nem tud): {string.Join(", ", t.Skipped)}." : "") +
            (HassAgentImport.IsRunning() ? " A HASS.Agent még fut: lépj ki belőle, és a Pulse átveszi a helyét. Utána el is távolíthatod (a Satellite Service-szel együtt)." : "");
        Log.Info($"Settings: Home Assistant taken over from HASS.Agent ({t.TakenOver.Count} buttons, {t.Skipped.Count} skipped)");
        ShowPage(keepScroll: true);
    }

    private Border BrokerCard(HomeAssistantSettings ha)
    {
        var host = new TextBox { Text = ha.Broker, Width = 220, ToolTip = "A broker címe: a Home Assistant IP-címe vagy neve, pl. homeassistant.local" };
        var port = new TextBox { Text = ha.Port.ToString(), Width = 70, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Port (általában 1883)" };
        var user = new TextBox { Text = ha.Username, Width = 220 };
        bool hasPassword = _services.Secrets?.Has(SecretStore.MqttPassword) == true;
        var password = new PasswordBox { Width = 220, ToolTip = hasPassword ? "Mentve; üresen hagyva marad a régi" : "A broker jelszava" };
        var device = new TextBox { Text = ha.DeviceName, Width = 220, ToolTip = $"Üresen: a gép neve ({HaDiscovery.SafeDeviceName(Environment.MachineName)})" };
        var problem = Secondary("");

        void Save()
        {
            if (!int.TryParse(port.Text.Trim(), out int p) || p is < 1 or > 65535)
            {
                problem.Text = "A port 1 és 65535 közötti szám.";
                return;
            }
            if (password.Password.Length > 0) _services.Secrets?.Set(SecretStore.MqttPassword, password.Password);
            password.Clear();
            ChangeHa(h => h with { Broker = host.Text.Trim(), Port = p, Username = user.Text.Trim(), DeviceName = device.Text.Trim() });
            ShowPage(keepScroll: true);
        }
        foreach (var box in new Control[] { host, port, user, password, device })
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                Save();
            };

        var hostRow = new StackPanel { Orientation = Orientation.Horizontal };
        hostRow.Children.Add(host);
        hostRow.Children.Add(port);
        var save = Button("Mentés", Save);
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Margin = new Thickness(0, 10, 0, 0);

        var content = new StackPanel();
        content.Children.Add(Text("Broker", 14, FontWeights.Normal));
        content.Children.Add(Secondary("A Home Assistant MQTT-brokere (pl. a Mosquitto bővítmény), ugyanaz, amihez a HASS.Agent is kapcsolódott."));
        content.Children.Add(Field("Cím és port", hostRow));
        content.Children.Add(Field("Felhasználó", user));
        content.Children.Add(Field(hasPassword ? "Jelszó (mentve)" : "Jelszó", password));
        content.Children.Add(Field("Eszköz neve", device));
        content.Children.Add(Secondary($"A Home Assistantben: {HomeAssistantBridge.DeviceName(ha)}. Átvétel után ne változtasd meg, mert új eszköz lenne belőle."));
        content.Children.Add(save);
        content.Children.Add(problem);
        problem.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        return Shell("\uE839", content);
    }

    private Border ApiCard(HomeAssistantSettings ha)
    {
        var url = new TextBox { Text = ha.Url, Width = 300, ToolTip = "Pl. http://homeassistant.local:8123" };
        bool hasToken = _services.Secrets?.Has(SecretStore.HomeAssistantToken) == true;
        var token = new PasswordBox { Width = 300, ToolTip = hasToken ? "Mentve; üresen hagyva marad a régi" : "Hosszú élettartamú hozzáférési token" };
        void Save()
        {
            if (token.Password.Length > 0) _services.Secrets?.Set(SecretStore.HomeAssistantToken, token.Password.Trim());
            token.Clear();
            ChangeHa(h => h with { Url = url.Text.Trim() });
            ShowPage(keepScroll: true);
        }
        url.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Save(); } };
        token.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Save(); } };
        var save = Button("Mentés", Save);
        save.HorizontalAlignment = HorizontalAlignment.Left;
        save.Margin = new Thickness(0, 10, 0, 0);

        var content = new StackPanel();
        content.Children.Add(Text("Cím és token", 14, FontWeights.Normal));
        content.Children.Add(Secondary("Az Otthon widgethez és az értesítések gombjaihoz kell: a widget ezen át látja és kapcsolja az eszközöket, " +
                                       "a gombnyomás pedig eseményként megérkezik a Home Assistantbe (hass_agent_notifications), ahogy a HASS.Agentnél. " +
                                       "Token: Home Assistant → a profilod → Biztonság → Hosszú élettartamú hozzáférési tokenek."));
        content.Children.Add(Field("Cím", url));
        content.Children.Add(Field(hasToken ? "Token (mentve)" : "Token", token));
        content.Children.Add(save);
        return Shell("\uE8D7", content);
    }

    private Border CommandCard(HaCommand command)
    {
        var kind = command.Kind;
        string glyph = kind switch
        {
            HaCommandKind.Sleep => "\uE708",
            HaCommandKind.Shutdown => "\uE7E8",
            HaCommandKind.Restart => "\uE777",
            _ => "\uE72E",
        };
        string description = kind switch
        {
            HaCommandKind.Sleep => "Alvó módba teszi a gépet.",
            HaCommandKind.Shutdown => "Leállítja a gépet, 30 másodperces figyelmeztetés után (ahogy a HASS.Agent).",
            HaCommandKind.Restart => "Újraindítja a gépet, 30 másodperces figyelmeztetés után.",
            _ => "Zárolja a gépet.",
        };
        if (command.Name.Length > 0) description += $" A Home Assistantben: {command.Name} (átvéve a HASS.Agentből).";
        return Card(glyph, PowerActions.Label(kind) + " gomb", description,
            Switch(command.Enabled, on => ChangeHa(h => h with
            {
                Commands = h.Commands.Select(c => c.Kind == kind ? c with { Enabled = on } : c).ToArray(),
            })));
    }

    private Border ValuesCard(HaSensorSettings sensors)
    {
        void Set(Func<HaSensorSettings, HaSensorSettings> change) => ChangeHa(h => h with { Sensors = change(h.Sensors) });
        var checks = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        checks.Children.Add(Check("CPU terhelés", sensors.Cpu, on => Set(x => x with { Cpu = on })));
        checks.Children.Add(Check("GPU terhelés", sensors.Gpu, on => Set(x => x with { Gpu = on })));
        checks.Children.Add(Check("Memória", sensors.Memory, on => Set(x => x with { Memory = on })));
        checks.Children.Add(Check("Egér akkumulátor", sensors.MouseBattery, on => Set(x => x with { MouseBattery = on })));
        checks.Children.Add(Check("Fejhallgató akkumulátor", sensors.HeadsetBattery, on => Set(x => x with { HeadsetBattery = on })));
        checks.Children.Add(Check("Most szól", sensors.Media, on => Set(x => x with { Media = on })));
        foreach (var c in checks.Children.OfType<CheckBox>()) c.Margin = new Thickness(0, 4, 24, 4);

        var content = new StackPanel();
        content.Children.Add(Text("A Pulse adatai", 14, FontWeights.Normal));
        content.Children.Add(Secondary("Szenzorok a Home Assistantben. A terhelés félpercenként frissül, a többi változáskor; a kikapcsolt eltűnik a Home Assistantből."));
        content.Children.Add(checks);
        return Shell("\uE9D9", content);
    }

    private Border LeftoversCard(HomeAssistantBridge bridge)
    {
        var leftovers = bridge.Leftovers;
        var remove = Button("Eltávolítás a Home Assistantből", async () =>
        {
            if (MessageBox.Show(this,
                    $"{leftovers.Count} entitás eltűnik a Home Assistantből; ami rájuk épül (dashboard, automatizmus), nem működik tovább. Folytatod?",
                    "Pulse", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            int removed = await bridge.RemoveLeftoversAsync();
            Log.Info($"Settings: removed {removed} leftover Home Assistant entities");
            ShowPage(keepScroll: true);
        });
        remove.HorizontalAlignment = HorizontalAlignment.Left;
        remove.Margin = new Thickness(0, 10, 0, 0);
        var content = new StackPanel();
        content.Children.Add(Text("Régi entitások ennél az eszköznél", 14, FontWeights.Normal));
        content.Children.Add(Secondary("Ezeket még a HASS.Agent jelentette be, és a Pulse nem vette át (például a billentyűküldő gombokat és a szenzorokat). " +
                                       "A HASS.Agent nélkül nem csinálnak semmit."));
        content.Children.Add(Secondary(string.Join(", ", leftovers.Select(l => l.Name))));
        content.Children.Add(remove);
        return Shell("\uE74D", content);
    }

    /// <summary>A label and an input on one line.</summary>
    private static FrameworkElement Field(string label, FrameworkElement input)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var text = Text(label, 13, FontWeights.Normal);
        text.Width = 140;
        text.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(text);
        row.Children.Add(input);
        return row;
    }
}
