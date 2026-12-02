using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Forms.DataVisualization.Charting;

namespace NetInfoCheckerX
{
    public partial class WlanScanForm : Form
    {
        private List<WlanHotspot> hotspots = new List<WlanHotspot>();
        private IPv4ScanVendorDatabase vendors;
        private readonly Dictionary<string, WlanHotspot> retained = new Dictionary<string, WlanHotspot>();
        private readonly Dictionary<string, WlanDetailForm> detailWindows = new Dictionary<string, WlanDetailForm>();
        private readonly System.Diagnostics.Stopwatch scanInterval = new System.Diagnostics.Stopwatch();
        private string baseTitle;
        private DateTime? lastScan;
        private bool busy;
        private bool adapterChangePending;
        private RadioButton[] rangeButtons;
        private (int Min, int Max)[] plotRanges;
        private object hoverTarget;
        private Control hoverOwner;
        private string hoverText;
        private string frontBssid;
        private Image loadedAvatar;

        public WlanScanForm()
        {
            InitializeComponent();
            rangeButtons = new[] { range1, range2, range3, range4 };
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

        private void ChannelGridSizeChanged(object sender, EventArgs e)
        {
            if (plotRanges != null && ChannelGroupCount() != channels.Columns.GetColumnCount(DataGridViewElementStates.Visible) / 3)
                DrawAnalysis();
        }

        private void SelectedPageChanged(object sender, EventArgs e)
        {
            if (plotRanges == null) return;
            if (tabs.SelectedTab == accessPage) hotspotView.Checked = true;
            else if (tabs.SelectedTab == channelPage) channelView.Checked = true;
            else if (tabs.SelectedTab == plotPage) frequencyView.Checked = true;
            else settingsView.Checked = true;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (DesignMode || System.ComponentModel.LicenseManager.UsageMode == System.ComponentModel.LicenseUsageMode.Designtime) return;
            baseTitle = Text;
            loadedAvatar = CopyMainAvatar(avatar);
            hoverTimer.Interval = Math.Max(1, toolTip1.InitialDelay);
            scan.Enabled = false;
            bands.SelectedIndex = 0;
            RetentionChanged(this, EventArgs.Empty);
            Rectangle workArea = Screen.FromControl(this).WorkingArea;
            Size = new Size(Math.Min(Width, workArea.Width), Math.Min(Height, workArea.Height));
            // Keep ordinary selectable pages in the Visual Studio designer.
            tabs.Appearance = TabAppearance.FlatButtons;
            tabs.SizeMode = TabSizeMode.Fixed;
            tabs.ItemSize = new Size(0, 1);
            tabs.TabStop = false;
            foreach (DataGridViewColumn column in channels.Columns)
            {
                column.SortMode = DataGridViewColumnSortMode.NotSortable;
                column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
                column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
                if (column.Index % 3 == 2) column.DividerWidth = 2;
            }
            ApplyTheme();
            SizeGrids();
            AutoChanged(this, EventArgs.Empty);
            CloudControl.UsedTimesCounter("WLANScan");
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            ApplyTheme();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            foreach (var detail in detailWindows.Values.ToArray()) detail.Close();
            base.OnFormClosed(e);
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            BeginInvoke(new Action(SizeGrids));
        }

        private void SizeGrids()
        {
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
                        int textWidth = TextRenderer.MeasureText(g, col.HeaderText, header).Width;
                        col.MinimumWidth = grid == access ? Math.Min(textWidth + 2 * margin, 24 * grid.DeviceDpi / 96)
                            : textWidth + 7 * margin;
                    }
                    int rowHeight = (int)Math.Ceiling(grid.Font.GetHeight(g)) + 2 * margin;
                    grid.RowTemplate.Height = rowHeight;
                    foreach (DataGridViewRow row in grid.Rows) row.Height = rowHeight;
                }
            }
            FitAccessColumns();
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
            foreach (Control input in new Control[] { adapters, bands, seconds, expirySeconds, scan, refresh, axisMin, axisMax })
            {
                input.BackColor = surface;
                input.ForeColor = text;
            }
            foreach (var button in new[] { scan, refresh }) button.FlatAppearance.BorderColor = accent;
            foreach (var button in rangeButtons)
            {
                button.ForeColor = text;
                button.BackColor = surface;
                button.FlatAppearance.BorderColor = line;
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
            foreach (var series in chart.Series) series.LabelForeColor = text;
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
                if (items.Count > 0) adapters.SelectedIndex = Math.Max(0, items.FindIndex(a => previous != null && a.Id == previous.Id));
                if (items.Count == 0 || previous == null || previous.Id != ((WlanAdapter)adapters.SelectedItem).Id) ClearResults();
                if (items.Count == 0) settingsView.Checked = true;
                status.Text = items.Count == 0 ? "未找到无线网卡。连接或启用网卡后可刷新。" : "就绪";
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                adapters.Items.Clear();
                ClearResults();
                status.Text = ex.Message;
                settingsView.Checked = true;
            }
            finally { if (!IsDisposed) SetBusy(false); }
            if (!IsDisposed && adapters.SelectedItem != null) ScanSelected(this, EventArgs.Empty);
        }

        private void ClearResults()
        {
            frontBssid = null;
            retained.Clear();
            hotspots.Clear();
            access.Rows.Clear();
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
            if (baseTitle == null) return;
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
            if (lastScan.HasValue) title += " | 已刷新(" + lastScan.Value.ToLocalTime().ToString("HH:mm:ss") + ")";
            if (busy) title += lastScan.HasValue ? " 扫描中" : " | 扫描中";
            else if (autoScan.Checked && adapters.SelectedItem != null)
            {
                int remaining = Math.Max(0, (int)Math.Ceiling((double)seconds.Value - scanInterval.Elapsed.TotalSeconds));
                title += (lastScan.HasValue ? " " : " | ") + (adapters.DroppedDown && remaining == 0
                    ? "扫描已暂缓" : "下次扫描(" + remaining + "s)");
            }
            if (Text != title) Text = title;
        }

        private void RetentionChanged(object sender, EventArgs e)
        {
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
            foreach (string bssid in expired) retained.Remove(bssid);
            return expired.Length > 0;
        }

        private void ColorMetric(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (!(e.Value is int value)) return;
            bool isAccess = sender == access;
            if (isAccess ? e.ColumnIndex != signal.Index : e.ColumnIndex % 3 != 2) return;
            double fraction = isAccess ? (value + 90.0) / 45 : 1 - value / 8.0;
            double position = Math.Max(0, Math.Min(1, fraction)) * 3;
            Color[] colors = MetricColors;
            int segment = Math.Min(2, (int)position);
            Color start = colors[segment], end = colors[segment + 1];
            double mix = position - segment;
            e.CellStyle.BackColor = Color.FromArgb((int)(start.R + (end.R - start.R) * mix),
                (int)(start.G + (end.G - start.G) * mix), (int)(start.B + (end.B - start.B) * mix));
            e.CellStyle.ForeColor = Color.Black;
        }

        private static readonly Color[] MetricColors = { Color.LightCoral, Color.SandyBrown, Color.Khaki, Color.MediumSeaGreen };

        private void RenderAccess()
        {
            ClearHover();
            int horizontalOffset = access.HorizontalScrollingOffset;
            DataGridViewColumn sortColumn = access.SortedColumn;
            var sortOrder = access.SortOrder;
            access.Rows.Clear();
            lastSeen.Visible = retained.Count > 0;
            foreach (var a in hotspots.Concat(retained.Values.OrderByDescending(ap => ap.LastSeen)))
            {
                int i = access.Rows.Add(a.Signal, a.Ssid, a.Mac, a.Vendor, a.Width, a.ChannelLabel,
                    a.Band?.Replace(" ", ""), a.Standards, a.Streams, a.Country, a.Security, a.DeviceName, a.Device, a.Uptime,
                    a.LastSeen.ToLocalTime().ToString("MM-dd HH:mm:ss") + (retained.ContainsKey(a.Mac) ? "（历史）" : ""));
                access.Rows[i].Tag = a;
                access.Rows[i].Cells[vendor.Index].ToolTipText = a.VendorToolTip;
                if (a.Channel > 0)
                    access.Rows[i].Cells[channel.Index].ToolTipText = a.ChannelDetails();
                if (!string.IsNullOrWhiteSpace(a.SupportedWidth))
                    access.Rows[i].Cells[width.Index].ToolTipText = "支持 " + a.SupportedWidth;
                if (!string.IsNullOrEmpty(a.StreamDetails))
                    access.Rows[i].Cells[streams.Index].ToolTipText = a.Streams + " " + a.StreamDetails;
                if (!string.IsNullOrEmpty(a.SecurityDetails))
                    access.Rows[i].Cells[security.Index].ToolTipText = a.SecurityDetails;
                if (!string.IsNullOrEmpty(a.Device))
                    access.Rows[i].Cells[device.Index].ToolTipText = a.Device;
                if (!string.IsNullOrEmpty(a.Uptime))
                    access.Rows[i].Cells[uptime.Index].ToolTipText = a.Uptime + " (TSF)";
            }
            if (sortColumn != null && sortColumn.Visible && sortOrder != SortOrder.None)
                access.Sort(sortColumn, sortOrder == SortOrder.Descending
                    ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending);
            FitAccessColumns();
            access.HorizontalScrollingOffset = horizontalOffset;
        }

        private void AccessDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || !(access.Rows[e.RowIndex].Tag is WlanHotspot hotspot)) return;
            ClearHover();
            if (!detailWindows.TryGetValue(hotspot.Mac, out WlanDetailForm detail))
            {
                detail = new WlanDetailForm(hotspot.Mac);
                detail.UpdateReading(hotspot, !retained.ContainsKey(hotspot.Mac));
                detailWindows.Add(hotspot.Mac, detail);
                detail.FormClosed += DetailClosed;
                detail.Show();
            }
            else
            {
                if (detail.WindowState == FormWindowState.Minimized) detail.WindowState = FormWindowState.Normal;
                detail.Activate();
            }
        }

        private void DetailClosed(object sender, FormClosedEventArgs e)
        {
            detailWindows.Remove(((WlanDetailForm)sender).Bssid);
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
            else if (e.Column == uptime) e.SortResult = first.UptimeMinutes.CompareTo(second.UptimeMinutes);
            else if (e.Column == lastSeen) e.SortResult = first.LastSeen.CompareTo(second.LastSeen);
            else return;

            if (e.SortResult == 0) e.SortResult = string.CompareOrdinal(first.Mac, second.Mac);
            e.Handled = true;
        }

        private void FitAccessColumns()
        {
            if (access.Rows.Count == 0) return;
            int content = ssid.GetPreferredWidth(DataGridViewAutoSizeColumnMode.AllCellsExceptHeader, true);
            int cap = 235 * access.DeviceDpi / 96;
            ssid.Width = Math.Max(ssid.MinimumWidth, Math.Min(cap, content + 6));
        }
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
            if (axisMin.Value >= axisMax.Value)
            {
                if (sender == axisMin) axisMin.Value = axisMax.Value - 1;
                else axisMax.Value = axisMin.Value + 1;
                return;
            }
            if (plotRanges != null) DrawPlot();
        }

        private void RangeChanged(object sender, EventArgs e)
        {
            if (plotRanges == null || !((RadioButton)sender).Checked) return;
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
            string value = e.RowIndex < 0 ? grid.Columns[e.ColumnIndex].ToolTipText : cell.ToolTipText;
            QueueHover(grid, cell, string.IsNullOrEmpty(value) ? Convert.ToString(cell.Value) : value);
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
            if (!(hit.Series.Points[hit.PointIndex].Tag is string bssid)) return;
            frontBssid = bssid;
            DrawPlot();
        }

        private async void ScanSelected(object sender, EventArgs e)
        {
            var adapter = adapters.SelectedItem as WlanAdapter;
            if (busy || adapters.DroppedDown || adapter == null) return;
            SetBusy(true);
            status.Text = "正在扫描 " + adapter.Description + "…";
            try
            {
                var items = await Task.Run(() =>
                {
                    var result = WlanScanner.Scan(adapter.Id);
                    if (vendors == null) vendors = IPv4ScanVendorDatabase.Load(Application.StartupPath);
                    foreach (var item in result) vendors.Lookup(item.Mac, out item.VendorToolTip, out item.Vendor);
                    return result.OrderByDescending(a => a.Signal).ToList();
                });
                if (IsDisposed) return;
                foreach (var previous in hotspots) retained[previous.Mac] = previous;
                foreach (var current in items) retained.Remove(current.Mac);
                RemoveExpired();
                DateTime observed = DateTime.UtcNow;
                lastScan = observed;
                foreach (var item in items) item.LastSeen = observed;
                hotspots = items;
                var currentByMac = items.ToDictionary(item => item.Mac);
                foreach (var detail in detailWindows.Values)
                {
                    currentByMac.TryGetValue(detail.Bssid, out WlanHotspot latest);
                    detail.UpdateReading(latest, latest != null);
                }
                RenderAccess();
                DrawAnalysis();
                status.Text = string.Format("{0:HH:mm:ss} 扫描完成，共 {1} 个接入点。 {2}", DateTime.Now, items.Count, vendors.Warning);
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                status.Text = ex.Message;
                settingsView.Checked = true;
            }
            finally { if (!IsDisposed) SetBusy(false); }
        }

        private int ChannelGroupCount()
        {
            int maxGroups = bands.SelectedIndex == 2 ? 4 : bands.SelectedIndex == 1 ? 2 : 1;
            int groupWidth = Math.Max(1, 245 * channels.DeviceDpi / 96);
            return Math.Max(1, Math.Min(maxGroups, channels.ClientSize.Width / groupWidth));
        }

        private void DrawAnalysis()
        {
            string selected = bands.SelectedItem as string;
            if (selected == null) return;
            var relevant = hotspots.Where(a => a.Band == selected && a.Channel > 0).ToList();
            var frequencies = new SortedDictionary<int, int>();
            if (selected == "2.4 GHz")
                for (int n = 1; n <= 14; n++) frequencies[n] = n == 14 ? 2484 : 2407 + n * 5;
            else if (selected == "6 GHz")
            {
                frequencies[2] = 5935;
                for (int n = 1; n <= 233; n += 4) frequencies[n] = 5950 + n * 5;
            }
            else
            {
                for (int n = 36; n <= 64; n += 4) frequencies[n] = 5000 + n * 5;
                for (int n = 100; n <= 144; n += 4) frequencies[n] = 5000 + n * 5;
                for (int n = 149; n <= 177; n += 4) frequencies[n] = 5000 + n * 5;
            }
            foreach (var ap in relevant) frequencies[ap.Channel] = ap.Frequency;
            var counts = relevant.ToLookup(a => a.Channel);
            channels.Rows.Clear();
            int groups = ChannelGroupCount();
            foreach (DataGridViewColumn column in channels.Columns)
                column.Visible = column.Index < groups * 3;

            var ordered = frequencies.ToArray();
            int rows = (ordered.Length + groups - 1) / groups;
            for (int row = 0; row < rows; row++)
            {
                var cells = new object[groups * 3];
                for (int group = 0; group < groups; group++)
                {
                    int index = group * rows + row;
                    if (index >= ordered.Length) break;
                    var entry = ordered[index];
                    cells[group * 3] = entry.Key;
                    cells[group * 3 + 1] = entry.Value;
                    cells[group * 3 + 2] = counts[entry.Key].Count();
                }
                channels.Rows.Add(cells);
            }
            channels.Rows.Add();

            DrawPlot();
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
            area.AxisX.Interval = bandName == "2.4 GHz" ? 1 : 4;
            area.AxisX.IntervalOffset = 2;
            area.AxisY.Maximum = double.NaN;
            area.AxisY.Minimum = (double)axisMin.Value;
            area.AxisY.Maximum = (double)axisMax.Value;
            SizePlot();
            Color[] palette = { Color.DodgerBlue, Color.MediumSeaGreen, Color.DarkOrange, Color.MediumOrchid,
                Color.Crimson, Color.DarkCyan, Color.Goldenrod, Color.SlateBlue };
            var visible = hotspots.Where(h => h.Band == bandName && h.Signal >= area.AxisY.Minimum)
                .Select((ap, i) => new { Ap = ap, Color = palette[i % palette.Length] })
                .OrderBy(item => item.Ap.Mac == frontBssid);
            foreach (var item in visible)
            {
                var ap = item.Ap;
                Color color = item.Color;
                int center = ap.CenterChannel > 0 ? ap.CenterChannel : ap.Channel;
                double radius = ap.SegmentWidth / 10.0;
                double peak = Math.Min(area.AxisY.Maximum, Math.Max(area.AxisY.Minimum, ap.Signal));
                string detail = ap.Mac + ", " + ap.Signal + " dBm";
                if (!string.IsNullOrEmpty(ap.Width)) detail += ", " + ap.Width;
                if (ap.Channel > 0) detail += "\r\n" + ap.ChannelDetails();
                AddPlotSegment(ap, center, radius, peak, color, detail, range, true);
                if (ap.SecondCenter > 0)
                    AddPlotSegment(ap, ap.SecondCenter, radius, peak, color, detail, range, false);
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
            int xStep = plotRanges.Length == 0 ? 1 : 4;
            double xPixelsPerTick = chart.ClientSize.Width * (99 - left) / 100 * xStep / (range.Max - range.Min + 4);
            int xLabelWidth = TextRenderer.MeasureText(range.Max.ToString(), area.AxisX.LabelStyle.Font).Width;
            int xStride = Math.Max(1, (int)Math.Ceiling((xLabelWidth + 2) / xPixelsPerTick));
            area.AxisX.CustomLabels.Clear();
            for (int ch = range.Min; ch <= range.Max; ch += xStep * xStride)
                area.AxisX.CustomLabels.Add(ch - 0.5, ch + 0.5, ch.ToString(), 0, LabelMarkStyle.None);

            int ySpan = Math.Max(1, (int)(axisMax.Value - axisMin.Value));
            int yStep = ySpan >= 40 ? 10 : ySpan >= 15 ? 5 : ySpan >= 6 ? 2 : 1;
            double yPixelsPerTick = chart.ClientSize.Height * (95 - bottom) / 100 * yStep / ySpan;
            int yLabelHeight = TextRenderer.MeasureText("-150", area.AxisY.LabelStyle.Font).Height;
            int yStride = Math.Max(1, (int)Math.Ceiling((yLabelHeight + 2) / yPixelsPerTick));
            area.AxisY.Interval = yStep;
            area.AxisY.LabelStyle.Interval = yStep * yStride;
        }

        private void AddPlotSegment(WlanHotspot ap, int center, double radius, double peak, Color color, string detail,
            (int Min, int Max) range, bool primary)
        {
            if (center + radius <= range.Min - 2 || center - radius >= range.Max + 2) return;
            string name = ap.Mac + (primary ? "/1" : "/2");
            double baseline = (double)axisMin.Value;
            var outline = new Series(name)
            {
                ChartType = SeriesChartType.Line,
                Color = color,
                BorderWidth = 2,
                LabelForeColor = ForeColor,
                Tag = detail
            };
            var fill = new Series(name + "/fill")
            {
                ChartType = SeriesChartType.Range,
                YValuesPerPoint = 2,
                Color = Color.FromArgb(65, color),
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
            top.MarkerSize = 6;
            top.Tag = ap.Mac;
            top.Label = (string.IsNullOrEmpty(ap.Ssid) ? ap.Mac : ap.Ssid.Replace("#", "＃")) + " " + ap.ChannelLabel;
            chart.Series.Add(outline);
        }

        private void WlanScanForm_Load(object sender, EventArgs e)
        {
            this.MinimumSize = this.Size;
            lblVersion.Text = Global.exeName + " " + Global.Version;
        }

        private void HideHover(object sender, ScrollEventArgs e)
        {

        }
    }

    // The designer keeps standard tab headers. At runtime the radios handle
    // navigation and the selected page covers the native tab control's frame.
    public sealed class WlanPageControl : TabControl
    {
        public override Rectangle DisplayRectangle =>
            Appearance == TabAppearance.FlatButtons ? ClientRectangle : base.DisplayRectangle;
    }
}
