#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
HP Batarya Izleyici - Linux surumu.

Windows surumunun (src/*.cs) Linux karsiligi. Yalnizca Python 3 standart
kutuphanesini kullanir (GUI icin tkinter).

Kaynaklar (sirasiyla):
  1. HP BIOS WMI (hucre gerilimleri dahil) - root + acpi_call modulu gerekir.
     Windows'taki hpqBIntM.hpqBIOSInt128(Command=1, CommandType=7) cagrisinin
     aynisi, ACPI WMxx metodu acpi_call ile dogrudan cagrilarak yapilir.
  2. /sys/class/power_supply/BAT* - her zaman, root gerekmez, hucre gerilimi yok.

Kullanim:
  hp_battery_linux.py            GUI
  hp_battery_linux.py --once     tek okuma, metin ciktisi
  hp_battery_linux.py --json     tek okuma, JSON
  hp_battery_linux.py --watch 1  konsolda her 1 sn'de bir
"""

import argparse
import glob
import json
import os
import re
import struct
import sys
import threading
import time

POWER_SUPPLY = "/sys/class/power_supply"
WMI_DEVICES = "/sys/bus/wmi/devices"
ACPI_CALL = "/proc/acpi/call"

# HP BIOS WMI GUID (Windows'taki hpqBIntM sinifinin _WDG karsiligi; Linux
# cekirdegindeki hp-wmi surucusu de ayni GUID'i kullanir).
HP_BIOS_GUID = "5FB7F034-2C63-45E9-BE91-3D44E2C707E4"

# Bilinen tek guvenli OKUMA komutu. Baska komut numarasi DENEMEYIN:
# ayni arayuz BIOS yazma komutlarini da tasir.
CMD_BATTERY_INFO = 1
CMD_TYPE_BATTERY_INFO = 7
SIGN_SECU = b"SECU"
METHOD_ID_128 = 3   # 128 bayt cikis -> hpqBIOSInt128 karsiligi

RETURN_CODES = {0x06: "batarya yok", 0x34: "batarya yok",
                0x36: "batarya mesgul", 0x37: "batarya haberlesmiyor"}

# Grafik / filtre sabitleri (src/CellChart.cs ile ayni)
WINDOW_S = 2 * 3600
MIN_WINDOW_S = 10
PACK_COLORS = ["#0072bd", "#c82828"]   # SOC, akim
CELL_COLORS = ["#d62728", "#1f77b4", "#2ca02c", "#9467bd"]


# --------------------------------------------------------------------------
# 1) /sys/class/power_supply
# --------------------------------------------------------------------------

def list_batteries():
    out = []
    for p in sorted(glob.glob(os.path.join(POWER_SUPPLY, "*"))):
        if _read(os.path.join(p, "type")) == "Battery":
            out.append(os.path.basename(p))
    return out


def _read(path):
    try:
        with open(path) as f:
            return f.read().strip()
    except (IOError, OSError):
        return None


def _int(path):
    v = _read(path)
    try:
        return int(v) if v is not None else None
    except ValueError:
        return None


def read_sysfs(name):
    """Bir bataryanin sysfs alanlarini mV / mA / mAh / mWh birimlerine cevirir."""
    base = os.path.join(POWER_SUPPLY, name)
    d = {"name": name}

    def milli(field):
        v = _int(os.path.join(base, field))
        return None if v is None else v // 1000

    d["status"] = _read(os.path.join(base, "status"))
    d["technology"] = _read(os.path.join(base, "technology"))
    d["manufacturer"] = _read(os.path.join(base, "manufacturer"))
    d["model"] = _read(os.path.join(base, "model_name"))
    d["serial"] = _read(os.path.join(base, "serial_number"))
    d["capacity_pct"] = _int(os.path.join(base, "capacity"))
    d["cycle_count"] = _int(os.path.join(base, "cycle_count"))
    d["voltage_mv"] = milli("voltage_now")
    d["design_voltage_mv"] = milli("voltage_min_design")

    t = _int(os.path.join(base, "temp"))
    d["temperature_c"] = None if t is None else t / 10.0

    # Kapasite: charge_* (uAh) ya da energy_* (uWh) olabilir.
    if os.path.exists(os.path.join(base, "charge_full")):
        d["unit"] = "mAh"
        d["design"] = milli("charge_full_design")
        d["full"] = milli("charge_full")
        d["remaining"] = milli("charge_now")
    else:
        d["unit"] = "mWh"
        d["design"] = milli("energy_full_design")
        d["full"] = milli("energy_full")
        d["remaining"] = milli("energy_now")

    cur = milli("current_now")
    if cur is None:
        pw = milli("power_now")  # mW
        if pw is not None and d["voltage_mv"]:
            cur = int(round(pw * 1000.0 / d["voltage_mv"]))
    # Bazi suruculer akimi her zaman pozitif verir; desarjda negatif yap.
    if cur is not None and d["status"] == "Discharging" and cur > 0:
        cur = -cur
    d["current_ma"] = cur
    return d


# --------------------------------------------------------------------------
# 2) HP BIOS WMI, acpi_call uzerinden
# --------------------------------------------------------------------------

class HpWmiError(Exception):
    pass


def _find_wmi_method():
    """HP BIOS GUID'inin ACPI yolunu ve WMxx metot adini bulur."""
    found = False
    for dev in glob.glob(os.path.join(WMI_DEVICES, "*")):
        guid = (_read(os.path.join(dev, "guid")) or os.path.basename(dev)[:36]).upper()
        if guid != HP_BIOS_GUID:
            continue
        found = True
        obj = _read(os.path.join(dev, "object_id"))
        if not obj:
            continue   # metot blogu degil (ornegin ayni GUID'in olay kopyasi)
        # Aygit agacinda yukari cikarak firmware_node'u olan ilk ataya ulas
        # (/sys/devices/platform/PNP0C14:xx/wmi_bus-.../<GUID> -> PNP0C14:xx).
        p = os.path.realpath(dev)
        while p and p != "/":
            node = _read(os.path.join(p, "firmware_node", "path"))
            if node:
                return node + ".WM" + obj
            p = os.path.dirname(p)
    if found:
        raise HpWmiError("HP BIOS WMI GUID'i var ama ACPI metot yolu cozulemedi "
                         "(object_id / firmware_node okunamadi).")
    raise HpWmiError("HP BIOS WMI GUID'i bulunamadi (bu makine HP degil ya da "
                     "BIOS bu arayuzu sunmuyor).")


def hp_wmi_query(battery_index=0):
    """Battery.Info komutunu calistirir; ayristirilmis sozluk dondurur."""
    if os.geteuid() != 0:
        raise HpWmiError("root gerekli (sudo ile calistirin).")
    if not os.path.exists(ACPI_CALL):
        raise HpWmiError("acpi_call modulu yuklu degil (sudo modprobe acpi_call).")

    method = _find_wmi_method()
    # struct hpqBDataIn { u32 sign; u32 command; u32 commandtype; u32 size; u8 data[128]; }
    # Windows WMI eslemecisi data alanini her zaman 128 bayt gonderir; BIOS da
    # o boyutu bekler (kisa tampon -> AE_AML_BUFFER_LIMIT). Size=1 kalir.
    data = bytearray(128)
    data[0] = battery_index & 0xFF
    args = SIGN_SECU + struct.pack("<III", CMD_BATTERY_INFO, CMD_TYPE_BATTERY_INFO, 1) + \
        bytes(data)
    call = "%s 0x0 0x%x b%s" % (method, METHOD_ID_128, args.hex())

    with open(ACPI_CALL, "w") as f:
        f.write(call)
    with open(ACPI_CALL) as f:
        resp = f.read().strip("\x00").strip()

    if resp.startswith("Error"):
        raise HpWmiError("acpi_call: " + resp)
    tokens = re.findall(r"0x([0-9a-fA-F]{1,2})\b", resp)
    if tokens and not resp.endswith("}"):
        tokens.pop()   # kesik yanitta son bayt yarim kalmis olabilir ("0x4" gibi)
    raw = bytes(int(x, 16) for x in tokens)
    # struct bios_return { u32 sigpass; u32 return_code; } + data[128]
    # acpi_call 1.2.x yaniti 256 karakterde keser (~42 bayt): hucre gerilimleri
    # (0x14-0x1B) gelir, sonraki metin alanlari gelmeyebilir.
    if len(raw) < 8 + 0x1C:
        raise HpWmiError("Beklenen yanit gelmedi: %r" % resp[:120])
    rc = struct.unpack_from("<I", raw, 4)[0]
    if rc != 0:
        raise HpWmiError("BIOS hata kodu 0x%X %s" % (rc, RETURN_CODES.get(rc, "")))
    return parse_hp(raw[8:])


def sbs_date(b, off):
    """SBS ManufactureDate: bit 15..9 yil-1980, 8..5 ay, 4..0 gun."""
    if len(b) < off + 2:
        return None
    v = struct.unpack_from("<H", b, off)[0]
    y, m, d = 1980 + (v >> 9), (v >> 5) & 0x0F, v & 0x1F
    if not (1 <= m <= 12 and 1 <= d <= 31):
        return None
    return "%04d-%02d-%02d" % (y, m, d)


def parse_hp(b):
    """128 baytlik yanit; yerlesim src/HpWmiBattery.cs ile birebir ayni."""
    u = lambda off: struct.unpack_from("<H", b, off)[0]

    def s(off, n):
        if len(b) < off + n:
            return None   # kesik yanit; sysfs degeri korunur
        v = b[off:off + n].split(b"\x00")[0].decode("ascii", "replace").strip()
        return v if v and all(32 <= ord(c) < 127 for c in v) else None

    d = {
        "design": u(0x00), "full": u(0x02), "remaining": u(0x04),
        "max_error": u(0x06), "cycle_count": u(0x08), "temperature_c": u(0x0A),
        "voltage_mv": u(0x0C), "current_ma": struct.unpack_from("<h", b, 0x0E)[0],
        "design_voltage_mv": u(0x10), "status_word": u(0x12),
        "cells_mv": [u(0x14 + 2 * i) for i in range(4)],
        "serial": s(0x1C, 16), "manufacturer": s(0x2C, 18), "ct_label": s(0x3E, 16),
        # Tek bir pakette (bq40z50) ham yanit dokulerek bulundu; acpi_call yaniti
        # kestigi icin Linux'ta genelde gelmez.
        "gauge_ic": s(0x4F, 7), "technology": s(0x56, 4),
        "manufacture_date": sbs_date(b, 0x5C),
    }
    return {k: v for k, v in d.items() if v is not None}


# --------------------------------------------------------------------------
# Birlesik okuma
# --------------------------------------------------------------------------

class Reader:
    def __init__(self):
        self.hp_blocked = None   # bir kez basarisiz olursa sebep (her turda denenmez)

    def read(self, name, index):
        d = read_sysfs(name)
        d["cells_mv"] = [0, 0, 0, 0]
        d["source"] = "sysfs"
        if self.hp_blocked is None:
            try:
                hp = hp_wmi_query(index)
                d.update(hp)
                d["unit"] = "mAh"
                d["source"] = "HP BIOS WMI"
            except HpWmiError as e:
                self.hp_blocked = str(e)
            except Exception as e:  # beklenmeyen: tekrar denememek icin kilitle
                self.hp_blocked = "HP BIOS WMI basarisiz: %s" % e
        d["hp_error"] = self.hp_blocked
        full, design, rem = d.get("full"), d.get("design"), d.get("remaining")
        d["soh_pct"] = round(full * 100.0 / design, 1) if full and design else None
        d["soc_pct"] = round(rem * 100.0 / full, 1) if rem is not None and full else d.get("capacity_pct")
        return d


FIELDS = [
    ("Kaynak", "source", ""), ("Durum", "status", ""),
    ("Tasarim kapasitesi", "design", "unit"), ("Tam sarj kapasitesi", "full", "unit"),
    ("Kalan kapasite", "remaining", "unit"), ("SOH", "soh_pct", "%"), ("SOC", "soc_pct", "%"),
    ("Gerilim", "voltage_mv", "mV"), ("Akim", "current_ma", "mA"),
    ("Tasarim gerilimi", "design_voltage_mv", "mV"), ("Dongu sayisi", "cycle_count", ""),
    ("Sicaklik", "temperature_c", "C"), ("Max hata", "max_error", "%"),
    ("Durum kelimesi", "status_word", ""), ("Seri no", "serial", ""),
    ("Uretici", "manufacturer", ""), ("Model", "model", ""), ("CT etiketi", "ct_label", ""),
    ("Kimya", "technology", ""), ("Yakit gostergesi IC", "gauge_ic", ""),
    ("Uretim tarihi", "manufacture_date", ""),
]


def fmt(d, key, unit):
    v = d.get(key)
    if v is None or v == "":
        return "yok"
    if key == "status_word":
        return "0x%04X" % v
    u = d.get("unit", "") if unit == "unit" else unit
    return ("%s %s" % (v, u)).strip()


def text_report(d):
    lines = ["%-20s %s" % (lbl + ":", fmt(d, k, u)) for lbl, k, u in FIELDS]
    for i, mv in enumerate(d["cells_mv"]):
        lines.append("%-20s %s" % ("VCell%d:" % (i + 1), "%d mV" % mv if mv else "yok"))
    if d.get("hp_error"):
        lines.append("Hucre gerilimi yok: " + d["hp_error"])
    return "\n".join(lines)


# --------------------------------------------------------------------------
# GUI (tkinter)
# --------------------------------------------------------------------------

def run_gui(reader, batteries):
    import tkinter as tk
    from tkinter import ttk

    root = tk.Tk()
    root.title("HP Batarya Izleyici (Linux)")
    root.geometry("820x950")

    top = ttk.Frame(root, padding=8)
    top.pack(fill="x")
    bat_var = tk.StringVar(value=batteries[0])
    ttk.Combobox(top, textvariable=bat_var, values=batteries, state="readonly", width=12).pack(side="left")
    rates = [("100 ms", 100), ("250 ms", 250), ("500 ms", 500), ("1 sn", 1000), ("2 sn", 2000), ("5 sn", 5000)]
    rate_var = tk.StringVar(value="500 ms")
    ttk.Combobox(top, textvariable=rate_var, values=[r[0] for r in rates], state="readonly",
                 width=8).pack(side="left", padx=8)
    copy_btn = ttk.Button(top, text="JSON kopyala")
    copy_btn.pack(side="left")
    status = ttk.Label(root, padding=(8, 0), foreground="#a05000", wraplength=780)
    status.pack(fill="x")

    grid = ttk.Frame(root, padding=8)
    grid.pack(fill="x")
    labels = {}
    names = [f[0] for f in FIELDS] + ["VCell%d" % i for i in range(1, 5)]
    for i, n in enumerate(names):
        r, c = i % 13, (i // 13) * 2
        ttk.Label(grid, text=n + ":").grid(row=r, column=c, sticky="w", padx=(0, 8))
        labels[n] = ttk.Label(grid, text="-", width=28)
        labels[n].grid(row=r, column=c + 1, sticky="w")

    canvas = tk.Canvas(root, background="white", highlightthickness=0)
    canvas.pack(fill="both", expand=True, padx=8, pady=(8, 4))
    pack_canvas = tk.Canvas(root, background="white", highlightthickness=0, height=170)
    pack_canvas.pack(fill="x", padx=8, pady=(4, 8))

    samples = []          # (t, [mv|None x4])
    pack_samples = []     # (t, SOC %|None, akim mA|None)
    state = {"last": None, "busy": False}

    def accept(t, cells):
        # 0 = pakette olmayan hucre; cizilmez. Olcumler suzulmeden islenir.
        row = [mv if mv else None for mv in cells]
        if any(v is not None for v in row):
            samples.append((t, row))
        while samples and t - samples[0][0] > WINDOW_S:
            samples.pop(0)

    def draw():
        canvas.delete("all")
        w, h = canvas.winfo_width(), canvas.winfo_height()
        pl, pr, pt, pb = 62, 10, 24, 22
        pw, ph = w - pl - pr, h - pt - pb
        if pw < 20 or ph < 20:
            return
        canvas.create_rectangle(pl, pt, pl + pw, pt + ph, outline="#999")
        if not samples:
            canvas.create_text(w / 2, h / 2, text="Hucre verisi yok", fill="#888")
            return
        now = samples[-1][0]
        span = min(max(now - samples[0][0], MIN_WINDOW_S), WINDOW_S)
        vals = [v for _, r in samples for v in r if v is not None]
        lo, hi = min(vals), max(vals)
        if hi - lo < 100:
            mid = (hi + lo) / 2.0
            lo, hi = mid - 50, mid + 50
        lo, hi = int(lo // 20 * 20), int(-(-hi // 20) * 20)
        y = lambda mv: pt + ph - (mv - lo) * ph / float(hi - lo)
        for k in range(5):
            mv = lo + (hi - lo) * k / 4.0
            canvas.create_line(pl, y(mv), pl + pw, y(mv), fill="#eee")
            canvas.create_text(pl - 4, y(mv), text="%d" % mv, anchor="e", font=("TkDefaultFont", 8))
        canvas.create_text(pl, h - 10, text="-%d sn" % span, anchor="w", font=("TkDefaultFont", 8))
        canvas.create_text(pl + pw, h - 10, text="simdi", anchor="e", font=("TkDefaultFont", 8))
        # Piksel sutunu basina ortalama (2 saat x 100 ms = 72 000 ornek).
        for ci in range(4):
            cols = {}
            for t, r in samples:
                if r[ci] is None:
                    continue
                x = int(pl + pw - (now - t) * pw / span)
                if x < pl:
                    continue
                s = cols.setdefault(x, [0, 0])
                s[0] += r[ci]
                s[1] += 1
            pts = []
            for x in sorted(cols):
                pts += [x, y(cols[x][0] / float(cols[x][1]))]
            if len(pts) >= 4:
                canvas.create_line(*pts, fill=CELL_COLORS[ci], width=2)
            if pts:
                canvas.create_text(pl + 6 + ci * 70, 12, text="VCell%d" % (ci + 1),
                                   anchor="w", fill=CELL_COLORS[ci])

    def draw_pack():
        c = pack_canvas
        c.delete("all")
        w, h = c.winfo_width(), c.winfo_height()
        pl, pr, pt, pb = 70, 70, 24, 22
        pw, ph = w - pl - pr, h - pt - pb
        if pw < 20 or ph < 20:
            return
        c.create_rectangle(pl, pt, pl + pw, pt + ph, outline="#999")
        if not pack_samples:
            c.create_text(w / 2, h / 2, text="SOC / akim verisi yok", fill="#888")
            return
        now = pack_samples[-1][0]
        span = min(max(now - pack_samples[0][0], MIN_WINDOW_S), WINDOW_S)

        def rng(vals, min_span, step, zero, lo_cap=None, hi_cap=None):
            if not vals:
                return None
            lo, hi = min(vals), max(vals)
            if zero:  # 0 mA her zaman gorunsun (+ sarj, - desarj)
                lo, hi = min(lo, 0), max(hi, 0)
            if hi - lo < min_span:
                mid = (hi + lo) / 2.0
                lo, hi = mid - min_span / 2.0, mid + min_span / 2.0
            lo, hi = int(lo // step * step), int(-(-hi // step) * step)
            if lo_cap is not None and lo < lo_cap:
                lo, hi = lo_cap, min(hi_cap, hi + (lo_cap - lo))
            if hi_cap is not None and hi > hi_cap:
                lo, hi = max(lo_cap, lo - (hi - hi_cap)), hi_cap
            return lo, hi

        series = [(1, rng([s[1] for s in pack_samples if s[1] is not None], 5, 5, False, 0, 100),
                   PACK_COLORS[0], "%", "SOC", "e", pl - 4),
                  (2, rng([s[2] for s in pack_samples if s[2] is not None], 200, 100, True),
                   PACK_COLORS[1], "mA", "Akim", "w", pl + pw + 4)]
        font = ("TkDefaultFont", 8)
        for k in range(5):
            yy = pt + ph - ph * k / 4.0
            if 0 < k < 4:
                c.create_line(pl, yy, pl + pw, yy, fill="#eee")
            for _, r_, col, unit, _, anc, xx in series:
                if r_:
                    c.create_text(xx, yy, text="%d %s" % (r_[0] + (r_[1] - r_[0]) * k / 4.0, unit),
                                  anchor=anc, fill=col, font=font)
        c.create_text(pl, h - 10, text="-%d sn" % span, anchor="w", font=font)
        c.create_text(pl + pw, h - 10, text="simdi", anchor="e", font=font)
        lx = pl
        for idx, r_, col, unit, name, _, _ in series:
            if not r_:
                continue
            lo, hi = r_
            y = lambda v: pt + ph - (v - lo) * ph / float(hi - lo)
            if idx == 2 and lo < 0 < hi:
                c.create_line(pl, y(0), pl + pw, y(0), fill=col, dash=(4, 3))
            cols = {}
            for t, *vals in pack_samples:
                v = vals[idx - 1]
                if v is None:
                    continue
                x = int(pl + pw - (now - t) * pw / span)
                if x < pl:
                    continue
                acc = cols.setdefault(x, [0, 0])
                acc[0] += v
                acc[1] += 1
            pts = []
            for x in sorted(cols):
                pts += [x, y(cols[x][0] / float(cols[x][1]))]
            if len(pts) >= 4:
                c.create_line(*pts, fill=col, width=2)
            last = pack_samples[-1][idx]
            txt = "%s: %s" % (name, ("%.1f %s" if idx == 1 else "%d %s") % (last, unit)
                              if last is not None else "-")
            c.create_text(lx, 12, text=txt, anchor="w", fill=col)
            lx += 150

    def render(d):
        state["last"] = d
        for lbl, k, u in FIELDS:
            labels[lbl].config(text=fmt(d, k, u))
        for i, mv in enumerate(d["cells_mv"]):
            labels["VCell%d" % (i + 1)].config(text="%d mV" % mv if mv else "yok")
        status.config(text=("Hucre gerilimi yok: " + d["hp_error"]) if d.get("hp_error") else "")
        t = time.time()
        accept(t, d["cells_mv"])
        soc, a = d.get("soc_pct"), d.get("current_ma")
        if soc is not None or a is not None:
            pack_samples.append((t, soc, a))
        while pack_samples and t - pack_samples[0][0] > WINDOW_S:
            pack_samples.pop(0)
        draw()
        draw_pack()

    def worker(name, idx):
        try:
            d = reader.read(name, idx)
            root.after(0, render, d)
        finally:
            state["busy"] = False

    def tick():
        # Onceki okuma bitmediyse bu turu atla; istekler kuyruga alinmaz.
        if not state["busy"]:
            state["busy"] = True
            name = bat_var.get()
            threading.Thread(target=worker, args=(name, batteries.index(name)), daemon=True).start()
        root.after(dict(rates)[rate_var.get()], tick)

    def copy():
        if state["last"]:
            root.clipboard_clear()
            root.clipboard_append(json.dumps(state["last"], indent=2, ensure_ascii=False))

    copy_btn.config(command=copy)
    canvas.bind("<Configure>", lambda e: draw())
    pack_canvas.bind("<Configure>", lambda e: draw_pack())
    tick()
    root.mainloop()


def main():
    ap = argparse.ArgumentParser(description="HP Batarya Izleyici (Linux)")
    ap.add_argument("--once", action="store_true", help="tek okuma, metin")
    ap.add_argument("--json", action="store_true", help="tek okuma, JSON")
    ap.add_argument("--watch", type=float, metavar="SN", help="konsolda periyodik okuma")
    ap.add_argument("--battery", default=None, help="ornek: BAT0")
    a = ap.parse_args()

    bats = list_batteries()
    if not bats:
        sys.exit("Batarya bulunamadi (%s altinda type=Battery yok)." % POWER_SUPPLY)
    name = a.battery or bats[0]
    if name not in bats:
        sys.exit("Batarya yok: %s (mevcut: %s)" % (name, ", ".join(bats)))
    reader = Reader()

    if a.json:
        print(json.dumps(reader.read(name, bats.index(name)), indent=2, ensure_ascii=False))
    elif a.once:
        print(text_report(reader.read(name, bats.index(name))))
    elif a.watch:
        try:
            while True:
                d = reader.read(name, bats.index(name))
                cells = " ".join("%4d" % c for c in d["cells_mv"] if c) or "-"
                print("%s  %5s mV  %6s mA  SOC %5s%%  hucreler: %s" % (
                    time.strftime("%H:%M:%S"), d["voltage_mv"], d["current_ma"], d["soc_pct"], cells))
                time.sleep(a.watch)
        except KeyboardInterrupt:
            pass
    else:
        run_gui(reader, bats)


if __name__ == "__main__":
    main()
