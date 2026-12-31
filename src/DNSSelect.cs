using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace NetInfoCheckerX
{
    public partial class DNSSelect : Form
    {
        private static int WritePrivateProfileString(string section, string key, string value, string filePath)
            => IniFileHelper.WritePrivateProfileString(section, key, value, filePath);
        private static int GetPrivateProfileString(string section, string key, string defaultValue,
            StringBuilder buffer, int size, string filePath)
            => IniFileHelper.GetPrivateProfileString(section, key, defaultValue, buffer, size, filePath);
        private string IniPath => Path.Combine(Application.StartupPath, "NetInfoCheckerX.ini");
        private const string IniSection = "DNSSelect";
        private const string SystemDefaultNic = "系统默认 (兼容模式)";

        private void SaveSettings()
        {
            try
            {
                if (!string.IsNullOrEmpty(comboTLD.Text))
                    WritePrivateProfileString(IniSection, "TLD", comboTLD.Text, IniPath);
                WritePrivateProfileString(IniSection, "Timeout", txtTimeout.Text, IniPath);
                if (radioDOH1.Checked) WritePrivateProfileString(IniSection, "Mode1", "DOH", IniPath);
                else WritePrivateProfileString(IniSection, "Mode1", "DNS", IniPath);
                if (radioDOH2.Checked) WritePrivateProfileString(IniSection, "Mode2", "DOH", IniPath);
                else WritePrivateProfileString(IniSection, "Mode2", "DNS", IniPath);
                if (radioDOH3.Checked) WritePrivateProfileString(IniSection, "Mode3", "DOH", IniPath);
                else WritePrivateProfileString(IniSection, "Mode3", "DNS", IniPath);
                if (radioDOH4.Checked) WritePrivateProfileString(IniSection, "Mode4", "DOH", IniPath);
                else WritePrivateProfileString(IniSection, "Mode4", "DNS", IniPath);
                if (!string.IsNullOrEmpty(comboServer1.Text))
                    WritePrivateProfileString(IniSection, "Server1", comboServer1.Text, IniPath);
                if (!string.IsNullOrEmpty(comboServer2.Text))
                    WritePrivateProfileString(IniSection, "Server2", comboServer2.Text, IniPath);
                if (!string.IsNullOrEmpty(comboServer3.Text))
                    WritePrivateProfileString(IniSection, "Server3", comboServer3.Text, IniPath);
                if (!string.IsNullOrEmpty(comboServer4.Text))
                    WritePrivateProfileString(IniSection, "Server4", comboServer4.Text, IniPath);
            }
            catch { }
        }

        private void LoadSettings()
        {
            try
            {
                var sb = new StringBuilder(256);
                string val;
                GetPrivateProfileString(IniSection, "TLD", "", sb, sb.Capacity, IniPath);
                string tld = sb.ToString();
                if (!string.IsNullOrEmpty(tld) && comboTLD.Items.Count > 0)
                {
                    int idx = -1;
                    for (int i = 0; i < comboTLD.Items.Count; i++)
                        if (comboTLD.Items[i].ToString() == tld) { idx = i; break; }
                    if (idx >= 0) comboTLD.SelectedIndex = idx;
                    else comboTLD.Text = tld;
                }
                GetPrivateProfileString(IniSection, "Timeout", "", sb, sb.Capacity, IniPath);
                if (!string.IsNullOrEmpty(val = sb.ToString())) txtTimeout.Text = val;
                GetPrivateProfileString(IniSection, "Mode1", "", sb, sb.Capacity, IniPath);
                if (!string.IsNullOrEmpty(val = sb.ToString())) { if (val == "DOH") radioDOH1.Checked = true; else if (val == "DNS") radioDNS1.Checked = true; }
                GetPrivateProfileString(IniSection, "Mode2", "", sb, sb.Capacity, IniPath);
                if (!string.IsNullOrEmpty(val = sb.ToString())) { if (val == "DOH") radioDOH2.Checked = true; else if (val == "DNS") radioDNS2.Checked = true; }
                GetPrivateProfileString(IniSection, "Mode3", "", sb, sb.Capacity, IniPath);
                if (!string.IsNullOrEmpty(val = sb.ToString())) { if (val == "DOH") radioDOH3.Checked = true; else if (val == "DNS") radioDNS3.Checked = true; }
                GetPrivateProfileString(IniSection, "Mode4", "", sb, sb.Capacity, IniPath);
                if (!string.IsNullOrEmpty(val = sb.ToString())) { if (val == "DOH") radioDOH4.Checked = true; else if (val == "DNS") radioDNS4.Checked = true; }
                GetPrivateProfileString(IniSection, "Server1", "", sb, sb.Capacity, IniPath);
                if (!string.IsNullOrEmpty(val = sb.ToString())) RestoreComboText(comboServer1, val);
                GetPrivateProfileString(IniSection, "Server2", "", sb, sb.Capacity, IniPath);
                if (!string.IsNullOrEmpty(val = sb.ToString())) RestoreComboText(comboServer2, val);
                GetPrivateProfileString(IniSection, "Server3", "", sb, sb.Capacity, IniPath);
                if (!string.IsNullOrEmpty(val = sb.ToString())) RestoreComboText(comboServer3, val);
                GetPrivateProfileString(IniSection, "Server4", "", sb, sb.Capacity, IniPath);
                if (!string.IsNullOrEmpty(val = sb.ToString())) RestoreComboText(comboServer4, val);
            }
            catch { }
        }

        private void RestoreComboText(ComboBox combo, string text)
        {
            for (int i = 0; i < combo.Items.Count; i++)
                if (combo.Items[i].ToString() == text) { combo.SelectedIndex = i; return; }
            combo.Text = text;
        }
        private bool isTesting = false;
        private int remainingSeconds = 300;
        private CancellationTokenSource cts;

        private static readonly Random globalRnd = new Random();

        public enum TestResultStatus
        {
            Success,
            LogicError,
            NetworkError
        }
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
        public DNSSelect()
        {
            InitializeComponent();
            GuideWindows.Bind(this, lnkGuide);
        }

        private void DNSSelect_Load(object sender, EventArgs e)
        {
            this.MouseDown += MyMouseDown;
            pictureBox1.MouseDown += MyMouseDown;
            this.MinimumSize = this.Size;
            timer2.Start();

            CloudControl.LoadDNSTLD(comboTLD);
            CloudControl.LoadDNSServers(comboServer1);
            CloudControl.LoadDNSServers(comboServer2);
            CloudControl.LoadDNSServers(comboServer3);
            CloudControl.LoadDNSServers(comboServer4);

            DNSSelectLoadALL();
            comboLocalEnd.SelectedItem = SystemDefaultNic;
            CloudControl.UsedTimesCounter("DNS真选");
            LoadSettings();
        }

        // 自动刷新网卡：当系统网卡变化导致选中网卡不存在时，刷新列表并恢复默认
        private void EnsureSelectedNICValid()
        {
            string selectedText = comboLocalEnd.Text;
            if (string.IsNullOrEmpty(selectedText) || selectedText == SystemDefaultNic) return;
            if (selectedText.Contains("Any") || selectedText.StartsWith("0.0.0.0") || selectedText.StartsWith("::")) return;

            comboLocalEnd.Text = "0.0.0.0 (Any)";
            DNSSelectLoadALL();

            bool found = false;
            foreach (var item in comboLocalEnd.Items)
            {
                if (item.ToString() == selectedText)
                {
                    comboLocalEnd.SelectedItem = item;
                    found = true;
                    break;
                }
            }
            if (!found && comboLocalEnd.Items.Count > 0) comboLocalEnd.SelectedIndex = 0;
        }

        private void DNSSelectLoadALL()
        {
            comboLocalEnd.Items.Clear();
            comboLocalEnd.Items.Add("0.0.0.0 (Any)");
            comboLocalEnd.Items.Add(":: (IPv6 Any)");
            comboLocalEnd.Items.Add(SystemDefaultNic);
            if (comboLocalEnd.Items.Count > 0) comboLocalEnd.SelectedIndex = 0;
            lblExeName.Text = Global.exeName + " " + Global.Version;
            DrawLatencyLegend(richServer4);
            label2.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | 耗时(ms)";

            //获取本机所有网卡
            try
            {
                foreach (NicAddressInfo nicAddress in NicHelper.GetUsableIPAddresses())
                {
                    comboLocalEnd.Items.Add(nicAddress.DisplayText);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("获取网卡列表失败: " + ex.Message);
            }
            // 开发调试服务器列表（仅在窗口载入时加载一次，此处不再重复加载）
            CloudControl.ApplyDevTitle(this);
        }

        private void lblLocalEnd_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right || isTesting) return;
            string selectedText = comboLocalEnd.Text;
            DNSSelectLoadALL();
            foreach (object item in comboLocalEnd.Items)
            {
                if (item.ToString() == selectedText)
                {
                    comboLocalEnd.SelectedItem = item;
                    break;
                }
            }
            toolTip1.Show("网卡列表已刷新", lblLocalEnd, 0, lblLocalEnd.Height, 800);
        }

        private async void btnStart_Click(object sender, EventArgs e)
        {
            if (!isTesting)
            {
                EnsureSelectedNICValid();

                string tld = comboTLD.Text;
                if (string.IsNullOrEmpty(tld)) { MessageBox.Show("请填入根域名"); return; }

                int timeout;
                if (!int.TryParse(txtTimeout.Text, out timeout)) timeout = 1000;

                string selectedIpInfo = comboLocalEnd.Text;
                string finalIp = selectedIpInfo.Split(' ')[0];

                if (finalIp == "0.0.0.0" || finalIp == "::")
                {
                    AddressFamily family = (finalIp == "0.0.0.0") ? AddressFamily.InterNetwork : AddressFamily.InterNetworkV6;
                    string realIp = GetRoutingLocalIp(family);

                    if (!string.IsNullOrEmpty(realIp))
                    {
                        for (int i = 0; i < comboLocalEnd.Items.Count; i++)
                        {
                            if (comboLocalEnd.Items[i].ToString().Split(' ')[0] == realIp)
                            {
                                comboLocalEnd.SelectedIndex = i;
                                finalIp = realIp;
                                break;
                            }
                        }
                    }
                }

                IPAddress bindAddress = null;
                if (selectedIpInfo != SystemDefaultNic && !IPAddress.TryParse(finalIp, out bindAddress))
                {
                    MessageBox.Show("请选择有效的网卡地址或系统默认（兼容模式）。");
                    return;
                }

                isTesting = true;
                btnStart.Text = "停止";
                ToggleUI(false);
                this.Text = Global.isUnlimitedTime
                    ? "DNS真选测速 ✧ NICX (0)"
                    : "DNS真选测速 ✧ NICX (300)";
                CloudControl.ApplyDevTitle(this);
                cts = new CancellationTokenSource();
                CancellationToken token = cts.Token;
                remainingSeconds = Global.isUnlimitedTime ? 0 : 300;
                foreach (var box in new[] { richServer1, richServer2, richServer3, richServer4 })
                {
                    box.Clear();
                    toolTip1.SetToolTip(box, null);
                }
                timer1.Start();
                for (int i = 1; i <= 4; i++)
                {
                    if (token.IsCancellationRequested) break;

                    ComboBox cb = (ComboBox)this.Controls.Find("comboServer" + i, true)[0];
                    RadioButton rbDoh = (RadioButton)this.Controls.Find("radioDOH" + i, true)[0];
                    RichTextBox rtb = (RichTextBox)this.Controls.Find("richServer" + i, true)[0];

                    if (!string.IsNullOrEmpty(cb.Text))
                    {
                        string serverAddr = cb.Text;
                        bool isDohMode = rbDoh.Checked;
                        toolTip1.SetToolTip(rtb, $"{serverAddr}\r\n等待首次解析…");

                        _ = Task.Run(async () =>
                        {
                            await StartTestLoop(rtb, serverAddr, isDohMode, tld, bindAddress, timeout, token);
                        }, token);
                    }

                    await Task.Delay(250);
                }
            }
            else
            {
                StopTesting();
            }
        }

        private sealed class QueryResult
        {
            public long Elapsed = -1;
            public TestResultStatus Status = TestResultStatus.NetworkError;
            public List<string> Addresses = new List<string>();
            public string Error;

            public string Describe(bool ipv6)
            {
                string title = ipv6 ? "IPv6 (AAAA)" : "IPv4 (A)";
                string text = Elapsed < 0 ? title : $"{title} {Elapsed} ms";
                if (Addresses.Count > 0)
                {
                    var lines = DNSTest.ChunkLines(Addresses, ipv6 ? 2 : 4);
                    text += $" ({Addresses.Count}):\r\n    " + string.Join("\r\n    ", lines);
                }
                else if (string.IsNullOrEmpty(Error))
                    text += ": 无记录";

                if (!string.IsNullOrEmpty(Error))
                    text += "\r\n    " + Error;
                return text;
            }
        }

        private static async Task<IPAddress> ResolveServerAsync(string server, IPAddress bindAddress)
        {
            AddressFamily? family = bindAddress?.AddressFamily;
            IPAddress address;
            if (server == "系统默认")
            {
                address = NicHelper.GetFirstSystemDns(family ?? AddressFamily.InterNetwork);
                if (address == null && !family.HasValue)
                    address = NicHelper.GetFirstSystemDns(AddressFamily.InterNetworkV6);
            }
            else if (!IPAddress.TryParse(server, out address))
            {
                var hosts = await Dns.GetHostAddressesAsync(server);
                address = Array.Find(hosts, host => !family.HasValue || host.AddressFamily == family.Value);
            }

            if (address == null || (family.HasValue && address.AddressFamily != family.Value))
                throw new InvalidOperationException("未找到与所选网卡地址族匹配的 DNS 服务器。");
            return address;
        }

        private static QueryResult UdpDnsTest(IPAddress server, string domain, IPAddress bindAddress,
            int timeout, bool ipv6, CancellationToken token)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                using (var socket = new Socket(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp))
                using (token.Register(() => socket.Close()))
                {
                    if (bindAddress != null)
                        socket.Bind(new IPEndPoint(bindAddress, 0));
                    socket.Connect(server, 53);
                    socket.ReceiveTimeout = timeout;
                    byte[] request = DNSTest.BuildDnsQuery(domain, ipv6);
                    byte[] response = new byte[65535];
                    var sw = Stopwatch.StartNew();
                    socket.Send(request);
                    int length = socket.Receive(response);
                    sw.Stop();

                    if (length < 12 || response[0] != request[0] || response[1] != request[1] ||
                        (response[2] & 0x80) == 0)
                        return new QueryResult { Error = "无效的 DNS 响应" };

                    int code = response[3] & 15;
                    var addresses = ipv6 ? DNSTest.ParseDnsAAAARecords(response, length)
                                         : DNSTest.ParseDnsARecords(response, length);
                    return CreateResult(sw.ElapsedMilliseconds, code, addresses, (response[2] & 2) != 0, null);
                }
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
            {
                return new QueryResult { Error = $"查询超时（{timeout} ms）" };
            }
            catch (Exception ex)
            {
                return new QueryResult { Error = ex.GetBaseException().Message };
            }
        }

        private sealed class DohResponse
        {
            public int? Status { get; set; }
            public bool TC { get; set; }
            public string Comment { get; set; }
            public DohRecord[] Answer { get; set; }
        }

        private sealed class DohRecord
        {
            public int Type { get; set; }
            public string Data { get; set; }
        }

        private static QueryResult CreateResult(long elapsed, int code, List<string> addresses,
            bool truncated, string comment)
        {
            var errors = new List<string>();
            switch (code)
            {
                case 0: break;
                case 1: errors.Add("格式错误 (FORMERR)"); break;
                case 2: errors.Add("服务器故障 (SERVFAIL)"); break;
                case 3: errors.Add("域名不存在 (NXDOMAIN)"); break;
                case 4: errors.Add("不支持该查询 (NOTIMP)"); break;
                case 5: errors.Add("服务器拒绝查询 (REFUSED)"); break;
                default: errors.Add($"解析失败 (RCODE {code})"); break;
            }
            if (truncated) errors.Add("服务器返回的响应已截断 (TC)");
            if (!string.IsNullOrWhiteSpace(comment)) errors.Add(comment);
            return new QueryResult
            {
                Elapsed = elapsed,
                Status = code == 0 ? TestResultStatus.Success : TestResultStatus.LogicError,
                Addresses = addresses.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Error = string.Join("\r\n    ", errors)
            };
        }

        private static async Task<QueryResult> DohDnsTest(string baseUrl, string domain,
            int timeout, bool ipv6, CancellationToken token)
        {
            int queryType = ipv6 ? 28 : 1;
            string url = baseUrl;
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;
            if (!url.Contains("/resolve") && !url.Contains("/dns-query")) url = url.TrimEnd('/') + "/resolve";
            url += (url.Contains("?") ? "&" : "?") + $"name={Uri.EscapeDataString(domain)}&type={queryType}";

            try
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    deadline.CancelAfter(timeout);
                    var sw = Stopwatch.StartNew();
                    string json = await HttpHelper.SendAsync(url, deadline.Token);
                    sw.Stop();
                    deadline.Token.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(json))
                        return new QueryResult { Error = "DoH 服务器返回空响应" };
                    if (!json.TrimStart().StartsWith("{", StringComparison.Ordinal))
                        return new QueryResult { Error = json };

                    var response = new JavaScriptSerializer().Deserialize<DohResponse>(json);
                    if (response == null || (response.Status == null && response.Answer == null))
                        return new QueryResult { Error = "无效的 DoH 响应: " + json };

                    var addresses = new List<string>();
                    var family = ipv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;
                    foreach (var record in response.Answer ?? Array.Empty<DohRecord>())
                    {
                        if (record?.Type == queryType && IPAddress.TryParse(record.Data, out var ip) &&
                            ip.AddressFamily == family)
                            addresses.Add(ip.ToString());
                    }
                    var result = CreateResult(sw.ElapsedMilliseconds, response.Status ?? 0,
                        addresses, response.TC, response.Comment);
                    if (response.Answer == null) result.Status = TestResultStatus.LogicError;
                    return result;
                }
            }
            catch (OperationCanceledException)
            {
                return new QueryResult { Error = $"查询超时（{timeout} ms）" };
            }
            catch (Exception ex)
            {
                return new QueryResult { Error = ex.GetBaseException().Message };
            }
        }

        //修改测试UI开关
        private void ToggleUI(bool v)
        {
            comboLocalEnd.Enabled = v;
            comboTLD.Enabled = v;
            txtTimeout.Enabled = v;
            comboServer1.Enabled = v;
            comboServer2.Enabled = v;
            comboServer3.Enabled = v;
            comboServer4.Enabled = v;
            radioDNS1.Enabled = v;
            radioDNS2.Enabled = v;
            radioDNS3.Enabled = v;
            radioDNS4.Enabled = v;
            radioDOH1.Enabled = v;
            radioDOH2.Enabled = v;
            radioDOH3.Enabled = v;
            radioDOH4.Enabled = v;
        }

        private void StopTesting()
        {
            isTesting = false;
            cts?.Cancel();
            cts?.Dispose();
            cts = null;
            timer1.Stop();
            this.Text = "DNS真选测速 ✧ NICX (已停止)";
            CloudControl.ApplyDevTitle(this);
            btnStart.Text = "开测";
            ToggleUI(true); // 恢复输入框
        }

        //循环测试方法
        private async Task StartTestLoop(RichTextBox targetRtb, string server, bool isDoh, string tld,
            IPAddress bindAddress, int timeout, CancellationToken token)
        {

            while (!token.IsCancellationRequested)
            {
                // 💡 使用类级别的 globalRnd
                string fullDomain = $"{GenerateRandomString(globalRnd.Next(4, 32), globalRnd)}.{tld}";
                Console.WriteLine(fullDomain);

                QueryResult a;
                QueryResult aaaa;
                string serverInfo = isDoh ? $"DoH 服务器: {server}" : $"DNS 服务器: {server}";
                try
                {
                    IPAddress endpoint = isDoh ? null : await ResolveServerAsync(server, bindAddress);
                    if (token.IsCancellationRequested) break;
                    if (endpoint != null && !IPAddress.TryParse(server, out _))
                        serverInfo += $" ({endpoint})";

                    Task<QueryResult> QueryAsync(bool ipv6)
                    {
                        if (isDoh) return DohDnsTest(server, fullDomain, timeout, ipv6, token);
                        return Task.Run(() => UdpDnsTest(endpoint, fullDomain, bindAddress, timeout, ipv6, token));
                    }

                    var results = await Task.WhenAll(QueryAsync(false), QueryAsync(true));
                    a = results[0];
                    aaaa = results[1];
                }
                catch (Exception ex)
                {
                    a = aaaa = new QueryResult { Error = ex.GetBaseException().Message };
                }

                if (token.IsCancellationRequested) break;

                // 保持测速栏的 A 查询计时口径，悬停时同时展示同一轮的 AAAA 结果。
                string textToShow = a.Status == TestResultStatus.NetworkError ? "失败" : a.Elapsed.ToString();
                string tooltip = $"{serverInfo}\r\n最新查询: {fullDomain}\r\n{a.Describe(false)}\r\n{aaaa.Describe(true)}";
                AppendResult(targetRtb, textToShow, a.Elapsed, a.Status, tooltip, token);

                try { await Task.Delay(1000, token); } catch { break; }
            }
        }

        // 输出颜色文本到对应文本框
        private void AppendResult(RichTextBox rtb, string text, long ms, TestResultStatus status,
            string tooltip, CancellationToken token)
        {
            if (rtb.IsDisposed) return;
            rtb.Invoke(new Action(() =>
            {
                if (token.IsCancellationRequested) return;
                toolTip1.SetToolTip(rtb, tooltip);
                rtb.SelectionStart = rtb.TextLength;
                rtb.SelectionLength = 0;

                if (status == TestResultStatus.NetworkError) rtb.SelectionColor = Color.Red;
                else if (ms <= 25) rtb.SelectionColor = Color.Lime;
                else if (ms <= 50) rtb.SelectionColor = Color.MediumSpringGreen;
                else if (ms <= 100) rtb.SelectionColor = Color.FromArgb(185, 210, 50);
                else if (ms <= 200) rtb.SelectionColor = Color.Gold;
                else if (ms <= 500) rtb.SelectionColor = Color.Orange;
                else rtb.SelectionColor = Color.Tomato;

                rtb.SelectionFont = new Font(rtb.Font, status == TestResultStatus.Success ? FontStyle.Regular : FontStyle.Italic);

                rtb.AppendText(text + ", ");
                rtb.ScrollToCaret();
            }));
        }

        // 在指定的 RichTextBox 中绘制延迟颜色对比图
        private void DrawLatencyLegend(RichTextBox rtb)
        {
            if (rtb == null) return;

            rtb.Invoke(new Action(() =>
            {
                rtb.Clear();

                // 定义颜色和对应文字的数组
                var legendItems = new[]
                {
            new { Text = "延迟颜色对照 ", Color = Color.LightYellow },
            new { Text = "≤25", Color = Color.Lime },
            new { Text = "50", Color = Color.MediumSpringGreen },
            new { Text = "100", Color = Color.FromArgb(185, 210, 50) },
            new { Text = "200", Color = Color.Gold },
            new { Text = "500", Color = Color.Orange },
            new { Text = ">500ms", Color = Color.Tomato },
            new { Text = "超时/失败", Color = Color.Red }
        };

                for (int i = 0; i < legendItems.Length; i++)
                {
                    var item = legendItems[i];

                    // 设置颜色
                    rtb.SelectionColor = item.Color;
                    // 设置加粗（对照表加粗一点更好看）
                    rtb.SelectionFont = new Font(rtb.Font, FontStyle.Bold);

                    // 写入文字
                    rtb.AppendText(item.Text);

                    // 如果不是最后一项，加一个分隔符
                    if (i < legendItems.Length - 1)
                    {
                        rtb.SelectionColor = Color.Gray; // 分隔符用灰色
                        rtb.SelectionFont = new Font(rtb.Font, FontStyle.Regular);
                        rtb.AppendText(" | ");
                    }
                }

                rtb.ScrollToCaret();
            }));
        }
        // 查找系统预期的出口 IP
        private string GetRoutingLocalIp(AddressFamily family)
        {
            try
            {
                // 尝试连接一个公网 IP（并不真正发送数据）
                IPAddress target = (family == AddressFamily.InterNetwork)
                    ? IPAddress.Parse("8.8.8.8")
                    : IPAddress.Parse("2001:4860:4860::8888");

                using (var socket = new Socket(family, SocketType.Dgram, ProtocolType.Udp))
                {
                    socket.Connect(target, 53);
                    if (socket.LocalEndPoint is IPEndPoint localEndPoint)
                    {
                        return localEndPoint.Address.ToString();
                    }
                }
            }
            catch
            {
                // 如果没有该协议族的出口（比如没开启IPv6），就返回空
            }
            return null;
        }
        private void timer1_Tick(object sender, EventArgs e)
        {
            if (Global.isUnlimitedTime)
            {
                remainingSeconds++;
                this.Text = $"DNS真选测速 ✧ NICX ({remainingSeconds})";
                CloudControl.ApplyDevTitle(this);
            }
            else
            {
                remainingSeconds--;
                if (remainingSeconds <= 0)
                {
                    StopTesting();
                }
                else
                {
                    this.Text = $"DNS真选测速 ✧ NICX ({remainingSeconds})";
                    CloudControl.ApplyDevTitle(this);
                }
            }
        }
        //随机字符串
        private string GenerateRandomString(int length, Random random)
        {
            const string chars = "abcdefghijklmnopqrstuvwxyz0123456789";
            char[] result = new char[length];

            for (int i = 0; i < length; i++)
            {
                result[i] = chars[random.Next(chars.Length)];
            }

            // 确保不以数字开头（符合域名规范）
            if (char.IsDigit(result[0]))
            {
                // 如果以数字开头，替换为字母
                result[0] = chars[random.Next(26)]; // 只取字母部分
            }

            return new string(result);
        }
        private void comboLocalEnd_SelectedIndexChanged(object sender, EventArgs e)
        {

        }

        private void DNSSelect_FormClosing(object sender, FormClosingEventArgs e)
        {
            SaveSettings();
            timer1.Stop();
            timer1.Dispose();
            timer2.Stop();
            timer2.Dispose();
            StopTesting();
        }

        private void timer2_Tick(object sender, EventArgs e)
        {
            label2.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | 耗时(ms)";
        }

        private void lblTLD_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                if (isTesting)
                {
                    StopTesting();
                }

                Point currentPkgLocation = this.Location;

                DNSSelect newForm = new DNSSelect();

                newForm.StartPosition = FormStartPosition.Manual;
                newForm.Location = currentPkgLocation;

                newForm.Show();

                this.Close();
                this.Dispose();
            }
        }

        private void lblTLD_DoubleClick(object sender, EventArgs e)
        {
            ComboItemPicker.SelectItem(comboTLD, "根域名");
        }
    }
}
