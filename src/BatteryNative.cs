using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace HpBatteryStandalone
{
    /// <summary>
    /// Windows batarya sinif surucusune (battc.sys / CmBatt) dogrudan IOCTL ile erisim.
    /// Hicbir HP yazilimina, BatteryTest.exe'ye veya yonetici hakkina ihtiyac duymaz.
    /// </summary>
    internal static class BatteryNative
    {
        // GUID_DEVCLASS_BATTERY / GUID_DEVICE_BATTERY
        private static readonly Guid GUID_DEVICE_BATTERY =
            new Guid("72631E54-78A4-11D0-BCF7-00AA00B7B32A");

        private const int DIGCF_PRESENT = 0x02;
        private const int DIGCF_DEVICEINTERFACE = 0x10;

        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x1;
        private const uint FILE_SHARE_WRITE = 0x2;
        private const uint OPEN_EXISTING = 3;

        // CTL_CODE(FILE_DEVICE_BATTERY=0x29, func, METHOD_BUFFERED, FILE_READ_ACCESS)
        private const uint IOCTL_BATTERY_QUERY_TAG = 0x294040;
        private const uint IOCTL_BATTERY_QUERY_INFORMATION = 0x294044;
        private const uint IOCTL_BATTERY_QUERY_STATUS = 0x29404C;

        // BATTERY_QUERY_INFORMATION_LEVEL
        private const int BatteryInformation = 0;
        private const int BatteryTemperature = 2;
        private const int BatteryEstimatedTime = 3;
        private const int BatteryDeviceName = 4;
        private const int BatteryManufactureDate = 5;
        private const int BatteryManufactureName = 6;
        private const int BatteryUniqueID = 7;
        private const int BatterySerialNumber = 8;

        // BATTERY_INFORMATION.Capabilities
        private const uint BATTERY_CAPACITY_RELATIVE = 0x40000000;

        // BATTERY_STATUS.PowerState
        internal const uint BATTERY_POWER_ON_LINE = 0x00000001;
        internal const uint BATTERY_DISCHARGING = 0x00000002;
        internal const uint BATTERY_CHARGING = 0x00000004;
        internal const uint BATTERY_CRITICAL = 0x00000008;

        private const uint BATTERY_UNKNOWN_CAPACITY = 0xFFFFFFFF;
        private const uint BATTERY_UNKNOWN_VOLTAGE = 0xFFFFFFFF;
        private const int BATTERY_UNKNOWN_RATE = unchecked((int)0x80000000);

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_QUERY_INFORMATION
        {
            public uint BatteryTag;
            public int InformationLevel;
            public int AtRate;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_INFORMATION
        {
            public uint Capabilities;
            public byte Technology;
            public byte Reserved0;
            public byte Reserved1;
            public byte Reserved2;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
            public byte[] Chemistry;
            public uint DesignedCapacity;
            public uint FullChargedCapacity;
            public uint DefaultAlert1;
            public uint DefaultAlert2;
            public uint CriticalBias;
            public uint CycleCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_WAIT_STATUS
        {
            public uint BatteryTag;
            public uint Timeout;
            public uint PowerState;
            public uint LowCapacity;
            public uint HighCapacity;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_STATUS
        {
            public uint PowerState;
            public uint Capacity;
            public uint Voltage;
            public int Rate;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BATTERY_MANUFACTURE_DATE
        {
            public byte Day;
            public byte Month;
            public ushort Year;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator,
            IntPtr hwndParent, int flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData,
            ref Guid interfaceClassGuid, int memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet,
            ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData,
            int deviceInterfaceDetailDataSize, ref int requiredSize, IntPtr deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFile(string fileName, uint desiredAccess, uint shareMode,
            IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(IntPtr device, uint ioControlCode,
            IntPtr inBuffer, int inBufferSize, IntPtr outBuffer, int outBufferSize,
            ref int bytesReturned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        /// <summary>Sistemdeki tum batarya cihazlarinin device interface yollari.</summary>
        internal static List<string> EnumerateBatteryPaths()
        {
            var result = new List<string>();
            Guid guid = GUID_DEVICE_BATTERY;
            IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero,
                DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1))
                return result;

            try
            {
                for (int index = 0; ; index++)
                {
                    var did = new SP_DEVICE_INTERFACE_DATA();
                    did.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index, ref did))
                        break;

                    int required = 0;
                    SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, ref required, IntPtr.Zero);
                    if (required <= 0)
                        continue;

                    IntPtr detail = Marshal.AllocHGlobal(required);
                    try
                    {
                        // SP_DEVICE_INTERFACE_DETAIL_DATA.cbSize: x64'te 8, x86'da 6
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(set, ref did, detail, required, ref required, IntPtr.Zero))
                            result.Add(Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4)));
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detail);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }
            return result;
        }

        /// <summary>Tek bir batarya cihazindan tum parametreleri okur.</summary>
        internal static BatteryData Read(string devicePath)
        {
            var data = new BatteryData { DevicePath = devicePath };

            IntPtr h = CreateFile(devicePath, GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == new IntPtr(-1))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Batarya cihazi acilamadi.");

            try
            {
                uint tag = QueryTag(h);
                data.Tag = tag;

                BATTERY_INFORMATION info = Query<BATTERY_INFORMATION>(h, tag, BatteryInformation);
                data.Capabilities = info.Capabilities;
                data.RelativeCapacity = (info.Capabilities & BATTERY_CAPACITY_RELATIVE) != 0;
                data.Chemistry = Encoding.ASCII.GetString(info.Chemistry ?? new byte[4]).Trim('\0', ' ');
                data.DesignCapacity = Nz(info.DesignedCapacity);
                data.FullChargeCapacity = Nz(info.FullChargedCapacity);
                data.CycleCount = info.CycleCount == 0 ? (uint?)null : info.CycleCount;

                BATTERY_STATUS status = QueryStatus(h, tag);
                data.PowerState = status.PowerState;
                data.RemainingCapacity = Nz(status.Capacity);
                data.Voltage = status.Voltage == BATTERY_UNKNOWN_VOLTAGE ? (uint?)null : status.Voltage;
                data.Rate = status.Rate == BATTERY_UNKNOWN_RATE ? (int?)null : status.Rate;

                // 10'da 1 Kelvin -> Celsius
                uint? tempK = TryQueryValue(h, tag, BatteryTemperature);
                if (tempK.HasValue)
                    data.TemperatureC = (tempK.Value / 10.0) - 273.15;

                uint? est = TryQueryValue(h, tag, BatteryEstimatedTime);
                if (est.HasValue && est.Value != BATTERY_UNKNOWN_CAPACITY)
                    data.EstimatedRuntimeSeconds = est.Value;

                data.DeviceName = TryQueryString(h, tag, BatteryDeviceName);
                data.Manufacturer = TryQueryString(h, tag, BatteryManufactureName);
                data.SerialNumber = TryQueryString(h, tag, BatterySerialNumber);
                data.UniqueId = TryQueryString(h, tag, BatteryUniqueID);

                try
                {
                    var md = Query<BATTERY_MANUFACTURE_DATE>(h, tag, BatteryManufactureDate);
                    if (md.Year > 1980 && md.Month >= 1 && md.Month <= 12 && md.Day >= 1 && md.Day <= 31)
                        data.ManufactureDate = new DateTime(md.Year, md.Month, md.Day);
                }
                catch { /* cihaz desteklemiyor */ }
            }
            finally
            {
                CloseHandle(h);
            }
            return data;
        }

        private static uint? Nz(uint value)
        {
            return value == BATTERY_UNKNOWN_CAPACITY ? (uint?)null : value;
        }

        private static uint QueryTag(IntPtr h)
        {
            IntPtr inBuf = Marshal.AllocHGlobal(4);
            IntPtr outBuf = Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(inBuf, 0);   // timeout = 0, hemen don
                int returned = 0;
                if (!DeviceIoControl(h, IOCTL_BATTERY_QUERY_TAG, inBuf, 4, outBuf, 4, ref returned, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Batarya etiketi (tag) alinamadi.");
                return (uint)Marshal.ReadInt32(outBuf);
            }
            finally
            {
                Marshal.FreeHGlobal(inBuf);
                Marshal.FreeHGlobal(outBuf);
            }
        }

        private static BATTERY_STATUS QueryStatus(IntPtr h, uint tag)
        {
            var wait = new BATTERY_WAIT_STATUS { BatteryTag = tag };
            int inSize = Marshal.SizeOf(typeof(BATTERY_WAIT_STATUS));
            int outSize = Marshal.SizeOf(typeof(BATTERY_STATUS));
            IntPtr inBuf = Marshal.AllocHGlobal(inSize);
            IntPtr outBuf = Marshal.AllocHGlobal(outSize);
            try
            {
                Marshal.StructureToPtr(wait, inBuf, false);
                int returned = 0;
                if (!DeviceIoControl(h, IOCTL_BATTERY_QUERY_STATUS, inBuf, inSize, outBuf, outSize,
                        ref returned, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Batarya durumu okunamadi.");
                return (BATTERY_STATUS)Marshal.PtrToStructure(outBuf, typeof(BATTERY_STATUS));
            }
            finally
            {
                Marshal.FreeHGlobal(inBuf);
                Marshal.FreeHGlobal(outBuf);
            }
        }

        private static T Query<T>(IntPtr h, uint tag, int level)
        {
            int outSize = Marshal.SizeOf(typeof(T));
            IntPtr outBuf = Marshal.AllocHGlobal(outSize);
            try
            {
                if (!QueryRaw(h, tag, level, outBuf, outSize))
                    throw new Win32Exception(Marshal.GetLastWin32Error(),
                        "Batarya bilgisi okunamadi (level " + level + ").");
                return (T)Marshal.PtrToStructure(outBuf, typeof(T));
            }
            finally
            {
                Marshal.FreeHGlobal(outBuf);
            }
        }

        private static uint? TryQueryValue(IntPtr h, uint tag, int level)
        {
            IntPtr outBuf = Marshal.AllocHGlobal(4);
            try
            {
                if (!QueryRaw(h, tag, level, outBuf, 4))
                    return null;
                return (uint)Marshal.ReadInt32(outBuf);
            }
            finally
            {
                Marshal.FreeHGlobal(outBuf);
            }
        }

        private static string TryQueryString(IntPtr h, uint tag, int level)
        {
            const int size = 512;
            IntPtr outBuf = Marshal.AllocHGlobal(size);
            try
            {
                if (!QueryRaw(h, tag, level, outBuf, size))
                    return null;
                string s = Marshal.PtrToStringUni(outBuf);
                return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            }
            catch
            {
                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(outBuf);
            }
        }

        private static bool QueryRaw(IntPtr h, uint tag, int level, IntPtr outBuf, int outSize)
        {
            var bqi = new BATTERY_QUERY_INFORMATION
            {
                BatteryTag = tag,
                InformationLevel = level,
                AtRate = 0
            };
            int inSize = Marshal.SizeOf(typeof(BATTERY_QUERY_INFORMATION));
            IntPtr inBuf = Marshal.AllocHGlobal(inSize);
            try
            {
                Marshal.StructureToPtr(bqi, inBuf, false);
                int returned = 0;
                return DeviceIoControl(h, IOCTL_BATTERY_QUERY_INFORMATION, inBuf, inSize, outBuf, outSize,
                    ref returned, IntPtr.Zero);
            }
            finally
            {
                Marshal.FreeHGlobal(inBuf);
            }
        }
    }
}
