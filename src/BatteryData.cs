using System;
using System.Text;

namespace HpBatteryStandalone
{
    /// <summary>Tek bir bataryanin okunan tum parametreleri.</summary>
    internal sealed class BatteryData
    {
        public string DevicePath;
        public uint Tag;
        public uint Capabilities;
        public bool RelativeCapacity;

        public string Chemistry;
        public string DeviceName;
        public string Manufacturer;
        public string SerialNumber;
        public string UniqueId;
        public DateTime? ManufactureDate;

        // Kapasiteler: RelativeCapacity false ise mWh, true ise birimsiz.
        public uint? DesignCapacity;
        public uint? FullChargeCapacity;
        public uint? RemainingCapacity;
        public uint? CycleCount;

        public uint? Voltage;              // mV
        public int? Rate;                  // mW (+ sarj, - desarj)
        public double? TemperatureC;
        public uint? EstimatedRuntimeSeconds;
        public uint PowerState;

        // Hucre gerilimleri (mV) - yalnizca EC kaynagi varsa dolar.
        public int?[] CellVoltages = new int?[4];

        // HP BIOS WMI'den gelen ham Battery.Info yaniti (varsa).
        public HpWmiBattery.Raw Hp;
        public string CellSource;          // hucre verisinin geldigi kaynak
        public string CellError;           // gelmediyse sebebi

        public bool Charging { get { return (PowerState & BatteryNative.BATTERY_CHARGING) != 0; } }
        public bool Discharging { get { return (PowerState & BatteryNative.BATTERY_DISCHARGING) != 0; } }
        public bool AcOnline { get { return (PowerState & BatteryNative.BATTERY_POWER_ON_LINE) != 0; } }
        public bool Critical { get { return (PowerState & BatteryNative.BATTERY_CRITICAL) != 0; } }

        public string PowerStateText
        {
            get
            {
                var sb = new StringBuilder();
                if (Charging) sb.Append("Sarj oluyor");
                else if (Discharging) sb.Append("Desarj");
                else sb.Append("Bekleme");
                if (AcOnline) sb.Append(" | AC bagli");
                if (Critical) sb.Append(" | KRITIK");
                sb.Append(string.Format("  (0x{0:X2})", PowerState));
                return sb.ToString();
            }
        }

        /// <summary>mWh degerini, tasarim gerilimi uzerinden mAh'e cevirir.</summary>
        public int? ToMilliampHours(uint? milliwattHours)
        {
            if (!milliwattHours.HasValue || !Voltage.HasValue || Voltage.Value == 0 || RelativeCapacity)
                return null;
            return (int)Math.Round(milliwattHours.Value * 1000.0 / Voltage.Value);
        }

        /// <summary>SOH % = tam sarj kapasitesi / tasarim kapasitesi.</summary>
        public double? StateOfHealth
        {
            get
            {
                if (!FullChargeCapacity.HasValue || !DesignCapacity.HasValue || DesignCapacity.Value == 0)
                    return null;
                return FullChargeCapacity.Value * 100.0 / DesignCapacity.Value;
            }
        }

        /// <summary>SOC % = kalan kapasite / tam sarj kapasitesi.</summary>
        public double? StateOfCharge
        {
            get
            {
                if (!RemainingCapacity.HasValue || !FullChargeCapacity.HasValue || FullChargeCapacity.Value == 0)
                    return null;
                return RemainingCapacity.Value * 100.0 / FullChargeCapacity.Value;
            }
        }

        /// <summary>Akim (mA) = guc (mW) / gerilim (mV) * 1000.</summary>
        public int? CurrentMilliamps
        {
            get
            {
                if (!Rate.HasValue || !Voltage.HasValue || Voltage.Value == 0)
                    return null;
                return (int)Math.Round(Rate.Value * 1000.0 / Voltage.Value);
            }
        }
    }
}
