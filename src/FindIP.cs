using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace NetInfoCheckerX
{
    public partial class FindIP : Form
    {
        [DllImport("user32.dll")]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        public static extern bool SendMessage(IntPtr hwnd, int wMsg, int wParam, int lParam);

        private const int WM_SYSCOMMAND = 0x0112;
        private const int SC_MOVE = 0xF010;
        private const int HTCAPTION = 0x0002;

        private void MyMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(this.Handle, WM_SYSCOMMAND, SC_MOVE + HTCAPTION, 0);
            }
        }

        private static int WritePrivateProfileString(string section, string key, string value, string filePath)
            => IniFileHelper.WritePrivateProfileString(section, key, value, filePath);

        private static int GetPrivateProfileString(string section, string key, string defaultValue,
            StringBuilder buffer, int size, string filePath)
            => IniFileHelper.GetPrivateProfileString(section, key, defaultValue, buffer, size, filePath);

        private string IniFilePath => Path.Combine(Application.StartupPath, "NetInfoCheckerX.ini");

        private const string SectionName = "FindIP";
        private const string KeyName = "GEO";

        private CancellationTokenSource _cts;
        private Task _currentQueryTask;
        private readonly object _queryLock = new object();
        private volatile bool _isClosing;
        private int _queryGeneration;

        private void WriteGeoIndexToIni()
        {
            try
            {
                int index = comboGEO.SelectedIndex;
                if (index >= 0)
                {
                    WritePrivateProfileString(SectionName, KeyName, index.ToString(), IniFilePath);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"写入 INI 配置失败: {ex.Message}");
            }
        }

        private int ReadGeoIndexFromIni()
        {
            try
            {
                if (File.Exists(IniFilePath))
                {
                    StringBuilder buffer = new StringBuilder(256);
                    GetPrivateProfileString(SectionName, KeyName, "", buffer, buffer.Capacity, IniFilePath);

                    string value = buffer.ToString();
                    Debug.WriteLine($"[梦酱调试] 读到的配置值是: '{value}'");
                    if (!string.IsNullOrEmpty(value) && int.TryParse(value, out int index))
                    {
                        return index;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"读取 INI 配置失败: {ex.Message}");
            }

            return 0;
        }

        public FindIP()
        {
            InitializeComponent();
            UpdateCustomSearchToolTip();
            lnkCustomSearch.MouseEnter += lnkCustomSearch_MouseEnter;
        }

        private void lnkCustomSearch_MouseEnter(object sender, EventArgs e)
        {
            // 用户可能刚在记事本中保存配置，每次移入时重新读取当前链接。
            UpdateCustomSearchToolTip();
        }

        private void UpdateCustomSearchToolTip()
        {
            toolTip1.SetToolTip(lnkCustomSearch,
                "使用设置的链接查询当前 IP（支持左右键分别设置）\r\n" +
                "左键：" + AppSettings.GetFindIPSearchUrl(true) + "\r\n" +
                "右键：" + AppSettings.GetFindIPSearchUrl(false));
        }

        private async Task ApplyFindIPThemeAsync()
        {
            bool isLight = Global.isThemelight;
            Color contrastColor = isLight ? Color.Black : Color.White;
            Color textBack = isLight ? Global.colorWhite : Global.themeBlack;
            Color yumeyoColor = isLight ? Global.Yumeyo : Global.Yumeyo2;
            Color btnDarkBack = Color.FromArgb(60, 60, 60);

            this.BackColor = isLight ? Global.themeLight : Global.themeBlack;

            Control[] yumeyoLabels = { lblTip, lblGEO };
            foreach (var l in yumeyoLabels)
            {
                if (l != null) l.ForeColor = yumeyoColor;
            }

            Control[] editControls = { txtIP, txtResult1, txtResult2, comboGEO };
            foreach (var c in editControls)
            {
                if (c != null)
                {
                    c.ForeColor = contrastColor;
                    c.BackColor = textBack;

                    if (c is ComboBox cb)
                    {
                        cb.FlatStyle = isLight ? FlatStyle.Standard : FlatStyle.Flat;
                    }
                }
            }

            Control[] allButtons = { btnOK, btnPaste };

            foreach (var b in allButtons)
            {
                if (b != null && b is Button btn)
                {
                    if (isLight)
                    {
                        btn.ForeColor = Color.Black;
                        btn.BackColor = SystemColors.Control;
                        btn.UseVisualStyleBackColor = true;
                        btn.FlatStyle = FlatStyle.Standard;
                    }
                    else
                    {
                        btn.ForeColor = Color.White;
                        btn.BackColor = btnDarkBack;
                        btn.FlatStyle = FlatStyle.Flat;
                        btn.FlatAppearance.BorderColor = Color.DimGray;
                        btn.FlatAppearance.MouseOverBackColor = Global.Yumeyo2;
                    }
                }
            }

            LinkLabel[] allLinks = { lnkPing, lnkTracert, lnkIP138, lnkPing0, lnkCustomSearch };
            foreach (LinkLabel link in allLinks)
            {
                if (link == null) continue;
                link.ForeColor = contrastColor;
                link.LinkColor = contrastColor;
                link.ActiveLinkColor = contrastColor;
                link.VisitedLinkColor = contrastColor;
                link.DisabledLinkColor = contrastColor;
                link.BackColor = Color.Transparent;
            }

            if (chkTop != null)
            {
                chkTop.ForeColor = contrastColor;
                chkTop.BackColor = Color.Transparent;
            }
        }

        private void FindIP_Load(object sender, EventArgs e)
        {
            this.MinimumSize = this.Size;
            this.MouseDown += MyMouseDown;
            lblTip.MouseDown += MyMouseDown;
            _ = ApplyFindIPThemeAsync();

            _refreshGeoProviders = CustomConfigurationUi.TrackGeoProviders(comboGEO, toolTip1);
            _refreshGeoProviders();
            Activated += (s, args) => _refreshGeoProviders();
            CloudControl.ApplyDevTitle(this);

            int savedIndex = ReadGeoIndexFromIni();

            if (savedIndex >= 0 && savedIndex < comboGEO.Items.Count)
            {
                comboGEO.SelectedIndex = savedIndex;
            }
            else
            {
                if (comboGEO.Items.Count > 0) comboGEO.SelectedIndex = 0;
            }
            CloudControl.UsedTimesCounter("手动查询IP");
            lblTip.Text = "准备就绪";
        }

        private string GetFormattedIP()
        {
            string raw = txtIP.Text.Trim();

            raw = TextHelper.SanitizeTargetInput(raw);

            if (string.IsNullOrEmpty(raw))
            {
                SystemSounds.Beep.Play();
                return String.Empty;
            }

            return raw;
        }

        private Action _refreshGeoProviders;

        private async void btnOK_Click(object sender, EventArgs e)
        {
            if (_isClosing) return;
            if (!CloudControl.CheckClickRate((Control)sender, this.toolTip1))
            {
                return;
            }
            if (btnOK.Enabled == false)
                return;

            string ip = GetFormattedIP();
            txtIP.Text = ip;

            if (string.IsNullOrWhiteSpace(ip))
            {
                lblTip.Text = "当前没有有效内容，不可以查询";
                return;
            }

            _refreshGeoProviders?.Invoke();
            var provider = comboGEO.SelectedItem as GeoProvider;
            string comboIndex = comboGEO.Text;
            if (provider == null) return;

            int generation = ++_queryGeneration;
            await CancelCurrentQueryAsync();
            if (_isClosing || generation != _queryGeneration) return;

            lblTip.Text = $"正在查询[{comboIndex}]: {ip}";

            txtResult1.Text = "...";
            txtResult2.Text = "...";

            try
            {
                var cts = new CancellationTokenSource();
                CancellationToken queryToken = cts.Token;


                var queryTask = provider.GetGeoTaskIgnoringPrivacy(ip, queryToken);

                lock (_queryLock)
                {
                    _cts = cts;
                    _currentQueryTask = queryTask;
                }

                var result = await queryTask;

                if (queryToken.IsCancellationRequested || _isClosing || generation != _queryGeneration)
                {
                    return;
                }

                txtResult1.Text = result.Loc;
                txtResult2.Text = result.AS;
                lblTip.Text = $"查询结果[{comboIndex}]: {ip}";
            }
            catch (OperationCanceledException)
            {
                if (!_isClosing && !IsDisposed && generation == _queryGeneration)
                {
                    lblTip.Text = "查询已取消";
                }
            }
            catch (Exception ex)
            {
                if (!_isClosing && !IsDisposed && generation == _queryGeneration)
                {
                    lblTip.Text = "查询出错啦~";
                    txtResult2.Text = ex.Message;
                }
                Console.WriteLine(ex.Message);
            }
            finally
            {
                if (!_isClosing && !IsDisposed && generation == _queryGeneration) btnOK.Enabled = true;
            }
        }

        private async Task CancelCurrentQueryAsync()
        {
            CancellationTokenSource cts;
            Task queryTask;
            lock (_queryLock)
            {
                cts = _cts;
                _cts = null;
                queryTask = _currentQueryTask;
            }

            if (cts != null)
            {
                try
                {
                    Task cancelTask = Task.Run(() =>
                    {
                        try { cts.Cancel(); }
                        catch (Exception) { }
                        finally { cts.Dispose(); }
                    });
                    await Task.WhenAny(cancelTask, Task.Delay(500)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("取消 IP 查询失败: " + ex.Message);
                }
            }

            if (queryTask != null && !queryTask.IsCompleted)
                await Task.WhenAny(queryTask, Task.Delay(500)).ConfigureAwait(false);

            if (queryTask != null)
            {
                lock (_queryLock)
                {
                    if (ReferenceEquals(_currentQueryTask, queryTask))
                        _currentQueryTask = null;
                }
            }
        }

        private void lnkIP138_Click(object sender, EventArgs e)
        {
            string ip = GetFormattedIP();
            if (string.IsNullOrEmpty(ip)) return;
            SystemSounds.Beep.Play();

            string safeIp = ip.Replace(":", "%3A");
            Process.Start($"https://www.ip138.com/iplookup.php?ip={safeIp}");
        }

        private void lnkPing0_Click(object sender, EventArgs e)
        {
            string ip = GetFormattedIP();
            if (string.IsNullOrEmpty(ip)) return;
            SystemSounds.Beep.Play();

            Process.Start($"https://ping0.cc/ip/{ip}");
        }

        private void chkTop_CheckedChanged(object sender, EventArgs e)
        {
            this.TopMost = chkTop.Checked;
            if (chkTop.Checked)
            {
                chkTop.Text = "已顶";
            }
            else
            {
                chkTop.Text = "置顶";
            }
        }

        private void btnPaste_Click(object sender, EventArgs e)
        {
            if (ClipboardHelper.TryGetText(out string clipText) && !string.IsNullOrEmpty(clipText))
            {
                txtIP.Text = clipText;
                string formatted = GetFormattedIP();
                txtIP.Text = formatted;

                lblTip.Text = $"已从剪贴板粘贴";
            }
        }

        private void lblGEO_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                WriteGeoIndexToIni();
                toolTip1.Show("已保存当前选中项", lblGEO, e.Location, 2000);
            }
        }

        private void txtIP_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;

                btnOK_Click(sender, e);
            }
        }

        private void FindIP_FormClosing(object sender, FormClosingEventArgs e)
        {
            _isClosing = true;
            _ = CancelCurrentQueryAsync();
        }

        private void lnkPing_Click(object sender, EventArgs e)
        {
            string ip = GetFormattedIP();
            SystemSounds.Beep.Play();
            if (string.IsNullOrEmpty(ip)) return;
            string cmd = $"ping -t {ip}";
            if (!string.IsNullOrEmpty(cmd)) RunCmd(cmd);
        }
        private void lnkTracert_Click(object sender, EventArgs e)
        {
            string ip = GetFormattedIP();
            SystemSounds.Beep.Play();
            if (string.IsNullOrEmpty(ip)) return;
            string cmd = $"tracert -w 1000 -d -h 64 {ip}";
            if (!string.IsNullOrEmpty(cmd)) RunCmd(cmd);
        }

        private void RunCmd(string command)
        {
            Process.Start("cmd.exe", $"/c {command} & pause");
        }

        private void btnPaste_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;

                btnOK_Click(sender, e);
            }
        }

        private void lnkPing_MouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                lnkPing_Click(sender, e);
            }
            else if (e.Button == MouseButtons.Middle)
            {
                PingPP secondForm = new PingPP();
                secondForm.Show();
            }
            else if (e.Button == MouseButtons.Right)
            {
                string command = NetworkTestSettingsDialog.ShowPing(this, GetFormattedIP());
                if (!string.IsNullOrEmpty(command)) RunCmd(command);
            }
        }

        private void lnkTracert_MouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                lnkTracert_Click(sender, e);
            }
            else if (e.Button == MouseButtons.Middle)
            {
                Trace secondForm = new Trace();
                secondForm.Show();
            }
            else if (e.Button == MouseButtons.Right)
            {
                string command = NetworkTestSettingsDialog.ShowTrace(this, GetFormattedIP());
                if (!string.IsNullOrEmpty(command)) RunCmd(command);
            }
        }

        private void lnkNetworkTool_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter && e.KeyCode != Keys.Space) return;

            e.Handled = true;
            e.SuppressKeyPress = true;
            if (sender == lnkPing) lnkPing_Click(sender, e);
            else if (sender == lnkTracert) lnkTracert_Click(sender, e);
        }

        private void lnkCustomSearch_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right) return;

            string ip = GetFormattedIP();
            txtIP.Text = ip;
            if (string.IsNullOrEmpty(ip)) return;

            SystemSounds.Beep.Play();
            string template = AppSettings.GetFindIPSearchUrl(e.Button == MouseButtons.Left);
            string url = AppSettings.ApplySearchIpTemplate(template, ip);

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法打开搜索链接：" + ex.Message, "搜索失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void txtResult1_TextChanged(object sender, EventArgs e)
        {
            toolTip1.SetToolTip(txtResult1, txtResult1.Text);
        }

        private void txtResult2_TextChanged(object sender, EventArgs e)
        {
            toolTip1.SetToolTip(txtResult2, txtResult2.Text);
        }
    }
}
