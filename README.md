# Pulse

Tálcawidgetek Windows 11-re: rendszerfigyelő, lejátszásvezérlő, hangkimenet-váltó, Pomodoro, vágólap-előzmények, egér- és fejhallgató-akkumulátor és egy eszköztár, közvetlenül a tálcán. C#, .NET 10, WPF.

## Telepítés

1. A [legújabb kiadásnál](https://github.com/BLINT15/Pulse/releases/latest) töltsd le a `PulseTaskbar-win-Setup.exe` fájlt, és futtasd.
2. A telepítő nem kér rendszergazdai jogot: a saját profilodba telepít (`%LOCALAPPDATA%\PulseTaskbar`), a Start menübe tesz egy „Pulse” ikont, és a Pulse ezután a Windows-zal indul (ez a beállításokban kikapcsolható). Ha hiányzik a .NET 10 Desktop Runtime, azt is felteszi.
3. A telepítő nincs kódaláírással ellátva, ezért a Windows SmartScreen figyelmeztethet („A Windows megvédte a számítógépet”). Ilyenkor: **További információ** → **Futtatás mindenképp**.

**Frissítés:** magától. A Pulse néhány óránként megnézi a kiadásokat, a háttérben letölti az új változatot (ha lehet, csak a különbséget), és a következő indításkor feltelepíti. Azonnal is lehet: Beállítások → Névjegy és napló → Frissítések.

**Eltávolítás:** Gépház → Alkalmazások → Telepített alkalmazások → Pulse. A beállítások a `%APPDATA%\Pulse` mappában maradnak.

Követelmény: Windows 11, x64.

## Mit tud

- **Rendszer** (jobbra): processzor, videókártya, memória és hálózat. Rákattintva nyílik a rendszerpanel a részletekkel; teljes képernyős játék alatt FPS-t mutat.
- **Lejátszás** (balra): az éppen szóló zene vagy videó, vezérlőgombokkal; a borítóra kattintva nyílik a lejátszási panel.
- **Hang** (jobbra): hangkimenet-váltás, hangerő, mikrofonnémítás (bárhonnan: **Ctrl+Alt+Shift+M**).
- **Pomodoro** (balra): fókusz- és szünetidőzítő, értesítéssel.
- **Vágólap** (jobbra, alapból kikapcsolva): az utolsó kimásolt szövegek egy kattintásra. Csak a memóriában tárol, és kihagyja a jelszókezelők másolatait.
- **Eszköztár** (közvetlenül a Start gomb mellett): kis eszközök. Az első a **YouTube-letöltő**: link alapján videó (MP4) vagy csak hang (MP3) a Letöltések mappába. A [yt-dlp](https://github.com/yt-dlp/yt-dlp)-t a Pulse maga tölti le a hivatalos kiadásokból, és ellenőrzőösszeggel ellenőrzi. Az MP3-hoz és a jobb minőségű videóhoz [FFmpeg](https://ffmpeg.org/) kell, a YouTube-hoz [Node.js](https://nodejs.org/) 22+ vagy [Deno](https://deno.com/); a letöltőablak szól, ha valamelyik hiányzik. Csak olyat tölts le, amihez jogod van.
- **Egér akkumulátora** (jobbra): a Logitech vezeték nélküli egér töltöttsége százalékban, a vevőn keresztül vagy kábelen. 20% alatt sárga, 10% alatt piros; ha az egér alszik vagy ki van kapcsolva, halványan az utolsó érték látszik. Csak akkor jelenik meg, ha egy ilyen egér válaszolt.
- **Fejhallgató akkumulátora** (jobbra): az Audeze Maxwell fejhallgató töltöttsége százalékban, az USB-s vevőjén keresztül. Ugyanazok a színek; kikapcsolva halványan az utolsó érték látszik. Csak akkor jelenik meg, ha a fejhallgató válaszolt.
- **Jelzések:** Caps / Num / Scroll Lock és Insert jelző; riasztás, ha a videókártya túl forró, vagy fogy a memória vagy a videómemória.
- **Több monitor:** minden tálcán megjelenik; monitoronként beállítható, melyik widget látszik.
- **Kíméletes:** átlagosan jóval 1% alatti processzorhasználat; teljes képernyős játék alatt ritkábban mér. Ha egy widget hibázik, csak az tűnik el, és pár másodperc múlva újraindul.

**Beállítások:** a tálcaikonra kattintva (a rejtett ikonok között, ^ alatt), vagy a Pulse újbóli elindításával. Minden változás azonnal érvénybe lép.

## Fejlesztés

Követelmény: .NET 10 SDK.

```powershell
.\scripts\build.ps1                                                 # build + egységtesztek
.\src\Pulse.App\bin\Debug\net10.0-windows10.0.22621.0\Pulse.exe   # indítás (--dev: fejlesztői ablakkal, --hw-render: hardveres renderelés)
.\scripts\pulsectl.ps1 status                                       # a futó példány vezérlése (a parancsok listája: pulsectl.ps1 help)
.\scripts\perflog.ps1                                               # a 10 percenként naplózott erőforrás-adatok táblázatban
.\scripts\publish.ps1                                               # Release mappa: artifacts\publish\
.\scripts\release.ps1 -Version 0.6.1 -Notes jegyzet.md             # kiadás a GitHubra: telepítő, teljes és különbségcsomag
```

A fejlesztői build nem frissül magától; csak a telepített példány. Napló: `%LOCALAPPDATA%\Pulse\logs\`.

## Licenc

Nincs nyílt forrású licenc: minden jog fenntartva. A kód megtekinthető, a kiadások szabadon telepíthetők.
