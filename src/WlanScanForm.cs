using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Forms.DataVisualization.Charting;
using HotspotKey = System.ValueTuple<System.ValueTuple<string, string, int>, uint>;
using WlanConnection = System.ValueTuple<System.ValueTuple<string, string, int>, int>;

namespace NetInfoCheckerX
{
    public partial class WlanScanForm : Form
    {
        private List<WlanHotspot> hotspots = new List<WlanHotspot>();
        private Task<IPv4ScanVendorDatabase> vendorLoad;
        private bool showingPreview;
        private readonly Dictionary<HotspotKey, WlanHotspot> retained = new Dictionary<HotspotKey, WlanHotspot>();
        private readonly Dictionary<HotspotKey, WlanDetailForm> detailWindows = new Dictionary<HotspotKey, WlanDetailForm>();
        private readonly System.Diagnostics.Stopwatch scanInterval = new System.Diagnostics.Stopwatch();
        private string baseTitle;
        private DateTime? lastScan;
        private bool scanTimedOut;
        private bool scanFailed;
        private int scanGeneration;
        private bool busy;
        private bool adapterChangePending;
        private RadioButton[] rangeButtons;
        private (int Min, int Max)[] plotRanges;
        private object hoverTarget;
        private Control hoverOwner;
        private string hoverText;
        private HotspotKey? highlightedHotspot;
        private Image loadedAvatar;
        private readonly ContextMenuStrip gridCopyMenu;
        private readonly ToolStripItem copyCellItem, copyRowItem;
        private readonly DataGridViewColumn[] fitContentColumns;
        private float accessColumnScale = 1F;
        private readonly Timer connectionTimer;
        private HashSet<WlanConnection> connections = new HashSet<WlanConnection>();
        private HashSet<HotspotKey> connectedHotspots = new HashSet<HotspotKey>();
        private Font connectedRowFont;
        private bool checkingConnection;
        private DataGridViewRow accessSpacerRow;
        private bool updatingAccess, fitQueued;
        private bool spacerColumnMoveQueued;
        private bool loadingSettings;
        private string channelTableBand;
        private readonly (double Min, double Max)[] channelColorRanges = new (double, double)[4];
        private readonly CheckBox[] channelColorChoices;
        private bool updatingChannelColors;
        private const string IniSection = "WlanScanSettings";
        private static string IniPath => Path.Combine(Application.StartupPath, "NetInfoCheckerX.ini");

        [DllImport("user32.dll")]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        public static extern bool SendMessage(IntPtr hwnd, int wMsg, int wParam, int lParam);

        private const int WM_SYSCOMMAND = 0x0112;
        private const int SC_MOVE = 0xF010;
        private const int HTCAPTION = 0x0002;
        private const int WM_SETREDRAW = 0x000B;

