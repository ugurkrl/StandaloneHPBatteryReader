# HP Battery Monitor

A single-file tool for **Windows and Linux** that reads smart-battery parameters straight
from the mainboard — including per-cell voltages (`VCell1`…`VCell4`) — **without depending
on HP's `BatteryTest.exe` or any installed HP software**.

- **Windows:** `bin/HpBatteryStandalone.exe` (.NET Framework, nothing to install)
- **Linux:** `linux/hp_battery_linux.py` (Python 3, see [linux/README.md](linux/README.md))

![Main window](docs/screenshot.png)

## Why

HP's diagnostic `BatteryTest.exe` is the only easy way to see per-cell voltages on an
HP laptop, and it only prints them as XML on stdout. Wrapping that executable means
shipping HP's signed binary alongside your own tool. This project removes that
dependency by talking to the same BIOS/EC endpoint directly — the call was recovered
by disassembling HP's CASL layer (see [How it works](#how-it-works)).

## Features

- **Per-cell voltages** (`VCell1`…`VCell4`) plus design/full-charge/remaining capacity,
  max error, cycle count, temperature, voltage, current, design voltage, status word,
  serial number, manufacturer, CT label, gauge IC, chemistry and manufacture date.
- **Live scrolling chart** of all cell voltages in one plot. The time axis starts narrow
  and grows as data accumulates, up to a 2-hour window, then scrolls.
- **SOC / current chart** below it — state of charge (%, left axis) and current
  (mA, right axis, dashed 0 mA line; + charging, − discharging) on the same time axis.
  Works in every mode, including without admin rights.
