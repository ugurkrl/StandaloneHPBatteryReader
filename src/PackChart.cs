using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace HpBatteryStandalone
{
    /// <summary>
    /// SOC (sol eksen, %) ve akimin (sag eksen, mA) kayan canli grafigi.
    /// Zaman ekseni CellChart ile aynidir: basta dar, veri biriktikce 2 saate
    /// kadar genisler, sonra kayar. Iki eksen de otomatik olceklenir; akim
    /// ekseninde 0 mA cizgisi belirgin cizilir (+ sarj, - desarj).
    /// </summary>
    internal sealed class PackChart : Control
    {
        private const int PadLeft = 62;
        private const int PadRight = 62;
        private const int PadTop = 24;
        private const int PadBottom = 22;
        private const int MinSpanPct = 5;
        private const int MinSpanMa = 200;
        private static readonly TimeSpan MinWindow = TimeSpan.FromSeconds(10);

        private static readonly Color SocColor = Color.FromArgb(0, 114, 189);
        private static readonly Color CurColor = Color.FromArgb(200, 40, 40);

        private struct Sample
        {
            public DateTime Time;
            public double Soc;  // %
            public bool HasSoc;
            public int Ma;
            public bool HasMa;
        }

        private readonly List<Sample> _samples = new List<Sample>();

        internal PackChart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.White;
        }

        /// <summary>Yeni olcum ekler. Bilinmeyen deger icin null verin.</summary>
        internal void Add(double? socPct, int? currentMa)
        {
            if (!socPct.HasValue && !currentMa.HasValue) return;
            _samples.Add(new Sample
            {
                Time = DateTime.UtcNow,
                Soc = socPct.HasValue ? socPct.Value : 0,
                HasSoc = socPct.HasValue,
                Ma = currentMa.HasValue ? currentMa.Value : 0,
                HasMa = currentMa.HasValue
            });
            Prune();
            Invalidate();
        }

        internal void Clear()
        {
            _samples.Clear();
            Invalidate();
        }

        private void Prune()
        {
            DateTime cutoff = DateTime.UtcNow - CellChart.Window;
            int drop = 0;
            while (drop < _samples.Count && _samples[drop].Time < cutoff) drop++;
            if (drop > 0) _samples.RemoveRange(0, drop);
        }

        private TimeSpan CurrentSpan(DateTime now)
        {
            if (_samples.Count == 0) return MinWindow;
            TimeSpan age = now - _samples[0].Time;
            if (age > CellChart.Window) return CellChart.Window;
            if (age < MinWindow) return MinWindow;
            return age;
        }

        private static string FormatAgo(TimeSpan ago)
        {
            double sec = ago.TotalSeconds;
            if (sec < 1) return "simdi";
            if (sec < 90) return "-" + (int)Math.Round(sec) + " sn";
            double min = ago.TotalMinutes;
            if (min < 90) return "-" + (int)Math.Round(min) + " dk";
            return "-" + ago.TotalHours.ToString("0.#", CultureInfo.InvariantCulture) + " sa";
        }

        /// <summary>Aralik hesaplar, en dar araliga genisletir ve yuvarlar.</summary>
        private static void Expand(ref int min, ref int max, int minSpan, int round)
        {
            if (max - min < minSpan)
            {
                int mid = (max + min) / 2;
                min = mid - minSpan / 2;
                max = mid + minSpan / 2;
            }
            min = (int)Math.Floor(min / (double)round) * round;
            max = (int)Math.Ceiling(max / (double)round) * round;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);

            var plot = new Rectangle(PadLeft, PadTop,
                Math.Max(1, Width - PadLeft - PadRight),
                Math.Max(1, Height - PadTop - PadBottom));
            using (var border = new Pen(Color.FromArgb(200, 200, 200)))
                g.DrawRectangle(border, plot);

            Prune();

            int vMin = int.MaxValue, vMax = int.MinValue, aMin = int.MaxValue, aMax = int.MinValue;
            foreach (Sample s in _samples)
            {
                if (s.HasSoc)
                {
                    vMin = Math.Min(vMin, (int)Math.Floor(s.Soc));
                    vMax = Math.Max(vMax, (int)Math.Ceiling(s.Soc));
                }
                if (s.HasMa) { aMin = Math.Min(aMin, s.Ma); aMax = Math.Max(aMax, s.Ma); }
            }
            bool haveV = vMin != int.MaxValue;
            bool haveA = aMin != int.MaxValue;

            if (!haveV && !haveA)
            {
                TextRenderer.DrawText(g, "SOC / akim verisi bekleniyor...", Font, plot, Color.Gray,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            if (haveV)
            {
                Expand(ref vMin, ref vMax, MinSpanPct, 5);
                // SOC 0..100 disina tasmasin; daralan tarafi digerine kaydir.
                if (vMin < 0) { vMax = Math.Min(100, vMax - vMin); vMin = 0; }
                if (vMax > 100) { vMin = Math.Max(0, vMin - (vMax - 100)); vMax = 100; }
            }
            if (haveA)
            {
                // 0 mA her zaman gorunur olsun ki sarj/desarj yonu okunabilsin.
                aMin = Math.Min(aMin, 0);
                aMax = Math.Max(aMax, 0);
                Expand(ref aMin, ref aMax, MinSpanMa, 100);
            }

            DateTime now = DateTime.UtcNow;
            TimeSpan span = CurrentSpan(now);
            DrawGrid(g, plot, haveV, vMin, vMax, haveA, aMin, aMax, span);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.SetClip(plot);
            if (haveV) DrawSeries(g, plot, now, span, true, vMin, vMax, SocColor);
            if (haveA) DrawSeries(g, plot, now, span, false, aMin, aMax, CurColor);
            g.ResetClip();
            g.SmoothingMode = SmoothingMode.Default;

            DrawLegend(g, plot);
        }

        private void DrawGrid(Graphics g, Rectangle plot, bool haveV, int vMin, int vMax,
            bool haveA, int aMin, int aMax, TimeSpan span)
        {
            using (var grid = new Pen(Color.FromArgb(235, 235, 235)))
            {
                for (int i = 0; i <= 4; i++)
                {
                    int y = plot.Bottom - plot.Height * i / 4;
                    if (i > 0 && i < 4)
                        g.DrawLine(grid, plot.Left + 1, y, plot.Right - 1, y);
                    if (haveV)
                        TextRenderer.DrawText(g, (vMin + (vMax - vMin) * i / 4) + " %", Font,
                            new Rectangle(0, y - 8, PadLeft - 6, 16), SocColor,
                            TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                    if (haveA)
                        TextRenderer.DrawText(g, (aMin + (aMax - aMin) * i / 4) + " mA", Font,
                            new Rectangle(plot.Right + 6, y - 8, PadRight - 6, 16), CurColor,
                            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                }

                if (haveA && aMin < 0 && aMax > 0)
                {
                    int y0 = plot.Bottom - (int)Math.Round(-aMin * (double)plot.Height / (aMax - aMin));
                    using (var zero = new Pen(Color.FromArgb(160, CurColor)) { DashStyle = DashStyle.Dash })
                        g.DrawLine(zero, plot.Left + 1, y0, plot.Right - 1, y0);
                }

                for (int i = 0; i <= 4; i++)
                {
                    int x = plot.Left + plot.Width * i / 4;
                    if (i > 0 && i < 4)
                        g.DrawLine(grid, x, plot.Top + 1, x, plot.Bottom - 1);
                    string label = FormatAgo(TimeSpan.FromMilliseconds(span.TotalMilliseconds * (4 - i) / 4));
                    int w = TextRenderer.MeasureText(label, Font).Width + 4;
                    int lx = Math.Max(0, Math.Min(Width - w, x - w / 2));
                    TextRenderer.DrawText(g, label, Font,
                        new Rectangle(lx, plot.Bottom + 2, w, PadBottom - 2), Color.FromArgb(110, 110, 110),
                        TextFormatFlags.HorizontalCenter);
                }
            }
        }

        /// <summary>Piksel sutunu basina ortalama alarak tek polyline cizer.</summary>
        private void DrawSeries(Graphics g, Rectangle plot, DateTime now, TimeSpan window,
            bool soc, int min, int max, Color color)
        {
            int cols = plot.Width;
            if (cols < 2) return;
            double span = window.TotalMilliseconds;
            var sum = new double[cols];
            var cnt = new int[cols];

            foreach (Sample s in _samples)
            {
                if (soc ? !s.HasSoc : !s.HasMa) continue;
                double ageMs = Math.Max(0, (now - s.Time).TotalMilliseconds);
                if (ageMs > span) continue;
                int col = (int)Math.Round((1.0 - ageMs / span) * (cols - 1));
                col = Math.Max(0, Math.Min(cols - 1, col));
                sum[col] += soc ? s.Soc : s.Ma;
                cnt[col]++;
            }

            var pts = new List<PointF>(cols);
            for (int col = 0; col < cols; col++)
            {
                if (cnt[col] == 0) continue;
                double v = sum[col] / cnt[col];
                pts.Add(new PointF(plot.Left + col, (float)(plot.Bottom - (v - min) * plot.Height / (max - min))));
            }

            if (pts.Count == 1)
                using (var b = new SolidBrush(color))
                    g.FillEllipse(b, pts[0].X - 2, pts[0].Y - 2, 4, 4);
            else if (pts.Count > 1)
                using (var p = new Pen(color, 1.5f))
                    g.DrawLines(p, pts.ToArray());
        }

        private void DrawLegend(Graphics g, Rectangle plot)
        {
            Sample last = _samples[_samples.Count - 1];
            int x = plot.Left;
            string[] texts =
            {
                "SOC: " + (last.HasSoc ? last.Soc.ToString("0.0", CultureInfo.InvariantCulture) + " %" : "-"),
                "Akim: " + (last.HasMa ? last.Ma + " mA" : "-")
            };
            Color[] colors = { SocColor, CurColor };
            for (int i = 0; i < 2; i++)
            {
                using (var b = new SolidBrush(colors[i]))
                    g.FillRectangle(b, x, 8, 10, 10);
                TextRenderer.DrawText(g, texts[i], Font, new Point(x + 14, 6), colors[i]);
                x += 14 + TextRenderer.MeasureText(texts[i], Font).Width + 16;
            }
        }
    }
}
