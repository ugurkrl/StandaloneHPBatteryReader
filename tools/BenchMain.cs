using System;
using System.Diagnostics;
namespace HpBatteryStandalone
{
    internal static class BenchMain
    {
        private static void Main()
        {
            var paths = BatteryNative.EnumerateBatteryPaths();
            if (paths.Count == 0) { Console.WriteLine("batarya yok"); return; }
            BatteryNative.Read(paths[0]);           // isinma
            var sw = new Stopwatch();
            double total = 0, max = 0;
            const int n = 40;
            for (int i = 0; i < n; i++)
            {
                sw.Restart();
                BatteryNative.Read(paths[0]);
                sw.Stop();
                double ms = sw.Elapsed.TotalMilliseconds;
                total += ms;
                if (ms > max) max = ms;
            }
            Console.WriteLine("IOCTL okuma: ortalama {0:0.00} ms, en kotu {1:0.00} ms ({2} tur)", total / n, max, n);
        }
    }
}