        private void MyMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(this.Handle, WM_SYSCOMMAND, SC_MOVE + HTCAPTION, 0);
            }
        }
        public WlanScanForm()
        {
            InitializeComponent();
            channelColorChoices = new[] { colorCoverageCount, colorPrimaryCount, colorStationCount, colorUtilization, colorStrongestSignal };
            foreach (var choice in channelColorChoices) choice.CheckedChanged += ChannelColorChanged;
            colorAllChannels.Click += ToggleAllChannelColors;
            connectionTimer = new Timer(components) { Interval = 2000 };
            connectionTimer.Tick += RefreshConnections;
            rangeButtons = new[] { range1, range2, range3, range4 };
            fitContentColumns = new[] { signal, ssid, mac, band, channel, streams, width, uptime };
            access.Scroll += (_, args) =>
            {
                if (args.ScrollOrientation == ScrollOrientation.VerticalScroll) QueueFitAccessColumns();
            };
            access.SizeChanged += (_, args) => QueueFitAccessColumns();
            access.VisibleChanged += (_, args) => QueueFitAccessColumns();
            access.Sorted += (_, args) => MoveAccessSpacerToBottom();
            access.ColumnDisplayIndexChanged += (_, args) => QueueAccessSpacerToRight();
            gridCopyMenu = new ContextMenuStrip(components);
            copyCellItem = gridCopyMenu.Items.Add("复制单元格", null, CopyGridText);
            copyRowItem = gridCopyMenu.Items.Add("复制热点", null, CopyGridText);
            access.CellMouseUp += CopyGridOnRightClick;
            channels.CellMouseUp += CopyGridOnRightClick;
            access.CellMouseDoubleClick += AccessDoubleClick;
            AddAccessSpacerRow();
            access.Sort(signal, System.ComponentModel.ListSortDirection.Descending);
        }

        internal static Image CopyMainAvatar(PictureBox target)
        {
            var main = Application.OpenForms.OfType<Form1>().FirstOrDefault();
            // Same main-window avatar source used by ConnectionTest.
            return main != null && main.TryCopyMainPictureTo(target) ? target.Image : null;
        }

        private void HoverTimerTick(object sender, EventArgs e)
        {
            hoverTimer.Stop();
            if (hoverOwner == null) return;
            Point p = hoverOwner.PointToClient(System.Windows.Forms.Cursor.Position);
            toolTip1.Show(hoverText, hoverOwner, p.X + 12, p.Y + 18, toolTip1.AutoPopDelay);
        }

        private void HideHover(object sender, EventArgs e) => ClearHover();
        private void PlotSizeChanged(object sender, EventArgs e)
        {
            if (plotRanges != null) SizePlot();
        }

        private void RangePanelSizeChanged(object sender, EventArgs e)
        {
            if (plotRanges != null) CenterRangePanel();
        }

        private void CenterRangePanel()
        {
            ranges.Left = Math.Max(0, (plotPage.ClientSize.Width - ranges.Width) / 2);
        }

        private void SelectedPageChanged(object sender, EventArgs e)
        {
            if (plotRanges == null) return;
            if (tabs.SelectedTab != plotPage && highlightedHotspot.HasValue)
            {
                highlightedHotspot = null;
                DrawPlot();
            }
            if (tabs.SelectedTab == accessPage) { hotspotView.Checked = true; bands.Enabled = false; }
            else if (tabs.SelectedTab == channelPage) { channelView.Checked = true; bands.Enabled = true; }
            else if (tabs.SelectedTab == plotPage) { frequencyView.Checked = true; bands.Enabled = true; }
            else { settingsView.Checked = true; bands.Enabled = false; }
            DrawAnalysis();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (DesignMode || System.ComponentModel.LicenseManager.UsageMode == System.ComponentModel.LicenseUsageMode.Designtime) return;
            baseTitle = Text;
            loadedAvatar = CopyMainAvatar(avatar);
            hoverTimer.Interval = Math.Max(1, toolTip1.InitialDelay);
            scan.Enabled = false;
            LoadSettings();
            RetentionChanged(this, EventArgs.Empty);
            // Keep ordinary selectable pages in the Visual Studio designer.
            tabs.Appearance = TabAppearance.FlatButtons;
            tabs.SizeMode = TabSizeMode.Fixed;
            tabs.ItemSize = new Size(0, 1);
            tabs.TabStop = false;
            ApplyTheme();
            SizeGrids();
            AutoChanged(this, EventArgs.Empty);
            connectionTimer.Start();
            RefreshConnections(this, EventArgs.Empty);
            CloudControl.UsedTimesCounter("WLANScan");
        }

        private void LoadSettings()
        {
            var read = IniFileHelper.ReadSnapshot(IniPath, 128);
            int ReadInt(string key, int fallback) =>
                int.TryParse(read(IniSection, key, ""), out int value) ? value : fallback;
            bool ReadBool(string key, bool fallback) =>
                bool.TryParse(read(IniSection, key, ""), out bool value) ? value : fallback;
            int ReadNumber(NumericUpDown input) =>
                Math.Max((int)input.Minimum, Math.Min((int)input.Maximum, ReadInt(input.Name, (int)input.Value)));

            loadingSettings = true;
            autoScan.Checked = ReadBool("AutoScan", autoScan.Checked);
            removeOld.Checked = ReadBool("RemoveOld", removeOld.Checked);
            seconds.Value = ReadNumber(seconds);
            timeoutSeconds.Value = ReadNumber(timeoutSeconds);
            expirySeconds.Value = ReadNumber(expirySeconds);
            filterCached.Checked = ReadBool(filterCached.Name, filterCached.Checked);
            cacheAgeSeconds.Value = ReadNumber(cacheAgeSeconds);
            cacheAgeSeconds.Enabled = filterCached.Checked;
            int lower = ReadNumber(axisMin), upper = ReadNumber(axisMax);
            if (upper - lower >= 20)
            {
                axisMin.Value = lower;
                axisMax.Value = upper;
            }
            foreach (var choice in channelColorChoices) choice.Checked = ReadBool(choice.Name, true);
            loadingSettings = false;
            ChannelColorChanged(this, EventArgs.Empty);

            int bandIndex = ReadInt("Band", 0);
            bands.SelectedIndex = bandIndex >= 0 && bandIndex < bands.Items.Count ? bandIndex : 0;

            var location = new Point(ReadInt("X", Left), ReadInt("Y", Top));
            int savedWidth = ReadInt("Width", 0), savedHeight = ReadInt("Height", 0);
            bool hasSavedBounds = savedWidth > 0 && savedHeight > 0;
            Rectangle workArea = (hasSavedBounds ? Screen.FromPoint(location) : Screen.FromControl(this)).WorkingArea;
            MinimumSize = new Size(Math.Min(Width, workArea.Width), Math.Min(Height, workArea.Height));
            if (!hasSavedBounds) return;

            int width = Math.Max(MinimumSize.Width, Math.Min(workArea.Width, savedWidth));
            int height = Math.Max(MinimumSize.Height, Math.Min(workArea.Height, savedHeight));
            StartPosition = FormStartPosition.Manual;
            SetBounds(Math.Max(workArea.Left, Math.Min(location.X, workArea.Right - width)),
                Math.Max(workArea.Top, Math.Min(location.Y, workArea.Bottom - height)), width, height);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel || baseTitle == null) return;
            Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            var values = new Dictionary<string, string>
            {
                ["X"] = bounds.X.ToString(),
                ["Y"] = bounds.Y.ToString(),
                ["Width"] = bounds.Width.ToString(),
                ["Height"] = bounds.Height.ToString(),
                ["Band"] = bands.SelectedIndex.ToString(),
                ["AutoScan"] = autoScan.Checked.ToString(),
                ["RemoveOld"] = removeOld.Checked.ToString(),
                [filterCached.Name] = filterCached.Checked.ToString(),
            };
            foreach (var input in new[] { seconds, timeoutSeconds, expirySeconds, cacheAgeSeconds, axisMin, axisMax })
                values[input.Name] = ((int)input.Value).ToString();
            foreach (var choice in channelColorChoices) values[choice.Name] = choice.Checked.ToString();
            IniFileHelper.WriteValues(IniSection, IniPath, values);
        }

        private void ToggleAllChannelColors(object sender, EventArgs e)
        {
            bool enabled = colorAllChannels.CheckState != CheckState.Checked;
            updatingChannelColors = true;
            foreach (var choice in channelColorChoices) choice.Checked = enabled;
            updatingChannelColors = false;
            ChannelColorChanged(sender, e);
        }

        private void ChannelColorChanged(object sender, EventArgs e)
        {
            if (loadingSettings || updatingChannelColors) return;
            int enabled = channelColorChoices.Count(choice => choice.Checked);
            colorAllChannels.CheckState = enabled == 0 ? CheckState.Unchecked :
                enabled == channelColorChoices.Length ? CheckState.Checked : CheckState.Indeterminate;
            channels.Invalidate();
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            ApplyTheme();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            connectionTimer.Stop();
            foreach (var detail in detailWindows.Values.ToArray()) detail.Close();
            base.OnFormClosed(e);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            BeginInvoke(new Action(SizeGrids));
        }

        private void SizeSettings(float scale)
        {
            // Reapply the 96-DPI layout from logical units after WinForms scales nested panels.
            int Px(int value) => (int)Math.Round(value * scale, MidpointRounding.AwayFromZero);
            options.SuspendLayout();
            try
            {
                options.Padding = new Padding(Px(10));
                foreach (Control row in options.Controls) row.Margin = new Padding(Px(3));
                foreach (TableLayoutPanel row in new[] { intervalRow, expiryRow, cacheFilterRow, axisRow })
                {
                    row.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                    foreach (Control item in row.Controls)
                    {
                        int column = row.GetColumn(item);
                        item.Margin = new Padding(Px(column == 0 ? 6 : 4), Px(2),
                            Px(column == row.ColumnCount - 1 ? 3 : 5), Px(2));
                    }
                }
                seconds.Width = Px(75);
                timeoutSeconds.Width = Px(70);
                expirySeconds.Width = cacheAgeSeconds.Width = Px(65);
                axisMin.Width = axisMax.Width = Px(62);
                channelColorTitle.Margin = new Padding(Px(6), Px(6), Px(3), Px(2));
                foreach (Control item in channelColorRow.Controls) item.Margin = new Padding(Px(3));
            }
            finally { options.ResumeLayout(true); }
        }

        private void SizeGrids()
        {
            SizeSettings(DpiHelper.GetScale(this));
            var horizontalView = CaptureAccessHorizontalView();
            float scale = DpiHelper.GetScale(access);
            float columnScaleChange = scale / accessColumnScale;
            accessColumnScale = scale;

            foreach (var grid in new[] { access, channels })
            {
                int margin = Math.Max(2, (int)Math.Ceiling(3 * grid.DeviceDpi / 96.0));
                grid.AllowUserToResizeRows = false;
                grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
                grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
                using (Graphics g = grid.CreateGraphics())
                {
                    Font header = grid.ColumnHeadersDefaultCellStyle.Font ?? grid.Font;
                    int height = (int)Math.Ceiling(header.GetHeight(g)) + 3 * margin;
                    grid.ColumnHeadersHeight = height;
                    foreach (DataGridViewColumn col in grid.Columns)
                    {
                        int previousWidth = col.Width;
                        int textWidth = TextRenderer.MeasureText(g, col.HeaderText, header).Width;
                        col.MinimumWidth = grid == access ? Math.Min(textWidth + 2 * margin, 24 * grid.DeviceDpi / 96)
                            : textWidth + 7 * margin;
                        // WinForms columns use pixel widths. Scale the existing width once per DPI change.
                        if (grid == access && columnScaleChange != 1F && !fitContentColumns.Contains(col))
                        {
                            int scaledWidth = (int)Math.Round(previousWidth * columnScaleChange, MidpointRounding.AwayFromZero);
                            col.Width = Math.Max(col.MinimumWidth, Math.Min(65536, scaledWidth));
                        }
                    }
                    int rowHeight = (int)Math.Ceiling(grid.Font.GetHeight(g)) + 2 * margin;
                    grid.RowTemplate.Height = rowHeight;
                    foreach (DataGridViewRow row in grid.Rows) row.Height = rowHeight;
                }
            }
            FitAccessColumns(preserveHorizontalView: false);
            RestoreAccessHorizontalView((horizontalView.Column, (int)Math.Round(horizontalView.HiddenWidth * columnScaleChange),
                (int)Math.Round(horizontalView.Offset * columnScaleChange)));
        }

        private void ApplyTheme()
        {
            bool light = Global.isThemelight;
            Color accent = light ? Global.Yumeyo : Global.Yumeyo2;
            Color text = light ? Global.colorBlack : Global.colorWhite;
            Color surface = light ? SystemColors.Window : Color.FromArgb(32, 32, 32);
            Color header = light ? SystemColors.Control : Color.FromArgb(45, 45, 48);
            Color line = light ? Color.LightGray : Color.DimGray;
            BackColor = light ? Global.themeLight : Global.themeBlack;
            ForeColor = text;
            lblVersion.ForeColor = accent;
            foreach (TabPage page in tabs.TabPages)
            {
                page.BackColor = BackColor;
                page.ForeColor = text;
            }
            foreach (Control input in new Control[] { adapters, bands, seconds, timeoutSeconds, expirySeconds, cacheAgeSeconds, axisMin, axisMax })
            {
                input.BackColor = surface;
                input.ForeColor = text;
            }
            foreach (var button in new[] { scan, refresh }) ApplyActionButtonTheme(button, light);
            foreach (var button in rangeButtons)
            {
                button.ForeColor = text;
                button.BackColor = surface;
                button.FlatAppearance.BorderColor = line;
                button.FlatAppearance.MouseOverBackColor = light ? SystemColors.ControlLight : accent;
                button.FlatAppearance.CheckedBackColor = accent;
                if (button.Checked)
                    button.ForeColor = accent.GetBrightness() > 0.52 ? Color.Black : Color.White;
            }
            adapters.FlatStyle = bands.FlatStyle = light ? FlatStyle.Standard : FlatStyle.Flat;
            foreach (var grid in new[] { access, channels })
            {
                grid.EnableHeadersVisualStyles = false;
                grid.BackgroundColor = grid.DefaultCellStyle.BackColor = surface;
                grid.GridColor = line;
                grid.DefaultCellStyle.ForeColor = text;
                grid.DefaultCellStyle.SelectionBackColor = accent;
                grid.DefaultCellStyle.SelectionForeColor = accent.R * 299 + accent.G * 587 + accent.B * 114 >= 150000 ? Color.Black : Color.White;
                grid.ColumnHeadersDefaultCellStyle.BackColor = grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = header;
                grid.ColumnHeadersDefaultCellStyle.ForeColor = grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = text;
            }
            channels.AlternatingRowsDefaultCellStyle.BackColor = light ? Color.FromArgb(223, 230, 242)
                : Color.FromArgb(53, 57, 67);
            var area = chart.ChartAreas[0];
            chart.BackColor = area.BackColor = surface;
            foreach (var axis in new[] { area.AxisX, area.AxisY })
            {
                axis.LabelStyle.ForeColor = axis.TitleForeColor = axis.LineColor = text;
                axis.MajorGrid.LineColor = axis.MajorTickMark.LineColor = line;
            }
            area.AxisX.MinorGrid.LineColor = light ? Color.FromArgb(233, 233, 233) : Color.FromArgb(62, 62, 62);
            foreach (var series in chart.Series) series.LabelForeColor = text;
        }

        internal static void ApplyActionButtonTheme(Button button, bool light)
        {
            button.ForeColor = light ? Color.Black : Color.White;
            button.BackColor = light ? SystemColors.Control : Color.FromArgb(60, 60, 60);
            button.FlatStyle = light ? FlatStyle.Standard : FlatStyle.Flat;
            button.UseVisualStyleBackColor = light;
            button.FlatAppearance.BorderColor = light ? SystemColors.ControlDark : Color.DimGray;
            button.FlatAppearance.MouseOverBackColor = light ? Color.Empty : Global.Yumeyo2;
        }

        private void ViewChanged(object sender, EventArgs e)
        {
            if (rangeButtons == null || !((RadioButton)sender).Checked || tabs.TabCount == 0) return;
            ClearHover();
            tabs.SelectedTab = hotspotView.Checked ? accessPage : channelView.Checked ? channelPage
                : frequencyView.Checked ? plotPage : settingsPage;
            ApplyTheme();
        }

        private void SetBusy(bool value)
        {
            busy = value;
            refresh.Enabled = adapters.Enabled = !value;
            scan.Text = value ? "扫描中…" : "扫描";
            scan.Enabled = !value && adapters.SelectedItem != null;
            if (!value) scanInterval.Restart();
            UpdateScanTitle();
        }

        private async void RefreshAdapters(object sender, EventArgs e)
        {
            if (busy) return;
            var previous = adapters.SelectedItem as WlanAdapter;
            SetBusy(true);
            status.Text = "正在读取无线网卡…";
            try
            {
                var items = await Task.Run(() => WlanScanner.Adapters());
                if (IsDisposed) return;
                adapters.Items.Clear();
                adapters.Items.AddRange(items.ToArray());
                if (items.Count > 0)
                    adapters.SelectedIndex = previous == null ? 0 : Math.Max(0, items.FindIndex(a => a.Id == previous.Id));
                if (items.Count == 0 || previous == null || previous.Id != ((WlanAdapter)adapters.SelectedItem).Id) ClearResults();
                scanFailed = items.Count == 0;
                scanTimedOut = false;
                status.Text = items.Count == 0 ? "未找到无线网卡。连接或启用网卡后可刷新。" : "就绪";
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                adapters.Items.Clear();
                ClearResults();
                status.Text = ex.Message;
                scanFailed = true;
                scanTimedOut = false;
            }
            finally { if (!IsDisposed) SetBusy(false); }
            if (!IsDisposed && adapters.SelectedItem != null) ScanSelected(this, EventArgs.Empty);
        }

        private void ClearResults()
        {
            highlightedHotspot = null;
            showingPreview = false;
            retained.Clear();
            hotspots.Clear();
            connectedHotspots.Clear();
            access.Rows.Clear();
            AddAccessSpacerRow();
            if (access.SortedColumn == null) access.Sort(signal, System.ComponentModel.ListSortDirection.Descending);
            DrawAnalysis();
        }

        private void AdapterChanged(object sender, EventArgs e)
        {
            var adapter = adapters.SelectedItem as WlanAdapter;
            toolTip1.SetToolTip(adapters, adapter?.ToString() ?? "选择用于扫描的无线网卡。");
            if (busy || plotRanges == null) return;
            if (adapters.DroppedDown)
            {
                adapterChangePending = true;
                return;
            }
            adapterChangePending = false;
            ClearResults();
            ScanSelected(sender, e);
        }

        private void AdapterDropDownClosed(object sender, EventArgs e)
        {
            if (adapterChangePending) AdapterChanged(sender, e);
        }

        private void AutoChanged(object sender, EventArgs e)
        {
            if (baseTitle == null || loadingSettings) return;
            scanInterval.Restart();
            timer.Enabled = autoScan.Checked;
            UpdateScanTitle();
        }

        private void ScanTimerTick(object sender, EventArgs e)
        {
            if (!busy && !adapters.DroppedDown && adapters.SelectedItem != null &&
                scanInterval.ElapsedMilliseconds >= (long)seconds.Value * 1000)
                ScanSelected(sender, e);
            else
                UpdateScanTitle();
        }

        private void UpdateScanTitle()
        {
            if (baseTitle == null) return;
            string title = baseTitle;
            bool hasResult = scanFailed || scanTimedOut || lastScan.HasValue;
            if (scanFailed) title += " | 扫描失败";
            else if (hasResult) title += " | 已刷新(" + (scanTimedOut ? "超时" : lastScan.Value.ToLocalTime().ToString("HH:mm:ss")) + ")";
            if (busy) title += hasResult ? " 扫描中" : " | 扫描中";
            else if (autoScan.Checked && adapters.SelectedItem != null)
            {
                int remaining = Math.Max(0, (int)Math.Ceiling((double)seconds.Value - scanInterval.Elapsed.TotalSeconds));
                title += (scanTimedOut ? ", " : hasResult ? " " : " | ") + (adapters.DroppedDown && remaining == 0
                    ? "扫描已暂缓" : "下次扫描(" + remaining + "s)");
            }
            if (showingPreview) title += " (缓存)";
            if (Text != title) Text = title;
        }

        private void RetentionChanged(object sender, EventArgs e)
        {
            if (loadingSettings) return;
            expirySeconds.Enabled = removeOld.Checked;
            expiryTimer.Enabled = removeOld.Checked && expirySeconds.Value > 0 && IsHandleCreated;
            ExpiryTick(sender, e);
        }

        private void ExpiryTick(object sender, EventArgs e)
        {
            if (expirySeconds.Value > 0 && RemoveExpired()) RenderAccess();
        }

        private bool RemoveExpired()
        {
            if (!removeOld.Checked) return false;
            if (expirySeconds.Value == 0)
            {
                bool hadRetained = retained.Count != 0;
                retained.Clear();
                return hadRetained;
            }
            DateTime cutoff = DateTime.UtcNow.AddSeconds(-(double)expirySeconds.Value);
            var expired = retained.Where(pair => pair.Value.LastSeen <= cutoff).Select(pair => pair.Key).ToArray();
            foreach (var key in expired) retained.Remove(key);
            return expired.Length > 0;
        }

        private void ColorMetric(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (sender == channels)
            {
                ColorChannelMetric(e);
                return;
            }
            bool connected = e.RowIndex >= 0 && access.Rows[e.RowIndex].Tag is WlanHotspot hotspot &&
                connectedHotspots.Contains(hotspot.Key);
            if (connected)
            {
                if (connectedRowFont == null) connectedRowFont = new Font(access.Font, access.Font.Style | FontStyle.Bold);
                e.CellStyle.Font = connectedRowFont;
            }
            if (e.ColumnIndex != signal.Index || !(e.Value is int value)) return;
            ApplyMetricColor(e.CellStyle, (value + 90.0) / 45);
            if (connected)
            {
                e.Value = value + "※";
                e.FormattingApplied = true;
            }
        }

        private void ColorChannelMetric(DataGridViewCellFormattingEventArgs e)
        {
            int choiceIndex = e.ColumnIndex - coverageCount.Index;
            if (e.Value == null || choiceIndex < 0 || choiceIndex >= channelColorChoices.Length ||
                !channelColorChoices[choiceIndex].Checked) return;
            double fraction;
            if (e.ColumnIndex == coverageCount.Index) fraction = 1 - (int)e.Value / 8.0;
            else
            {
                int index = e.ColumnIndex - primaryCount.Index;
                var (min, max) = channelColorRanges[index];
                if (max <= min) (min, max) = ChannelColorFallbacks[index];
                fraction = (max - Convert.ToDouble(e.Value)) / (max - min);
            }
            ApplyMetricColor(e.CellStyle, fraction);
        }

        private static void ApplyMetricColor(DataGridViewCellStyle style, double fraction)
        {
            double position = Math.Max(0, Math.Min(1, fraction)) * 3;
            Color[] colors = MetricColors;
            int segment = Math.Min(2, (int)position);
            Color start = colors[segment], end = colors[segment + 1];
            double mix = position - segment;
            style.BackColor = Color.FromArgb((int)(start.R + (end.R - start.R) * mix),
                (int)(start.G + (end.G - start.G) * mix), (int)(start.B + (end.B - start.B) * mix));
            style.ForeColor = Color.Black;
        }

        private async void RefreshConnections(object sender, EventArgs e)
        {
            if (checkingConnection) return;
            checkingConnection = true;
            try
            {
                var current = await Task.Run(WlanScanner.Connections);
                if (IsDisposed || connections.SetEquals(current)) return;
                connections = current;
                var matched = MatchConnections(hotspots.Concat(retained.Values));
                if (connectedHotspots.SetEquals(matched)) return;
                connectedHotspots = matched;
                ClearHover();
                access.Invalidate();
                QueueFitAccessColumns();
            }
            finally { checkingConnection = false; }
        }

        private HashSet<HotspotKey> MatchConnections(IEnumerable<WlanHotspot> candidates)
        {
            var result = new HashSet<HotspotKey>();
            foreach (var connection in connections)
            {
                var (network, channelNumber) = connection;
                var matches = candidates.Where(ap => ap.Key.Network.Equals(network) &&
                    (channelNumber <= 0 || ap.Channel == channelNumber)).Take(2).ToArray();
                // A channel number may map to several bands. Only mark an unambiguous match.
                if (matches.Length == 1) result.Add(matches[0].Key);
            }
            return result;
        }

        private static readonly Color[] MetricColors = { Color.LightCoral, Color.SandyBrown, Color.Khaki, Color.MediumSeaGreen };
        private static readonly (double Min, double Max)[] ChannelColorFallbacks = { (0, 8), (0, 32), (0, 1), (-90, -45) };

        private void RenderAccess()
        {
            ClearHover();
            var horizontalView = CaptureAccessHorizontalView();
            int firstIndex = access.FirstDisplayedScrollingRowIndex;
            if (access.Rows.Count == 1 && accessSpacerRow?.Index == 0) firstIndex = -1;
            var firstRow = firstIndex >= 0 ? access.Rows[firstIndex] : null;
            var current = access.CurrentCell;
            var selected = access.SelectedRows.Cast<DataGridViewRow>().ToArray();
            DataGridViewColumn sortColumn = access.SortedColumn;
            var direction = access.SortOrder == SortOrder.Descending
                ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending;
            var all = hotspots.Concat(retained.Values.OrderByDescending(ap => ap.LastSeen)).ToArray();
            connectedHotspots = MatchConnections(all);
            var live = new HashSet<HotspotKey>(all.Select(hotspot => hotspot.Key));
            var rows = new Dictionary<HotspotKey, DataGridViewRow>();
            bool sortChanged = false;
            bool redraw = access.IsHandleCreated && access.Visible;
            updatingAccess = true;
            access.SuspendLayout();
            if (redraw) SendMessage(access.Handle, WM_SETREDRAW, 0, 0);
            try
            {
                lastSeen.Visible = retained.Count > 0;
                for (int i = access.Rows.Count - 1; i >= 0; i--)
                {
                    var row = access.Rows[i];
                    if (row == accessSpacerRow) continue;
                    if (row.Tag is WlanHotspot previous && live.Contains(previous.Key))
                        rows.Add(previous.Key, row);
                    else
                    {
                        access.Rows.RemoveAt(i);
                    }
                }
                for (int i = 0; i < all.Length; i++)
                {
                    var hotspot = all[i];
                    string seen = hotspot.LastSeen == default(DateTime) ? "" :
                        hotspot.LastSeen.ToLocalTime().ToString("MM-dd HH:mm:ss") + (retained.ContainsKey(hotspot.Key) ? "（历史）" : "");
                    if (rows.TryGetValue(hotspot.Key, out var row) &&
                        ReferenceEquals(row.Tag, hotspot) && Equals(row.Cells[lastSeen.Index].Value, seen)) continue;

                    object[] values = GetHotspotRowValues(hotspot, seen);
                    if (row == null)
                    {
                        int index = accessSpacerRow?.Index ?? -1;
                        if (index < 0) index = access.Rows.Add(values);
                        else access.Rows.Insert(index, values);
                        row = access.Rows[index];
                        sortChanged = true;
                    }
                    else
                    {
                        for (int col = 0; col < values.Length; col++)
                        {
                            var cell = row.Cells[col];
                            if (Equals(cell.Value, values[col])) continue;
                            cell.Value = values[col];
                            sortChanged |= col == sortColumn?.Index;
                        }
                    }
                    row.Tag = hotspot;
                }

                if (sortColumn != null && sortColumn.Visible)
                {
                    if (sortChanged) access.Sort(sortColumn, direction);
                }
                else
                {
                    access.Sort(signal, System.ComponentModel.ListSortDirection.Descending);
                }
                if (accessSpacerRow?.DataGridView != access) AddAccessSpacerRow();

                if (current?.OwningRow == accessSpacerRow && all.Length > 0 && firstIndex < 0)
                    access.CurrentCell = access.Rows[0].Cells[signal.Index];
                else if (current?.OwningRow?.DataGridView == access && current.Visible && access.CurrentCell != current)
                    access.CurrentCell = current;
                foreach (var row in selected)
                    if (row != accessSpacerRow && row.DataGridView == access) row.Selected = true;
                if (firstIndex >= 0 && access.Rows.Count > 0)
                {
                    int index = firstRow.DataGridView == access ? firstRow.Index : Math.Min(firstIndex, access.Rows.Count - 1);
                    if (index != access.FirstDisplayedScrollingRowIndex) access.FirstDisplayedScrollingRowIndex = index;
                }
                FitAccessColumns(preserveHorizontalView: false);
            }
            finally
            {
                access.ResumeLayout(true);
                RestoreAccessHorizontalView(horizontalView);
                if (redraw)
                {
                    SendMessage(access.Handle, WM_SETREDRAW, 1, 0);
                    access.Invalidate();
                }
                updatingAccess = false;
            }
        }

        private void MoveAccessSpacerToBottom()
        {
            if (accessSpacerRow?.DataGridView != access || accessSpacerRow.Index == access.Rows.Count - 1) return;
            access.Rows.Remove(accessSpacerRow);
            AddAccessSpacerRow();
        }

        private void AddAccessSpacerRow() => accessSpacerRow = access.Rows[access.Rows.Add()];

        private void QueueAccessSpacerToRight()
        {
            if (spacerColumnMoveQueued || !IsHandleCreated || accessSpacer.DisplayIndex == access.ColumnCount - 1) return;
            spacerColumnMoveQueued = true;
            BeginInvoke(new Action(() =>
            {
                spacerColumnMoveQueued = false;
                if (!IsDisposed) accessSpacer.DisplayIndex = access.ColumnCount - 1;
            }));
        }

        private object[] GetHotspotRowValues(WlanHotspot hotspot, string seen)
        {
            var values = new object[access.ColumnCount];
            values[signal.Index] = hotspot.Signal;
            values[ssid.Index] = hotspot.Ssid;
            values[mac.Index] = hotspot.Mac;
            values[vendor.Index] = hotspot.Vendor;
            values[band.Index] = hotspot.Band;
            values[width.Index] = hotspot.WidthDetails();
            values[channel.Index] = hotspot.ChannelLabel;
            values[modes.Index] = hotspot.Standards;
            values[streams.Index] = hotspot.Streams;
            values[security.Index] = hotspot.Security;
            values[country.Index] = hotspot.Country;
            values[uptime.Index] = hotspot.Uptime;
            values[stationCount.Index] = hotspot.StationCount;
            values[channelUtilization.Index] = hotspot.ChannelUtilization;
            values[quality.Index] = hotspot.LinkQuality / 100.0;
            values[txPower.Index] = hotspot.ReportedTxPower;
            values[bssMode.Index] = hotspot.Mode;
            values[deviceName.Index] = hotspot.DeviceName;
            values[device.Index] = hotspot.Device;
            values[minimumRate.Index] = hotspot.MinimumRateDetails();
            values[roaming.Index] = hotspot.Roaming;
            values[beaconInterval.Index] = hotspot.BeaconIntervalMs;
            values[dtimPeriod.Index] = hotspot.DtimPeriod;
            values[lastSeen.Index] = seen;
            values[shortGi.Index] = hotspot.ShortGuardIntervals;
            values[mcsNss.Index] = hotspot.McsSummary;
            values[ldpc.Index] = hotspot.Ldpc;
            return values;
        }

        private void CopyGridOnRightClick(object sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var grid = (DataGridView)sender;
            if (grid == access && (access.Rows[e.RowIndex] == accessSpacerRow || e.ColumnIndex == accessSpacer.Index)) return;
            if (grid == channels && grid[frequency.Index, e.RowIndex].Value == null) return;
            var cell = grid[e.ColumnIndex, e.RowIndex];
            ClearHover();
            grid.ClearSelection();
            grid.CurrentCell = cell;
            cell.OwningRow.Selected = true;

            copyRowItem.Tag = string.Join("\t", cell.OwningRow.Cells.Cast<DataGridViewCell>()
                .Where(c => c.Visible && c.OwningColumn != accessSpacer)
                .OrderBy(c => c.OwningColumn.DisplayIndex)
                .Select(GridCopyValue));
            string value = GridCopyValue(cell);
            copyCellItem.Tag = value;
            copyCellItem.Enabled = !string.IsNullOrEmpty(value);
            copyRowItem.Text = grid == channels ? "复制信道" : "复制热点";
            gridCopyMenu.Show(grid, grid.PointToClient(System.Windows.Forms.Cursor.Position));
        }

        private void CopyGridText(object sender, EventArgs e) =>
            ClipboardHelper.TrySetText(((ToolStripItem)sender).Tag as string);

        private string GridCopyValue(DataGridViewCell cell) =>
            Convert.ToString(cell.OwningColumn == signal ? cell.Value : cell.FormattedValue);

        private void AccessDoubleClick(object sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || e.RowIndex < 0 || e.ColumnIndex == accessSpacer.Index ||
                !(access.Rows[e.RowIndex].Tag is WlanHotspot hotspot)) return;
            ClearHover();
            if (!detailWindows.TryGetValue(hotspot.Key, out WlanDetailForm detail))
            {
                detail = new WlanDetailForm(hotspot, !retained.ContainsKey(hotspot.Key), oui =>
                    vendorLoad?.Status == TaskStatus.RanToCompletion ? vendorLoad.Result.LookupOui(oui) : null);
                detailWindows.Add(hotspot.Key, detail);
                detail.FormClosed += DetailClosed;
                detail.Show(this);
                return;
            }
            else
            {
                detail.UpdateReading(hotspot, !retained.ContainsKey(hotspot.Key));
            }

            if (detail.WindowState == FormWindowState.Minimized) detail.WindowState = FormWindowState.Normal;
            detail.Activate();
        }

        private void DetailClosed(object sender, FormClosedEventArgs e)
        {
            detailWindows.Remove(((WlanDetailForm)sender).HotspotKey);
        }

        private void AccessSortCompare(object sender, DataGridViewSortCompareEventArgs e)
        {
            var first = (WlanHotspot)access.Rows[e.RowIndex1].Tag;
            var second = (WlanHotspot)access.Rows[e.RowIndex2].Tag;
            if (first == null || second == null) return;

            if (e.Column == channel) e.SortResult = first.Channel.CompareTo(second.Channel);
            else if (e.Column == width)
                e.SortResult = (first.SegmentWidth * (first.SecondCenter > 0 ? 2 : 1))
                    .CompareTo(second.SegmentWidth * (second.SecondCenter > 0 ? 2 : 1));
            else if (e.Column == minimumRate)
            {
                e.SortResult = Nullable.Compare(first.MinimumBasicRate ?? first.MinimumSupportedRate,
                    second.MinimumBasicRate ?? second.MinimumSupportedRate);
                if (e.SortResult == 0) e.SortResult = Nullable.Compare(first.MinimumSupportedRate, second.MinimumSupportedRate);
            }
            else if (e.Column == uptime) e.SortResult = first.UptimeMinutes.CompareTo(second.UptimeMinutes);
            else if (e.Column == lastSeen) e.SortResult = first.LastSeen.CompareTo(second.LastSeen);
            else return;

            if (e.SortResult == 0) e.SortResult = first.Key.CompareTo(second.Key);
            e.Handled = true;
        }

        private void QueueFitAccessColumns()
        {
            if (updatingAccess || fitQueued || !IsHandleCreated || !access.Visible) return;
            fitQueued = true;
            BeginInvoke(new Action(() =>
            {
                fitQueued = false;
                if (!IsDisposed && access.Visible) FitAccessColumns();
            }));
        }

        private void FitAccessColumns(bool preserveHorizontalView = true)
        {
            if (!access.Visible) return;
            var horizontalView = preserveHorizontalView ? CaptureAccessHorizontalView() : default;
            // Preferred width already includes the text. Add only the extra padding needed above 100%.
            int extraPadding = Math.Max(0, (int)Math.Ceiling(6 * (accessColumnScale - 1F)));
            foreach (var column in fitContentColumns)
            {
                var mode = column == uptime ? DataGridViewAutoSizeColumnMode.AllCells : DataGridViewAutoSizeColumnMode.DisplayedCells;
                int measured = Math.Min(65536, column.GetPreferredWidth(mode, true) + extraPadding);
                int preferred = Math.Max(column.MinimumWidth, measured);
                if (column.Width != preferred) column.Width = preferred;
            }
            if (preserveHorizontalView) RestoreAccessHorizontalView(horizontalView);
        }

        private (DataGridViewColumn Column, int HiddenWidth, int Offset) CaptureAccessHorizontalView()
        {
            int index = access.FirstDisplayedScrollingColumnIndex;
            return (index >= 0 ? access.Columns[index] : null, access.FirstDisplayedScrollingColumnHiddenWidth,
                access.HorizontalScrollingOffset);
        }

        private void RestoreAccessHorizontalView((DataGridViewColumn Column, int HiddenWidth, int Offset) view)
        {
            int offset = view.Offset;
            if (view.Column != null && view.Column.Visible && !view.Column.Frozen)
            {
                offset = Math.Min(view.HiddenWidth, view.Column.Width - 1);
                foreach (DataGridViewColumn column in access.Columns)
                    if (column.Visible && !column.Frozen && column.DisplayIndex < view.Column.DisplayIndex)
                        offset += column.Width;
            }
            if (access.HorizontalScrollingOffset != offset) access.HorizontalScrollingOffset = offset;
        }

        private void CacheFilterChanged(object sender, EventArgs e) => cacheAgeSeconds.Enabled = filterCached.Checked;
        private void BandChanged(object sender, EventArgs e)
        {
            if (rangeButtons == null) return;
            plotRanges = bands.SelectedIndex == 1 ? new[] { (36, 64), (100, 144), (149, 177) }
                : bands.SelectedIndex == 2 ? new[] { (1, 57), (61, 117), (121, 177), (181, 233) }
                : Array.Empty<(int, int)>();
            for (int i = 0; i < rangeButtons.Length; i++)
            {
                rangeButtons[i].Visible = i < plotRanges.Length;
                if (i < plotRanges.Length)
                    rangeButtons[i].Text = plotRanges[i].Min + "–" + plotRanges[i].Max;
            }
            ranges.Visible = plotRanges.Length > 0;
            range1.Checked = true;
            DrawAnalysis();
        }

        private void AxisChanged(object sender, EventArgs e)
        {
            if (loadingSettings) return;
            if (axisMax.Value - axisMin.Value < 20)
            {
                if (sender == axisMin)
                {
                    if (axisMax.Value - axisMin.Value < 20)
                        axisMin.Value = Math.Max(axisMin.Minimum, axisMax.Value - 20);
                }
                else
                {
                    if (axisMax.Value - axisMin.Value < 20)
                        axisMax.Value = Math.Min(axisMax.Maximum, axisMin.Value + 20);
                }
            }

            if (axisMin.Value >= axisMax.Value)
            {
                if (sender == axisMin) axisMin.Value = axisMax.Value - 20;
                else axisMax.Value = axisMin.Value + 20;
                return;
            }
            if (tabs.SelectedTab == plotPage) DrawPlot();
        }

        private void RangeChanged(object sender, EventArgs e)
        {
            if (plotRanges == null || tabs.SelectedTab != plotPage || !((RadioButton)sender).Checked) return;
            ApplyTheme();
            DrawPlot();
        }

        private void ClearHover()
        {
            hoverTimer.Stop();
            if (hoverOwner != null) toolTip1.Hide(hoverOwner);
            hoverOwner = null;
            hoverTarget = null;
        }

        private void QueueHover(Control owner, object target, string value)
        {
            if (ReferenceEquals(hoverTarget, target)) return;
            ClearHover();
            if (string.IsNullOrWhiteSpace(value)) return;
            hoverTarget = target;
            hoverOwner = owner;
            hoverText = value;
            hoverTimer.Start();
        }

        private void GridHover(object sender, DataGridViewCellEventArgs e)
        {
            var grid = (DataGridView)sender;
            if (e.ColumnIndex < 0) { ClearHover(); return; }
            var cell = e.RowIndex < 0 ? grid.Columns[e.ColumnIndex].HeaderCell : grid[e.ColumnIndex, e.RowIndex];
            if (ReferenceEquals(hoverTarget, cell)) return;
            string value = e.RowIndex < 0 ? grid.Columns[e.ColumnIndex].ToolTipText : cell.ToolTipText;
            if (grid == access && cell.OwningRow?.Tag is WlanHotspot hotspot)
                value = HotspotTooltip(cell.OwningColumn, hotspot);
            QueueHover(grid, cell, string.IsNullOrEmpty(value) ? Convert.ToString(cell.FormattedValue) : value);
        }

        private string HotspotTooltip(DataGridViewColumn column, WlanHotspot hotspot)
        {
            if (column == vendor) return hotspot.VendorToolTip;
            if (column == mcsNss) return hotspot.McsDetails;
            if (column == channel) return hotspot.ChannelDetails();
            if (column == width) return hotspot.WidthDetails();
            if (column == streams)
                return string.Join("\r\n", new[]
                {
                    (hotspot.Streams + " " + hotspot.StreamDetails).Trim(),
                    hotspot.MuDetails == null ? null : "MU: " + hotspot.MuDetails
                }.Where(text => !string.IsNullOrEmpty(text)));
            if (column == security && !string.IsNullOrWhiteSpace(hotspot.SecurityDetails))
                return hotspot.Security + "\r\n" + hotspot.SecurityDetails;
            if (column == device) return hotspot.DeviceDetails;
            if (column == signal || column == quality)
                return (connectedHotspots.Contains(hotspot.Key) ? "※ Windows 当前连接\r\n" : "") + "信号: " + hotspot.SignalDetails();
            if (column == uptime && !string.IsNullOrEmpty(hotspot.Uptime)) return hotspot.Uptime + " (TSF)";
            return null;
        }

        private void ChartHover(object sender, MouseEventArgs e)
        {
            var hit = chart.HitTest(e.X, e.Y);
            var series = hit.Series;
            if (series == null) ClearHover();
            else QueueHover(chart, series, series.Tag as string);
        }

        private void ChartClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            var hit = chart.HitTest(e.X, e.Y);
            if (hit.Series == null || hit.PointIndex < 0 || hit.PointIndex >= hit.Series.Points.Count) return;
            if (!(hit.Series.Points[hit.PointIndex].Tag is HotspotKey key)) return;
            highlightedHotspot = highlightedHotspot.HasValue && highlightedHotspot.Value.Equals(key) ? (HotspotKey?)null : key;
            DrawPlot();
        }

        private async void ScanSelected(object sender, EventArgs e)
        {
            var adapter = adapters.SelectedItem as WlanAdapter;
            if (busy || adapters.DroppedDown || adapter == null) return;
            int timeoutMilliseconds = (int)timeoutSeconds.Value * 1000;
            int maxAgeSeconds = filterCached.Checked ? (int)cacheAgeSeconds.Value : 0;
            int generation = ++scanGeneration;
            SetBusy(true);
            status.Text = "正在扫描 " + adapter.Description + "…";
            try
            {
                if (vendorLoad == null || vendorLoad.IsFaulted)
                    vendorLoad = Task.Run(() => IPv4ScanVendorDatabase.Load(Application.StartupPath));
                Task<IPv4ScanVendorDatabase> vendorLookup = vendorLoad;
                IProgress<List<WlanHotspot>> preview = hotspots.Count == 0 ? new Progress<List<WlanHotspot>>(cached =>
                    ShowScanPreview(cached, generation, maxAgeSeconds, vendorLookup)) : null;
                var result = await Task.Run(async () =>
                {
                    var scanned = WlanScanner.Scan(adapter.Id, timeoutMilliseconds, preview);
                    DateTime observed = DateTime.UtcNow;
                    var vendors = await vendorLookup.ConfigureAwait(false);
                    var current = PrepareScanItems(scanned, vendors, observed, maxAgeSeconds);
                    return (Items: current, Observed: observed, FilteredCount: scanned.Count - current.Count, vendors.Warning);
                });
                if (IsDisposed) return;
                var items = result.Items;
                lastScan = result.Observed;
                scanTimedOut = false;
                scanFailed = false;
                foreach (var item in items)
                    if (item.LastSeen == default) item.LastSeen = result.Observed;
                ApplyScanResults(items);
                status.Text = $"{result.Observed.ToLocalTime():HH:mm:ss} 扫描完成，共 {items.Count} 个接入点。" +
                    (result.FilteredCount == 0 ? "" : $" 已过滤 {result.FilteredCount} 条过期缓存。") +
                    (string.IsNullOrEmpty(result.Warning) ? "" : " " + result.Warning);
            }
            catch (TimeoutException ex)
            {
                if (IsDisposed) return;
                scanTimedOut = true;
                scanFailed = false;
                status.Text = ex.Message;
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == WlanScanner.RadioPoweredDown)
            {
                if (IsDisposed) return;
                scanFailed = true;
                scanTimedOut = false;
                ApplyScanResults(new List<WlanHotspot>());
                status.Text = "本机无线网卡的 Wi-Fi 已关闭。";
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                scanFailed = true;
                scanTimedOut = false;
                status.Text = ex.Message;
            }
            finally { if (!IsDisposed) SetBusy(false); }
        }

        private void ApplyScanResults(List<WlanHotspot> items)
        {
            if (!showingPreview)
                foreach (var previous in hotspots) retained[previous.Key] = previous;
            showingPreview = false;
            foreach (var current in items) retained.Remove(current.Key);
            RemoveExpired();
            hotspots = items;
            var currentByKey = items.ToDictionary(item => item.Key);
            foreach (var detail in detailWindows.Values)
            {
                currentByKey.TryGetValue(detail.HotspotKey, out WlanHotspot latest);
                detail.UpdateReading(latest, latest != null);
            }
            RenderAccess();
            DrawAnalysis();
        }

        private static List<WlanHotspot> PrepareScanItems(IEnumerable<WlanHotspot> items, IPv4ScanVendorDatabase vendors,
            DateTime observed, int maxAgeSeconds)
        {
            DateTime cutoff = maxAgeSeconds > 0 ? observed.AddSeconds(-maxAgeSeconds) : DateTime.MinValue;
            var current = items.Where(item => item.LastSeen == default || item.LastSeen >= cutoff)
                .OrderByDescending(item => item.Signal).ToList();
            foreach (var item in current) item.Vendor = vendors.Lookup(item.Mac, out item.VendorToolTip, fallbackToIeee: true);
            return current;
        }

        private async void ShowScanPreview(List<WlanHotspot> items, int generation, int maxAgeSeconds,
            Task<IPv4ScanVendorDatabase> vendorLookup)
        {
            if (IsDisposed || !busy || generation != scanGeneration || hotspots.Count != 0) return;
            List<WlanHotspot> preview;
            try
            {
                var vendors = await vendorLookup;
                preview = await Task.Run(() => PrepareScanItems(items, vendors, DateTime.UtcNow, maxAgeSeconds));
            }
            catch (Exception)
            {
                // The scan reports lookup failures through its normal error path.
                return;
            }
            if (IsDisposed || !busy || generation != scanGeneration || hotspots.Count != 0 || preview.Count == 0) return;
            showingPreview = true;
            hotspots = preview;
            RenderAccess();
            DrawAnalysis();
            UpdateScanTitle();
        }

        private void DrawAnalysis()
        {
            string selected = bands.SelectedItem as string;
            if (selected == null) return;
            if (tabs.SelectedTab == plotPage)
            {
                DrawPlot();
                return;
            }
            if (tabs.SelectedTab != channelPage) return;

            var relevant = hotspots.Where(ap => ap.Band == selected && ap.Channel > 0).ToArray();
            var frequencies = new SortedSet<(int Frequency, int Channel)>();
            if (selected == "2.4GHz")
            {
                for (int n = 1; n <= 13; n++) frequencies.Add((2407 + n * 5, n));
                frequencies.Add((2484, 14));
            }
            else if (selected == "6GHz")
            {
                frequencies.Add((5935, 2));
                for (int n = 1; n <= 233; n += 4) frequencies.Add((5950 + n * 5, n));
            }
            else
            {
                for (int n = 36; n <= 64; n += 4) frequencies.Add((5000 + n * 5, n));
                for (int n = 100; n <= 144; n += 4) frequencies.Add((5000 + n * 5, n));
                for (int n = 149; n <= 177; n += 4) frequencies.Add((5000 + n * 5, n));
            }
            foreach (var ap in relevant) frequencies.Add((ap.Frequency, ap.Channel));

            var primary = relevant.ToLookup(ap => (ap.Frequency, ap.Channel));
            int first = channelTableBand == selected ? channels.FirstDisplayedScrollingRowIndex : 0;
            string firstFrequency = channelTableBand == selected && first >= 0
                ? channels[frequency.Index, first].Value as string : null;
            channelTableBand = selected;
            int rowCount = frequencies.Count + 1;
            while (channels.Rows.Count > rowCount) channels.Rows.RemoveAt(channels.Rows.Count - 1);
            if (channels.Rows.Count < rowCount) channels.Rows.Add(rowCount - channels.Rows.Count);
            int index = 0, anchorIndex = -1;
            foreach (var entry in frequencies)
            {
                var onChannel = primary[entry].ToArray();
                var stations = onChannel.Where(ap => ap.StationCount.HasValue).Select(ap => ap.StationCount.Value).ToArray();
                double? utilization = onChannel.Average(ap => ap.ChannelUtilization);
                string frequencyLabel = string.Format(CultureInfo.InvariantCulture, "{0} ({1:0.000}GHz)",
                    entry.Channel, entry.Frequency / 1000.0);
                if (frequencyLabel == firstFrequency) anchorIndex = index;
                object[] values =
                {
                    frequencyLabel,
                    relevant.Count(ap => ap.OverlapsChannel(entry.Frequency)),
                    onChannel.Length == 0 ? (int?)null : onChannel.Length,
                    stations.Length == 0 ? (int?)null : stations.Sum(),
                    utilization,
                    onChannel.Max(ap => (int?)ap.Signal)
                };
                var row = channels.Rows[index];
                for (int col = 0; col < values.Length; col++)
                    if (!Equals(row.Cells[col].Value, values[col])) row.Cells[col].Value = values[col];

                row.Cells[frequency.Index].ToolTipText = IsMainlandChannel(selected, entry.Frequency)
                    ? "" : "超出中国大陆常规WLAN频段";
                row.Cells[channelStations.Index].ToolTipText = onChannel.Length == 0 ? "" :
                    $"站点数: {stations.Length}/{onChannel.Length}个热点上报";
                row.Cells[channelUtilizationAverage.Index].ToolTipText = onChannel.Length == 0 ? "" :
                    $"信道利用率: {onChannel.Count(ap => ap.ChannelUtilization.HasValue)}/{onChannel.Length}个热点上报";
                index++;
            }
            foreach (DataGridViewCell cell in channels.Rows[index].Cells)
            {
                if (cell.Value != null) cell.Value = null;
                if (cell.ToolTipText.Length != 0) cell.ToolTipText = "";
            }
            UpdateChannelColorRanges(index);
            if (first >= 0 && channels.Rows.Count > 0)
            {
                int scrollTo = anchorIndex >= 0 ? anchorIndex : Math.Min(first, channels.Rows.Count - 1);
                if (scrollTo != channels.FirstDisplayedScrollingRowIndex) channels.FirstDisplayedScrollingRowIndex = scrollTo;
            }
        }

        private void UpdateChannelColorRanges(int rowCount)
        {
            bool changed = false;
            for (int index = 0; index < channelColorRanges.Length; index++)
            {
                int column = primaryCount.Index + index;
                double min = double.PositiveInfinity, max = double.NegativeInfinity;
                for (int row = 0; row < rowCount; row++)
                {
                    object value = channels[column, row].Value;
                    if (value == null) continue;
                    double number = Convert.ToDouble(value);
                    min = Math.Min(min, number);
                    max = Math.Max(max, number);
                }
                if (channelColorRanges[index].Equals((min, max))) continue;
                channelColorRanges[index] = (min, max);
                changed = true;
            }
            if (changed) channels.Invalidate();
        }

        private static bool IsMainlandChannel(string band, int frequency)
        {
            // MIIT [2021] No. 129, using the full nominal 20MHz channel span.
            if (band == "2.4GHz") return frequency - 10 >= 2400 && frequency + 10 <= 2483.5;
            return band == "5GHz" && ((frequency - 10 >= 5150 && frequency + 10 <= 5350) ||
                (frequency - 10 >= 5725 && frequency + 10 <= 5850));
        }


        private (int Min, int Max) SelectedPlotRange()
        {
            int index = Array.FindIndex(rangeButtons, button => button.Checked);
            return plotRanges.Length == 0 ? (1, 13) : plotRanges[Math.Max(0, index)];
        }

        private void DrawPlot()
        {
            ClearHover();
            string bandName = bands.SelectedItem as string;
            var range = SelectedPlotRange();
            var area = chart.ChartAreas[0];
            chart.Series.Clear();
            area.AxisX.Maximum = double.NaN;
            area.AxisX.Minimum = range.Min - 2;
            area.AxisX.Maximum = range.Max + 2;
            area.AxisX.Interval = bandName == "2.4GHz" ? 1 : 4;
            area.AxisX.IntervalOffset = 2;
            area.AxisX.MinorGrid.Enabled = bandName == "5GHz";
            area.AxisX.MinorGrid.Interval = 4;
            area.AxisX.MinorGrid.IntervalOffset = 0;
            area.AxisY.Maximum = double.NaN;
            area.AxisY.Minimum = (double)axisMin.Value;
            area.AxisY.Maximum = (double)axisMax.Value;

            Color[] palette = { Color.DodgerBlue, Color.MediumSeaGreen, Color.DarkOrange, Color.MediumOrchid,
                Color.Crimson, Color.DarkCyan, Color.Goldenrod, Color.SlateBlue };

            chart.Titles.Clear();
            if (!hotspots.Any(h => h.Band == bandName && h.Channel >= range.Min && h.Channel <= range.Max &&
                h.Signal >= area.AxisY.Minimum && h.Signal <= area.AxisY.Maximum))
            {
                var title = chart.Titles.Add($"\n\n\n\n没有符合条件的热点喵qwq\n\n({bandName}、{range.Min}-{range.Max}信道、{axisMin.Value}~{axisMax.Value}dBm)");
                title.Alignment = ContentAlignment.MiddleCenter;
                title.ForeColor = ForeColor;
                title.Font = new Font("微软雅黑", 11F, FontStyle.Regular);
                SizePlot();
                return;
            }
            SizePlot();

            var selected = !highlightedHotspot.HasValue ? null : hotspots.FirstOrDefault(ap => ap.Key.Equals(highlightedHotspot.Value) &&
                ap.Band == bandName && ap.Signal >= area.AxisY.Minimum);
            bool hasHighlight = selected != null &&
                (PlotSegmentVisible(selected.CenterChannel > 0 ? selected.CenterChannel : selected.Channel, selected.SegmentWidth / 10.0, range)
                || (selected.SecondCenter > 0 && PlotSegmentVisible(selected.SecondCenter, selected.SegmentWidth / 10.0, range)));

            // Assign colors before sorting so selecting a hotspot only changes its emphasis and draw order.
            var visibleWithColor = hotspots.Where(h => h.Band == bandName && h.Signal >= area.AxisY.Minimum)
                .Select((ap, i) => new { Ap = ap, Color = palette[i % palette.Length] })
                .OrderBy(item => highlightedHotspot.HasValue && item.Ap.Key.Equals(highlightedHotspot.Value));

            foreach (var item in visibleWithColor)
            {
                var ap = item.Ap;
                Color color = item.Color;
                int center = ap.CenterChannel > 0 ? ap.CenterChannel : ap.Channel;
                double radius = ap.SegmentWidth / 10.0;
                double peak = Math.Min(area.AxisY.Maximum, Math.Max(area.AxisY.Minimum, ap.Signal));
                string detail = ap.Mac + "\r\n信号: " + ap.SignalDetails();
                string bandwidth = ap.WidthDetails();
                if (!string.IsNullOrEmpty(bandwidth)) detail += "\r\n频宽: " + bandwidth;
                if (ap.Channel > 0) detail += "\r\n" + ap.ChannelDetails();
                AddPlotSegment(ap, center, radius, peak, color, detail, range, hasHighlight);
                if (ap.SecondCenter > 0)
                    AddPlotSegment(ap, ap.SecondCenter, radius, peak, color, detail, range, hasHighlight);
            }
        }
        private void SizePlot()
        {
            CenterRangePanel();
            if (chart.ClientSize.Width <= 0 || chart.ClientSize.Height <= 0) return;
            var area = chart.ChartAreas[0];
            int labelWidth = TextRenderer.MeasureText("-150", area.AxisY.LabelStyle.Font).Width;
            float left = Math.Min(30, 100F * (labelWidth + 10 * chart.DeviceDpi / 96) / chart.ClientSize.Width);
            int rowHeight = TextRenderer.MeasureText("123", area.AxisX.LabelStyle.Font).Height;
            float bottom = Math.Min(32, 100F * (rowHeight + 5) / chart.ClientSize.Height);
            area.Position = new ElementPosition(0, 0, 100, 100);
            area.InnerPlotPosition = new ElementPosition(left, 5, 99 - left, 95 - bottom);

            var range = SelectedPlotRange();

            int mainStep = bands.SelectedIndex == 0 ? 1 : 4;
            double halfStep = mainStep / 2.0;
            double xPixelsPerTick = chart.ClientSize.Width * (99 - left) / 100 * mainStep / (range.Max - range.Min + 4);
            int xLabelWidth = TextRenderer.MeasureText(range.Max.ToString(), area.AxisX.LabelStyle.Font).Width;
            int xStride = Math.Max(1, (int)Math.Ceiling((xLabelWidth + 2) / xPixelsPerTick));

            area.AxisX.CustomLabels.Clear();
            for (int ch = range.Min; ch <= range.Max; ch += mainStep * xStride)
                area.AxisX.CustomLabels.Add(ch - halfStep, ch + halfStep, ch.ToString(), 0, LabelMarkStyle.None);

            int ySpan = Math.Max(1, (int)(axisMax.Value - axisMin.Value));
            int yStep = ySpan >= 40 ? 10 : ySpan >= 15 ? 5 : ySpan >= 6 ? 2 : 1;
            double yPixelsPerTick = chart.ClientSize.Height * (95 - bottom) / 100 * yStep / ySpan;
            int yLabelHeight = TextRenderer.MeasureText("-150", area.AxisY.LabelStyle.Font).Height;
            int yStride = Math.Max(1, (int)Math.Ceiling((yLabelHeight + 2) / yPixelsPerTick));
            area.AxisY.Interval = yStep;
            area.AxisY.LabelStyle.Interval = yStep * yStride;
        }

        private static bool PlotSegmentVisible(int center, double radius, (int Min, int Max) range) =>
            center + radius > range.Min - 2 && center - radius < range.Max + 2;

        private void AddPlotSegment(WlanHotspot ap, int center, double radius, double peak, Color color, string detail,
            (int Min, int Max) range, bool hasHighlight)
        {
            if (!PlotSegmentVisible(center, radius, range)) return;
            bool highlighted = hasHighlight && ap.Key.Equals(highlightedHotspot.Value);
            Color stroke = Color.FromArgb(highlighted ? 255 : hasHighlight ? 100 : 150, color);
            string name = "Hotspot " + chart.Series.Count;
            double baseline = (double)axisMin.Value;
            var outline = new Series(name)
            {
                ChartType = SeriesChartType.Line,
                Color = stroke,
                BorderWidth = (int)Math.Round((highlighted ? 7 : 2) * chart.DeviceDpi / 96.0),
                LabelForeColor = ForeColor,
                Tag = detail
            };
            var fill = new Series(name + "/fill")
            {
                ChartType = SeriesChartType.Range,
                YValuesPerPoint = 2,
                Color = Color.FromArgb(highlighted ? 185 : hasHighlight ? 20 : 36, color),
                Tag = detail
            };
            if (radius > 0)
            {
                double shoulder = radius - Math.Min(2, radius / 2);
                double[] x = { center - radius, center - shoulder, center, center + shoulder, center + radius };
                for (int i = 0; i < x.Length; i++)
                {
                    double y = i == 0 || i == x.Length - 1 ? baseline : peak;
                    fill.Points.AddXY(x[i], y, baseline);
                    outline.Points.AddXY(x[i], y);
                }
                chart.Series.Add(fill);
            }
            else
            {
                outline.Points.AddXY(center, baseline);
                outline.Points.AddXY(center, peak);
            }

            var top = outline.Points[radius > 0 ? 2 : 1];
            top.MarkerStyle = MarkerStyle.Circle;
            top.MarkerSize = highlighted ? 10 : 6;
            top.MarkerColor = stroke;
            top.Tag = ap.Key;
            top.Label = (string.IsNullOrEmpty(ap.Ssid) ? ap.Mac : ap.Ssid.Replace("#", "＃")) + " " + ap.ChannelLabel;
            chart.Series.Add(outline);
        }

        private void WlanScanForm_Load(object sender, EventArgs e)
        {
            lblVersion.Text = Global.exeName + " " + Global.Version;
            this.MouseDown += MyMouseDown;
            avatar.MouseDown += MyMouseDown;
        }

        private void HideHover(object sender, ScrollEventArgs e)
        {
            ClearHover();
        }
    }

    // The designer keeps standard tab headers. At runtime the radios handle
    // navigation and the selected page covers the native tab control's frame.
    public sealed class WlanPageControl : TabControl
    {
        public override Rectangle DisplayRectangle =>
            Appearance == TabAppearance.FlatButtons ? ClientRectangle : base.DisplayRectangle;
    }

    public sealed class WlanGridView : DataGridView
    {
        public WlanGridView()
        {
            DoubleBuffered = true;
        }
    }
}
