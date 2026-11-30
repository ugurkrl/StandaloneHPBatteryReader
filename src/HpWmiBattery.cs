using System;
using System.Management;
using System.Text;

namespace HpBatteryStandalone
{
    /// <summary>
    /// HP BIOS WMI arayuzune (root\wmi : hpqBIntM) dogrudan erisim.
    ///
    /// Bu yol, hputils64.dll (CASL) disassemble edilerek cikarildi:
    ///   HPCASL::Common::CBattery::GetRawInfo
    ///     -> CCaslObject::hpqExecMethodEx(Command = 1, CommandType = 7,
    ///                                     giris = 1 bayt batarya indeksi,
    ///                                     cikis = 128 bayt)
    ///     -> hpqBIntM.hpqBIOSInt128(InData = hpqBDataIn{ Sign="SECU",
    ///                                Command, CommandType, Size, hpqBData })
    ///
    /// Donen 128 baytin ilk 78 baytinin alan yerlesimi
    /// HPCASL::Common::CBattery::Info icindeki XML uretiminden alindi:
    ///   0x00 u16 DesignCapacity        0x02 u16 LastFullChargeCapacity
    ///   0x04 u16 RemainingCapacity     0x06 u16 MaxError
    ///   0x08 u16 CycleCount            0x0A u16 Temperature
    ///   0x0C u16 Voltage               0x0E u16 Current
    ///   0x10 u16 DesignVoltage         0x12 u16 StatusWord
    ///   0x14 u16 CellVoltage1          0x16 u16 CellVoltage2
    ///   0x18 u16 CellVoltage3          0x1A u16 CellVoltage4
    ///   0x1C char[16] SerialNumber     0x2C char[18] Manufacturer
    ///   0x3E char[16] CTLabel
    ///
    /// Asagidaki alanlar CASL'in XML'inde yok; tek bir pakette (bq40z50) ham
    /// yanit dokulerek bulundu, dogrulanmis ama baska paketlerde denenmemis:
    ///   0x4F char[7] DeviceName (yakit gostergesi IC, ornek "bq40z50")
    ///   0x56 char[4] DeviceChemistry (ornek "LION")
    ///   0x5C u16 ManufactureDate, SBS bicimi: (yil-1980)*512 + ay*32 + gun
    ///
    /// hpqBIntM yalnizca yonetici haklariyla acilir; haklar yoksa "Access denied" doner.
    /// </summary>
    internal static class HpWmiBattery
    {
        private const uint CMD_BATTERY_INFO = 1;
        private const uint CMD_TYPE_BATTERY_INFO = 7;
        private static readonly byte[] SIGN_SECU = { 0x53, 0x45, 0x43, 0x55 }; // "SECU"

        internal sealed class Raw
        {
            public uint ReturnCode;
            public ushort DesignCapacity;        // mAh
            public ushort FullChargeCapacity;    // mAh
            public ushort RemainingCapacity;     // mAh
            public ushort MaxError;              // %
            public ushort CycleCount;
            public ushort Temperature;           // C
            public ushort Voltage;               // mV
            public short Current;                // mA (isaretli)
            public ushort DesignVoltage;         // mV
            public ushort StatusWord;
            public ushort[] CellVoltages = new ushort[4]; // mV
            public string SerialNumber;
            public string Manufacturer;
            public string CTLabel;
            public string DeviceName;            // yakit gostergesi IC
            public string Chemistry;
            public DateTime? ManufactureDate;
        }

