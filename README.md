# Pulse

Tálcawidgetek Windows 11-re: rendszerfigyelő, lejátszásvezérlő, hangkimenet-váltó, Pomodoro, vágólap-előzmények, egér- és fejhallgató-akkumulátor és egy eszköztár, közvetlenül a tálcán, és kapcsolat a Home Assistanttel: az otthon eszközei egy tálcapanelen, a gép pedig a Home Assistantben. C#, .NET 10, WPF.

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
- **Eszköztár** (közvetlenül a Start gomb mellett): kis eszközök. Az első a **Videóletöltő**: YouTube-, TikTok- és Instagram-link (Reels, poszt) alapján videó (MP4) vagy csak hang (MP3) a Letöltések mappába; a vágólapon lévő linket magától beírja. Az Instagram sok posztot csak bejelentkezve ad ki (vagy hang nélkül): ehhez a böngészőből kiexportált cookies.txt tölthető be, amiből a Pulse csak az instagram.com sütijeit tartja meg, titkosítva, és csak Instagram-letöltéshez használja. A [yt-dlp](https://github.com/yt-dlp/yt-dlp)-t a Pulse maga tölti le a hivatalos kiadásokból, és ellenőrzőösszeggel ellenőrzi. Az MP3-hoz és a jobb minőségű videóhoz [FFmpeg](https://ffmpeg.org/) kell, a YouTube-hoz [Node.js](https://nodejs.org/) 22+ vagy [Deno](https://deno.com/); a letöltőablak szól, ha valamelyik hiányzik. Csak olyat tölts le, amihez jogod van.
- **Egér akkumulátora** (jobbra): a Logitech vezeték nélküli egér töltöttsége százalékban, a vevőn keresztül vagy kábelen. 20% alatt sárga, 10% alatt piros; ha az egér alszik vagy ki van kapcsolva, halványan az utolsó érték látszik. Csak akkor jelenik meg, ha egy ilyen egér válaszolt.
- **Fejhallgató akkumulátora** (jobbra): az Audeze Maxwell fejhallgató töltöttsége százalékban, az USB-s vevőjén keresztül. Ugyanazok a színek; kikapcsolva halványan az utolsó érték látszik. Csak akkor jelenik meg, ha a fejhallgató válaszolt.
- **Otthon** (jobbra): a kiválasztott Home Assistant-eszközök (lámpák, konnektorok, redőnyök, a tévé, jelenetek, érzékelők) egy panelen, élő állapottal; a tálcán az látszik, hány van bekapcsolva. Gyorsbillentyűk is rendelhetők hozzájuk. Részletek lent.
- **Home Assistant** (alapból kikapcsolva): a Home Assistant MQTT-brokerén keresztül, a [HASS.Agent](https://github.com/LAB02-Research/HASS.Agent) helyett. Részletek lent.
- **Jelzések:** Caps / Num / Scroll Lock és Insert jelző; riasztás, ha a videókártya túl forró, vagy fogy a memória vagy a videómemória.
- **Több monitor:** minden tálcán megjelenik; monitoronként beállítható, melyik widget látszik.
- **Kíméletes:** átlagosan jóval 1% alatti processzorhasználat; teljes képernyős játék alatt ritkábban mér. Ha egy widget hibázik, csak az tűnik el, és pár másodperc múlva újraindul.

**Beállítások:** a tálcaikonra kattintva (a rejtett ikonok között, ^ alatt), vagy a Pulse újbóli elindításával. Minden változás azonnal érvénybe lép.

## Home Assistant

Beállítások → **Home Assistant**. Kell hozzá a Home Assistant MQTT-integrációja egy brokerrel (pl. a Mosquitto bővítmény).

- **Gombok a Home Assistantben:** alvó mód, leállítás, újraindítás, zárolás; egyenként kapcsolhatók. A leállítás és az újraindítás 30 másodperces figyelmeztetéssel indul (`shutdown /a` még leállítja).
- **Hangkimenet:** lenyíló lista a gép hangkimeneteivel; amit kiválasztasz, arra vált a Pulse.
- **A Pulse adatai** szenzorként, egyenként kapcsolhatók: processzor-, videókártya- és memóriaterhelés (félpercenként), az egér és a fejhallgató akkumulátora, és ami éppen szól.
- **Értesítések:** a Home Assistantből küldött értesítések Windows-értesítésként jelennek meg, képpel és legfeljebb 5 gombbal. A gombnyomás MQTT-n és (ha megadod a Home Assistant címét és egy tokent) `hass_agent_notifications` eseményként is visszamegy.
- **Átvétel a HASS.Agentből:** ha a gépen megvannak a HASS.Agent beállításai, egy gombbal átveszi a brokert, az eszköznevet és az azonosítókat. A Home Assistant ugyanazt az eszközt látja: a meglévő gombok és a `hass_agent` integráció értesítési szolgáltatása tovább működik. Amíg a HASS.Agent ugyanazzal az eszköznévvel fut, a Pulse vár. Amit a Pulse nem tud (pl. a HASS.Agent szenzorai), azt a beállításoldal felsorolja, és egy gombbal eltávolítható a Home Assistantből.
- A broker jelszavát és a tokent a Pulse a Windows adatvédelmével (DPAPI) titkosítva, a beállításoktól külön tárolja (`%APPDATA%\Pulse\secrets.dat`): csak a te felhasználóddal, ezen a gépen olvasható vissza.

### Otthon widget

Beállítások → **Otthon**. A Home Assistant WebSocket API-ját használja: kell hozzá a Home Assistant címe és egy hosszú élettartamú token (Beállítások → Home Assistant → Home Assistant API; a HASS.Agent átvételekor ez is átjön). Az MQTT-kapcsolat nem kell hozzá.

- **Eszközök:** a Home Assistant saját listájából választhatók, területenként, kereshetően (ékezet nélkül is); átnevezhetők és sorba rendezhetők, legfeljebb 24.
- **A panel:** a lámpa, a konnektor, a tévé kattintásra kapcsol, a jelenet és a szkript elindul; a redőnynek fel / állj / le, a termosztátnak − / + gombja van; az érzékelők, zárak és a többi csak az állapotát mutatja. Minden élőben frissül.
- **Gyorsbillentyűk:** bármelyik eszközhöz, választható művelettel (be/ki, be, ki, fel, le, állj, futtatás), bárhonnan; utána rövid jelzés a képernyő alján („Nappali lámpa · Ég · 80%”). A HASS.Agent gyorsműveleteinek billentyűi egy gombbal átvehetők.

## Fejlesztés

Követelmény: .NET 10 SDK.

```powershell
.\scripts\build.ps1                                                 # build + egységtesztek
.\src\Pulse.App\bin\Debug\net10.0-windows10.0.22621.0\Pulse.exe   # indítás (--dev: fejlesztői ablakkal, --hw-render: hardveres renderelés)
.\scripts\pulsectl.ps1 status                                       # a futó példány vezérlése (a parancsok listája: pulsectl.ps1 help)
.\src\Pulse.App\bin\Debug\net10.0-windows10.0.22621.0\Pulse.exe --profile C:\proba  # külön beállításokkal és titkokkal (a valódiak érintetlenek)
.\scripts\perflog.ps1                                               # a 10 percenként naplózott erőforrás-adatok táblázatban
.\scripts\publish.ps1                                               # Release mappa: artifacts\publish\
.\scripts\release.ps1 -Version 0.6.1 -Notes jegyzet.md             # kiadás a GitHubra: telepítő, teljes és különbségcsomag
```

A fejlesztői build nem frissül magától; csak a telepített példány. Napló: `%LOCALAPPDATA%\Pulse\logs\`.

## Licenc

Nincs nyílt forrású licenc: minden jog fenntartva. A kód megtekinthető, a kiadások szabadon telepíthetők.
