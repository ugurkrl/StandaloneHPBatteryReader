using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace HpBatteryStandalone
{
    internal sealed class MainForm : Form
    {
        private readonly ComboBox _batterySelect = new ComboBox();
        private readonly Timer _timer = new Timer();
        private readonly Dictionary<string, Label> _values =
            new Dictionary<string, Label>(StringComparer.Ordinal);
        private readonly ProgressBar _soh = new ProgressBar();
        private readonly ProgressBar _soc = new ProgressBar();
        private readonly Label _sohText = new Label();
        private readonly Label _socText = new Label();
        private readonly Label _status = new Label();
        private readonly Button _copy = new Button();
        private readonly Button _elevate = new Button();
        private readonly ComboBox _intervalSelect = new ComboBox();
        private readonly CellChart _chart = new CellChart();
        private readonly PackChart _packChart = new PackChart();

        private List<string> _paths = new List<string>();
        private BatteryData _last;

        // Okuma arka planda yapilir; onceki tur bitmeden yenisi baslatilmaz.
        private int _reading;

        // HP BIOS WMI her turda denenmesin: bir kez basarisiz olursa sebebi saklanir.
        private bool _hpBlocked;
        private string _hpBlockReason;

        internal MainForm()
        {
            Text = "HP Batarya Izleyici (bagimsiz)";
            ClientSize = new Size(820, 975);
            MinimumSize = new Size(760, 885);
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterScreen;

            BuildLayout();

            _timer.Interval = 500;
            _timer.Tick += (s, e) => Refresh_();
            _timer.Start();

            Load += (s, e) => { ReloadDevices(); Refresh_(); };
        }

        private void BuildLayout()
        {
            // Yerlesim tamamen akis/tablo panelleriyle kurulur; mutlak piksel
            // konumu kullanilmaz, boylece yuksek DPI'da veya pencere kucultuldugunde
            // kontroller disari tasmaz.
            var top = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 44,
                WrapContents = false,
                AutoScroll = false,
                Padding = new Padding(12, 8, 12, 4)
            };

            _batterySelect.DropDownStyle = ComboBoxStyle.DropDownList;
            _batterySelect.Width = 150;
            _batterySelect.Margin = new Padding(0, 2, 12, 0);
            _batterySelect.SelectedIndexChanged += (s, e) => Refresh_();

            _intervalSelect.DropDownStyle = ComboBoxStyle.DropDownList;
            _intervalSelect.Width = 90;
            _intervalSelect.Margin = new Padding(0, 2, 12, 0);
            foreach (var it in RefreshRates)
                _intervalSelect.Items.Add(it);
            _intervalSelect.SelectedIndex = 2;   // 500 ms
            _intervalSelect.SelectedIndexChanged += (s, e) =>
            {
                var r = (RefreshRate)_intervalSelect.SelectedItem;
                _timer.Interval = r.Milliseconds;
            };

            _copy.Text = "XML kopyala";
            _copy.AutoSize = true;
            _copy.Margin = new Padding(0, 1, 8, 0);
            _copy.Click += (s, e) => CopyXml();

            _elevate.Text = "Yonetici olarak yeniden baslat";
            _elevate.AutoSize = true;
            _elevate.Margin = new Padding(0, 1, 0, 0);
            _elevate.Visible = !HpWmiBattery.IsElevated();
            _elevate.Click += (s, e) => RestartElevated();

            top.Controls.Add(Caption("Batarya:"));
            top.Controls.Add(_batterySelect);
            top.Controls.Add(Caption("Yenileme:"));
            top.Controls.Add(_intervalSelect);
            top.Controls.Add(_copy);
            top.Controls.Add(_elevate);

            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 4,
                Padding = new Padding(12, 8, 12, 8)
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 23f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 23f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27f));

            string[] left =
            {
                "Design Capacity", "Full Charge Capacity", "Remaining Capacity", "Max Error",
                "Cycle Count", "Temperature", "Voltage", "Current", "Design Voltage", "Kalan sure",
                "Gauge IC"
            };
            string[] right =
            {
                "Cell Voltage 1", "Cell Voltage 2", "Cell Voltage 3", "Cell Voltage 4",
                "Serial Number", "Manufacturer", "CT Label", "Chemistry",
                "Status Word", "Pack Status", "Manufacture Date"
            };

            // Satirlar icerige gore boyutlanir, artan bos alan en alta birakilir;
            // aksi halde bosluk satirlar arasina dagilirdi.
            grid.RowCount = left.Length + 1;
            for (int i = 0; i < left.Length; i++)
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            for (int i = 0; i < left.Length; i++)
            {
                AddCell(grid, 0, i, left[i]);
                AddCell(grid, 2, i, right[i]);
            }

            _chart.Dock = DockStyle.Bottom;
            _chart.Height = 230;
            _packChart.Dock = DockStyle.Bottom;
            _packChart.Height = 170;

            var bars = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                ColumnCount = 1,
                RowCount = 5,
                Height = 156,
                Padding = new Padding(12, 4, 12, 6)
            };
            bars.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            bars.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // SOH basligi
            bars.RowStyles.Add(new RowStyle(SizeType.Absolute, 26f));
            bars.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // SOC basligi
            bars.RowStyles.Add(new RowStyle(SizeType.Absolute, 26f));
            bars.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));  // durum satiri

            bars.Controls.Add(BarHeader("SOH (saglik)", _sohText), 0, 0);
            bars.Controls.Add(SetupBar(_soh), 0, 1);
            bars.Controls.Add(BarHeader("SOC (doluluk)", _socText), 0, 2);
            bars.Controls.Add(SetupBar(_soc), 0, 3);

            _status.Dock = DockStyle.Fill;
            _status.AutoSize = false;
            _status.Margin = new Padding(0, 4, 0, 0);
            bars.Controls.Add(_status, 0, 4);

            Controls.Add(grid);
            Controls.Add(_chart);   // bars'tan once eklenir ki grafik onun ustunde kalsin
            Controls.Add(_packChart);   // hucre grafiginin altinda, cubuklarin ustunde
            Controls.Add(bars);
            Controls.Add(top);
        }

        private Label Caption(string text)
        {
            return new Label { Text = text, AutoSize = true, Margin = new Padding(0, 6, 6, 0) };
        }

        /// <summary>Baslik + yuzde degerini yan yana tutan satir.</summary>
        private FlowLayoutPanel BarHeader(string caption, Label value)
        {
            value.AutoSize = true;
            value.Text = "-";
            value.Font = new Font(Font, FontStyle.Bold);
            value.Margin = new Padding(0);

            var row = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0)
            };
            row.Controls.Add(new Label { Text = caption, AutoSize = true, Margin = new Padding(0, 0, 10, 0) });
            row.Controls.Add(value);
            return row;
        }

        private ProgressBar SetupBar(ProgressBar bar)
        {
            bar.Dock = DockStyle.Fill;
            bar.Maximum = 1000;
            bar.Margin = new Padding(0, 2, 0, 4);
            return bar;
        }

        private void AddCell(TableLayoutPanel grid, int col, int row, string caption)
        {
            var name = new Label
            {
                Text = caption + ":",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(3, 6, 3, 3)
            };
            var value = new Label
            {
                Text = "-",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(3, 6, 3, 3),
                Font = new Font("Consolas", 9.5f)
            };
            grid.Controls.Add(name, col, row);
            grid.Controls.Add(value, col + 1, row);
            _values[caption] = value;
        }

        private void ReloadDevices()
        {
            _paths = BatteryNative.EnumerateBatteryPaths();
            _batterySelect.Items.Clear();
            for (int i = 0; i < _paths.Count; i++)
                _batterySelect.Items.Add("Batarya " + i);
            if (_batterySelect.Items.Count > 0)
                _batterySelect.SelectedIndex = 0;
        }

        private void Refresh_()
        {
            if (_paths.Count == 0)
            {
                ReloadDevices();
                if (_paths.Count == 0)
                {
                    SetStatus("Sistemde batarya cihazi bulunamadi.", true);
                    return;
                }
            }

            // Onceki okuma hala suruyorsa bu turu atla; boylece hizli
            // araliklarda istekler birikmez ve arayuz donmaz.
            if (System.Threading.Interlocked.CompareExchange(ref _reading, 1, 0) != 0)
                return;

            int index = Math.Max(0, _batterySelect.SelectedIndex);
            if (index >= _paths.Count) index = 0;
            string path = _paths[index];

            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                BatteryData data = null;
                string error = null;
                try
                {
                    data = BatteryNative.Read(path);
                    FillHpData(data, index);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
                finally
                {
                    System.Threading.Interlocked.Exchange(ref _reading, 0);
                }
                OnReadCompleted(data, error);
            });
        }

        private void OnReadCompleted(BatteryData data, string error)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (error != null)
                    {
                        SetStatus("Batarya okunamadi: " + error, true);
                        _paths.Clear();   // cihaz kaybolmus olabilir, sonraki turda yeniden tara
                        return;
                    }
                    _last = data;
                    Render(data);
                });
            }
            catch (ObjectDisposedException)
            {
                // Form okuma sirasinda kapandi.
            }
        }

        /// <summary>
        /// Once HP BIOS WMI'yi (hucre gerilimleri dahil tam veri), o olmazsa CASL'i dener.
        /// Ikisi de olmazsa yalnizca Windows API verisi gosterilir.
        /// </summary>
        private void FillHpData(BatteryData d, int index)
        {
            if (!_hpBlocked)
            {
                string err;
                HpWmiBattery.Raw raw = HpWmiBattery.Query(index, out err);
                if (raw != null)
                {
                    d.Hp = raw;
                    for (int i = 0; i < 4; i++)
                        d.CellVoltages[i] = raw.CellVoltages[i];
                    d.CellSource = "HP BIOS WMI (hpqBIntM / Command=1, CommandType=7)";
                    if (!string.IsNullOrEmpty(raw.SerialNumber)) d.SerialNumber = raw.SerialNumber;
                    if (!string.IsNullOrEmpty(raw.Manufacturer)) d.Manufacturer = raw.Manufacturer;
                    if (string.IsNullOrEmpty(d.Chemistry) && !string.IsNullOrEmpty(raw.Chemistry))
                        d.Chemistry = raw.Chemistry;
                    if (raw.ManufactureDate.HasValue) d.ManufactureDate = raw.ManufactureDate;
                    return;
                }
                _hpBlocked = true;
                _hpBlockReason = err;
            }

            CaslCellReader.Fill(d, index);
            if (d.CellSource == null)
                d.CellError = _hpBlockReason +
                              (HpWmiBattery.IsElevated()
                                  ? ""
                                  : "  Yonetici olarak yeniden baslatmayi deneyin.");
        }

        private void Render(BatteryData d)
        {
            HpWmiBattery.Raw hp = d.Hp;

            if (hp != null)
            {
                // HP BIOS verisi varsa BatteryTest.exe ile birebir ayni degerler.
                Set("Design Capacity", hp.DesignCapacity + " mAh");
                Set("Full Charge Capacity", hp.FullChargeCapacity + " mAh");
                Set("Remaining Capacity", hp.RemainingCapacity + " mAh");
                Set("Max Error", hp.MaxError + " %");
                Set("Cycle Count", hp.CycleCount.ToString());
                Set("Temperature", hp.Temperature + " C");
                Set("Voltage", hp.Voltage + " mV");
                Set("Current", hp.Current + " mA");
                Set("Design Voltage", hp.DesignVoltage + " mV");
                Set("CT Label", string.IsNullOrEmpty(hp.CTLabel) ? "-" : hp.CTLabel);
                Set("Status Word", string.Format("0x{0:X4} ({0})", hp.StatusWord));
                SetBar(_soh, _sohText, Pct(hp.FullChargeCapacity, hp.DesignCapacity));
                SetBar(_soc, _socText, Pct(hp.RemainingCapacity, hp.FullChargeCapacity));
            }
            else
            {
                string unit = d.RelativeCapacity ? "" : " mWh";
                Set("Design Capacity", Cap(d.DesignCapacity, d, unit));
                Set("Full Charge Capacity", Cap(d.FullChargeCapacity, d, unit));
                Set("Remaining Capacity", Cap(d.RemainingCapacity, d, unit));
                Set("Max Error", "yok");
                Set("Cycle Count", d.CycleCount.HasValue ? d.CycleCount.Value.ToString() : "bildirilmiyor");
                Set("Temperature", d.TemperatureC.HasValue
                    ? d.TemperatureC.Value.ToString("0.0", CultureInfo.InvariantCulture) + " C"
                    : "bildirilmiyor");
                Set("Voltage", d.Voltage.HasValue ? d.Voltage.Value + " mV" : "-");
                Set("Current", Current(d));
                Set("Design Voltage", "yok");
                Set("CT Label", "yok");
                Set("Status Word", "yok");
                SetBar(_soh, _sohText, d.StateOfHealth);
                SetBar(_soc, _socText, d.StateOfCharge);
            }

            Set("Kalan sure", d.EstimatedRuntimeSeconds.HasValue
                ? TimeSpan.FromSeconds(d.EstimatedRuntimeSeconds.Value).ToString(@"h\:mm")
                : "-");

            for (int i = 0; i < 4; i++)
                Set("Cell Voltage " + (i + 1),
                    d.CellVoltages[i].HasValue ? d.CellVoltages[i].Value + " mV" : "yok");

            if (hp != null)
            {
                _chart.Add(hp.CellVoltages);
                _packChart.Add(Pct(hp.RemainingCapacity, hp.FullChargeCapacity), hp.Current);
            }
            else
            {
                _packChart.Add(d.StateOfCharge, d.CurrentMilliamps);
            }

            Set("Serial Number", d.SerialNumber ?? "-");
            Set("Manufacturer", d.Manufacturer ?? "-");
            Set("Chemistry", string.IsNullOrEmpty(d.Chemistry) ? "-" : d.Chemistry);
            Set("Pack Status", d.PowerStateText);
            Set("Gauge IC", hp != null && !string.IsNullOrEmpty(hp.DeviceName) ? hp.DeviceName : "yok");
            Set("Manufacture Date", d.ManufactureDate.HasValue
                ? d.ManufactureDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "yok");

            if (d.CellSource != null)
                SetStatus("Kaynak: " + d.CellSource, false);
            else
                SetStatus("Hucre gerilimleri okunamiyor. " + (d.CellError ?? ""), true);
        }

        private static double? Pct(ushort part, ushort whole)
        {
            if (whole == 0) return null;
            return part * 100.0 / whole;
        }

        private static string Cap(uint? value, BatteryData d, string unit)
        {
            if (!value.HasValue) return "-";
            string s = value.Value + unit;
            int? mah = d.ToMilliampHours(value);
            if (mah.HasValue) s += "  (~" + mah.Value + " mAh)";
            return s;
        }

        private static string Current(BatteryData d)
        {
            if (!d.Rate.HasValue) return "-";
            int mw = d.Rate.Value;
            int? ma = d.CurrentMilliamps;
            string sign = mw > 0 ? "+" : "";
            return sign + mw + " mW" + (ma.HasValue ? "  (" + sign + ma.Value + " mA)" : "");
        }

        private void Set(string key, string value)
        {
            Label l;
            if (_values.TryGetValue(key, out l))
                l.Text = value;
        }

        private void SetBar(ProgressBar bar, Label text, double? percent)
        {
            if (!percent.HasValue)
            {
                bar.Value = 0;
                text.Text = "-";
                return;
            }
            double p = Math.Max(0, Math.Min(100, percent.Value));
            bar.Value = (int)Math.Round(p * 10);
            text.Text = percent.Value.ToString("0.##", CultureInfo.InvariantCulture) + " %";
        }

        private void SetStatus(string message, bool warning)
        {
            _status.Text = message;
            _status.ForeColor = warning ? Color.FromArgb(150, 60, 0) : Color.FromArgb(0, 100, 40);
        }

        private void RestartElevated()
        {
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath)
                {
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
                Close();
            }
            catch (Exception ex)
            {
                SetStatus("Yukseltme basarisiz: " + ex.Message, true);
            }
        }

        private void CopyXml()
        {
            if (_last == null) return;
            HpWmiBattery.Raw hp = _last.Hp;
            var sb = new StringBuilder();
            sb.AppendLine("<BatteryInfo>");
            if (hp != null)
            {
                sb.AppendLine("  <DesignCapacity>" + hp.DesignCapacity + "</DesignCapacity>");
                sb.AppendLine("  <LastFullChargeCapacity>" + hp.FullChargeCapacity + "</LastFullChargeCapacity>");
                sb.AppendLine("  <RemainingCapacity>" + hp.RemainingCapacity + "</RemainingCapacity>");
                sb.AppendLine("  <MaxError>" + hp.MaxError + "</MaxError>");
                sb.AppendLine("  <CycleCount>" + hp.CycleCount + "</CycleCount>");
                sb.AppendLine("  <Temperature>" + hp.Temperature + "</Temperature>");
                sb.AppendLine("  <Voltage>" + hp.Voltage + "</Voltage>");
                sb.AppendLine("  <Current>" + hp.Current + "</Current>");
                sb.AppendLine("  <DesignVoltage>" + hp.DesignVoltage + "</DesignVoltage>");
                sb.AppendLine("  <StatusWord>" + hp.StatusWord + "</StatusWord>");
                for (int i = 0; i < 4; i++)
                    sb.AppendLine("  <CellVoltage" + (i + 1) + ">" + hp.CellVoltages[i] +
                                  "</CellVoltage" + (i + 1) + ">");
                sb.AppendLine("  <SerialNumber>" + hp.SerialNumber + "</SerialNumber>");
                sb.AppendLine("  <Manufacturer>" + hp.Manufacturer + "</Manufacturer>");
                sb.AppendLine("  <CTLabel>" + hp.CTLabel + "</CTLabel>");
                sb.AppendLine("  <DeviceName>" + (hp.DeviceName ?? "") + "</DeviceName>");
            }
            else
            {
                sb.AppendLine("  <DesignCapacity>" + N(_last.DesignCapacity) + "</DesignCapacity>");
                sb.AppendLine("  <LastFullChargeCapacity>" + N(_last.FullChargeCapacity) + "</LastFullChargeCapacity>");
                sb.AppendLine("  <RemainingCapacity>" + N(_last.RemainingCapacity) + "</RemainingCapacity>");
                sb.AppendLine("  <CycleCount>" + N(_last.CycleCount) + "</CycleCount>");
                sb.AppendLine("  <Temperature>" + (_last.TemperatureC.HasValue
                    ? _last.TemperatureC.Value.ToString("0.0", CultureInfo.InvariantCulture) : "") + "</Temperature>");
                sb.AppendLine("  <Voltage>" + N(_last.Voltage) + "</Voltage>");
                sb.AppendLine("  <Rate>" + (_last.Rate.HasValue ? _last.Rate.Value.ToString() : "") + "</Rate>");
                sb.AppendLine("  <SerialNumber>" + (_last.SerialNumber ?? "") + "</SerialNumber>");
                sb.AppendLine("  <Manufacturer>" + (_last.Manufacturer ?? "") + "</Manufacturer>");
            }
            sb.AppendLine("  <Chemistry>" + (_last.Chemistry ?? "") + "</Chemistry>");
            sb.AppendLine("  <ManufactureDate>" + (_last.ManufactureDate.HasValue
                ? _last.ManufactureDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "") +
                "</ManufactureDate>");
            sb.AppendLine("  <PowerState>" + _last.PowerStateText + "</PowerState>");
            sb.AppendLine("</BatteryInfo>");
            try
            {
                Clipboard.SetText(sb.ToString());
                SetStatus("XML panoya kopyalandi.", false);
            }
            catch (Exception ex)
            {
                SetStatus("Panoya kopyalanamadi: " + ex.Message, true);
            }
        }

        private static string N(uint? v)
        {
            return v.HasValue ? v.Value.ToString() : "";
        }

        private sealed class RefreshRate
        {
            public readonly int Milliseconds;
            private readonly string _text;
            public RefreshRate(int ms, string text) { Milliseconds = ms; _text = text; }
            public override string ToString() { return _text; }
        }

        private static readonly RefreshRate[] RefreshRates =
        {
            new RefreshRate(100, "100 ms"),
            new RefreshRate(250, "250 ms"),
            new RefreshRate(500, "500 ms"),
            new RefreshRate(1000, "1 sn"),
            new RefreshRate(2000, "2 sn"),
            new RefreshRate(5000, "5 sn")
        };

        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
