# Pulse

Saját Windows 11 tálca-widget alkalmazás: a FluentFlyout kiváltására, rendszermonitorral bővítve.
C#, .NET 10, WPF. Munkanév.

- Terv: [TERV.md](TERV.md)
- F0 jelentés (tálcába ágyazás): [docs/F0-jelentes.md](docs/F0-jelentes.md)
- F1 jelentés (rendszermonitor): [docs/F1-jelentes.md](docs/F1-jelentes.md)
- F2 jelentés (média): [docs/F2-jelentes.md](docs/F2-jelentes.md)
- F3 jelentés (hang, beállítások, tálcaikon): [docs/F3-jelentes.md](docs/F3-jelentes.md)

## Build és futtatás

```powershell
.\scripts\build.ps1                                                 # build + egységtesztek
.\src\Pulse.App\bin\Debug\net10.0-windows10.0.22621.0\Pulse.exe   # indítás (--dev: fejlesztői ablakkal, --spike: az F0 próbawidgettel is, --hw-render: hardveres renderelés)
.\scripts\pulsectl.ps1 media                                        # a futó példány vezérlése (a parancsok listája: pulsectl.ps1 help)
.\scripts\perflog.ps1                                               # a 10 percenként naplózott erőforrás-adatok táblázatban
.\scripts\publish.ps1                                               # Release mappa: artifacts\publish\
```

A rendszer-widgetre (jobbra) kattintva nyílik a rendszerpanel. Innen indítható a Feladatkezelő és a fejlesztői ablak, és itt lehet kilépni.
A média widgeten (balra) a gombok vezérlik a lejátszást; a borítóra vagy a címre kattintva nyílik a lejátszási panel.
A hang widgeten (jobbra) a mikrofonra kattintva némíthatsz, máshová kattintva nyílik a hangpanel (kimenetváltás, hangerő); görgetéssel a hangerő változik.
Mikrofonnémítás bárhonnan: **Ctrl+Alt+Shift+M** (a beállításokban átírható).
Caps / Num / Scroll Lock vagy Insert lenyomásakor 2 másodpercre jelző jelenik meg annak a monitornak az alján, ahol éppen dolgozol.

**Beállítások:** a tálcaikonra kattintva (a rejtett ikonok, ^ alatt), vagy a Pulse újbóli elindításával. Minden változás azonnal érvénybe lép. Fájl: `%APPDATA%\Pulse\settings.json`.

**Automatikus indítás:** a beállítások „Általános” oldalán kapcsolható (HKCU Run kulcs). Most az `artifacts\publish\Pulse.exe`-t indítja. Mivel ez a példány az `artifacts\publish` mappából fut, új Release előtt állítsd le (`.\scripts\pulsectl.ps1 exit`), különben a publish nem tudja felülírni a fájlokat.

Követelmény: .NET 10 SDK. Napló: `%LOCALAPPDATA%\Pulse\logs\`.
