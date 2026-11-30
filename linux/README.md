# HP Batarya Izleyici — Linux surumu

`hp_battery_linux.py`, Windows surumunun (`../src/*.cs`) Linux karsiligidir. Tek bir
Python dosyasidir; yalnizca Python 3 standart kutuphanesini kullanir (GUI icin `tkinter`).
Kurulum, derleme ya da HP yazilimi gerekmez.

## Hizli baslangic

Bu klasoru (`hp_battery_linux.py` + `README.md`) Linux makineye kopyalayin, klasorde
bir terminal acin:

```bash
python3 -c "import tkinter" || sudo apt install python3-tk   # yalnizca GUI icin
sudo apt install acpi-call-dkms && sudo modprobe acpi_call    # yalnizca hucre gerilimleri icin
chmod +x hp_battery_linux.py
sudo ./hp_battery_linux.py --once                             # once konsolda deneyin
sudo ./hp_battery_linux.py                                    # sonra GUI
```

Komutlar Ubuntu/Debian icindir; diger dagitimlar asagida.

## Gereksinimler

| | |
|---|---|
| Python | 3.6 veya uzeri |
| GUI icin | `tkinter` (Debian/Ubuntu: `sudo apt install python3-tk`, Fedora: `sudo dnf install python3-tkinter`, Arch: `sudo pacman -S tk`) |
| Hucre gerilimleri icin | HP makine **+** root **+** `acpi_call` cekirdek modulu |

`acpi_call` kurulumu:

```bash
sudo apt install acpi-call-dkms      # Debian/Ubuntu/Mint
sudo pacman -S acpi_call-dkms        # Arch/Manjaro (ya da cekirdege uygun acpi_call paketi)
sudo modprobe acpi_call
ls /proc/acpi/call                   # varsa modul yuklu
```

Fedora'nin resmi depolarinda paket yok; kaynaktan derleyin:

```bash
sudo dnf install git make gcc kernel-devel-$(uname -r)
git clone https://github.com/nix-community/acpi_call.git
cd acpi_call && make && sudo make install && sudo depmod -a
sudo modprobe acpi_call
```

## Kullanim

```bash
chmod +x hp_battery_linux.py
./hp_battery_linux.py                 # GUI, root olmadan: hucre gerilimi yok
sudo ./hp_battery_linux.py            # GUI, hucre gerilimleri dahil
sudo ./hp_battery_linux.py --once     # tek okuma, metin ciktisi
sudo ./hp_battery_linux.py --json     # tek okuma, JSON
sudo ./hp_battery_linux.py --watch 1  # konsolda saniyede bir satir
./hp_battery_linux.py --battery BAT1  # belirli bir batarya
```

> Wayland altinda `sudo` ile GUI acilmazsa: `sudo -E ./hp_battery_linux.py` deneyin ya da
> `xhost +si:localuser:root` ile root'a ekran izni verin. Konsol modlari her zaman calisir.

GUI'de: batarya secimi, ornekleme araligi (100 ms – 5 sn), tum alanlar, ve VCell1…4 icin
canli grafik (zaman ekseni 10 sn'den 2 saate kadar buyur, sonra kayar). "JSON kopyala"
dugmesi son okumayi panoya kopyalar. Altta ikinci bir grafik SOC'yi (%, sol
eksen) ve akimi (mA, sag eksen, kesikli 0 mA cizgisi; + sarj, - desarj) gosterir; bu
grafik root olmadan da calisir. Olcumler suzulmez; gelen her deger oldugu gibi
cizilir.

## Nasil calisir

Program iki kaynagi sirayla dener.

### 1. HP BIOS WMI — tum veriler, root + acpi_call gerekir

Windows surumu `root\wmi : hpqBIntM.hpqBIOSInt128` metodunu cagirir. Bu WMI sinifi
aslinda BIOS'un ACPI tablolarinda tanimli bir WMI blogudur (GUID
`5FB7F034-2C63-45E9-BE91-3D44E2C707E4`; Linux cekirdegindeki `hp-wmi` surucusu de ayni
GUID'i kullanir). Linux'ta kullanici alanindan WMI metodu cagirmanin standart bir yolu
olmadigi icin program, bu GUID'in arkasindaki ACPI metodunu `acpi_call` ile dogrudan
cagirir:

1. `/sys/bus/wmi/devices/*/guid` icinde HP GUID'i bulunur.
2. Ayni dizindeki `object_id` (ornegin `AA`) metot adini verir: `WMAA`.
3. Ust aygitin `firmware_node/path` dosyasi ACPI yolunu verir (ornegin `\_SB.WMID`).
4. `/proc/acpi/call` dosyasina su yazilir:

```
\_SB.WMID.WMAA 0x0 0x3 b53454355010000000700000001000000[indeks][127 x 00]
               |   |   '- struct { "SECU", Command=1, CommandType=7, Size=1, data[128] }
               |   |      data[0] = batarya indeksi, kalan 127 bayt sifir (toplam 144 bayt;
               |   |      kisa tampon AE_AML_BUFFER_LIMIT hatasi verir)
               |   '- metot no 3 = 128 bayt cikis (hpqBIOSInt128 karsiligi)
               '- ornek no 0
```

