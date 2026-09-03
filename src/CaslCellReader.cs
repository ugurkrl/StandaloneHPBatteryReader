using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Xml;

namespace HpBatteryStandalone
{
    /// <summary>
    /// Hucre gerilimleri (VCell1..VCell4) Windows'un batarya API'sinde yoktur; bunlar
    /// akilli batarya (SBS) yongasindan EC uzerinden okunur. HP tarafinda bunun tek
    /// desteklenen yolu CASL'in Execute("Battery.Info") komutudur.
    ///
    /// Bu sinif CASL'i BatteryTest.exe'ye hic ihtiyac duymadan, dogrudan COM uzerinden
    /// cagirir. CASL cagiran EXE'nin yaninda gecerli bir "<exe>.hpsign" imza dosyasi
    /// arar; imza yoksa Execute komutlarini 0x80001005 ile reddeder. Bu durumda hucre
    /// gerilimleri okunamaz ve sebep CellError alanina yazilir.
    /// </summary>
    internal static class CaslCellReader
    {
        private static object _casl;
        private static MethodInfo _execute;
        private static bool _initTried;
        private static string _initError;

        private static readonly string[] InteropPaths =
        {
            @"HP\Shared\Net4.5\Interop.hputilsLib.dll",
            @"Hewlett-Packard\Shared\Net4.5\Interop.hputilsLib.dll"
        };

        internal static bool Available
        {
            get { EnsureInit(); return _casl != null; }
        }

        internal static string InitError
        {
            get { EnsureInit(); return _initError; }
        }

        private static void EnsureInit()
        {
            if (_initTried) return;
            _initTried = true;

            try
            {
                Type caslType = LoadCaslType();
                if (caslType == null)
                {
                    _initError = "CASL (hputils / hpcaslutils.CaslCommand) bu makinede bulunamadi.";
                    return;
                }

                object instance = Activator.CreateInstance(caslType);
                MethodInfo exec = caslType.GetMethod("Execute",
                    new[] { typeof(string), typeof(object), typeof(object).MakeByRefType() });
                if (exec == null)
                {
                    _initError = "CASL bulundu fakat Execute metodu cozulemedi.";
                    return;
                }

                _casl = instance;
                _execute = exec;
            }
            catch (Exception ex)
            {
                _initError = "CASL baslatilamadi: " + Root(ex).Message;
            }
        }

        private static Type LoadCaslType()
        {
            foreach (string root in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
                     })
            {
                if (string.IsNullOrEmpty(root)) continue;
                foreach (string rel in InteropPaths)
                {
                    string path = Path.Combine(root, rel);
                    if (!File.Exists(path)) continue;
                    Assembly asm = Assembly.LoadFrom(path);
                    Type t = asm.GetType("hputilsLib.CaslCommandClass");
                    if (t != null) return t;
                }
            }

            // Interop sarmalayicisi yoksa dogrudan ProgID uzerinden dene.
            return Type.GetTypeFromProgID("hpcaslutils.CaslCommand", false);
        }

        /// <summary>
        /// CASL'den ham Battery.Info XML'ini alir. Basarisiz olursa null doner ve
        /// sebebi <paramref name="error"/> icine yazar.
        /// </summary>
        internal static string GetRawXml(int batteryIndex, out string error)
        {
            error = null;
            EnsureInit();
            if (_casl == null)
            {
                error = _initError;
                return null;
            }

            try
            {
                object[] args = { "Battery.Info", batteryIndex, null };
                _execute.Invoke(_casl, args);
                object result = args[2];
                if (result == null)
                {
                    error = "CASL bos yanit dondurdu.";
                    return null;
                }
                return result as string ?? Convert.ToString(result, CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                Exception real = Root(ex);
                var com = real as System.Runtime.InteropServices.COMException;
                if (com != null && (uint)com.ErrorCode == 0x80001005)
                    error = "CASL Execute(Battery.Info) reddedildi (0x80001005): " +
                            "HP, bu komutu yalnizca yaninda gecerli .hpsign imzasi olan " +
                            "kendi imzali programlarina aciyor.";
                else
                    error = "CASL Execute(Battery.Info) hatasi: " + real.Message;
                return null;
            }
        }

        /// <summary>CASL XML'inden hucre gerilimlerini ve varsa ek alanlari doldurur.</summary>
        internal static void Fill(BatteryData data, int batteryIndex)
        {
            string error;
            string xml = GetRawXml(batteryIndex, out error);
            if (xml == null)
            {
                data.CellError = error;
                return;
            }

            Dictionary<string, string> fields = ParseFields(xml);
            for (int i = 0; i < 4; i++)
            {
                string v;
                int mv;
                if (fields.TryGetValue("CellVoltage" + (i + 1), out v) &&
                    int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out mv))
                    data.CellVoltages[i] = mv;
            }
            data.CellSource = "CASL Battery.Info";

            // CASL varsa Windows API'sinde bulunmayan alanlari da tamamla.
            string s;
            if (fields.TryGetValue("SerialNumber", out s) && !string.IsNullOrWhiteSpace(s))
                data.SerialNumber = s.Trim();
            if (fields.TryGetValue("Manufacturer", out s) && !string.IsNullOrWhiteSpace(s))
                data.Manufacturer = s.Trim();
        }

        private static Dictionary<string, string> ParseFields(string xml)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var doc = new XmlDocument();
                doc.LoadXml(xml);
                XmlNodeList nodes = doc.GetElementsByTagName("*");
                foreach (XmlNode node in nodes)
                    if (node.ChildNodes.Count == 1 && node.FirstChild.NodeType == XmlNodeType.Text)
                        map[node.LocalName] = node.InnerText;
            }
            catch
            {
                // Bicim beklenenden farkliysa sessizce bos don.
            }
            return map;
        }

        private static Exception Root(Exception ex)
        {
            while (ex is TargetInvocationException && ex.InnerException != null)
                ex = ex.InnerException;
            return ex;
        }
    }
}