        /// <summary>Yonetici haklari var mi?</summary>
        internal static bool IsElevated()
        {
            try
            {
                using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                    return new System.Security.Principal.WindowsPrincipal(id)
                        .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Battery.Info komutunu calistirir. Basarisiz olursa null doner,
        /// sebebi <paramref name="error"/> icine yazilir.
        /// </summary>
        internal static Raw Query(int batteryIndex, out string error)
        {
            error = null;
            try
            {
                var scope = new ManagementScope(@"\\.\root\wmi");
                scope.Connect();

                ManagementObject target = null;
                using (var cls = new ManagementClass(scope, new ManagementPath("hpqBIntM"), null))
                foreach (ManagementObject mo in cls.GetInstances())
                {
                    target = mo;
                    break;
                }
                if (target == null)
                {
                    error = "hpqBIntM ornegi bulunamadi (bu makine HP BIOS WMI desteklemiyor).";
                    return null;
                }

                using (target)
                using (var inCls = new ManagementClass(scope, new ManagementPath("hpqBDataIn"), null))
                using (ManagementObject inObj = inCls.CreateInstance())
                {
                    inObj["Sign"] = SIGN_SECU;
                    inObj["Command"] = CMD_BATTERY_INFO;
                    inObj["CommandType"] = CMD_TYPE_BATTERY_INFO;
                    inObj["Size"] = (uint)1;
                    inObj["hpqBData"] = new[] { (byte)batteryIndex };

                    using (ManagementBaseObject pars = target.GetMethodParameters("hpqBIOSInt128"))
                    {
                        pars["InData"] = inObj;
                        using (ManagementBaseObject ret = target.InvokeMethod("hpqBIOSInt128", pars, null))
                        {
                            var outData = ret["OutData"] as ManagementBaseObject;
                            if (outData == null)
                            {
                                error = "hpqBIOSInt128 bos OutData dondurdu.";
                                return null;
                            }
                            var bytes = outData["Data"] as byte[];
                            uint rc = Convert.ToUInt32(outData["rwReturnCode"] ?? 0u);
                            if (bytes == null || bytes.Length < 0x4E)
                            {
                                error = "Beklenen 78 bayt gelmedi (rc=0x" + rc.ToString("X") + ").";
                                return null;
                            }
                            if (rc != 0)
                            {
                                error = "BIOS hata kodu dondurdu: 0x" + rc.ToString("X") +
                                        DescribeReturnCode(rc);
                                return null;
                            }
                            return Parse(bytes, rc);
                        }
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                error = "Erisim reddedildi: hpqBIntM icin yonetici haklari gerekli.";
                return null;
            }
            catch (ManagementException ex)
            {
                error = ex.ErrorCode == ManagementStatus.AccessDenied
                    ? "Erisim reddedildi: hpqBIntM icin yonetici haklari gerekli."
                    : "WMI hatasi: " + ex.Message;
                return null;
            }
            catch (Exception ex)
            {
                error = "HP BIOS WMI cagrisi basarisiz: " + ex.Message;
                return null;
            }
        }

        private static string DescribeReturnCode(uint rc)
        {
            // BatteryTest.exe icindeki hata metinleri.
            switch (rc)
            {
                case 0x06:
                case 0x34: return " (batarya yok)";
                case 0x36: return " (batarya mesgul)";
                case 0x37: return " (batarya haberlesmiyor)";
                default: return "";
            }
        }

        private static Raw Parse(byte[] b, uint rc)
        {
            var r = new Raw
            {
                ReturnCode = rc,
                DesignCapacity = U16(b, 0x00),
                FullChargeCapacity = U16(b, 0x02),
                RemainingCapacity = U16(b, 0x04),
                MaxError = U16(b, 0x06),
                CycleCount = U16(b, 0x08),
                Temperature = U16(b, 0x0A),
                Voltage = U16(b, 0x0C),
                Current = unchecked((short)U16(b, 0x0E)),
                DesignVoltage = U16(b, 0x10),
                StatusWord = U16(b, 0x12),
                SerialNumber = Str(b, 0x1C, 16),
                Manufacturer = Str(b, 0x2C, 18),
                CTLabel = Str(b, 0x3E, 16)
            };
            for (int i = 0; i < 4; i++)
                r.CellVoltages[i] = U16(b, 0x14 + i * 2);
            if (b.Length >= 0x5E)
            {
                r.DeviceName = Str(b, 0x4F, 7);
                r.Chemistry = Str(b, 0x56, 4);
                r.ManufactureDate = SbsDate(U16(b, 0x5C));
            }
            return r;
        }

        /// <summary>SBS ManufactureDate: bit 15..9 yil-1980, 8..5 ay, 4..0 gun.</summary>
        private static DateTime? SbsDate(ushort v)
        {
            int year = 1980 + (v >> 9), month = (v >> 5) & 0x0F, day = v & 0x1F;
            if (month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
                return null;
            return new DateTime(year, month, day);
        }

        private static ushort U16(byte[] b, int off)
        {
            return (ushort)(b[off] | (b[off + 1] << 8));
        }

        private static string Str(byte[] b, int off, int len)
        {
            int end = off;
            while (end < off + len && b[end] != 0) end++;
            string s = Encoding.ASCII.GetString(b, off, end - off).Trim();
            // Yazdirilamayan karakter varsa alan bu pakette bos/farkli demektir.
            foreach (char c in s)
                if (c < 32 || c > 126) return "";
            return s;
        }
    }
}
