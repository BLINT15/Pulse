# Pulse

Saját Windows 11 tálca-widget alkalmazás: a FluentFlyout kiváltására, rendszermonitorral bővítve.
C#, .NET 10, WPF. Munkanév.

- Terv: [TERV.md](TERV.md)
- F0 jelentés (tálcába ágyazás): [docs/F0-jelentes.md](docs/F0-jelentes.md)
- F1 jelentés (rendszermonitor): [docs/F1-jelentes.md](docs/F1-jelentes.md)
- F2 jelentés (média): [docs/F2-jelentes.md](docs/F2-jelentes.md)
- F3 jelentés (hang, beállítások, tálcaikon): [docs/F3-jelentes.md](docs/F3-jelentes.md)
- F4 jelentés (monitoronkénti widgetek, hibatűrés, témák, játékmód, memória): [docs/F4-jelentes.md](docs/F4-jelentes.md)
- F5 jelentés (riasztások, FPS, Pomodoro, vágólap-előzmények): [docs/F5-jelentes.md](docs/F5-jelentes.md)
- F6 jelentés (eszköztár, YouTube-letöltő): [docs/F6-jelentes.md](docs/F6-jelentes.md)

## Build és futtatás

```powershell
.\scripts\build.ps1                                                 # build + egységtesztek
.\src\Pulse.App\bin\Debug\net10.0-windows10.0.22621.0\Pulse.exe   # indítás (--dev: fejlesztői ablakkal, --spike: az F0 próbawidgettel is, --hw-render: hardveres renderelés)
.\scripts\pulsectl.ps1 media                                        # a futó példány vezérlése (a parancsok listája: pulsectl.ps1 help)
.\scripts\perflog.ps1                                               # a 10 percenként naplózott erőforrás-adatok táblázatban
.\scripts\publish.ps1                                               # Release mappa: artifacts\publish\ (ReadyToRun, 4 MB-os GC gen0-keret)
.\scripts\pulsectl.ps1 perf memory                                 # memória tulajdonosonként (perf threads: CPU szálanként, faults: widgethibák)
```

A rendszer-widgetre (jobbra) kattintva nyílik a rendszerpanel. Innen indítható a Feladatkezelő és a fejlesztői ablak, és itt lehet kilépni.
A média widgeten (balra) a gombok vezérlik a lejátszást; a borítóra vagy a címre kattintva nyílik a lejátszási panel.
A hang widgeten (jobbra) a mikrofonra kattintva némíthatsz, máshová kattintva nyílik a hangpanel (kimenetváltás, hangerő); görgetéssel a hangerő változik.
Mikrofonnémítás bárhonnan: **Ctrl+Alt+Shift+M** (a beállításokban átírható).
Caps / Num / Scroll Lock vagy Insert lenyomásakor 2 másodpercre jelző jelenik meg annak a monitornak az alján, ahol éppen dolgozol.
A Pomodoro widgeten (balra) a gomb indítja és megállítja az időzítőt, máshová kattintva nyílik a panel.
A vágólap widget (jobbra, alapból kikapcsolva) az utolsó kimásolt szövegeket mutatja; egy bejegyzésre kattintva visszamásolja.
Az **Eszköztár** gombra (közvetlenül a Start gomb mellett) kattintva nyílnak az eszközök. Az első a **YouTube-letöltő**: link, videó (MP4) vagy csak hang (MP3), Letöltés; a fájlok a Letöltések mappába kerülnek. A yt-dlp-t a Pulse maga tölti le és frissíti (`%LOCALAPPDATA%\Pulse\tools`).
**Riasztások:** ha a videókártya túl forró, vagy fogy a memória vagy a videómemória, a tálcaikon értesítést küld (Beállítások → Riasztások).
**FPS:** teljes képernyős játék alatt a rendszerwidget a hálózat helyén a képkockasebességet mutatja.

**Ha egy widget hibázik,** csak az tűnik el, és pár másodperc múlva újraindul. Ha 10 percen belül negyedszer is hibázik, kikapcsol (értesítést kapsz), és a beállítások módosításakor vagy a Pulse újraindításakor jön vissza.
**Játékmód:** teljes képernyős alkalmazás (játék, film) mellett a Pulse ritkábban mér, és visszaadja a nélkülözhető memóriát (az „Általános” oldalon kikapcsolható).

**Beállítások:** a tálcaikonra kattintva (a rejtett ikonok, ^ alatt), vagy a Pulse újbóli elindításával. Minden változás azonnal érvénybe lép. Fájl: `%APPDATA%\Pulse\settings.json`.

**Automatikus indítás:** a beállítások „Általános” oldalán kapcsolható (HKCU Run kulcs). Most az `artifacts\publish\Pulse.exe`-t indítja. Mivel ez a példány az `artifacts\publish` mappából fut, új Release előtt állítsd le (`.\scripts\pulsectl.ps1 exit`), különben a publish nem tudja felülírni a fájlokat.

Követelmény: .NET 10 SDK. Napló: `%LOCALAPPDATA%\Pulse\logs\`.
