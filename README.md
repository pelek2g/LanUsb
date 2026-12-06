# LanUsb — Darmowa alternatywa dla VirtualHere (USB przez LAN)

W 100% darmowa aplikacja Open Source (licencja MIT) do udostępniania urządzeń USB przez sieć lokalną (LAN) w układzie **Serwer + Klient**, stworzona z myślą o streamowaniu (np. Stream Deck, kamera 4K, mikrofon, interfejs audio, słuchawki na drugim PC).

Brak jakichkolwiek licencji, limitów urządzeń czy płatnych subskrypcji.

---

## ⚠️ BARDZO WAŻNY WYMÓG: Sieć prywatna w Windows!

> [!IMPORTANT]
> **Profil sieci w systemie Windows (Wi-Fi lub Ethernet) MUSI być ustawiony jako "Prywatna" (Private), a NIE "Publiczna".**
> - W sieci **Publicznej** zapora systemu Windows ze względów bezpieczeństwa całkowicie blokuje ruch LAN, wykrywanie innych komputerów (UDP `32400`) oraz przesyłanie USB (TCP `3240`).
> - **Gdy włączysz sieć Prywatną, aplikacja natychmiast zadziała!**
> - Bezpośrednio w programie (w Serwerze i Kliencie) znajduje się pasek z przyciskiem **🌐 Ustawienia sieci** (otwiera ustawienia Windows) oraz **⚡ Zmień na Prywatną** (automatyczne przestawienie profilu).

---

## ⬇️ Automatyczne pobieranie sterowników w programie

W obu aplikacjach znajduje się bezpośredni przycisk **⬇️ Pobierz sterownik**:
- **LanUsb.Server**: automatycznie sprawdza, pobiera z oficjalnego repozytorium GitHub najnowszy instalator `usbipd-win` i uruchamia instalację.
- **LanUsb.Client**: automatycznie pobiera najnowszy podpisany sterownik `usbip-win2` bezpośrednio z GitHub i instaluje wirtualny kontroler USB w systemie.

---

## Szybki start

### 1. Komputer z urządzeniami USB (Serwer)
1. Uruchom `LanUsb.Server.exe` (najlepiej **jako Administrator**).
2. Jeśli sterownik nie jest jeszcze zainstalowany, kliknij przycisk **⬇️ Pobierz sterownik** (program pobierze i zainstaluje `usbipd-win`).
3. Upewnij się, że Twoja sieć w Windows to **Prywatna** (użyj przycisku w programie, jeśli trzeba).
4. Zaznacz urządzenie na liście i kliknij **🟢 Udostępnij (Bind)** (lub podwójny klik na wierszu).

### 2. Komputer do streamowania (Klient — Windows)
1. Pobierz `LanUsb.Client.exe` (Single-File) z zakładki Releases lub skompiluj projekt.
2. Uruchom `LanUsb.Client.exe` (wymaga uprawnień Administratora).
3. Jeśli sterownik nie jest jeszcze zainstalowany, kliknij **⬇️ Pobierz sterownik** (program sam pobierze i zainstaluje `usbip-win2`).
4. Upewnij się, że sieć to **Prywatna**.
5. Serwer w sieci LAN pojawi się automatycznie na liście w ciągu ~2 sekund (lub użyj **🔍 Skanuj sieć LAN** / dodaj IP ręcznie).
6. Kliknij dwukrotnie wybrane urządzenie lub wybierz je i kliknij **🚀 Podłącz (Attach)** — pojawi się w Windows tak, jakby było fizycznie wpięte do portu USB!
7. Kliknij **⭐ Auto-łącz**, aby urządzenie łączyło się samoczynnie przy każdym włączeniu komputera lub restarcie serwera.

### 3. Komputer do streamowania (Klient — Linux, Wczesna Beta)
> [!NOTE]
> Wersja dla Linuxa to **wczesna beta (tylko Klient)** — wspiera **Linux Mint** (w tym LMDE), Ubuntu, Debian, Arch, Fedora i SteamOS. Łączy się z serwerem `LanUsb.Server` działającym na Windowsie.

#### Opcja A: Instalator `.deb` (Linux Mint Software Manager / GDebi / Ubuntu / Debian)
1. Pobierz plik `lanusb-client_1.0.3-beta_amd64.deb` z zakładki **Releases** (Pre-release).
2. Kliknij dwukrotnie pobrany plik (otworzy się **GDebi / Menedżer Oprogramowania**) i kliknij **Zainstaluj** — lub uruchom w terminalu:
   ```bash
   sudo apt install ./lanusb-client_1.0.3-beta_amd64.deb
   ```
3. Po instalacji aplikacja okienkowa (GUI) pojawi się w menu systemowym jako **LanUsb Client (Beta)** lub uruchom ją poleceniem `lanusb-client`.

#### Opcja B: Paczka `.tar.gz` (inne dystrybucje: Arch, Fedora, SteamOS)
1. Pobierz paczkę `LanUsb-Client-Linux-x64-v1.0.3-beta.tar.gz` z zakładki **Releases** (Pre-release) i rozpakuj ją:
   ```bash
   tar -xzf LanUsb-Client-Linux-x64-v1.0.3-beta.tar.gz
   chmod +x install-linux.sh lanusb-client
   ```
2. Zainstaluj narzędzia `usbip` i załaduj moduł jądra `vhci-hcd`:
   ```bash
   sudo ./install-linux.sh
   ```
3. Uruchom okienkową aplikację GUI:
   ```bash
   ./lanusb-client
   ```

