using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using ScottPlot;

namespace NetInfoCheckerX
{
    public partial class PingChart : Form
    {
        private System.Windows.Forms.Timer _refreshTimer;

        private readonly object _dataLock = new object();
        private readonly List<double> _times = new List<double>(8192);
        private readonly List<double> _rtts = new List<double>(8192);

        private string _target = "";
        private string _protocol = "";
        private double _elapsedSeconds;
        private bool _autoScroll = true;
        private bool _chartDirty;
        private bool _allowClose;
        private double _lastSetXMin, _lastSetXMax;
        private bool _viewportRequested;
        private bool _fitAll;
        private int _lastPlotWidth;
        private const double DisplayWindowSeconds = 10;//自动滚动显示秒
        private const double AutoScrollMarginSec = 2;
        private const int RefreshMs = 100;

        private static readonly (double ms, Color color)[] _thresholds = new[]
        {
            (15.0,  Color.Lime),
            (30.0,  Color.MediumSpringGreen),
            (50.0,  Color.FromArgb(185, 210, 50)),
            (100.0, Color.Gold),
            (200.0, Color.Orange),
            (500.0, Color.Tomato),
        };

        public PingChart()
        {
            components = new System.ComponentModel.Container();
            InitializeComponent();

            formsPlot1.MouseDoubleClick += (s, e) => SetViewport(false);
            formsPlot1.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Middle) SetViewport(true);
            };

