# HangHíd

Saját WO Mic / AudioRelay-szerű megoldás, két irányban:

```
PC hang  ──Wi-Fi/UDP──▶  telefon  ──Bluetooth──▶  fülhallgató
PC "mikrofon" (CABLE Output)  ◀──Wi-Fi/UDP──  telefon beépített mikrofonja
```

- **pc/**: Windows program (C#, .NET 8, WPF, NAudio). Felveszi, ami a gépen szól (WASAPI loopback), és elküldi a telefonnak. A telefonról érkező mikrofonhangot a VB-Audio Virtual Cable-be játssza, így a Windowsban mikrofonként látszik.
- **android/**: Android app (Kotlin, nincs külső függősége). Előtérben futó szolgáltatásként lejátssza a PC hangját (az Android magától a csatlakoztatott BT fülhallgatóra küldi), és a telefon saját mikrofonját visszaküldi a PC-nek.

### Funkciók (2.0)

| | PC | Telefon |
|---|---|---|
| Sötét, letisztult felület | ✓ | ✓ |
| Hangszintmérők | mindkét irány | mindkét irány |
| Hangerő boost (limiterrel, nem torzít) | PC hang és mikrofon, max. 400% | PC hang, max. 300% |
| AI zajszűrés (RNNoise) + erősség + csendkapu | ✓ | (a telefon saját, egyszerűbb szűrője) |
| Mikrofon némítás | gomb, tálca, **Ctrl+Shift+Alt+M** | gomb |
| Késleltetés-állítás | mikrofon puffer | fülhallgató puffer |
| Visszhang-felismerés és -javítás | ✓ (lásd lent) | |
| Tálcaikon, indulás Windows-szal | ✓ | |

A formátum mindkét irányban tömörítetlen 48 kHz-es, 16 bites PCM, 10 ms-os UDP csomagokban. A PC→telefon irány sztereó, kb. 1,5 Mbit/s, a mikrofon mono, kb. 0,8 Mbit/s. Ez otthoni Wi-Fin bőven belefér.

---

## 0. GitHub: feltöltés és automatikus build

A repóban van egy GitHub Actions workflow (`.github/workflows/build.yml`). Minden feltöltéskor magától lebuildeli:
- **HangHid.exe**: Windowson, önállóan futó exe, nem kell hozzá .NET,
- **HangHid.apk**: telepíthető Android app.

Így a gépedre nem kell sem .NET SDK, sem Android Studio.

### Feltöltés

**A) GitHub Desktop (a legegyszerűbb):** File → Add local repository → válaszd a `HangHid` mappát → „create a repository” → Commit → **Publish repository**. Privát is lehet.

**B) Parancssorból:** előtte hozz létre egy üres repót a github.com-on, README nélkül.
```bash
cd HangHid
git init
git add .
git commit -m "HangHíd első verzió"
git branch -M main
git remote add origin https://github.com/FELHASZNALONEV/HangHid.git
git push -u origin main
```

> A böngészős „Upload files” is működik, de figyelj, hogy a `.github` mappa és az `android/gradle/wrapper/gradle-wrapper.jar` is felkerüljön.

### Hol találod a kész fájlokat?

- **Minden feltöltés után:** a repóban **Actions** fül → a legutóbbi „Build” futás → lent az **Artifacts** résznél `HangHid-PC` és `HangHid-Android` (zip-ben).
- **Rendes kiadás:** tegyél rá egy verziócímkét:
  ```bash
  git tag v1.0.0
  git push origin v1.0.0
  ```
  Ezután a **Releases** oldalon megjelenik a `HangHid.exe` és a `HangHid.apk`, közvetlenül letölthetően. Ezt GitHub Desktopból is megteheted: History → jobb klikk a commitra → Create Tag.

### Saját aláíró kulcs az APK-hoz (ajánlott, de nem kötelező)

Kulcs nélkül a GitHub minden buildnél új, ideiglenes debug kulccsal írja alá az APK-t. Ilyenkor a telefon nem engedi felülírni a régit („Az alkalmazás nincs telepítve”), és minden frissítés előtt le kell törölnöd. Saját kulccsal a frissítés simán megy.

1. Kulcs létrehozása. A `keytool` benne van az Android Studióban (`jbr\bin\keytool.exe`) és minden JDK-ban:
   ```powershell
   keytool -genkeypair -v -keystore hanghid.jks -alias hanghid -keyalg RSA -keysize 2048 -validity 10000
   ```
2. Alakítsd szöveggé, és másold a vágólapra (PowerShell):
   ```powershell
   [Convert]::ToBase64String([IO.File]::ReadAllBytes("hanghid.jks")) | Set-Clipboard
   ```
3. GitHubon: repó → **Settings → Secrets and variables → Actions → New repository secret**:

   | Név | Érték |
   |---|---|
   | `KEYSTORE_BASE64` | a vágólap tartalma |
   | `KEYSTORE_PASSWORD` | a kulcstároló jelszava |
   | `KEY_ALIAS` | `hanghid` |
   | `KEY_PASSWORD` | a kulcs jelszava (ha nem adtál meg külön, ugyanaz) |

4. A `hanghid.jks` fájlt **tedd el biztonságos helyre, és ne töltsd fel**. A `.gitignore` kizárja. Ha elveszik, az appot csak törlés után lehet újratelepíteni.

---

## 1. PC oldal

1. Telepítsd a **VB-Audio Virtual Cable**-t (ingyenes): https://vb-audio.com/Cable/. A telepítő után indítsd újra a gépet.
2. Töltsd le a `HangHid.exe`-t a GitHub Releases/Actions oldalról (lásd fent), vagy fordítsd le a `pc\build-pc.bat`-tal. Ehhez .NET 8 SDK kell.
3. Indítsd el. A program magától választ:
   - **Forrás**: az alapértelmezett hangszóró/fejhallgató. Ennek a hangját hallod a fülhallgatóban.
   - **Mikrofon kimenete**: `CABLE Input`.

   Mindkettőt átállíthatod a legördülő listákban.
4. Ha a Windows tűzfal rákérdez, engedélyezd **Magánhálózaton** (UDP 47801).
5. A fejlécben látod, melyik IP-címet kell beírni a telefonon. Az ablak bezárásakor a program a **tálcán** fut tovább. Kilépés: jobb klikk a tálcaikonon → Kilépés.

**Mikrofonként** Discordban, OBS-ben, játékokban stb. ezt válaszd: **CABLE Output (VB-Audio Virtual Cable)**.

### Visszhang („visszahallom magam a fülhallgatóban”)

Ez akkor van, ha a mikrofonhang valahol visszakerül abba a kimenetbe, amit a program a telefonra küld. A program magától keresi a tipikus okokat, figyelmeztet, és ahol lehet, egy **Javítás** gombot is ad:

1. **A Windows alapértelmezett kimenete a „CABLE Input”.** A VB-Cable telepítője gyakran ezt állítja be. Ilyenkor minden hang, a mikrofonod is, a kábelbe megy. → *Javítás* gomb: visszaállítja a hangszóródra.
2. **Be van kapcsolva „Az eszköz figyelése” a CABLE Output-on.** → A gomb megnyitja a beállítást: CABLE Output → Tulajdonságok → Figyelés → vedd ki a pipát.
3. **Egy program kijátssza a mikrofont**, pl. az OBS-ben a mikrofonon „Monitor and Output” van. → Állítsd „Monitor Off”-ra.

Ezen felül a program **méri is**, hogy a mikrofonod hangja megjelenik-e a küldött hangban. Ha igen, piros „Visszhang észlelve” jelzést mutat, akkor is, ha az ok valami más.

### AI zajszűrés

Az [RNNoise](https://github.com/xiph/rnnoise) neurális hálós zajszűrő (Xiph.org, BSD licenc) a PC-n fut, a telefonról jövő hangon. Ventilátorzajt teszteken kb. 50 dB-lel csökkent, a beszédet meghagyja.
- **Erősség**: 100% = teljesen szűrt hang. Ha robotos a hangod, vedd lejjebb.
- **Csendkapu**: amikor nem beszélsz, teljes csendet ad. A halk, egyenletes zajokat is eltünteti.

A `native/rnnoise.dll` az RNNoise v0.1.1 forrásából készült MinGW-vel (`-O3 -shared`). Licenc: `native/RNNOISE-LICENSE.txt`.

## 2. Android oldal

1. Nyisd meg az `android` mappát **Android Studióban** (File → Open). Az első szinkronizálás letölti a Gradle-t és az Android pluginokat.
2. Telefonon kapcsold be az USB-hibakeresést, csatlakoztasd a géphez, és nyomj a **Run ▶** gombra.
   Ha csak APK kell: Build → Build App Bundle(s) / APK(s) → Build APK(s). Parancssorból: `gradlew assembleDebug`.
3. Minimum Android 8.0 kell.

## 3. Használat

1. Párosítsd a **fülhallgatót a telefonnal**, ne a PC-vel.
2. Indítsd el a PC-n a `HangHid.exe`-t.
3. A telefonon nyisd meg a HangHíd appot, és nyomj a **Keresés** gombra (vagy írd be a PC IP címét), majd az **Indítás**-ra.
4. Kérni fogja a mikrofon és az értesítés engedélyt. Az értesítésből bármikor le lehet állítani, és lezárt képernyővel is megy.
5. A boost, a puffer és a némítás futás közben is állítható.

---

## Tippek

- **Késleltetés:** a Bluetooth fülhallgató önmagában 150–250 ms-ot hozzátesz, ezt semmilyen app nem tudja megkerülni. Videónézéshez és beszélgetéshez rendben van, ritmusjátékhoz nem. Ha teheted, 5 GHz-es Wi-Fit használj.
- **Wi-Fi nélkül:** kapcsold be a telefonon az **USB-internetmegosztást** (USB tethering). Így a PC és a telefon közös hálózatra kerül a kábelen át, ami gyakran stabilabb is. A Keresés ilyenkor is működik.
- **Miért a telefon saját mikrofonja?** Ha a BT fülhallgató mikrofonját használná, a fülhallgató „telefon módba” (HFP) váltana, és a zene telefonhang-minőségűre romlana. Az app ezért kifejezetten a beépített mikrofont kéri.
- **Telefon saját zajszűrése:** az Android hangkommunikációs módja. Az AI zajszűrés a PC-n jobb, ezt csak akkor kapcsold be, ha az nem elég.
- **A PC hangszórója is szól?** A loopback azt veszi fel, ami a kiválasztott kimeneten megy. Ha a PC-n nem akarod hallani, a hangszóró saját gombjával halkítsd le, vagy húzd ki. A Windows hangerő-csúszka vagy a némítás a továbbított hangot is befolyásolhatja.

## Hibaelhárítás

| Tünet | Megoldás |
|---|---|
| „Nincs válasz a PC-től” | Fut az exe? Ugyanazon a hálózaton vagytok? Tűzfalon engedélyezve van (Magánhálózat)? Vendég-Wi-Fi vagy „AP isolation” letilthatja a gépek közti forgalmat. |
| A Keresés nem talál semmit | Néhány router blokkolja a broadcastot. Írd be kézzel a PC által kiírt IP-t. |
| Kapcsolódva van, de nincs hang | Szól valami a PC-n? Ha a gépen semmi sem szól, nem megy csomag. Jó forrást választottál? |
| Recseg, szaggat | Gyenge Wi-Fi. Közelebb a routerhez, 5 GHz, vagy USB-internetmegosztás. |
| Visszhangzik a saját hangom | Lásd fent a „Visszhang” részt. A program figyelmeztet és javítani is tud. |
| Szaggat / recseg | Növeld a puffert: a mikrofonét a PC-n, a fülhallgatóét a telefonon. |
| Torzít a hang | Vedd lejjebb a boostot. A limiter megakadályozza a túlvezérlést, de 300% fölött már hallható, ahogy dolgozik. |
| Nincs mikrofon a PC-n | Discordban/OBS-ben a **CABLE Output** legyen kiválasztva bemenetnek. |

## Protokoll (ha bővíteni akarod)

Egyetlen UDP port (47801). Minden csomag: `'H' 'B' típus sorszám(4 bájt, big endian) adat…`

| Típus | Irány | Tartalom |
|---|---|---|
| `0x01` PC_AUDIO | PC → tel | 480 minta sztereó PCM16 LE (1920 bájt) |
| `0x02` MIC_AUDIO | tel → PC | 480 minta mono PCM16 LE (960 bájt) |
| `0x10` HELLO | tel → PC | 1 bájt flag: bit0 = kéri a PC hangot, bit1 = küld mikrofont. Kb. 1 mp-enként megy, és ebből tudja a PC, hova küldjön. |
| `0x11` BYE | tel → PC | kilépés |
| `0x12` HELLO_ACK | PC → tel | gépnév (UTF-8) |
| `0x20` / `0x21` | broadcast / válasz | felfedezés, a válasz a gépnév |

Ha 4 mp-ig nincs HELLO, a PC bontja a kapcsolatot. A régebbi vagy duplikált csomagokat a sorszám alapján mindkét oldal eldobja.

## Továbbfejlesztési ötletek

- Opus tömörítés (kevesebb sávszélesség, mobilnetes kapcsolathoz is jó lenne)
- Több telefon egyszerre