#### 🎛️ Stream Deck na Linuxie (OpenDeck)
Elgato nie udostępnia oficjalnego oprogramowania Stream Deck na Linuxa. Aby korzystać ze Stream Decka po podłączeniu go przez **LanUsb**:
1. Podłącz Stream Decka w aplikacji **LanUsb Client** (**🚀 Podłącz**).
2. Pobierz darmowy program **OpenDeck** z GitHuba: [https://github.com/nekename/OpenDeck/releases](https://github.com/nekename/OpenDeck/releases) (dla Linux Mint / Ubuntu wybierz paczkę `.deb`).
3. Zainstaluj `.deb` klikając dwukrotnie plik (lub `sudo apt install ./OpenDeck_*.deb`).
4. Uruchom **OpenDeck**, wybierz swój Stream Deck i skonfiguruj akcje / wtyczki (np. OBS Studio).

---

## Porty sieciowe (Firewall Windows)

Uruchom plik `Otworz-Porty-Firewall.bat` (automatycznie doda reguły w Zaporze Windows) lub zezwól na:
- **TCP `3240`** — ruch USB/IP (`usbipd`)
- **UDP `32400`** — automatyczne wykrywanie serwerów w LAN (`LanUsb`)
- **TCP `32401`** — zdalne Bind/Unbind (`LanUsb`)

---

## 🔒 FAQ: Jak zabezpieczyć się przed włamaniem przez udostępniane porty?

Protokół USB/IP (TCP `3240`) oraz zdalne sterowanie (TCP `32401`, UDP `32400`) są przeznaczone wyłącznie do zaufanej sieci lokalnej (LAN) i nie posiadają wbudowanego hasła ani szyfrowania. Aby zachować pełne bezpieczeństwo:

- **Nigdy nie przekierowuj portów na routerze (Port Forwarding):** nie wystawiaj portów `3240`, `32400` ani `32401` publicznie do Internetu.
- **Ogranicz Zaporę Windows do konkretnego IP i sieci Prywatnej:** w *Zaporze Windows Defender z zabezpieczeniami zaawansowanymi* (Reguły przychodzące) ustaw dla reguł LanUsb profil wyłącznie na **Prywatny**, a w zakładce **Zakres → Zdalne adresy IP** wpisz lokalny adres IP swojego drugiego komputera `(TWOJE_IP_KLIENTA)` (np. `192.168.x.x`) zamiast „Dowolny adres IP”.
- **Zabezpiecz zaporę na Linuxie (UFW):** na Linux Mint / Ubuntu włącz zaporę (`sudo ufw enable`) z domyślnym blokowaniem ruchu przychodzącego (`sudo ufw default deny incoming`), a jeśli kiedykolwiek udostępniasz porty po stronie Linuxa (np. `usbipd`), zezwól na ruch wyłącznie z konkretnego IP w sieci lokalnej (zastąp `(TWOJE_IP_KLIENTA)` swoim adresem bez nawiasów):
  ```bash
  sudo ufw allow from (TWOJE_IP_KLIENTA) to any port 3240,32401 proto tcp
  sudo ufw allow from (TWOJE_IP_KLIENTA) to any port 32400 proto udp
  ```
- **Do łączenia spoza domu użyj VPN:** zamiast otwierać porty na świat, zainstaluj np. **Tailscale**, **WireGuard** lub **ZeroTier** i łącz się przez bezpieczny, szyfrowany tunel VPN.
- **Udostępniaj tylko potrzebne urządzenia:** klikaj *Udostępnij (Bind)* tylko przy urządzeniach, z których aktualnie korzystasz, i odłączaj je po zakończeniu pracy.

### 🔍 Jak znaleźć lokalny adres IP swojego komputera (Windows i Linux)?

- **Windows (Wiersz polecenia):** naciśnij `Win + R`, wpisz `cmd` i zatwierdź Enterem. Wpisz `ipconfig` i odszukaj aktywną kartę sieciową (Wi-Fi lub Ethernet) — Twój lokalny adres to wartość przy polu **Adres IPv4** (zwykle `192.168.x.x`). Możesz go też podejrzeć bezpośrednio na górnym pasku w oknie programu **LanUsb.Server**.
- **Windows (Ustawienia graficzne):** otwórz *Ustawienia → Sieć i internet*, wejdź we *Właściwości* aktywnego połączenia i sprawdź sekcję **Adres IPv4**.
- **Linux (Terminal):** wpisz `hostname -I` (zwykle pierwszy adres to lokalne IP, np. `192.168.x.x` lub `10.x.x.x`) albo `ip -4 addr show` (ignoruj adres `127.0.0.1` — to adres lokalny samego systemu).
- **Linux (Pulpit graficzny):** kliknij ikonę sieci na pasku zadań i wybierz *Informacje o połączeniu* lub *Ustawienia sieciowe → szczegóły* — adres znajdziesz w polu **Adres IPv4**.

---

## ☕ Wesprzyj Autora (Dotacja)

Aplikacja LanUsb jest i zawsze będzie w 100% darmowa. Jeśli program ułatwił Ci streamowanie lub zaoszczędził wydatek na komercyjne licencje, możesz dobrowolnie wesprzeć autora:
- **BuyCoffee:** [https://buycoffee.to/pelek2g](https://buycoffee.to/pelek2g) (BLIK, szybki przelew, karta, Apple Pay, Google Pay)
- **PayPal:** `szefkacperek@gmail.com`

---

## Kompilacja ze źródeł (.NET 8)

```powershell
dotnet build LanUsb.sln -c Release
```

Pliki wykonywalne:
- `LanUsb.Server\bin\Release\net8.0-windows\LanUsb.Server.exe`
- `LanUsb.Client\bin\Release\net8.0-windows\LanUsb.Client.exe`
- `LanUsb.Client.Linux\bin\Release\net8.0\lanusb-client` (Klient Linux — wczesna beta)
