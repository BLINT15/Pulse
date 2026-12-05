using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Pulse.Core;
using Pulse.Core.Home;
using Pulse.Core.Input;
using Pulse.Core.Security;
using Pulse.Core.Settings;
using Pulse.Widgets.Home;

namespace Pulse.App.Settings;

/// <summary>The "Otthon" page: the home panel's entities (picked from Home Assistant's list) and the home hotkeys.</summary>
internal sealed partial class SettingsWindow
{
    /// <summary>At most this many entities in the picker at once; the search narrows it down.</summary>
    private const int PickerLimit = 120;

    // Home Assistant's entities, for the picker and the hotkeys' entity lists: loaded once per
    // window ("Frissítés" reloads), kept while the page is rebuilt.
    private IReadOnlyList<HaEntityInfo>? _homeEntities;
    private string? _homeEntitiesProblem;
    private bool _homeLoading;
    private string _homeSearch = "";
    private bool _homeAll;
    private string? _homeImportReport;

    private void ChangeHome(Func<HomeSettings, HomeSettings> change) => Change(s => s with { Home = change(s.Home) });

    private bool HomeConnectable =>
        Current.HomeAssistant.Url.Length > 0 && _services.Secrets?.Has(SecretStore.HomeAssistantToken) == true;

    private UIElement BuildHome()
    {
        var panel = new StackPanel();
        var home = Current.Home;
        var service = _services.Home;
        bool connectable = HomeConnectable;
        if (connectable && _homeEntities is null && _homeEntitiesProblem is null) LoadHomeEntities();

        var status = Secondary("");
        void Refresh() => status.Text = HomeStatusText(service, connectable);
        Refresh();
        if (service is not null)
        {
            // Changes come from the connection's thread; the card lives until the page or the window changes.
            Action<HomeSnapshot> changed = _ => Dispatcher.BeginInvoke(Refresh);
            service.Changed += changed;
            status.Unloaded += (_, _) => service.Changed -= changed;
        }
        panel.Children.Add(Card("\uE80F", "Otthon widget a tálcán",
            "A kiválasztott eszközök egy panelen, élő állapottal; a tálcán az látszik, hány van bekapcsolva. Kattintásra kapcsol, a redőny fel-le megy.",
            Switch(Current.HomeWidget.Enabled, on => Change(s => s with { HomeWidget = s.HomeWidget with { Enabled = on } })), below: status));
        if (!connectable)
            panel.Children.Add(Card("\uE8D7", "Előbb a kapcsolat",
                "Az Otthon widget a Home Assistant API-ján át látja és kapcsolja az eszközöket. Add meg a címét és egy hosszú élettartamú tokent " +
                "a Home Assistant oldal „Home Assistant API” részénél.",
                Button("Home Assistant oldal", () => ShowPage(HomeAssistantPage))));

        panel.Children.Add(Group("A panelen"));
        if (home.Tiles.Length == 0) panel.Children.Add(Note("Még üres: lent választhatsz eszközt a Home Assistantből."));
        for (int i = 0; i < home.Tiles.Length; i++) panel.Children.Add(TileCard(home.Tiles[i], i, home.Tiles.Length, service));
        panel.Children.Add(PickerCard(connectable));

        panel.Children.Add(Group("Gyorsbillentyűk"));
        panel.Children.Add(Note("Bárhonnan működnek, a panel megnyitása nélkül. Kattints a billentyűmezőbe, és nyomd le a kombinációt; Esc: mégse."));
        if (QuickActionsCard() is { } quickActions) panel.Children.Add(quickActions);
        if (_homeImportReport is not null) panel.Children.Add(Note(_homeImportReport));
        for (int i = 0; i < home.Hotkeys.Length; i++) panel.Children.Add(HotkeyCard(i, home.Hotkeys[i], connectable));
        var add = Button("Gyorsbillentyű hozzáadása", () =>
        {
            ChangeHome(h => h with { Hotkeys = [.. h.Hotkeys, new HomeHotkey()] });
            ShowPage(keepScroll: true);
        });
        add.IsEnabled = home.Hotkeys.Length < HomeSettings.MaxHotkeys;
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 4, 0, 8);
        panel.Children.Add(add);
        panel.Children.Add(Card("\uE7F4", "Jelzés a képernyőn",
            "Gyorsbillentyű után rövid jelzés a képernyő alján: melyik eszköz, és mi lett vele (például „Ég · 80%”).",
            Switch(home.HotkeyIndicator, on => ChangeHome(h => h with { HotkeyIndicator = on }))));
        return panel;
    }

    private string HomeStatusText(HomeService? service, bool connectable)
    {
        if (service is null) return "Az Otthon szolgáltatás nem indult el (a részletek a naplóban).";
        if (!connectable) return "Nincs megadva a Home Assistant címe vagy tokenje.";
        var s = service.Snapshot;
        return s.Connection switch
        {
            HomeConnectionState.Connected => $"Kapcsolódva a Home Assistanthez ({service.Connection.HaVersion})." +
                (s.Tiles.Count > 0 ? $" A panelen {s.Tiles.Count} eszköz, ebből {s.OnCount} bekapcsolva." : ""),
            HomeConnectionState.Off => Current.Home.Watched().Count == 0
                ? "Még nincs kiválasztott eszköz; ha lesz, a Pulse kapcsolódik a Home Assistanthez."
                : "Kikapcsolva: a widget ki van kapcsolva, és nincs gyorsbillentyű.",
            HomeConnectionState.Connecting => "Kapcsolódás…",
            HomeConnectionState.AuthFailed => "A Home Assistant nem fogadta el a tokent: adj meg újat a Home Assistant oldalon.",
            _ => $"Nincs kapcsolat{(s.Problem is { Length: > 0 } p ? $" ({p})" : "")}; hamarosan újrapróbálja.",
        };
    }

    // ---- the panel's entities -----------------------------------------------------------------

    private Border TileCard(HomeTile tile, int index, int count, HomeService? service)
    {
        var state = service?.StateOf(tile.EntityId);
        var info = _homeEntities?.FirstOrDefault(e => e.EntityId == tile.EntityId);
        string haName = state?.Name ?? info?.Name ?? tile.EntityId;

        var name = new TextBox
        {
            Text = tile.Name.Length > 0 ? tile.Name : haName, Width = 240, HorizontalAlignment = HorizontalAlignment.Left,
            ToolTip = "A panelen ez a név látszik; üresen a Home Assistant neve",
        };
        void SaveName()
        {
            string text = name.Text.Trim();
            if (text == haName) text = ""; // the same as Home Assistant's: keep following it
            if (Current.Home.Tiles.FirstOrDefault(t => t.EntityId == tile.EntityId) is not { } now || now.Name == text) return;
            ChangeHome(h => h with { Tiles = h.Tiles.Select(t => t.EntityId == tile.EntityId ? t with { Name = text } : t).ToArray() });
        }
        name.LostKeyboardFocus += (_, _) => SaveName();
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            SaveName();
            Keyboard.ClearFocus();
        };

        var parts = new List<string>();
        if (info is { Area.Length: > 0 }) parts.Add(info.Area);
        parts.Add(tile.EntityId);
        if (service?.Snapshot.Connected == true) parts.Add(state is null ? "nem található a Home Assistantben" : HomeText.State(state));
        var detail = Secondary(string.Join(" · ", parts.Where(p => p.Length > 0)));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        buttons.Children.Add(SmallIconButton("\uE70E", "Feljebb", index > 0, () => MoveTile(index, -1)));
        buttons.Children.Add(SmallIconButton("\uE70D", "Lejjebb", index < count - 1, () => MoveTile(index, +1)));
        buttons.Children.Add(SmallIconButton("\uE74D", "Eltávolítás a panelről", true, () =>
        {
            ChangeHome(h => h with { Tiles = h.Tiles.Where(t => t.EntityId != tile.EntityId).ToArray() });
            ShowPage(keepScroll: true);
        }));

        var texts = new StackPanel();
        texts.Children.Add(name);
        texts.Children.Add(detail);
        var dock = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        dock.Children.Add(buttons);
        dock.Children.Add(texts);
        return Shell(HomeGlyphs.For(HaState.DomainOf(tile.EntityId), state), dock);
    }

    private void MoveTile(int index, int direction)
    {
        ChangeHome(h =>
        {
            int other = index + direction;
            if (index < 0 || other < 0 || index >= h.Tiles.Length || other >= h.Tiles.Length) return h;
            var tiles = h.Tiles.ToArray();
            (tiles[index], tiles[other]) = (tiles[other], tiles[index]);
            return h with { Tiles = tiles };
        });
        ShowPage(keepScroll: true);
    }

    private Border PickerCard(bool connectable)
    {
        var content = new StackPanel();
        content.Children.Add(Text("Eszköz hozzáadása", 14, FontWeights.Normal));
        if (!connectable)
        {
            content.Children.Add(Secondary("A Home Assistant eszközeinek listájához előbb add meg a címét és a tokenjét."));
            return Shell("\uE710", content);
        }
        content.Children.Add(Secondary("A Home Assistant eszközei területenként. Kattints duplán arra, amelyiket a panelre szeretnéd, vagy jelöld ki, és nyomd meg a Hozzáadás gombot."));

        var search = new TextBox { Text = _homeSearch, Width = 240, ToolTip = "Keresés a névben, a területben vagy az azonosítóban" };
        var list = new ListBox { Height = 280, Margin = new Thickness(0, 8, 0, 0) };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var summary = Secondary("");
        var kinds = Choice([(false, "Kapcsolható eszközök"), (true, "Minden, érzékelők is")], _homeAll, v =>
        {
            _homeAll = v;
            Fill();
        });
        kinds.MinWidth = 180;
        kinds.Margin = new Thickness(8, 0, 0, 0);
        var reload = Button("Frissítés", () =>
        {
            _homeEntities = null;
            _homeEntitiesProblem = null;
            LoadHomeEntities();
            Fill();
        });
        reload.Margin = new Thickness(8, 0, 0, 0);
        reload.ToolTip = "A lista újra lekérése a Home Assistantből";
        var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        row.Children.Add(search);
        row.Children.Add(kinds);
        row.Children.Add(reload);

        var add = Button("Hozzáadás", AddSelected);
        add.SetResourceReference(StyleProperty, "AccentButtonStyle");
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 8, 0, 0);

        void Fill()
        {
            list.Items.Clear();
            if (_homeLoading)
            {
                summary.Text = "Betöltés a Home Assistantből…";
                return;
            }
            if (_homeEntitiesProblem is { } problem)
            {
                summary.Text = $"Nem sikerült lekérni a listát: {problem}";
                return;
            }
            var onPanel = Current.Home.Tiles.Select(t => t.EntityId).ToHashSet(StringComparer.Ordinal);
            var matches = (_homeEntities ?? []).Where(e => (_homeAll || Controllable(e.Domain)) && e.Matches(_homeSearch)).ToList();
            foreach (var e in matches.Take(PickerLimit)) list.Items.Add(PickerItem(e, onPanel.Contains(e.EntityId)));
            summary.Text = matches.Count == 0 ? "Nincs találat."
                : matches.Count > PickerLimit ? $"{matches.Count} találat, ebből az első {PickerLimit} látszik: szűkíts a kereséssel."
                : $"{matches.Count} eszköz.";
        }

        void AddSelected()
        {
            if (list.SelectedItem is ListBoxItem { Tag: HaEntityInfo e }) AddTile(e);
        }

        search.TextChanged += (_, _) =>
        {
            _homeSearch = search.Text;
            Fill();
        };
        list.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(list, d) is ListBoxItem { Tag: HaEntityInfo info, IsEnabled: true })
                AddTile(info);
        };
        list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            AddSelected();
        };
        Fill();

        content.Children.Add(row);
        content.Children.Add(list);
        content.Children.Add(summary);
        content.Children.Add(add);
        return Shell("\uE710", content);
    }

    private ListBoxItem PickerItem(HaEntityInfo e, bool onPanel)
    {
        var glyph = new TextBlock
        {
            Text = HomeGlyphs.For(e.Domain, null), FontFamily = new FontFamily(IconFont), FontSize = 16,
            Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Text(e.Name, 13, FontWeights.Normal));
        var detail = Secondary(e.Area.Length > 0 ? $"{e.Area} · {e.EntityId}" : e.EntityId);
        detail.TextWrapping = TextWrapping.NoWrap;
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        texts.Children.Add(detail);
        var state = Secondary(onPanel ? "a panelen" : HomeText.State(new HaState(e.EntityId, e.State, HaState.NoAttributes, default)));
        state.VerticalAlignment = VerticalAlignment.Center;
        state.Margin = new Thickness(12, 0, 4, 0);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(glyph);
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        Grid.SetColumn(state, 2);
        grid.Children.Add(state);
        return new ListBoxItem
        {
            Content = grid, Tag = e, IsEnabled = !onPanel, Padding = new Thickness(8, 4, 8, 4),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, // the state at the right edge
        };
    }

    private void AddTile(HaEntityInfo e)
    {
        if (Current.Home.Tiles.Length >= HomeSettings.MaxTiles)
        {
            MessageBox.Show(this, $"Legfeljebb {HomeSettings.MaxTiles} eszköz fér a panelre.", "Pulse", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        ChangeHome(h => h with { Tiles = [.. h.Tiles, new HomeTile { EntityId = e.EntityId }] });
        Log.Info($"Settings: {e.Domain} entity added to the home panel");
        ShowPage(keepScroll: true);
    }

    /// <summary>The picker's default list: what the panel can switch or set (no automations).</summary>
    private static bool Controllable(string domain) =>
        domain is "climate" or "lock" || (domain != "automation" && HomeActions.For(domain).Count > 0);

    private async void LoadHomeEntities()
    {
        if (_services.Home is not { } service || _homeLoading) return;
        _homeLoading = true;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            _homeEntities = await service.ListEntitiesAsync(cts.Token);
            _homeEntitiesProblem = null;
            Log.Info($"Settings: {_homeEntities.Count} Home Assistant entities listed");
        }
        catch (Exception ex)
        {
            _homeEntitiesProblem = ex switch
            {
                HaApiException { AuthFailed: true } => "a Home Assistant nem fogadta el a tokent",
                OperationCanceledException => "a Home Assistant nem válaszolt időben",
                _ => ex.Message,
            };
            Log.Warn($"Settings: Home Assistant entities could not be listed ({ex.GetType().Name}: {ex.Message})");
        }
        finally { _homeLoading = false; }
        if (IsLoaded && _nav.SelectedIndex == HomePage) ShowPage(keepScroll: true);
    }

    // ---- hotkeys --------------------------------------------------------------------------------

    private Border HotkeyCard(int index, HomeHotkey row, bool connectable)
    {
        HomeHotkey? Now() => Current.Home.Hotkeys.ElementAtOrDefault(index);
        void ChangeRow(Func<HomeHotkey, HomeHotkey> change) =>
            ChangeHome(h => h with { Hotkeys = h.Hotkeys.Select((r, i) => i == index ? change(r) : r).ToArray() });

        var problem = Secondary("");
        problem.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        void ShowProblem(TextBlock p)
        {
            if (Now() is not { } r) return;
            var rows = Current.Home.Hotkeys;
            int first = Array.FindIndex(rows, x => x.Hotkey.Length > 0 && x.Hotkey == r.Hotkey);
            string? registered = r.Hotkey.Length == 0 ? null
                : r.EntityId.Length == 0 ? "Válassz hozzá eszközt; addig nem működik."
                : first >= 0 && first < index ? $"Ugyanez a kombináció a {first + 1}. sorban is szerepel; csak az ottani működik."
                : SameHotkey(r.Hotkey, Current.Audio.MicMuteHotkey) ? "Ez a mikrofon némításának gyorsbillentyűje (a Hang oldalon)."
                : _services.HomeHotkeyProblem(index);
            ShowHotkeyProblem(p, r.Hotkey, registered);
        }

        var box = HotkeyBox(() => Now()?.Hotkey ?? "", key => ChangeRow(r => r with { Hotkey = key }), problem, ShowProblem);
        box.MinWidth = 190;

        // The entity: those with an action, by area; an unknown one stays in the list, marked.
        var entities = (_homeEntities ?? []).Where(e => HomeActions.For(e.Domain).Count > 0).ToList();
        if (row.EntityId.Length > 0 && !entities.Any(e => e.EntityId == row.EntityId))
            entities.Insert(0, new HaEntityInfo(row.EntityId,
                _homeEntities is null ? row.EntityId : $"{row.EntityId} (nincs meg a Home Assistantben)", "", ""));
        var entity = new ComboBox { Width = 250, Margin = new Thickness(8, 0, 0, 0), ToolTip = row.EntityId.Length > 0 ? row.EntityId : "Melyik eszköz" };
        foreach (var e in entities)
            entity.Items.Add(new ComboBoxItem { Content = e.Area.Length > 0 ? $"{e.Name} · {e.Area}" : e.Name, Tag = e.EntityId, ToolTip = e.EntityId });
        entity.SelectedIndex = entities.FindIndex(e => e.EntityId == row.EntityId);
        entity.IsEnabled = connectable && _homeEntities is not null;
        entity.SelectionChanged += (_, _) =>
        {
            if (entity.SelectedItem is not ComboBoxItem { Tag: string id } || id == Now()?.EntityId) return;
            var actions = HomeActions.For(HaState.DomainOf(id));
            ChangeRow(r => r with { EntityId = id, Action = actions.Contains(r.Action) ? r.Action : actions.FirstOrDefault() });
            ShowPage(keepScroll: true); // the actions follow the entity's kind
        };

        string domain = HaState.DomainOf(row.EntityId);
        var actions = HomeActions.For(domain);
        FrameworkElement action;
        if (actions.Count > 0)
            action = Choice(actions.Select(a => (a, HomeActions.Label(a, domain))).ToList(), row.Action, a => ChangeRow(r => r with { Action = a }));
        else
            action = new ComboBox { IsEnabled = false };
        action.Margin = new Thickness(8, 0, 0, 0);
        ((ComboBox)action).MinWidth = 150;

        var remove = SmallIconButton("\uE74D", "Sor törlése", true, () =>
        {
            ChangeHome(h => h with { Hotkeys = h.Hotkeys.Where((_, i) => i != index).ToArray() });
            ShowPage(keepScroll: true);
        });
        remove.Margin = new Thickness(8, 0, 0, 0);

        var line = new WrapPanel();
        line.Children.Add(box);
        line.Children.Add(entity);
        line.Children.Add(action);
        line.Children.Add(remove);
        var content = new StackPanel();
        content.Children.Add(line);
        content.Children.Add(problem);
        problem.Margin = new Thickness(0, 6, 0, 0);
        ShowProblem(problem);
        return Shell("\uE765", content);
    }

    private static bool SameHotkey(string a, string b) =>
        Hotkey.TryParse(a, out var x) && Hotkey.TryParse(b, out var y) && x == y;

    /// <summary>HASS.Agent's quick actions with hotkeys, while some are not taken over yet.</summary>
    private Border? QuickActionsCard()
    {
        HassAgentQuickActions? quick;
        try { quick = HassAgentImport.ReadQuickActions(HassAgentImport.ConfigFolder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Log.Warn($"Settings: HASS.Agent's quick actions could not be read ({ex.Message})");
            return null;
        }
        if (quick is null || quick.Hotkeys.Count == 0) return null;
        var have = Current.Home.Hotkeys.Select(h => h.Hotkey).Where(h => h.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = quick.Hotkeys.Where(h => !have.Contains(h.Hotkey)).ToList();
        if (missing.Count == 0) return null;

        var button = Button("Átvétel", () =>
        {
            int room = HomeSettings.MaxHotkeys - Current.Home.Hotkeys.Length;
            var taken = missing.Take(Math.Max(0, room)).ToList();
            ChangeHome(h => h with { Hotkeys = [.. h.Hotkeys, .. taken] });
            int unknown = _homeEntities is { } known ? taken.Count(t => !known.Any(e => e.EntityId == t.EntityId)) : 0;
            _homeImportReport = $"{taken.Count} gyorsbillentyű átvéve a HASS.Agentből." +
                (unknown > 0 ? $" {unknown} eszközét már másképp hívják a Home Assistantben: a sorában válaszd ki az újat." : "") +
                (taken.Count < missing.Count ? $" {missing.Count - taken.Count} már nem fért el (legfeljebb {HomeSettings.MaxHotkeys} lehet)." : "") +
                (HassAgentImport.IsRunning() ? " Amíg a HASS.Agent fut, ő foglalja ezeket a billentyűket: lépj ki belőle." : "");
            Log.Info($"Settings: {taken.Count} home hotkeys taken over from HASS.Agent ({unknown} with an unknown entity)");
            ShowPage(keepScroll: true);
        });
        button.SetResourceReference(StyleProperty, "AccentButtonStyle");
        string example = Display(missing[0].Hotkey);
        string skipped = quick.Skipped.Count > 0 ? $" Nem vehető át: {string.Join("; ", quick.Skipped)}." : "";
        return Card("\uE8B5", "Gyorsbillentyűk a HASS.Agentből",
            $"A HASS.Agentben {missing.Count} gyorsművelet van billentyűvel (például {example}). Átvételkor ugyanazok a billentyűk ugyanazt teszik; " +
            "ha egy eszközt azóta másképp hívnak a Home Assistantben, a sorában kiválaszthatod az újat." + skipped,
            button);
    }

    /// <summary>A small square button with an icon (move, remove).</summary>
    private static Button SmallIconButton(string glyph, string tip, bool enabled, Action click)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = 13 },
            Padding = new Thickness(9, 7, 9, 7),
            Margin = new Thickness(4, 0, 0, 0),
            ToolTip = tip,
            IsEnabled = enabled,
        };
        b.Click += (_, _) => click();
        return b;
    }
}
