# Pulse

Saját Windows 11 tálca-widget alkalmazás: a FluentFlyout kiváltására, rendszermonitorral bővítve.
C#, .NET 10, WPF. Munkanév.

- Terv: [TERV.md](TERV.md)
- F0 jelentés (tálcába ágyazás): [docs/F0-jelentes.md](docs/F0-jelentes.md)

## Build és futtatás

```powershell
.\scripts\build.ps1                                   # build + egységtesztek
.\src\Pulse.App\bin\Debug\net10.0-windows\Pulse.exe   # indítás (F0 vezérlőablakkal; --no-window nélküle)
.\scripts\pulsectl.ps1 status                         # a futó példány vezérlése
.\scripts\publish.ps1                                 # Release mappa: artifacts\publish\
```

Követelmény: .NET 10 SDK. Napló: `%LOCALAPPDATA%\Pulse\logs\`.
