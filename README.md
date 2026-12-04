# Pulse

Saját Windows 11 tálca-widget alkalmazás: a FluentFlyout kiváltására, rendszermonitorral bővítve.
C#, .NET 10, WPF. Munkanév.

- Terv: [TERV.md](TERV.md)
- F0 jelentés (tálcába ágyazás): [docs/F0-jelentes.md](docs/F0-jelentes.md)
- F1 jelentés (rendszermonitor): [docs/F1-jelentes.md](docs/F1-jelentes.md)

## Build és futtatás

```powershell
.\scripts\build.ps1                                   # build + egységtesztek
.\src\Pulse.App\bin\Debug\net10.0-windows\Pulse.exe   # indítás (--dev: fejlesztői ablakkal, --spike: az F0 próbawidgettel is, --hw-render: hardveres renderelés)
.\scripts\pulsectl.ps1 sensors                        # a futó példány vezérlése (a parancsok listája: pulsectl.ps1 help)
.\scripts\perflog.ps1                                 # a 10 percenként naplózott erőforrás-adatok táblázatban
.\scripts\publish.ps1                                 # Release mappa: artifacts\publish\
```

A tálca-widgetre kattintva nyílik a rendszerpanel. Innen indítható a Feladatkezelő és a fejlesztői ablak, és itt lehet kilépni.

Követelmény: .NET 10 SDK. Napló: `%LOCALAPPDATA%\Pulse\logs\`.