5. Yanit `{ sigpass u32, return_code u32, Data[128] }` tamponudur. `return_code` 0 degilse
   hata verilir (`0x06`/`0x34` batarya yok, `0x36` mesgul, `0x37` haberlesmiyor).
6. `Data` alani Windows surumuyle birebir ayni sekilde ayristirilir (little-endian `uint16`):

| Ofset | Alan | Ofset | Alan |
|---|---|---|---|
| `0x00` | DesignCapacity (mAh) | `0x12` | StatusWord |
| `0x02` | FullChargeCapacity | `0x14`–`0x1A` | **CellVoltage1–4 (mV)** |
| `0x04` | RemainingCapacity | `0x1C` | SerialNumber `char[16]` |
| `0x06` | MaxError (%) | `0x2C` | Manufacturer `char[18]` |
| `0x08` | CycleCount | `0x3E` | CTLabel `char[16]` |
| `0x0A` | Temperature (°C) | | |
| `0x0C` | Voltage (mV) | | |
| `0x0E` | Current (**int16**, mA) | | |
| `0x10` | DesignVoltage (mV) | | |

Yalnizca `Command=1 / CommandType=7` (batarya bilgisi okuma) kullanilir. **Baska komut
numaralarini denemeyin** — ayni arayuz BIOS yazma komutlarini da tasir.

Ilk denemede basarisiz olursa (root yok, modul yok, HP degil) sebep ekranda gosterilir ve
program kapanana kadar tekrar denenmez.

### 2. `/sys/class/power_supply/BAT*` — her zaman, root gerekmez

Cekirdegin ACPI batarya surucusu: durum, kapasite (`charge_*` µAh ya da `energy_*` µWh),
gerilim, akim/guc, dongu sayisi, uretici, model, seri no. Hucre gerilimleri bu arayuzde
**yoktur**. HP yolu basariliysa onun degerleri (mAh) bunlarin uzerine yazilir.

## Sorun giderme

Hucre gerilimleri gelmezse sebep `--once` ciktisinin sonunda ("Hucre gerilimi yok: ...")
ve `--json` ciktisindaki `hp_error` alaninda yazar.

| Mesaj | Sebep / cozum |
|---|---|
| `root gerekli` | `sudo` ile calistirin. |
| `acpi_call modulu yuklu degil` | `sudo modprobe acpi_call`; `ls /proc/acpi/call` dosyayi gostermeli. |
| `Key was rejected by service` (modprobe) | Secure Boot imzasiz modulu engelliyor: Secure Boot'u kapatin ya da `sudo mokutil --import /var/lib/dkms/mok.pub` + yeniden baslatip MOK'u kaydedin. |
| `GUID'i bulunamadi` | BIOS bu WMI arayuzunu sunmuyor; asagidaki tani komutlarinin ciktisina bakin. |
| `ACPI metot yolu cozulemedi` | GUID var ama `object_id`/`firmware_node` okunamadi; tani komutlarinin ciktisini kaydedin. |
| `AE_AML_BUFFER_LIMIT` | Istek tamponu kisa. Guncel surumde 144 bayt gonderilir; eski dosyayi kullanmadiginizdan emin olun. |
| `BIOS hata kodu 0x34/0x06` | Batarya yok / `--battery` ile yanlis indeks. `0x36` mesgul, `0x37` haberlesmiyor. |

Tani komutlari:

```bash
ls /sys/bus/wmi/devices/ | grep -i 5FB7F034
for d in /sys/bus/wmi/devices/5FB7F034*; do echo "$d"; readlink -f "$d"; cat "$d/object_id" 2>/dev/null; done
sudo ./hp_battery_linux.py --json
```

## Sinirlamalar

- `acpi_call` (1.2.x) yaniti 256 karakterde keser; 128 baytin yalnizca ilk ~40 bayti
  gelir. Kapasiteler, gerilim, akim, sicaklik ve **hucre gerilimleri** bu kisimdadir ve
  okunur; `SerialNumber`, `Manufacturer` ve `CTLabel` ise genelde gelmez. Bu durumda seri
  no ve uretici sysfs'ten gosterilir, CT etiketi `yok` gorunur.

- Linux'taki HP WMI yolu Windows'taki dogrulanmis cagriyla ayni protokolu kullanir, ancak
  Linux uzerinde gercek bir HP makinede **henuz test edilmedi**. Sorun cikarsa `--json`
  ciktisindaki `hp_error` alanina bakin.
- Secure Boot acikken imzasiz `acpi_call` modulu yuklenmeyebilir (DKMS anahtarini MOK ile
  kaydetmeniz gerekir).
- Bazi modellerde ACPI `object_id`/yol farkli olabilir; program bunlari sysfs'ten okur,
  sabit yol varsaymaz.
- 100 ms aralikta EC okumasi zamanlayicidan yavas olabilir; onceki okuma bitmeden yenisi
  baslatilmaz, etkin hiz duser.
