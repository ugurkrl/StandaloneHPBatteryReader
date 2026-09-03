using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace HpBatteryStandalone
{
    // Gelistirme dogrulamasi: ana pencereyi acip ekran goruntusunu PNG'ye yazar.
    internal static class FormShot
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var f = new MainForm();
            var t = new Timer { Interval = 2500 };
            t.Tick += (s, e) =>
            {
                t.Stop();
                using (var bmp = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                    bmp.Save(args.Length > 0 ? args[0] : "form.png", ImageFormat.Png);
                }
                Console.WriteLine("kaydedildi " + f.Width + "x" + f.Height);
                f.Close();
            };
            f.Shown += (s, e) => t.Start();
            Application.Run(f);
        }
    }
}
