using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace HpBatteryStandalone
{
    /// <summary>
    /// Hucre gerilimlerinin kayan canli grafigi.
    ///
    /// Grafigin piksel genisligi sabittir. Zaman ekseni basta dardir ve veri
    /// biriktikce genisler: gosterilen aralik [ilk ornek .. simdi], en fazla
    /// 2 saat. Pencere 2 saate ulastiktan sonra kaymaya baslar; 2 saati asan
    /// ornekler soldan dusup bellekten silinir.
    ///
    /// Dikey eksen varsayilan olarak otomatik olceklenir; sol ustteki ve sol
    /// alttaki kutulara deger yazip Enter'a basarak elle sabitlenebilir.
    /// Kutu bosaltilip Enter'a basilirsa o sinir otomatige doner.
    /// </summary>
    internal sealed class CellChart : Control
    {
        internal static readonly TimeSpan Window = TimeSpan.FromHours(2);

        private const int CellCount = 4;
        private const int PadLeft = 62;
        private const int PadRight = 10;
        private const int PadTop = 24;
        private const int PadBottom = 22;
        private const int MinSpanMv = 100;   // en dar dikey aralik
        private const int RoundMv = 20;      // eksen sinirlarinin yuvarlanmasi
        private static readonly TimeSpan MinWindow = TimeSpan.FromSeconds(10);

        // --- Gecersiz veri suzgeci ------------------------------------------
        // Li-ion hucre gerilimi bu araligin disina cikmaz; disari dusen degerler
        // olcum/aktarim hatasidir (ornegin EC mesgulken gelen 0 veya 1000 mV).
        private const int PlausibleMinMv = 2000;
        private const int PlausibleMaxMv = 4600;
        // Kisa surede bu kadar buyuk bir sicrama fiziksel degildir.
        private const int MaxJumpMv = 300;
        private static readonly TimeSpan JumpWindow = TimeSpan.FromSeconds(5);

        private struct Sample
        {
            public DateTime Time;
            public ushort V0, V1, V2, V3;

            public ushort Get(int i)
            {
                switch (i)
                {
                    case 0: return V0;
                    case 1: return V1;
                    case 2: return V2;
                    default: return V3;
                }
            }

            public void Set(int i, ushort v)
            {
                switch (i)
                {
                    case 0: V0 = v; break;
                    case 1: V1 = v; break;
                    case 2: V2 = v; break;
                    default: V3 = v; break;
                }
            }
        }

        private static readonly Color[] CellColors =
        {
            Color.FromArgb(0, 114, 189),    // mavi
            Color.FromArgb(217, 83, 25),    // turuncu
            Color.FromArgb(34, 139, 34),    // yesil
            Color.FromArgb(126, 47, 142)    // mor
        };

        private readonly List<Sample> _samples = new List<Sample>();
        private readonly bool[] _active = new bool[CellCount];

        // Suzgec durumu: hucre basina son gecerli deger ve zamani.
        private readonly ushort[] _lastGood = new ushort[CellCount];
        private readonly DateTime[] _lastGoodTime = new DateTime[CellCount];

        private readonly TextBox _maxBox = new TextBox();
        private readonly TextBox _minBox = new TextBox();
        private int? _manualMin;
        private int? _manualMax;

        /// <summary>Suzgecin eledigi olcum sayisi (arayuzde gosterilir).</summary>
        internal int RejectedCount { get; private set; }

        internal CellChart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Color.White;

            SetupBox(_maxBox, "Ust esik (mV). Bos birakip Enter: otomatik.");
            SetupBox(_minBox, "Alt esik (mV). Bos birakip Enter: otomatik.");
            Controls.Add(_maxBox);
            Controls.Add(_minBox);
        }

        private void SetupBox(TextBox box, string tip)
        {
            box.Width = PadLeft - 8;
            box.TextAlign = HorizontalAlignment.Right;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;   // Windows uyari sesi calmasin
                ApplyManualLimits();
            };
            new ToolTip().SetToolTip(box, tip);
        }

        /// <summary>Kutulardaki degerleri okuyup dikey ekseni sabitler ya da otomatige dondurur.</summary>
        private void ApplyManualLimits()
        {
            _manualMax = ParseLimit(_maxBox.Text);
            _manualMin = ParseLimit(_minBox.Text);

            // Tutarsiz giris (alt >= ust) yok sayilir, ikisi de otomatige doner.
            if (_manualMin.HasValue && _manualMax.HasValue && _manualMin.Value >= _manualMax.Value)
            {
                _manualMin = null;
                _manualMax = null;
            }
            Invalidate();
        }

        private static int? ParseLimit(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            int v;
            if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
                return null;
            return v;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutBoxes();
        }

        private void LayoutBoxes()
        {
            int plotTop = PadTop;
            int plotBottom = Math.Max(PadTop + 1, Height - PadBottom);
            _maxBox.Location = new Point(4, plotTop - _maxBox.Height / 2);
            _minBox.Location = new Point(4, plotBottom - _minBox.Height / 2);
        }

        /// <summary>
        /// Yeni bir olcum ekler. Makul olmayan degerler (aralik disi ya da ani
        /// sicrama) o hucre icin elenir; grafikte o noktada bosluk olusur,
        /// cizgi hatali degere inip cikmaz.
        /// </summary>
        internal void Add(ushort[] cells)
        {
            if (cells == null || cells.Length < CellCount) return;

            DateTime now = DateTime.UtcNow;
            var s = new Sample { Time = now };
            bool any = false;

            for (int i = 0; i < CellCount; i++)
            {
                ushort v = cells[i];

                // 0 = bu pakette olmayan hucre; suzgece takilmaz, cizilmez.
                if (v == 0)
                {
                    s.Set(i, 0);
                    continue;
                }

                if (!IsPlausible(i, v, now))
                {
                    RejectedCount++;
                    s.Set(i, 0);
                    continue;
                }

                s.Set(i, v);
                _lastGood[i] = v;
                _lastGoodTime[i] = now;
                _active[i] = true;
                any = true;
            }

            if (!any && _samples.Count == 0)
                return;   // hic gecerli veri yoksa bos ornek biriktirme

            _samples.Add(s);
            Prune();
            Invalidate();
        }

        private bool IsPlausible(int cell, ushort v, DateTime now)
        {
            if (v < PlausibleMinMv || v > PlausibleMaxMv)
                return false;

            // Son gecerli deger yoksa mutlak aralik testi yeterli.
            if (_lastGood[cell] == 0)
                return true;

            // Uzun bir aradan sonra buyuk degisim mesru olabilir; hiz testini
            // yalnizca yakin gecmisteki olcumlere uygula.
            if (now - _lastGoodTime[cell] > JumpWindow)
                return true;

            return Math.Abs(v - _lastGood[cell]) <= MaxJumpMv;
        }

        /// <summary>
        /// Gosterilecek zaman araligi: ilk ornekten bu yana gecen sure,
        /// en az 10 saniye, en fazla 2 saat.
        /// </summary>
        private TimeSpan CurrentSpan(DateTime now)
        {
            if (_samples.Count == 0) return MinWindow;
            TimeSpan age = now - _samples[0].Time;
            if (age > Window) return Window;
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

        private void Prune()
        {
            DateTime cutoff = DateTime.UtcNow - Window;
            int drop = 0;
            while (drop < _samples.Count && _samples[drop].Time < cutoff) drop++;
            if (drop > 0) _samples.RemoveRange(0, drop);
        }

        internal void Clear()
        {
            _samples.Clear();
            Array.Clear(_active, 0, _active.Length);
            Array.Clear(_lastGood, 0, _lastGood.Length);
            RejectedCount = 0;
            Invalidate();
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

            int min, max;
            bool haveRange = ComputeRange(out min, out max);
            SyncBoxes(haveRange, min, max);

            if (!haveRange)
            {
                TextRenderer.DrawText(g, "Hucre gerilimi verisi bekleniyor...", Font,
                    plot, Color.Gray,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            DateTime now = DateTime.UtcNow;
            TimeSpan span = CurrentSpan(now);
            DrawGrid(g, plot, min, max, span);
            DrawSeries(g, plot, min, max, now, span);
            DrawLegend(g, plot);
        }

        /// <summary>Otomatik moddaki kutulara gecerli sinirlari yazar (kullanici yazarken dokunmaz).</summary>
        private void SyncBoxes(bool haveRange, int min, int max)
        {
            if (!_manualMax.HasValue && !_maxBox.Focused)
                _maxBox.Text = haveRange ? max.ToString(CultureInfo.InvariantCulture) : "";
            if (!_manualMin.HasValue && !_minBox.Focused)
                _minBox.Text = haveRange ? min.ToString(CultureInfo.InvariantCulture) : "";

            Color manual = Color.FromArgb(255, 250, 225);
            _maxBox.BackColor = _manualMax.HasValue ? manual : Color.White;
            _minBox.BackColor = _manualMin.HasValue ? manual : Color.White;
        }

        /// <summary>
        /// Dikey ekseni belirler: elle girilmis sinirlar onceliklidir,
        /// girilmeyen taraf aktif hucrelerin gorunur min/max degerinden hesaplanir.
        /// </summary>
        private bool ComputeRange(out int min, out int max)
        {
            min = int.MaxValue;
            max = int.MinValue;
            foreach (Sample s in _samples)
            {
                for (int i = 0; i < CellCount; i++)
                {
                    if (!_active[i]) continue;
                    int v = s.Get(i);
                    if (v <= 0) continue;
                    if (v < min) min = v;
                    if (v > max) max = v;
                }
            }

            bool haveData = min != int.MaxValue;
            if (haveData)
            {
                min = min / RoundMv * RoundMv - RoundMv;
                max = (max + RoundMv - 1) / RoundMv * RoundMv + RoundMv;
            }
            else if (!_manualMin.HasValue || !_manualMax.HasValue)
            {
                return false;   // veri de yok, elle tam aralik da verilmemis
            }

            if (_manualMin.HasValue) min = _manualMin.Value;
            if (_manualMax.HasValue) max = _manualMax.Value;

            if (max - min < MinSpanMv)
            {
                int mid = (max + min) / 2;
                min = mid - MinSpanMv / 2;
                max = mid + MinSpanMv / 2;
            }
            return true;
        }

        private void DrawGrid(Graphics g, Rectangle plot, int min, int max, TimeSpan span)
        {
            using (var grid = new Pen(Color.FromArgb(235, 235, 235)))
            using (var brush = new SolidBrush(Color.FromArgb(110, 110, 110)))
            {
                // Yatay: 4 aralik. Uc degerler kutularda gosterildigi icin
                // yalnizca aradaki etiketler cizilir.
                for (int i = 1; i < 4; i++)
                {
                    int mv = min + (max - min) * i / 4;
                    int y = plot.Bottom - (int)Math.Round((mv - min) * (double)plot.Height / (max - min));
                    g.DrawLine(grid, plot.Left + 1, y, plot.Right - 1, y);
                    TextRenderer.DrawText(g, mv.ToString(CultureInfo.InvariantCulture), Font,
                        new Rectangle(0, y - 8, PadLeft - 6, 16), brush.Color,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                }

                // Dikey: gecerli araligi 4'e boler, etiketler sureye gore
                // saniye/dakika/saat olarak bicimlenir.
                for (int i = 0; i <= 4; i++)
                {
                    int x = plot.Left + plot.Width * i / 4;
                    if (i > 0 && i < 4)
                        g.DrawLine(grid, x, plot.Top + 1, x, plot.Bottom - 1);
                    var ago = TimeSpan.FromMilliseconds(span.TotalMilliseconds * (4 - i) / 4);
                    string label = FormatAgo(ago);

                    // Ilk ve son etiket kenardan tasmasin diye ice hizalanir.
                    int w = TextRenderer.MeasureText(label, Font).Width + 4;
                    int lx = x - w / 2;
                    if (lx < 0) lx = 0;
                    else if (lx + w > Width) lx = Width - w;
                    TextRenderer.DrawText(g, label, Font,
                        new Rectangle(lx, plot.Bottom + 2, w, PadBottom - 2), brush.Color,
                        TextFormatFlags.HorizontalCenter);
                }
            }
        }

        /// <summary>
        /// Ornekleri piksel sutunlarina indirger (2 saat * 100 ms = 72000 ornek olabilir,
        /// hepsini tek tek cizmek gereksiz), sonra her hucreyi tek polyline olarak cizer.
        /// <paramref name="window"/> o an gosterilen zaman araligidir.
        /// </summary>
        private void DrawSeries(Graphics g, Rectangle plot, int min, int max,
            DateTime now, TimeSpan window)
        {
            int cols = plot.Width;
            if (cols < 2 || _samples.Count == 0) return;

            double span = window.TotalMilliseconds;
            var sum = new double[cols];
            var cnt = new int[cols];
            var pts = new List<PointF>(cols);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.SetClip(plot);

            for (int c = 0; c < CellCount; c++)
            {
                if (!_active[c]) continue;

                Array.Clear(sum, 0, cols);
                Array.Clear(cnt, 0, cols);

                foreach (Sample s in _samples)
                {
                    int v = s.Get(c);
                    if (v <= 0) continue;
                    double ageMs = (now - s.Time).TotalMilliseconds;
                    if (ageMs < 0) ageMs = 0;
                    if (ageMs > span) continue;
                    int col = (int)Math.Round((1.0 - ageMs / span) * (cols - 1));
                    if (col < 0) col = 0;
                    else if (col >= cols) col = cols - 1;
                    sum[col] += v;
                    cnt[col]++;
                }

                pts.Clear();
                for (int col = 0; col < cols; col++)
                {
                    if (cnt[col] == 0) continue;
                    double mv = sum[col] / cnt[col];
                    float y = (float)(plot.Bottom - (mv - min) * plot.Height / (max - min));
                    pts.Add(new PointF(plot.Left + col, y));
                }

                if (pts.Count == 1)
                {
                    using (var b = new SolidBrush(CellColors[c]))
                        g.FillEllipse(b, pts[0].X - 2, pts[0].Y - 2, 4, 4);
                }
                else if (pts.Count > 1)
                {
                    using (var p = new Pen(CellColors[c], 1.5f))
                        g.DrawLines(p, pts.ToArray());
                }
            }

            g.ResetClip();
            g.SmoothingMode = SmoothingMode.Default;
        }

        private void DrawLegend(Graphics g, Rectangle plot)
        {
            Sample last = _samples[_samples.Count - 1];
            int x = plot.Left;
            for (int c = 0; c < CellCount; c++)
            {
                if (!_active[c]) continue;
                ushort v = last.Get(c);
                string text = "Cell " + (c + 1) + ": " +
                              (v > 0 ? v + " mV" : _lastGood[c] + " mV");
                Size sz = TextRenderer.MeasureText(text, Font);
                using (var b = new SolidBrush(CellColors[c]))
                    g.FillRectangle(b, x, 8, 10, 10);
                TextRenderer.DrawText(g, text, Font, new Point(x + 14, 6), CellColors[c]);
                x += 14 + sz.Width + 16;
            }

            if (RejectedCount > 0)
            {
                string note = RejectedCount + " gecersiz olcum elendi";
                int w = TextRenderer.MeasureText(note, Font).Width;
                TextRenderer.DrawText(g, note, Font,
                    new Point(Math.Max(x, plot.Right - w), 6), Color.FromArgb(150, 60, 0));
            }
        }
    }
}
