# HangHíd

Saját WO Mic / AudioRelay-szerű megoldás, két irányban:

```
PC hang  ──Wi-Fi/UDP──▶  telefon  ──Bluetooth──▶  fülhallgató
PC "mikrofon" (CABLE Output)  ◀──Wi-Fi/UDP──  telefon beépített mikrofonja
```

- **pc/**: Windows konzolprogram (C#, .NET 8, NAudio). Felveszi, ami a gépen szól (WASAPI loopback), és elküldi a telefonnak. A telefonról érkező mikrofonhangot a VB-Audio Virtual Cable-be játssza, így a Windowsban mikrofonként látszik.
- **android/**: Android app (Kotlin, nincs külső függősége). Előtérben futó szolgáltatásként lejátssza a PC hangját (az Android magától a csatlakoztatott BT fülhallgatóra küldi), és a telefon saját mikrofonját visszaküldi a PC-nek.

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
2. Telepítsd a **.NET 8 SDK**-t (csak a fordításhoz kell): https://dotnet.microsoft.com/download/dotnet/8.0
3. Futtasd a `pc\build-pc.bat`-ot. Ez a `pc\publish\HangHid.exe` fájlt készíti el, ami önmagában is fut, nem kell hozzá .NET.
4. Indítsd el a `HangHid.exe`-t. Első indításkor megkérdezi:
   - **melyik kimenet hangját küldje**: Enter = az alapértelmezett hangszóró/fejhallgató,
   - **hova menjen a telefon mikrofonja**: Enter = `CABLE Input` (ezt magától felajánlja).

   A választást megjegyzi. Ha újra akarod választani: `HangHid.exe --setup`
5. Ha a Windows tűzfal rákérdez, engedélyezd **Magánhálózaton**. A program az UDP **47801**-es portot használja.
6. A program kiírja a gép IP-címét. Az ablak címsorában élőben látod az állapotot és a csomagszámot.

**Mikrofonként** Discordban, OBS-ben, játékokban stb. válaszd ki ezt: **CABLE Output (VB-Audio Virtual Cable)**.

> Fejlesztés közben: `cd pc` → `dotnet run` (vagy `dotnet run -- --setup`).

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

---

## Tippek

- **Késleltetés:** a Bluetooth fülhallgató önmagában 150–250 ms-ot hozzátesz, ezt semmilyen app nem tudja megkerülni. Videónézéshez és beszélgetéshez rendben van, ritmusjátékhoz nem. Ha teheted, 5 GHz-es Wi-Fit használj.
- **Wi-Fi nélkül:** kapcsold be a telefonon az **USB-internetmegosztást** (USB tethering). Így a PC és a telefon közös hálózatra kerül a kábelen át, ami gyakran stabilabb is. A Keresés ilyenkor is működik.
- **Miért a telefon saját mikrofonja?** Ha a BT fülhallgató mikrofonját használná, a fülhallgató „telefon módba” (HFP) váltana, és a zene telefonhang-minőségűre romlana. Az app ezért kifejezetten a beépített mikrofont kéri.
- **Zajszűrés:** az Android hangkommunikációs módját használja (zajszűrés és visszhangszűrés). Ha furcsán szól, vagy romlik tőle a fülhallgató hangja, kapcsold ki.
- **A PC hangszórója is szól?** A loopback azt veszi fel, ami a kiválasztott kimeneten megy. Ha a PC-n nem akarod hallani, a hangszóró saját gombjával halkítsd le, vagy húzd ki. A Windows hangerő-csúszka vagy a némítás a továbbított hangot is befolyásolhatja.

## Hibaelhárítás

| Tünet | Megoldás |
|---|---|
| „Nincs válasz a PC-től” | Fut az exe? Ugyanazon a hálózaton vagytok? Tűzfalon engedélyezve van (Magánhálózat)? Vendég-Wi-Fi vagy „AP isolation” letilthatja a gépek közti forgalmat. |
| A Keresés nem talál semmit | Néhány router blokkolja a broadcastot. Írd be kézzel a PC által kiírt IP-t. |
| Kapcsolódva van, de nincs hang | Szól valami a PC-n? Ha a gépen semmi sem szól, nem megy csomag (`PC→tel 0/s`). Jó kimenetet választottál? (`--setup`) |
| Recseg, szaggat | Gyenge Wi-Fi. Közelebb a routerhez, 5 GHz, vagy USB-internetmegosztás. |
| Visszhangzik a saját hangom | A „hova menjen a mikrofon” és a „melyik kimenet hangját küldjem” ugyanaz az eszköz lett, vagy a Windows alapértelmezett kimenete a CABLE Input. A program ilyenkor figyelmeztet. |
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
- Tálcaikonos (WPF/WinForms) felület a konzol helyett
- Állítható pufferméret / késleltetés a telefonon
- Több telefon egyszerre