- **Manual Y-axis thresholds** — type a value into the min/max box and press <kbd>Enter</kbd>.
- **Adjustable sample rate**, 100 ms to 5 s.
- **SOH / SOC** bars, and one-click XML export of the current reading to the clipboard.
- **Linux version** with the same data, both charts and a console mode — see
  [Linux](#linux).
- **Graceful degradation** — on a non-HP machine or without admin rights it falls back to
  the Windows battery API and keeps working, minus the cell voltages.

## Requirements

| | Windows | Linux |
|---|---|---|
| OS | Windows 10 / 11, 64-bit | Any distribution with `/sys/class/power_supply` |
| Runtime | .NET Framework 4.x — ships with Windows | Python 3.6+, `tkinter` for the GUI |
| For cell voltages | An HP machine **and** administrator rights | An HP machine, root **and** the `acpi_call` module |

No installer, no DLLs, no HP software. On Windows copy `HpBatteryStandalone.exe` anywhere
and run it; on Linux copy the `linux/` folder.

## Usage

Run the executable normally and you get capacity, voltage, current, SOH and SOC, plus the
SOC / current chart. Cell voltages will read `yok` (none) and the cell chart stays empty — that data is not exposed by
the Windows battery API.

For the full data set, run it **as administrator**: either press the
*"Yonetici olarak yeniden baslat"* button in the toolbar, or right-click the executable
and choose *Run as administrator*. The `hpqBIntM` WMI class is admin-only.

### Charts

The window has two live charts sharing the same time axis: new samples enter from the
right, the window grows to 2 h maximum, then scrolls. Readings are plotted as received;
there is no filtering.

**Cell voltages**

![Cell voltage chart](docs/chart.png)

- Three cells in one plot, colour-coded; unused cells are never drawn.
- The boxes at the top-left and bottom-left corners set the Y-axis bounds. Enter a value
  in mV and press <kbd>Enter</kbd> to pin that bound (the box turns yellow); clear it and
  press <kbd>Enter</kbd> to return to auto-scaling. Each bound is independent.

**SOC and current**

![SOC and current chart](docs/soc_chart.png)

- SOC in % on the left axis (blue), auto-scaled but never outside 0–100 %.
- Pack current in mA on the right axis (red). The dashed line is 0 mA: above it the pack
  is charging, below it discharging.
- In HP mode SOC is `RemainingCapacity / FullChargeCapacity`, the same value as the SOC
  bar; otherwise it comes from the Windows battery API (Linux: sysfs).

## Linux

```bash
cd linux
python3 -c "import tkinter" || sudo apt install python3-tk     # GUI only
sudo apt install acpi-call-dkms && sudo modprobe acpi_call      # cell voltages only
sudo ./hp_battery_linux.py            # GUI
sudo ./hp_battery_linux.py --once     # one reading as text (also --json, --watch 1)
```

Without root it still runs, reading `/sys/class/power_supply` (no cell voltages). With
root and `acpi_call` it issues the same HP BIOS WMI battery-info call as the Windows
version by invoking the BIOS's ACPI `WMxx` method directly. `acpi_call` truncates the reply
at 256 characters, so serial number, manufacturer and CT label usually come from sysfs
instead. Installation for other distributions, how it works and troubleshooting are in
[linux/README.md](linux/README.md) (Turkish).

## How it works

The tool tries three sources in order.

### 1. HP BIOS WMI — full data, admin required

The `root\wmi` class `hpqBIntM` is published by the **BIOS itself** and exposed by
Windows' in-box `wmiacpi.sys` mapper, so no HP software has to be installed. This is the
only source that carries per-cell voltages.

The exact call was recovered by disassembling `hputils64.dll` (HP CASL) with capstone,
enumerating functions from `.pdata` and following the chain:

```
HPCASL::Common::CBattery::GetRawInfo   @ 0x18003bed0   (Command = 1, CommandType = 7)
  -> CCaslObject::hpqExecMethodEx      @ 0x180026b50
  -> CBiosInterfaceGeneric::Exec       @ 0x18008e190
  -> WMI path                          @ 0x180093840 / 0x1800931d0
```

which reduces to a single WMI method call:

```
root\wmi : hpqBIntM . hpqBIOSInt128(
    InData = hpqBDataIn {
        Sign        = "SECU"   // 53 45 43 55
        Command     = 1
        CommandType = 7
        Size        = 1
        hpqBData    = [ batteryIndex ]     // 0 = primary
    })
-> OutData = hpqBDataOut128 { rwReturnCode, Data[128] }
```

The field layout of the returned buffer was taken from `HPCASL::Common::CBattery::Info`
(`0x18003c060`), where each value is formatted into the XML that `BatteryTest.exe` prints.
All numeric fields are little-endian `uint16`:

| Offset | Field | Offset | Field |
|---|---|---|---|
| `0x00` | DesignCapacity (mAh) | `0x14` | **CellVoltage1 (mV)** |
| `0x02` | LastFullChargeCapacity | `0x16` | **CellVoltage2** |
| `0x04` | RemainingCapacity | `0x18` | **CellVoltage3** |
| `0x06` | MaxError (%) | `0x1A` | **CellVoltage4** |
| `0x08` | CycleCount | `0x1C` | SerialNumber, `char[16]` |
| `0x0A` | Temperature (°C) | `0x2C` | Manufacturer, `char[18]` |
| `0x0C` | Voltage (mV) | `0x3E` | CTLabel, `char[16]` |
| `0x0E` | Current (**int16**, mA) | | |
| `0x10` | DesignVoltage (mV) | | |
| `0x12` | StatusWord | | |

Three more fields were found by dumping the raw buffer of one pack (a TI bq40z50 gauge).
They are not in CASL's XML, so treat them as observed rather than verified across models:

| Offset | Field |
|---|---|
| `0x4F` | DeviceName (gauge IC), `char[7]`, e.g. `bq40z50` |
| `0x56` | DeviceChemistry, `char[4]`, e.g. `LION` |
| `0x5C` | ManufactureDate, SBS format `(year-1980)*512 + month*32 + day` |

The app shows them as *Gauge IC*, *Chemistry* and *Manufacture Date*; a field that does not
decode to printable text or a valid date is shown as `yok`.

The string offsets are self-consistent (`0x1C + 16 = 0x2C`, `0x2C + 18 = 0x3E`), which also
confirms `Current` is signed two's-complement rather than needing the `65535 - x` fixup
that ad-hoc wrappers often apply.

`rwReturnCode` values: `0x06` / `0x34` no battery, `0x36` battery busy,
`0x37` battery not communicating.

### 2. HP CASL — usually blocked

If HP CASL is installed it is tried next, but it normally fails. CASL looks for a valid
`<caller>.hpsign` signature file next to the calling executable and rejects
`Execute("Battery.Info")` with `0x80001005` for unsigned callers. `BatteryTest.exe` ships
with that signature; a home-built executable cannot have one. This is the reason a
BatteryTest-wrapping tool exists in the first place.

### 3. Windows battery API — always available

`SetupDiGetClassDevs` over `GUID_DEVCLASS_BATTERY`, then
`IOCTL_BATTERY_QUERY_TAG` / `_QUERY_INFORMATION` / `_QUERY_STATUS`. No admin rights, works
on any vendor. Gives capacity, voltage, rate, chemistry and serial — but **no cell
voltages**, which simply do not exist in this API. Measured at ~0.5 ms per full read.

When source 1 succeeds, capacities are shown in mAh; otherwise in mWh with an approximate
mAh conversion in parentheses.

## Verified output

The reverse-engineered call was confirmed against a live pack. Every field the WMI call
returns matches what `BatteryTest.exe` reports for the same battery, including the
identifiers (`SerialNumber` `00547 03/18/2023`, `Manufacturer` `333-AC-33-A`,
`CTLabel` `6JRKQ0E78ETIJR`).

An independent consistency check: the three cell voltages sum to
`4442 + 4464 + 4435 = 13341 mV`, against a pack `Voltage` of `13343 mV` reported in a
separate field of the same buffer — 2 mV apart, so the offsets are decoded correctly.

## Building

No SDK, no NuGet, no project file — the compiler that ships with .NET Framework is enough.
A prebuilt executable is committed under `bin/`, so building is optional.

```bat
build.cmd
```

Or invoke the compiler directly:

```bat
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe ^
    /target:winexe /platform:x64 /out:bin\HpBatteryStandalone.exe ^
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
    /r:System.Xml.dll /r:System.Management.dll ^
    src\BatteryNative.cs src\BatteryData.cs src\CaslCellReader.cs ^
    src\HpWmiBattery.cs src\CellChart.cs src\PackChart.cs src\MainForm.cs
```

## Repository layout

```
build.cmd                    One-command build
bin/HpBatteryStandalone.exe  Prebuilt, ready to run
src/                         Application sources
tools/                       Development harnesses (not part of the app)
docs/                        Screenshots used by this README
linux/                       Linux version (Python, see linux/README.md)
```

| Source | Purpose |
|---|---|
| `src/BatteryNative.cs` | Windows battery IOCTL layer (SetupAPI + `DeviceIoControl`) |
| `src/HpWmiBattery.cs` | HP BIOS WMI call and response parsing |
| `src/CaslCellReader.cs` | Optional HP CASL COM fallback |
| `src/BatteryData.cs` | Data model, SOH/SOC and unit conversions |
| `src/CellChart.cs` | Scrolling cell-voltage chart, manual thresholds |
| `src/PackChart.cs` | SOC / current chart (dual axis) |
| `src/MainForm.cs` | UI and refresh loop |

Each harness under `tools/` carries its own `Main`, so it is compiled by adding the file to
the source list and selecting the entry point with `/main:`.

| Harness | What it does |
|---|---|
| `tools/TestMain.cs` | Console dump of every field from all three sources |
| `tools/BenchMain.cs` | Times the IOCTL read path |
| `tools/ChartPreview.cs` | Renders the cell chart to PNG from synthetic data |
| `tools/FormShot.cs` | Screenshots the main window to PNG (`formshot.exe <out.png> [delayMs]`) |

```bat
csc /target:exe /platform:x64 /main:HpBatteryStandalone.TestMain /out:tools\test.exe ^
    /r:System.dll /r:System.Xml.dll /r:System.Management.dll ^
    src\BatteryNative.cs src\BatteryData.cs src\CaslCellReader.cs ^
    src\HpWmiBattery.cs tools\TestMain.cs
```

## Limitations

- Cell voltages require an HP machine **and** administrator rights (Linux: root +
  `acpi_call`). Elsewhere the tool falls back to the OS battery API rather than failing.
- The Linux HP WMI path uses the same protocol as the verified Windows call, but has seen
  far less testing.
- On some models the ACPI tables do not report cycle count or temperature; those values
  then only come from the HP BIOS WMI path.
- In Windows-API mode the serial number may be a placeholder such as `SerialNumber` —
  that is what the BIOS reports over ACPI.
- At a 100 ms interval the BIOS/EC query can be slower than the timer. Requests are never
  queued: a tick is skipped while the previous read is still running, so the UI stays
  responsive but the effective rate is lower.