            var contextMenu = new ContextMenuStrip(components);
            contextMenu.Items.Add("复制图像", null, (s2, e2) =>
            {
                using (var bmp = formsPlot1.Plot.Render())
                {
                    if (!ClipboardHelper.TrySetImage(bmp))
                        MessageBox.Show("剪贴板正被其他程序占用，请稍后重试。", "复制失败",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            });
            contextMenu.Items.Add("图像另存为...", null, (s2, e2) =>
            {
                using (var sfd = new SaveFileDialog { Filter = "PNG图像|*.png|JPEG图像|*.jpg|BMP图像|*.bmp", FileName = $"PingChart_{_target}_{DateTime.Now:yyyyMMdd_HHmmss}" })
                {
                    if (sfd.ShowDialog() == DialogResult.OK)
                        formsPlot1.Plot.SaveFig(sfd.FileName);
                }
            });
            contextMenu.Items.Add(new ToolStripSeparator());
            contextMenu.Items.Add("缩放至适应数据", null, (s2, e2) => SetViewport(true));
            contextMenu.Items.Add(new ToolStripSeparator());
            contextMenu.Items.Add("操作帮助", null, (s2, e2) =>
                MessageBox.Show("左键拖拽：平移\n右键拖拽：框选缩放\n滚轮：缩放\n中键：适应数据\n双击：恢复自动滚动\n最小化：暂停绘制",
                    "Ping+ 统计图", MessageBoxButtons.OK, MessageBoxIcon.Information));
            formsPlot1.ContextMenuStrip = contextMenu;

            ConfigurePlotStyle();
            DrawThresholdLines();
            formsPlot1.Refresh();

            _refreshTimer = new System.Windows.Forms.Timer(components) { Interval = RefreshMs };
            _refreshTimer.Tick += (s, e) => RefreshChart();
            _refreshTimer.Start();

            this.FormClosing += (s, e) =>
            {
                if (_allowClose)
                {
                    _refreshTimer.Stop();
                    return;
                }
                e.Cancel = true;
                this.WindowState = FormWindowState.Minimized;
            };
        }

        private void ConfigurePlotStyle(float scale = 1f)
        {
            var plt = formsPlot1.Plot;
            plt.Style(
                figureBackground: Color.FromArgb(17, 17, 17),
                dataBackground: Color.FromArgb(24, 24, 24)
            );
            plt.Grid(color: Color.FromArgb(42, 42, 42), lineStyle: LineStyle.Solid);
            plt.XAxis.Color(Color.FromArgb(160, 160, 160));
            plt.YAxis.Color(Color.FromArgb(160, 160, 160));
            plt.XAxis.Label($"测试时长(s) ✧ {Global.exeName} {Global.Version}", color: Color.FromArgb(200, 200, 200), size: 11 * scale);
            plt.YAxis.Label("延迟(ms) ✧ NICX", color: Color.FromArgb(200, 200, 200), size: 11 * scale);
            plt.XAxis.TickLabelStyle(color: Color.FromArgb(180, 180, 180), fontSize: 8 * scale);
            plt.YAxis.TickLabelStyle(color: Color.FromArgb(180, 180, 180), fontSize: 8 * scale);
            plt.Layout(left: 12 * scale, right: 3 * scale, bottom: 12 * scale, top: 3 * scale);
            plt.XAxis2.Hide();
            plt.YAxis2.Hide();
            plt.SetAxisLimits(0, 10, 0, 100);
            formsPlot1.Refresh();
        }

        private void DrawThresholdLines()
        {
            var plt = formsPlot1.Plot;
            foreach (var (ms, color) in _thresholds)
            {
                var hline = plt.AddHorizontalLine(ms, color, width: 1, style: LineStyle.Dot);
                hline.IgnoreAxisAuto = true;
            }
        }

        public void SetInfo(string target, string protocol, int tickRate)
        {
            lock (_dataLock)
            {
                _target = target;
                _protocol = protocol;
                _times.Clear();
                _rtts.Clear();
                _times.Capacity = 8192;
                _rtts.Capacity = 8192;
                _elapsedSeconds = 0;
                _autoScroll = true;
                _viewportRequested = true;
                _fitAll = false;
            }

            UpdateTitle(target, protocol, tickRate);
        }

        private void UpdateTitle(string target, string protocol, int tickRate)
        {
            if (!this.IsHandleCreated) return;
            this.BeginInvoke(new Action(() =>
            {
                this.Text = $"Ping+ 统计图 ✧ NetInfoCheckerX - {target} [{protocol}] @{tickRate}tick";
            }));
        }

        public void AddDataPoint(double elapsedSeconds, double rttMs)
        {
            lock (_dataLock)
            {
                _times.Add(elapsedSeconds);
                _rtts.Add(rttMs);
                _elapsedSeconds = elapsedSeconds;
                _chartDirty = true;
            }
        }

        private void PingChart_Load(object sender, EventArgs e)
        {
            float scale = DpiHelper.GetScale(this);
            if (scale > 1.05f)
                ConfigurePlotStyle(scale);
            this.MinimumSize = this.Size;
        }

        private void SetViewport(bool fitAll)
        {
            lock (_dataLock)
            {
                _autoScroll = !fitAll;
                _fitAll = fitAll;
                _viewportRequested = true;
            }
        }

        private void RefreshChart()
        {
            if (this.WindowState == FormWindowState.Minimized)
            {
                // Discard all accumulated data so restore is instant
                lock (_dataLock)
                {
                    if (_times.Count > 0)
                    {
                        _times.Clear();
                        _rtts.Clear();
                        _lastSetXMin = _lastSetXMax = 0;
                        _autoScroll = true;
                        _chartDirty = false;
                    }
                }
                return;
            }

            var plt = formsPlot1.Plot;
            var limits = plt.GetAxisLimits();
            double xMin, xMax;
            double[] xs, ys;
            int width = Math.Max(1, formsPlot1.ClientSize.Width);
            lock (_dataLock)
            {
                if (_times.Count == 0) return;
                bool moved = _lastSetXMax > _lastSetXMin &&
                    (Math.Abs(limits.XMin - _lastSetXMin) > 1e-8 ||
                     Math.Abs(limits.XMax - _lastSetXMax) > 1e-8);
                if (!_chartDirty && !moved && !_viewportRequested && width == _lastPlotWidth) return;
                if (moved && !_viewportRequested) _autoScroll = false;

                xMax = _autoScroll ? _elapsedSeconds + AutoScrollMarginSec : limits.XMax;
                xMin = _autoScroll ? Math.Max(0, xMax - DisplayWindowSeconds) : limits.XMin;
                if (_fitAll)
                {
                    xMin = _times[0];
                    xMax = Math.Max(xMin + 0.001, _elapsedSeconds);
                }

                (xs, ys) = ChartViewport.Sample(_times, _rtts, xMin, xMax, width);
                _chartDirty = false;
                _viewportRequested = _fitAll = false;
                _lastPlotWidth = width;
            }

            plt.Clear();
            DrawThresholdLines();
            var scatter = xs.Length == 0 ? null : plt.AddScatter(xs, ys, Color.Cyan, lineWidth: 1, markerSize: 0);
            if (scatter != null) scatter.MarkerShape = ScottPlot.MarkerShape.filledCircle;

            double yMin = double.MaxValue, yMax = double.MinValue;
            bool hasVisible = false;
            int visibleCount = 0;
            for (int i = 0; i < xs.Length; i++)
            {
                if (xs[i] >= xMin - 0.5 && xs[i] <= xMax + 0.5)
                {
                    if (ys[i] < yMin) yMin = ys[i];
                    if (ys[i] > yMax) yMax = ys[i];
                    hasVisible = true;
                    visibleCount++;
                }
            }
            if (scatter != null) scatter.MarkerSize = visibleCount <= 200 ? 3 : 0;
            if (!hasVisible) { yMin = 0; yMax = 100; }
            else
            {
                double margin = Math.Max((yMax - yMin) * 0.12, 2);
                yMin = Math.Max(0, yMin - margin);
                yMax += margin;
            }

            plt.SetAxisLimits(xMin, xMax, yMin, yMax);
            _lastSetXMin = xMin;
            _lastSetXMax = xMax;
            formsPlot1.Refresh();
        }

        public void Shutdown()
        {
            _allowClose = true;
            try { this.Close(); } catch { }
        }

        private const int CS_NOCLOSE = 0x200;

        protected override System.Windows.Forms.CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= CS_NOCLOSE;
                return cp;
            }
        }
    }
}
