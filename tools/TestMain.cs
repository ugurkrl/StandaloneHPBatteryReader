using System;
namespace HpBatteryStandalone
{
    internal static class TestMain
    {
        [STAThread]
        private static void Main()
        {
            var paths = BatteryNative.EnumerateBatteryPaths();
            Console.WriteLine("cihaz sayisi: " + paths.Count);
            for (int i = 0; i < paths.Count; i++)
            {
                Console.WriteLine("--- " + paths[i]);
                var d = BatteryNative.Read(paths[i]);
                string hpErr;
                var hp = HpWmiBattery.Query(i, out hpErr);
                if (hp != null)
                {
                    d.Hp = hp;
                    for (int c = 0; c < 4; c++) d.CellVoltages[c] = hp.CellVoltages[c];
                    d.CellSource = "HP BIOS WMI";
                    Console.WriteLine("  [HP] rc=" + hp.ReturnCode + " DC=" + hp.DesignCapacity +
                        " FCC=" + hp.FullChargeCapacity + " RC=" + hp.RemainingCapacity +
                        " MaxErr=" + hp.MaxError + " Cyc=" + hp.CycleCount + " Temp=" + hp.Temperature +
                        " V=" + hp.Voltage + " I=" + hp.Current + " Vdes=" + hp.DesignVoltage +
                        " Status=" + hp.StatusWord);
                    Console.WriteLine("  [HP] cells=" + string.Join(",", Array.ConvertAll(hp.CellVoltages, x => x.ToString())) +
                        " serial='" + hp.SerialNumber + "' manuf='" + hp.Manufacturer + "' ct='" + hp.CTLabel + "'" +
                        " ic='" + hp.DeviceName + "' chem='" + hp.Chemistry + "' mfg=" + hp.ManufactureDate);
                }
                else
                {
                    Console.WriteLine("  [HP] yok: " + hpErr);
                    CaslCellReader.Fill(d, i);
                }
                Console.WriteLine("  Chemistry=" + d.Chemistry + " Relative=" + d.RelativeCapacity);
                Console.WriteLine("  Design=" + d.DesignCapacity + " FCC=" + d.FullChargeCapacity + " RC=" + d.RemainingCapacity);
                Console.WriteLine("  Cycle=" + d.CycleCount + " TempC=" + d.TemperatureC + " Volt=" + d.Voltage + " Rate=" + d.Rate);
                Console.WriteLine("  mAh design=" + d.ToMilliampHours(d.DesignCapacity) + " curr_mA=" + d.CurrentMilliamps);
                Console.WriteLine("  SOH=" + d.StateOfHealth + " SOC=" + d.StateOfCharge);
                Console.WriteLine("  Serial=" + d.SerialNumber + " Manuf=" + d.Manufacturer + " Name=" + d.DeviceName + " Uid=" + d.UniqueId);
                Console.WriteLine("  MfgDate=" + d.ManufactureDate + " Est=" + d.EstimatedRuntimeSeconds);
                Console.WriteLine("  State=" + d.PowerStateText);
                Console.WriteLine("  Cells=" + d.CellVoltages[0] + "," + d.CellVoltages[1] + "," + d.CellVoltages[2] + "," + d.CellVoltages[3]);
                Console.WriteLine("  CellSource=" + d.CellSource + " CellError=" + d.CellError);
            }
        }
    }
}
