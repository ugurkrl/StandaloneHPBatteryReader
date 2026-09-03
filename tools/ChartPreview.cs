using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Windows.Forms;

namespace HpBatteryStandalone
{
    // Sadece gelistirme dogrulamasi: grafigi sahte veriyle cizip PNG'ye kaydeder.
    internal static class ChartPreview
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            var chart = new CellChart { Width = 796, Height = 230 };

            // Ornekleri gecmise yaymak icin Sample listesine dogrudan yaziyoruz.
            FieldInfo fSamples = typeof(CellChart).GetField("_samples",
                BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo fActive = typeof(CellChart).GetField("_active",
                BindingFlags.NonPublic | BindingFlags.Instance);
            Type tSample = typeof(CellChart).GetNestedType("Sample", BindingFlags.NonPublic);
            var list = (System.Collections.IList)fSamples.GetValue(chart);
            var active = (bool[])fActive.GetValue(chart);

            int minutes = int.Parse(args.Length > 0 ? args[0] : "120");
            var rnd = new Random(7);
            DateTime now = DateTime.UtcNow;
            int n = minutes * 60 * 2;   // 500 ms ornekleme
            for (int i = 0; i < n; i++)
            {
                double t = i / (double)n;
                object smp = Activator.CreateInstance(tSample);
                tSample.GetField("Time").SetValue(smp, now.AddMinutes(-minutes * (1 - t)));
                tSample.GetField("V0").SetValue(smp, (ushort)(3950 - 180 * t + rnd.Next(-4, 5)));
                tSample.GetField("V1").SetValue(smp, (ushort)(3944 - 172 * t + rnd.Next(-4, 5)));
                tSample.GetField("V2").SetValue(smp, (ushort)(3958 - 190 * t + rnd.Next(-4, 5)));
                tSample.GetField("V3").SetValue(smp, (ushort)0);
                list.Add(smp);
            }
            active[0] = active[1] = active[2] = true;

            // Suzgec dogrulamasi: normal -> bozuk -> normal dizisi Add() uzerinden
            // gecirilir; bozuk deger grafige islenmemelidir.
            if (args.Length > 2 && args[2] == "glitch")
            {
                chart.Add(new ushort[] { 3770, 3766, 3772, 0 });
                chart.Add(new ushort[] { 1000, 3765, 4200, 0 });   // gecersiz
                chart.Add(new ushort[] { 3769, 3767, 3771, 0 });
                Console.WriteLine("elenen olcum sayisi = " + chart.RejectedCount);
            }

            using (var bmp = new Bitmap(chart.Width, chart.Height))
            {
                chart.DrawToBitmap(bmp, new Rectangle(0, 0, chart.Width, chart.Height));
                bmp.Save(args.Length > 1 ? args[1] : "chart.png", ImageFormat.Png);
            }
            Console.WriteLine("kaydedildi, ornek sayisi=" + list.Count);
        }
    }
}
