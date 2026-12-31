using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using Open.Nat;

namespace NetInfoCheckerX
{
    public partial class UPnP : Form
    {
        private const string WindowTitle = "UPnP控制台 ✧ NetInfoCheckerX";
        private int _refreshCountdown;
        private NatDevice _device;
        private CancellationTokenSource _discoveryCancellation;
        private int _discoveryGeneration;
        private bool _updatingIpLists;
        private bool _updatingServerSelection;
        private bool _isDiscovering;
        private bool _controlsBusy;
        private CancellationTokenSource _mappingReadCancellation;
        private bool _loadingSettings;

        private sealed class UpnpServerEntry
        {
            internal IPEndPoint EndPoint;
            internal Uri ControlUri;
            internal NatDevice Device;
            public override string ToString() => EndPoint.ToString();
        }
        private bool _suppressNameUpdate = true;
        private SemaphoreSlim _scanSemaphore = new SemaphoreSlim(100);
        private bool _isConfirmingDelete = false;
        private DateTime _lastDelClickTime;
        private bool _isConfirmingDeleteAll = false;
        private DateTime _lastDelAllClickTime;
        private ContextMenuStrip gridCopyMenu;

        // 反射缓存：绕过 SSDP，直接从 TCP 端口拉取 UPnP 设备描述 XML
        private static System.Reflection.MethodInfo _cachedBuildMethod;
        private static System.Reflection.ConstructorInfo _cachedDeviceCtor;
        private static PropertyInfo _cachedControlUriProperty;
        private static PropertyInfo _cachedHostEndPointProperty;
        private static volatile object _cachedSearcher;
        private static readonly object _reflectionLock = new object();

        private static long WritePrivateProfileString(string section, string key, string val, string filePath)
            => IniFileHelper.WritePrivateProfileString(section, key, val, filePath);
        private static int GetPrivateProfileString(string section, string key, string def, System.Text.StringBuilder retVal, int size, string filePath)
            => IniFileHelper.GetPrivateProfileString(section, key, def, retVal, size, filePath);

        private string _iniPath = Path.Combine(Application.StartupPath, "NetInfoCheckerX.ini");
        private const string SettingsSection = "UPnP";
        private const string ClientIpPlaceholder = "{ClientIP}";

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
        private string ReadConfig(string section, string key)
        {
            var temp = new System.Text.StringBuilder(255);
            GetPrivateProfileString(section, key, "", temp, 255, _iniPath);
            return temp.ToString();
        }

        private void SaveSettings()
        {
            try
            {
                WritePrivateProfileString(SettingsSection, "ClientPort", numClientPort.Value.ToString(), _iniPath);
                WritePrivateProfileString(SettingsSection, "PublicPort", numPublicPort.Value.ToString(), _iniPath);
                WritePrivateProfileString(SettingsSection, "TCP", chkTCP.Checked ? "1" : "0", _iniPath);
                WritePrivateProfileString(SettingsSection, "UDP", chkUDP.Checked ? "1" : "0", _iniPath);
                WritePrivateProfileString(SettingsSection, "LeaseTime", comboTime.Text, _iniPath);

                // 默认映射名包含客户端 IP；用占位符保存后，启动时改用当前 IP 还原。
                string mappingName = txtName.Text ?? string.Empty;
                string clientIp = comboCilentIP.Text;
                if (!string.IsNullOrEmpty(clientIp))
                    mappingName = mappingName.Replace(clientIp, ClientIpPlaceholder);
                WritePrivateProfileString(SettingsSection, "MappingName", mappingName, _iniPath);
                WritePrivateProfileString(SettingsSection, "MappingNameSaved", "1", _iniPath);
            }
            catch { }
        }

        private void LoadSettings()
        {
            _loadingSettings = true;
            _suppressNameUpdate = true;
            bool restoredMappingName = false;
            try
            {
                string value = ReadConfig(SettingsSection, "ClientPort");
                if (decimal.TryParse(value, out decimal clientPort) &&
                    clientPort >= numClientPort.Minimum && clientPort <= numClientPort.Maximum)
                    numClientPort.Value = clientPort;

                value = ReadConfig(SettingsSection, "PublicPort");
                if (decimal.TryParse(value, out decimal publicPort) &&
                    publicPort >= numPublicPort.Minimum && publicPort <= numPublicPort.Maximum)
                    numPublicPort.Value = publicPort;

                bool tcp = ReadConfig(SettingsSection, "TCP") != "0";
                bool udp = ReadConfig(SettingsSection, "UDP") == "1";
                if (tcp || udp)
                {
                    chkTCP.Checked = tcp;
                    chkUDP.Checked = udp;
                }

                string leaseTime = ReadConfig(SettingsSection, "LeaseTime");
                if (!string.IsNullOrEmpty(leaseTime))
                {
                    int index = comboTime.Items.IndexOf(leaseTime);
                    if (index >= 0) comboTime.SelectedIndex = index;
                }

                string mappingName = ReadConfig(SettingsSection, "MappingName");
                if (ReadConfig(SettingsSection, "MappingNameSaved") == "1")
                {
                    txtName.Text = mappingName.Replace(ClientIpPlaceholder, comboCilentIP.Text);
                    restoredMappingName = true;
                }
            }
            catch { }
            finally
            {
                _loadingSettings = false;
                _suppressNameUpdate = false;
                if (!restoredMappingName) UpdateMappingName();
            }
        }

        public UPnP()
        {
            InitializeComponent();
            SetupGridCopyMenu();
        }

        private void ApplyUPnPTheme()
        {
            bool isLight = Global.isThemelight;
            Color foreground = isLight ? Global.colorBlack : Global.colorWhite;
            Color formBackground = isLight ? Global.themeLight : Global.themeBlack;
            Color controlBackground = isLight ? SystemColors.Window : Color.FromArgb(32, 32, 32);
            Color headerBackground = isLight ? SystemColors.Control : Color.FromArgb(45, 45, 48);
            Color alternateBackground = isLight ? Color.FromArgb(248, 248, 248) : Color.FromArgb(25, 25, 25);
            Color accent = isLight ? Global.Yumeyo : Global.Yumeyo2;
            Color accentText = GetReadableTextColor(accent);

            BackColor = formBackground;
            ForeColor = foreground;

            foreach (Control control in new Control[]
            {
                lblPublicPort, lblClientIP, lblName, lblTime, lblClientPort,
                label1, lblUPnPServer, chkTCP, chkUDP
            })
            {
                control.BackColor = Color.Transparent;
                control.ForeColor = foreground;
            }

            foreach (NumericUpDown numeric in new[] { numClientPort, numPublicPort })
            {
                numeric.BackColor = controlBackground;
                numeric.ForeColor = foreground;
                numeric.BorderStyle = isLight ? BorderStyle.Fixed3D : BorderStyle.FixedSingle;
            }

            foreach (TextBox textBox in new[] { txtName })
            {
                textBox.BackColor = controlBackground;
                textBox.ForeColor = foreground;
                textBox.BorderStyle = isLight ? BorderStyle.Fixed3D : BorderStyle.FixedSingle;
            }

            foreach (ComboBox comboBox in new[] { comboCilentIP, comboTime, comboNIC, comboUPnPServer })
            {
                comboBox.BackColor = controlBackground;
                comboBox.ForeColor = foreground;
                comboBox.FlatStyle = isLight ? FlatStyle.Standard : FlatStyle.Flat;
            }

            foreach (Button button in new[] { btnCreate, btnDel, btnRefresh, btnRefreshNIC, btnDelAll })
            {
                ApplyUPnPButtonTheme(button);
            }

            dataGridView1.EnableHeadersVisualStyles = false;
            dataGridView1.BackgroundColor = controlBackground;
            dataGridView1.GridColor = isLight ? Color.FromArgb(210, 210, 210) : Color.FromArgb(65, 65, 65);
            dataGridView1.ColumnHeadersDefaultCellStyle.BackColor = headerBackground;
            dataGridView1.ColumnHeadersDefaultCellStyle.ForeColor = foreground;
            dataGridView1.ColumnHeadersDefaultCellStyle.SelectionBackColor = headerBackground;
            dataGridView1.ColumnHeadersDefaultCellStyle.SelectionForeColor = foreground;
            dataGridView1.RowHeadersDefaultCellStyle.BackColor = headerBackground;
            dataGridView1.RowHeadersDefaultCellStyle.ForeColor = foreground;
            dataGridView1.RowHeadersDefaultCellStyle.SelectionBackColor = accent;
            dataGridView1.RowHeadersDefaultCellStyle.SelectionForeColor = accentText;
            dataGridView1.DefaultCellStyle.BackColor = controlBackground;
            dataGridView1.DefaultCellStyle.ForeColor = foreground;
            dataGridView1.DefaultCellStyle.SelectionBackColor = accent;
            dataGridView1.DefaultCellStyle.SelectionForeColor = accentText;
            dataGridView1.RowsDefaultCellStyle.BackColor = controlBackground;
            dataGridView1.RowsDefaultCellStyle.ForeColor = foreground;
            dataGridView1.RowsDefaultCellStyle.SelectionBackColor = accent;
            dataGridView1.RowsDefaultCellStyle.SelectionForeColor = accentText;
            dataGridView1.AlternatingRowsDefaultCellStyle.BackColor = alternateBackground;
            dataGridView1.AlternatingRowsDefaultCellStyle.ForeColor = foreground;
            dataGridView1.AlternatingRowsDefaultCellStyle.SelectionBackColor = accent;
            dataGridView1.AlternatingRowsDefaultCellStyle.SelectionForeColor = accentText;
        }

        private void ApplyUPnPButtonTheme(Button button)
        {
            bool isLight = Global.isThemelight;
            Color foreground = isLight ? Global.colorBlack : Global.colorWhite;
            Color accent = isLight ? Global.Yumeyo : Global.Yumeyo2;

            if (isLight)
            {
                button.ForeColor = SystemColors.ControlText;
                button.BackColor = SystemColors.Control;
                button.FlatStyle = FlatStyle.Standard;
                button.UseVisualStyleBackColor = true;
            }
            else
            {
                button.ForeColor = foreground;
                button.UseVisualStyleBackColor = false;
                button.FlatStyle = FlatStyle.Flat;
                button.BackColor = Color.FromArgb(60, 60, 60);
                button.FlatAppearance.BorderColor = Color.FromArgb(120, 120, 120);
                button.FlatAppearance.MouseOverBackColor = accent;
            }
        }

        private static Color GetReadableTextColor(Color background)
        {
            int brightness = (background.R * 299 + background.G * 587 + background.B * 114) / 1000;
            return brightness >= 150 ? Color.Black : Color.White;
        }

        private void SetupGridCopyMenu()
        {
            gridCopyMenu = new ContextMenuStrip(components);
            ToolStripMenuItem copyItem = new ToolStripMenuItem("复制");
            copyItem.Click += (sender, e) => CopyCurrentCell();
            gridCopyMenu.Items.Add(copyItem);

            dataGridView1.MouseDown += (sender, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                DataGridView.HitTestInfo hit = dataGridView1.HitTest(e.X, e.Y);
                if (hit.RowIndex < 0 || hit.ColumnIndex < 0) return;
                dataGridView1.CurrentCell = dataGridView1.Rows[hit.RowIndex].Cells[hit.ColumnIndex];
                gridCopyMenu.Show(dataGridView1, e.Location);
            };
        }

        private void CopyCurrentCell()
        {
            DataGridViewCell cell = dataGridView1.CurrentCell;
            if (cell == null || cell.Value == null) return;
            string text = cell.Value.ToString();
            if (string.IsNullOrEmpty(text)) return;
            try { Clipboard.SetText(text); }
            catch { }
        }

        #region 核心逻辑：获取与筛选设备

        private Task<NatDevice> GetNatDevice()
        {
            // 所有读写操作只使用用户已选定的设备，绝不在创建/删除时隐式选择。
            return Task.FromResult(_device);
        }

        private async Task DiscoverServersAsync(string preferredServer = null)
        {
            _discoveryCancellation?.Cancel();
            int generation = ++_discoveryGeneration;
            var cancellation = new CancellationTokenSource();
            _discoveryCancellation = cancellation;
            CancellationToken token = cancellation.Token;
            _device = null;
            ApplyAutoRefreshSetting();
            _isDiscovering = true;
            _updatingServerSelection = true;
            comboUPnPServer.Items.Clear();
            comboUPnPServer.Items.Add("正在扫描…");
            comboUPnPServer.SelectedIndex = 0;
            _updatingServerSelection = false;
            ShowServerPrompt("正在扫描所选网卡的 UPnP 服务器…");
            UpdateServerControls();
            try
            {
                IPAddress selectedIp;
                if (!IPAddress.TryParse(comboNIC.Text, out selectedIp))
                {
                    ApplyDiscoveredServers(new List<UpnpServerEntry>(), null);
                    return;
                }
                IPAddress gateway = GetGatewayIp(selectedIp, selectedIp.ToString());
                // 两路并行，保留各自发现的设备。只有合并结果为空时才进入全量扫描。
                var results = await Task.WhenAll(
                    DiscoverOrEmptyAsync(() => DiscoverDevicesOnInterface(selectedIp, 1500, token), "SSDP", token),
                    DiscoverOrEmptyAsync(() => DiscoverDevicesOnCommonPorts(gateway, selectedIp, token), "常用端口", token));
                token.ThrowIfCancellationRequested();
                var servers = results.SelectMany(entries => entries).ToList();
                if (servers.Count == 0 && gateway != null && CheckFullScanConfig())
                {
                    var device = await RunFullScanLogic(gateway, selectedIp, token);
                    token.ThrowIfCancellationRequested();
                    if (device != null) servers.Add(device);
                }
                if (generation != _discoveryGeneration || IsDisposed || Disposing) return;
                ApplyDiscoveredServers(servers, preferredServer);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (generation == _discoveryGeneration && !IsDisposed && !Disposing)
                {
                    ApplyDiscoveredServers(new List<UpnpServerEntry>(), null);
                    ShowServerPrompt("发现 UPnP 服务器失败：" + ex.Message);
                }
            }
            finally
            {
                if (ReferenceEquals(_discoveryCancellation, cancellation)) _discoveryCancellation = null;
                cancellation.Dispose();
                if (generation == _discoveryGeneration && !IsDisposed && !Disposing)
                {
                    _isDiscovering = false;
                    UpdateServerControls();
                }
            }
            if (generation != _discoveryGeneration || IsDisposed || Disposing) return;
            if (comboUPnPServer.SelectedItem is UpnpServerEntry)
                await UseSelectedServerAsync();
            else if (comboUPnPServer.Items.Count > 1 && comboUPnPServer.Enabled)
                comboUPnPServer.DroppedDown = true;
        }

        private static async Task<List<UpnpServerEntry>> DiscoverOrEmptyAsync(
            Func<Task<List<UpnpServerEntry>>> discover, string stage, CancellationToken token)
        {
            try { return await discover(); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                token.ThrowIfCancellationRequested();
                System.Diagnostics.Debug.WriteLine($"UPnP {stage} 搜索失败：{ex.Message}");
                return new List<UpnpServerEntry>();
            }
        }

        private void ApplyDiscoveredServers(List<UpnpServerEntry> servers, string preferredServer)
        {
            var unique = servers.GroupBy(x => x.ControlUri.AbsoluteUri, StringComparer.Ordinal)
                .Select(x => x.First()).OrderBy(x => x.ControlUri.AbsoluteUri, StringComparer.Ordinal).ToList();
            _updatingServerSelection = true;
            comboUPnPServer.Items.Clear();
            _device = null;
            if (unique.Count == 0) comboUPnPServer.Items.Add("未发现服务器");
            else
            {
                if (unique.Count > 1) comboUPnPServer.Items.Add("请选择 UPnP 服务器");
                foreach (var server in unique) comboUPnPServer.Items.Add(server);
            }
            int widestItem = comboUPnPServer.Items.Cast<object>()
                .Max(item => TextRenderer.MeasureText(item.ToString(), comboUPnPServer.Font).Width);
            comboUPnPServer.DropDownWidth = Math.Min(Screen.FromControl(comboUPnPServer).WorkingArea.Width,
                Math.Max(comboUPnPServer.Width, widestItem + SystemInformation.VerticalScrollBarWidth));
            comboUPnPServer.SelectedIndex = 0;
            var preferred = unique.FirstOrDefault(x => x.ControlUri.AbsoluteUri == preferredServer);
            if (preferred != null) comboUPnPServer.SelectedItem = preferred;
            _updatingServerSelection = false;
            if (unique.Count == 0)
                ShowServerPrompt("未发现 UPnP 服务器，请检查路由器服务或刷新网卡重试。");
            else if (!(comboUPnPServer.SelectedItem is UpnpServerEntry))
                ShowServerPrompt("发现多个 UPnP 服务器，请先选择服务器，再操作映射。");
        }

        private async Task<List<UpnpServerEntry>> DiscoverDevicesOnInterface(
            IPAddress localAddress, int timeoutMs, CancellationToken token)
        {
            var multicastEndPoint = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
            string[] searchTargets =
            {
                "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
                "urn:schemas-upnp-org:device:InternetGatewayDevice:2",
                "upnp:rootdevice"
            };
            var locations = new HashSet<string>(StringComparer.Ordinal);

            try
            {
                using (var client = new UdpClient(AddressFamily.InterNetwork))
                using (token.Register(() => client.Close()))
                {
                    // Windows 会将某些 ICMP 不可达通知转换成下一次 UDP 接收的
                    // WSAECONNRESET (10054)。SSDP 无连接，不能据此中止整个发现流程。
                    try
                    {
                        const int sioUdpConnReset = unchecked((int)0x9800000C);
                        client.Client.IOControl(sioUdpConnReset, new byte[4], null);
                    }
                    catch (SocketException) { /* 不支持此选项时由接收循环处理 */ }
                    catch (NotSupportedException) { }

                    client.Client.Bind(new IPEndPoint(localAddress, 0));
                    client.Client.SetSocketOption(
                        SocketOptionLevel.IP,
                        SocketOptionName.MulticastInterface,
                        localAddress.GetAddressBytes());

                    foreach (string searchTarget in searchTargets)
                    {
                        token.ThrowIfCancellationRequested();
                        string request =
                            "M-SEARCH * HTTP/1.1\r\n" +
                            "HOST: 239.255.255.250:1900\r\n" +
                            "MAN: \"ssdp:discover\"\r\n" +
                            "MX: 1\r\n" +
                            "ST: " + searchTarget + "\r\n\r\n";
                        byte[] requestBytes = Encoding.ASCII.GetBytes(request);
                        try
                        {
                            await client.SendAsync(requestBytes, requestBytes.Length, multicastEndPoint);
                        }
                        catch (SocketException ex) when (IsTransientSsdpError(ex))
                        {
                            // 一次探测失败仍继续发送其他搜索目标并接收回复。
                        }
                    }

                    DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                    while (DateTime.UtcNow < deadline)
                    {
                        token.ThrowIfCancellationRequested();
                        int remainingMs = Math.Max(1, (int)(deadline - DateTime.UtcNow).TotalMilliseconds);
                        UdpReceiveResult response;
                        try
                        {
                            Task<UdpReceiveResult> receiveTask = client.ReceiveAsync();
                            Task delayTask = Task.Delay(remainingMs, token);
                            Task completedTask = await Task.WhenAny(receiveTask, delayTask);

                            if (completedTask != receiveTask)
                            {
                                // 关闭后观察未完成的接收任务，避免留下未观察的套接字异常。
                                client.Close();
                                try { await receiveTask; }
                                catch (SocketException) { }
                                catch (ObjectDisposedException) { }
                                token.ThrowIfCancellationRequested();
                                break;
                            }

                            response = await receiveTask;
                        }
                        catch (SocketException ex) when (IsTransientSsdpError(ex))
                        {
                            token.ThrowIfCancellationRequested();
                            await Task.Delay(Math.Min(10, remainingMs), token);
                            continue;
                        }

                        string responseText = Encoding.UTF8.GetString(response.Buffer);
                        string location = GetSsdpHeaderValue(responseText, "LOCATION");
                        Uri locationUri;
                        if (!Uri.TryCreate(location, UriKind.Absolute, out locationUri)) continue;
                        if (locationUri.Scheme != Uri.UriSchemeHttp && locationUri.Scheme != Uri.UriSchemeHttps) continue;

                        locations.Add(locationUri.AbsoluteUri);
                    }
                }
            }
            catch (SocketException ex)
            {
                // SSDP 不可用时仍保留已收到的地址，并允许常用端口及全量扫描兜底。
                token.ThrowIfCancellationRequested();
                System.Diagnostics.Debug.WriteLine("UPnP SSDP 搜索失败，继续直连探测：" + ex.Message);
            }
            catch (ObjectDisposedException) when (token.IsCancellationRequested)
            {
                token.ThrowIfCancellationRequested();
            }

            // 解析设备描述不占用 SSDP 接收窗口，避免慢设备使其他回复丢失。
            var results = await Task.WhenAll(locations.Select(location =>
                TryGetDeviceFromDescriptionAsync(localAddress, location, token)));
            token.ThrowIfCancellationRequested();
            return results.Where(x => x != null).ToList();
        }

        private static bool IsTransientSsdpError(SocketException exception)
        {
            return exception.SocketErrorCode == SocketError.ConnectionReset ||
                exception.SocketErrorCode == SocketError.ConnectionRefused ||
                exception.SocketErrorCode == SocketError.NetworkReset;
        }

        private async Task<List<UpnpServerEntry>> DiscoverDevicesOnCommonPorts(
            IPAddress gateway, IPAddress localAddress, CancellationToken token)
        {
            var devices = new List<UpnpServerEntry>();
            if (gateway == null) return devices;
            foreach (int port in new[] { 1900, 2189, 2869, 5000, 5800, 5431, 80, 8080 })
            {
                token.ThrowIfCancellationRequested();
                if (!await QuickCheckPort(gateway, port, localAddress)) continue;
                devices.AddRange(await GetDevicesOnPortAsync(gateway, port, localAddress, token, stopAfterFirst: false));
            }
            return devices;
        }

        internal static string GetSsdpHeaderValue(string response, string headerName)
        {
            string[] lines = response.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string line in lines)
            {
                int separator = line.IndexOf(':');
                if (separator <= 0) continue;
                if (!line.Substring(0, separator).Trim().Equals(headerName, StringComparison.OrdinalIgnoreCase)) continue;
                return line.Substring(separator + 1).Trim();
            }
            return null;
        }

        private async Task<UpnpServerEntry> RunFullScanLogic(IPAddress gatewayIp, IPAddress localAddress, CancellationToken cancellationToken)
        {
            var masterCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            return await Task.Run(async () =>
            {
                var foundDevice = new TaskCompletionSource<UpnpServerEntry>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                try
                {
                    const int firstPort = 1;
                    const int lastPort = 65535;
                    const int workerCount = 500;
                    int nextPort = firstPort - 1;

                    Func<Task<UpnpServerEntry>> scanWorker = async () =>
                    {
                        while (!masterCts.IsCancellationRequested)
                        {
                            int targetPort = Interlocked.Increment(ref nextPort);
                            if (targetPort > lastPort) return null;

                            try
                            {
                                if (masterCts.IsCancellationRequested) return null;
                                if (await QuickCheckPort(gatewayIp, targetPort, localAddress))
                                {
                                    var devices = await GetDevicesOnPortAsync(gatewayIp, targetPort, localAddress,
                                        masterCts.Token, stopAfterFirst: true);
                                    var device = devices.FirstOrDefault();
                                    if (device != null)
                                    {
                                        foundDevice.TrySetResult(device);
                                        masterCts.Cancel();
                                        return device;
                                    }
                                }
                            }
                            catch { }
                            finally
                            {
                                if (targetPort % 100 == 0 && !IsDisposed && IsHandleCreated)
                                {
                                    try
                                    {
                                        BeginInvoke(new Action(() =>
                                        {
                                            if (!IsDisposed && !Disposing)
                                                btnRefresh.Text = targetPort.ToString();
                                        }));
                                    }
                                    catch (InvalidOperationException) { }
                                }
                            }
                        }
                        return null;
                    };

                    var scanTasks = new Task<UpnpServerEntry>[workerCount];
                    for (int i = 0; i < scanTasks.Length; i++)
                        scanTasks[i] = scanWorker();

                    Task<UpnpServerEntry[]> allWorkers = Task.WhenAll(scanTasks);
                    Task completed = await Task.WhenAny(foundDevice.Task, allWorkers);
                    if (completed == foundDevice.Task)
                    {
                        if (allWorkers.IsCompleted)
                            masterCts.Dispose();
                        else
                            _ = allWorkers.ContinueWith(_ => masterCts.Dispose(),
                                TaskScheduler.Default);
                        return await foundDevice.Task;
                    }

                    var results = await allWorkers;
                    masterCts.Dispose();
                    return results.FirstOrDefault(device => device != null);
                }
                catch
                {
                    masterCts.Dispose();
                    throw;
                }
            });
        }

        private async Task<bool> QuickCheckPort(IPAddress ip, int port, IPAddress localAddress)
        {
            try
            {
                using (var client = new TcpClient(AddressFamily.InterNetwork))
                {
                    client.Client.Bind(new IPEndPoint(localAddress, 0));
                    var task = client.ConnectAsync(ip, port);
                    if (await Task.WhenAny(task, Task.Delay(100)) == task && client.Connected) return true;
                }
            }
            catch { }
            return false;
        }

        private async Task<List<UpnpServerEntry>> GetDevicesOnPortAsync(
            IPAddress gatewayIp, int port, IPAddress localAddress, CancellationToken token, bool stopAfterFirst)
        {
            string[] commonPaths = {
                "/rootDesc.xml",
                "/igddesc.xml",
                "/upnp/rootDesc.xml",
                "/gateway.xml",
                "/device.xml",
                "/description.xml",
                "/upnp/desc.xml"
            };

            var devices = new List<UpnpServerEntry>();
            foreach (string path in commonPaths)
            {
                string url = $"http://{gatewayIp}:{port}{path}";
                var device = await TryGetDeviceFromDescriptionAsync(localAddress, url, token);
                if (device == null) continue;
                devices.Add(device);
                if (stopAfterFirst) break;
            }
            return devices;
        }

        private static async Task<UpnpServerEntry> TryGetDeviceFromDescriptionAsync(
            IPAddress localAddress, string url, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Task<UpnpServerEntry> downloadTask = Task.Run(() =>
            {
                try
                {
                    var info = CallBuildUpnpNatDeviceInfo(localAddress, url);
                    if (info == null) return null;
                    var controlUri = _cachedControlUriProperty.GetValue(info) as Uri;
                    var endPoint = _cachedHostEndPointProperty.GetValue(info) as IPEndPoint;
                    if (controlUri == null || !controlUri.IsAbsoluteUri || endPoint == null) return null;
                    return new UpnpServerEntry
                    {
                        EndPoint = endPoint,
                        ControlUri = controlUri,
                        Device = CreateUpnpDevice(info)
                    };
                }
                catch { return null; }
            });

            if (await Task.WhenAny(downloadTask, Task.Delay(800, token)) != downloadTask)
            {
                token.ThrowIfCancellationRequested();
                _ = downloadTask.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                return null;
            }
            return await downloadTask;
        }

        private static object CallBuildUpnpNatDeviceInfo(IPAddress localAddress, string url)
        {
            EnsureReflectionCache();
            var info = _cachedBuildMethod.Invoke(_cachedSearcher, new object[] { localAddress, new Uri(url) });
            return info;
        }

        private static NatDevice CreateUpnpDevice(object deviceInfo)
        {
            EnsureReflectionCache();
            return (NatDevice)_cachedDeviceCtor.Invoke(new[] { deviceInfo });
        }

        private static void EnsureReflectionCache()
        {
            if (_cachedSearcher != null) return;
            lock (_reflectionLock)
            {
                if (_cachedSearcher != null) return;
                var asm = typeof(NatDiscoverer).Assembly;
                var ipProviderType = asm.GetType("Open.Nat.IPAddressesProvider");
                var ipProvider = Activator.CreateInstance(ipProviderType);
                var searcherType = asm.GetType("Open.Nat.UpnpSearcher");
                var ipProviderInterfaceType = asm.GetType("Open.Nat.IIPAddressesProvider");
                var searcherConstructor = searcherType.GetConstructor(
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic,
                    null, new[] { ipProviderInterfaceType }, null);
                if (searcherConstructor == null)
                    throw new MissingMethodException("Open.Nat.UpnpSearcher 构造函数不可用");
                _cachedBuildMethod = searcherType.GetMethod("BuildUpnpNatDeviceInfo",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var deviceType = asm.GetType("Open.Nat.UpnpNatDevice");
                var deviceInfoType = asm.GetType("Open.Nat.UpnpNatDeviceInfo");
                _cachedControlUriProperty = deviceInfoType.GetProperty("ServiceControlUri",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _cachedHostEndPointProperty = deviceInfoType.GetProperty("HostEndPoint",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _cachedDeviceCtor = deviceType.GetConstructor(
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                    null, new[] { deviceInfoType }, null);
                _cachedSearcher = searcherConstructor.Invoke(new[] { ipProvider });
            }
        }

        private IPAddress GetGatewayIp(IPAddress selectedIp, string selectedIpStr)
        {
            try
            {
                foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (!NicHelper.TryGetIPProperties(adapter, out IPInterfaceProperties properties)) continue;
                    if (properties.UnicastAddresses.Any(ua => ua.Address.Equals(selectedIp)))
                    {
                        var gateway = properties.GatewayAddresses
                            .Select(g => g.Address)
                            .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);

                        if (gateway != null) return gateway;
                    }
                }
            }
            catch { }

            // 兜底：假设网关是 .1
            string[] parts = selectedIpStr.Split('.');
            if (parts.Length == 4)
            {
                return IPAddress.Parse($"{parts[0]}.{parts[1]}.{parts[2]}.1");
            }

            return null;
        }

        private bool CheckFullScanConfig()
        {
            string savedChoice = ReadConfig("UPnP", "RememberFullScan");

            if (savedChoice == "Yes") return true;
            if (savedChoice == "No") return false;

            var result = MessageBox.Show(
                "正常扫描未找到UPnP设备，是否尝试全量扫描？\n将依次扫描当前选择网关的所有端口，尝试发现非标准设备",
                "扫描失败了",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);

            bool userWantsScan = (result == DialogResult.Yes);

            string actionText = userWantsScan ? "【直接进入】" : "【不进入】";
            string rememberMessage = $"下次是否默认{actionText}全量扫描，不再询问？\n需恢复请删除运行目录\\NetInfoCheckerX.ini\\[UPnP]节";

            var remember = MessageBox.Show(
                rememberMessage,
                "是否要记住",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);

            if (remember == DialogResult.Yes)
            {
                WritePrivateProfileString("UPnP", "RememberFullScan", userWantsScan ? "Yes" : "No", _iniPath);
            }

            return userWantsScan;
        }

        #endregion

        #region UI 交互与状态控制

        private void ToggleControls(bool isEnabled, Button activeBtn = null, bool exceptButtons = false)
        {
            _controlsBusy = !isEnabled || exceptButtons;
            foreach (Control c in this.Controls)
            {
                if (c is DataGridView) continue;

                // 中间恢复阶段：逐类恢复控件时，先只启用非交互组件
                if (exceptButtons && (c is Button || c is ComboBox || c is RadioButton || c is TextBox))
                {
                    c.Enabled = false;
                    continue;
                }
                c.Enabled = isEnabled;
            }
            UpdateServerControls();
            UpdateAutoRefreshTimer();
        }

        private void UpdateServerControls()
        {
            comboNIC.Enabled = btnRefreshNIC.Enabled = !_controlsBusy;
            comboUPnPServer.Enabled = !_controlsBusy && !_isDiscovering &&
                comboUPnPServer.Items.OfType<UpnpServerEntry>().Any();
            btnRefresh.Enabled = !_controlsBusy && !_isDiscovering && comboNIC.SelectedIndex >= 0;
            btnCreate.Enabled = btnDel.Enabled = btnDelAll.Enabled = !_controlsBusy && !_isDiscovering && _device != null;
        }

        private void ShowServerPrompt(string message)
        {
            dataGridView1.Rows.Clear();
            dataGridView1.Rows.Add(null, message, null, null, null, null, null);
        }

        private async void comboUPnPServer_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_updatingServerSelection) return;
            await UseSelectedServerAsync();
        }

        private async Task UseSelectedServerAsync()
        {
            _device = (comboUPnPServer.SelectedItem as UpnpServerEntry)?.Device;
            timer1.Stop();
            _isConfirmingDelete = _isConfirmingDeleteAll = false;
            btnDel.Text = "删除映射";
            ApplyUPnPButtonTheme(btnDel);
            RestoreDelAllButton();
            if (_device == null)
            {
                ApplyAutoRefreshSetting();
                ShowServerPrompt("请先选择 UPnP 服务器，再操作映射。");
                UpdateServerControls();
                return;
            }
            ToggleControls(false);
            try
            {
                await RefreshListInternal();
                if (IsDisposed || Disposing) return;
                ApplyAutoRefreshSetting();
            }
            finally
            {
                if (!IsDisposed && !Disposing) ToggleControls(true);
            }
        }

        private async Task RefreshListInternal()
        {
            _mappingReadCancellation?.Cancel();
            var cancellation = new CancellationTokenSource();
            _mappingReadCancellation = cancellation;
            CancellationToken token = cancellation.Token;
            NatDevice device = _device;
            dataGridView1.Rows.Clear();
            try
            {
                if (device == null)
                {
                    ShowServerPrompt("请先点击“获取映射”扫描服务器，再选择 UPnP 服务器。");
                    timer1.Stop();
                    return;
                }

                ShowServerPrompt("正在读取映射…");
                var mappings = new List<Mapping>();
                bool incremental = await ReadMappingsIncrementallyAsync(device, mapping =>
                {
                    if (mappings.Count == 0) dataGridView1.Rows.Clear();
                    mappings.Add(mapping);
                    AddMappingRow(mapping, mappings.Count);
                }, token);
                if (!incremental) mappings.AddRange(await device.GetAllMappingsAsync());
                if (!token.IsCancellationRequested && ReferenceEquals(device, _device) && !IsDisposed && !Disposing)
                    ShowMappings(mappings);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested || !ReferenceEquals(device, _device) || IsDisposed || Disposing) return;
                if (dataGridView1.Rows.Count == 1 && dataGridView1.Rows[0].Tag == null)
                    dataGridView1.Rows.Clear();
                dataGridView1.Rows.Add(null, "读取异常：", ex.Message, null, "喵", null, "");
            }
            finally
            {
                if (ReferenceEquals(_mappingReadCancellation, cancellation)) _mappingReadCancellation = null;
                cancellation.Dispose();
            }
        }

        private void ShowMappings(IEnumerable<Mapping> mappings)
        {
            dataGridView1.Rows.Clear();
            int number = 0;
            foreach (var mapping in mappings)
                AddMappingRow(mapping, ++number);
            if (number == 0)
                dataGridView1.Rows.Add(null, "当前没有任何映射规则", null, null, "喵", null, "");
        }

        private void AddMappingRow(Mapping mapping, int number)
        {
            // Open.NAT 将租期为 0 的映射的 Expiration 设为读取时刻。
            string expiry = mapping.Lifetime == 0 ? "0" : mapping.Expiration.ToLocalTime().ToString();
            int index = dataGridView1.Rows.Add(number, mapping.PrivateIP, mapping.PrivatePort,
                mapping.PublicPort, mapping.Protocol.ToString().ToUpper(), expiry, mapping.Description);
            dataGridView1.Rows[index].Tag = mapping;
        }

        private static async Task<bool> ReadMappingsIncrementallyAsync(NatDevice device,
            Action<Mapping> onMapping, CancellationToken token)
        {
            // Open.NAT 2.1.0 的公开接口只返回完整列表。复用同一设备的 SOAP 客户端和响应解析器。
            const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type deviceType = device.GetType();
            if (deviceType.FullName != "Open.Nat.UpnpNatDevice") return false;
            object client = deviceType.GetField("_soapClient", members)?.GetValue(device);
            object info = deviceType.GetField("DeviceInfo", members)?.GetValue(device);
            string serviceType = info?.GetType().GetProperty("ServiceType", members)?.GetValue(info) as string;
            MethodInfo invoke = client?.GetType().GetMethod("InvokeAsync", members, null,
                new[] { typeof(string), typeof(IDictionary<string, object>) }, null);
            Type replyType = deviceType.Assembly.GetType("Open.Nat.GetPortMappingEntryResponseMessage");
            ConstructorInfo replyConstructor = replyType?.GetConstructor(members, null,
                new[] { typeof(XmlDocument), typeof(string), typeof(bool) }, null);
            PropertyInfo host = replyType?.GetProperty("InternalClient", members);
            PropertyInfo protocol = replyType?.GetProperty("Protocol", members);
            PropertyInfo privatePort = replyType?.GetProperty("InternalPort", members);
            PropertyInfo publicPort = replyType?.GetProperty("ExternalPort", members);
            PropertyInfo lifetime = replyType?.GetProperty("LeaseDuration", members);
            PropertyInfo description = replyType?.GetProperty("PortMappingDescription", members);
            if (invoke == null || serviceType == null || replyConstructor == null || host == null ||
                protocol == null || privatePort == null || publicPort == null || lifetime == null || description == null)
                return false;

            for (int index = 0; index <= ushort.MaxValue; index++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var args = new Dictionary<string, object> { { "NewPortMappingIndex", index } };
                    var request = (Task<XmlDocument>)invoke.Invoke(client, new object[] { "GetGenericPortMappingEntry", args });
                    using (var wait = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        if (await Task.WhenAny(request, Task.Delay(4000, wait.Token)) != request)
                        {
                            _ = request.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                            token.ThrowIfCancellationRequested();
                            throw new TimeoutException("等待 UPnP 服务器返回映射条目超时。");
                        }
                        wait.Cancel();
                    }
                    XmlDocument response = await request;
                    token.ThrowIfCancellationRequested();
                    object reply = replyConstructor.Invoke(new object[] { response, serviceType, true });
                    if (IPAddress.TryParse((string)host.GetValue(reply), out IPAddress address))
                        onMapping(new Mapping((Protocol)protocol.GetValue(reply), address, (int)privatePort.GetValue(reply),
                            (int)publicPort.GetValue(reply), (int)lifetime.GetValue(reply), (string)description.GetValue(reply)));
                }
                catch (MappingException ex) when (ex.ErrorCode == 713 || ex.ErrorCode == 714 || ex.ErrorCode == 402 ||
                    (ex.ErrorCode == 501 && string.Equals(ex.ErrorText?.Trim(), "Invalid NewPortMappingIndex", StringComparison.OrdinalIgnoreCase)))
                {
                    // 部分路由器在索引越界时返回 402 或这条 501，而非标准的 713。
                    break;
                }
            }
            return true;
        }

        #endregion

        #region 按钮事件

        private async void btnRefresh_Click(object sender, EventArgs e)
        {
            if (_controlsBusy || _isDiscovering) return;
            EnsureSelectedNICValid();

            try
            {
                timer1.Stop();
                btnRefresh.Text = "获取中...";
                string preferred = (comboUPnPServer.SelectedItem as UpnpServerEntry)?.ControlUri.AbsoluteUri;
                await DiscoverServersAsync(preferred);
            }
            catch (Exception ex)
            {
                MessageBox.Show("刷新时出错：" + ex.Message, "刷新失败了", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                {
                    btnRefresh.Text = "获取映射";
                    UpdateServerControls();
                }
            }
        }

        private async void btnCreate_Click(object sender, EventArgs e)
        {
            var protocols = new List<Protocol>();
            if (chkTCP.Checked) protocols.Add(Protocol.Tcp);
            if (chkUDP.Checked) protocols.Add(Protocol.Udp);
            if (protocols.Count == 0)
            {
                MessageBox.Show("请至少选择 TCP 或 UDP 协议。", "请选择协议", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // EnsureSelectedNICValid 会重置 comboCilentIP，先保存再恢复
            string savedClientIP = comboCilentIP.Text;

            EnsureSelectedNICValid();

            _suppressNameUpdate = true;
            comboCilentIP.Text = savedClientIP;
            _suppressNameUpdate = false;

            string pattern = @"^[a-zA-Z0-9\x20-\x7e]+$";
            if (string.IsNullOrWhiteSpace(txtName.Text) || !System.Text.RegularExpressions.Regex.IsMatch(txtName.Text, pattern))
            {
                MessageBox.Show("描述只能用英文、数字和英文符号", "描述太坏了", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string originalText = btnCreate.Text;
            try
            {
                btnCreate.Text = "创建中";
                ToggleControls(false, btnCreate);

                var device = await GetNatDevice();
                if (device != null)
                {
                    int createdCount = 0;
                    var errors = new List<string>();
                    foreach (Protocol protocol in protocols)
                    {
                        try
                        {
                            Mapping newMap = new Mapping(
                                protocol,
                                IPAddress.Parse(savedClientIP),
                                (int)numClientPort.Value,
                                (int)numPublicPort.Value,
                                GetLifetimeInSeconds(comboTime.Text),
                                txtName.Text
                            );
                            await device.CreatePortMapAsync(newMap);
                            createdCount++;
                        }
                        catch (Exception ex)
                        {
                            errors.Add($"{protocol.ToString().ToUpper()}: {ex.Message}");
                        }
                    }

                    if (createdCount > 0)
                    {
                        btnCreate.Text = errors.Count == 0 ? "创建完毕" : "部分完成";
                        await RefreshListInternal();

                        _suppressNameUpdate = true;
                        comboCilentIP.Text = savedClientIP;
                        _suppressNameUpdate = false;
                    }

                    if (errors.Count > 0)
                    {
                        string title = createdCount > 0 ? "部分完成" : "创建失败了";
                        string message = createdCount > 0
                            ? $"已成功创建 {createdCount} 个协议映射，以下协议失败：\n{string.Join("\n", errors)}"
                            : $"所选协议映射均创建失败：\n{string.Join("\n", errors)}";
                        MessageBox.Show(message, title, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                    }
                }
                else
                    MessageBox.Show("请先扫描并选择 UPnP 服务器。", "尚未选择服务器", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                string msg = ex.Message;
                MessageBox.Show(msg, "创建失败了", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
            finally
            {
                ToggleControls(true, exceptButtons: true);
                ToggleControls(true);
                btnCreate.Text = originalText;
            }
        }

        private static bool IsSamePortMapping(Mapping left, Mapping right)
        {
            return left != null && right != null &&
                left.Protocol == right.Protocol &&
                left.PublicPort == right.PublicPort &&
                left.PrivatePort == right.PrivatePort &&
                object.Equals(left.PrivateIP, right.PrivateIP);
        }

        private async void btnDel_Click(object sender, EventArgs e)
        {
            if (dataGridView1.SelectedRows.Count == 0)
            {
                MessageBox.Show("请先在列表中点击选中想要删除的行喵~", "提示");
                return;
            }

            if (btnDel.Text == "删除中") return;

            // 双击确认：首次点击进入确认状态，2 秒内再次点击才执行删除
            if (!_isConfirmingDelete || (DateTime.Now - _lastDelClickTime).TotalSeconds > 2)
            {
                _isConfirmingDelete = true;
                _lastDelClickTime = DateTime.Now;
                btnDel.Text = "确认删除";
                btnDel.ForeColor = Color.Yellow;

                await Task.Run(async () =>
                {
                    await Task.Delay(2000);

                    if (_isConfirmingDelete)
                    {
                        this.BeginInvoke(new Action(() =>
                        {
                            // 再次检查时间，防止极端情况下刚好被重置
                            if ((DateTime.Now - _lastDelClickTime).TotalSeconds >= 2)
                            {
                                _isConfirmingDelete = false;
                                btnDel.Text = "删除映射";
                                ApplyUPnPButtonTheme(btnDel);
                            }
                        }));
                    }
                });
                return;
            }

            _isConfirmingDelete = false;

            try
            {
                btnDel.Text = "删除中";
                ApplyUPnPButtonTheme(btnDel);
                ToggleControls(false, btnDel);

                var device = await GetNatDevice();
                if (device == null) return;

                var mappings = await device.GetAllMappingsAsync();
                var selectedMappings = dataGridView1.SelectedRows.Cast<DataGridViewRow>()
                    .Select(row => row.Tag).OfType<Mapping>()
                    .Where(selected => mappings.Any(current => IsSamePortMapping(selected, current))).ToList();

                int attempted = 0;
                foreach (Mapping mapping in selectedMappings)
                {
                    try { await device.DeletePortMapAsync(mapping); }
                    catch { /* 继续删除其余映射，最终按路由器实际列表核对结果 */ }
                    btnDel.Text = $"处理中{++attempted}/{selectedMappings.Count}";
                }

                List<Mapping> remainingMappings;
                try
                {
                    remainingMappings = (await device.GetAllMappingsAsync()).ToList();
                }
                catch (Exception ex)
                {
                    MessageBox.Show("删除请求已发送，但无法核对实际结果：" + ex.Message,
                        "无法确认删除结果", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    await RefreshListInternal();
                    return;
                }

                int successCount = selectedMappings.Count(mapping =>
                    !remainingMappings.Any(remaining => IsSamePortMapping(mapping, remaining)));
                int failCount = selectedMappings.Count - successCount;
                btnDel.Text = $"已删{successCount}条";
                if (failCount > 0)
                {
                    MessageBox.Show($"本次删除映射 {selectedMappings.Count} 条，成功 {successCount} 条，失败 {failCount} 条",
                        "删除完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }

                await Task.Delay(1000);
                await RefreshListInternal();
            }
            catch (Exception ex)
            {
                MessageBox.Show("删除出错：" + ex.Message);
            }
            finally
            {
                ToggleControls(true);
                btnDel.Text = "删除映射";
                ApplyUPnPButtonTheme(btnDel);
            }
        }

        private async void btnDelAll_Click(object sender, EventArgs e)
        {
            if (btnDelAll.Text == "删除中") return;

            // 双击确认：首次点击进入确认状态，2 秒内再次点击才执行
            if (!_isConfirmingDeleteAll || (DateTime.Now - _lastDelAllClickTime).TotalSeconds > 2)
            {
                _isConfirmingDeleteAll = true;
                _lastDelAllClickTime = DateTime.Now;
                btnDelAll.Text = "确认全删";
                btnDelAll.BackColor = Color.Red;
                btnDelAll.ForeColor = Color.Yellow;

                await Task.Run(async () =>
                {
                    await Task.Delay(2000);
                    if (_isConfirmingDeleteAll)
                    {
                        this.BeginInvoke(new Action(() =>
                        {
                            if ((DateTime.Now - _lastDelAllClickTime).TotalSeconds >= 2)
                            {
                                _isConfirmingDeleteAll = false;
                                RestoreDelAllButton();
                            }
                        }));
                    }
                });
                return;
            }

            _isConfirmingDeleteAll = false;

            try
            {
                btnDelAll.Text = "删除中";
                ApplyUPnPButtonTheme(btnDelAll);
                ToggleControls(false, btnDelAll);

                var device = await GetNatDevice();
                if (device == null) return;

                var mappings = (await device.GetAllMappingsAsync()).ToList();
                int total = mappings.Count();

                foreach (var m in mappings)
                {
                    try { await device.DeletePortMapAsync(m); }
                    catch { /* 最后按路由器实际列表核对，不以请求是否抛异常作为删除结果 */ }
                }

                List<Mapping> remainingMappings;
                try
                {
                    remainingMappings = (await device.GetAllMappingsAsync()).ToList();
                }
                catch (Exception ex)
                {
                    MessageBox.Show("删除请求已发送，但无法核对实际结果：" + ex.Message,
                        "无法确认删除结果", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    await RefreshListInternal();
                    return;
                }

                int success = mappings.Count(mapping =>
                    !remainingMappings.Any(remaining => IsSamePortMapping(mapping, remaining)));
                int fail = total - success;
                MessageBox.Show($"本次删除映射 {total} 条，成功 {success} 条，失败 {fail} 条", "清理完毕", MessageBoxButtons.OK, MessageBoxIcon.Information);
                await RefreshListInternal();
            }
            catch (Exception ex)
            {
                MessageBox.Show("删除出错：" + ex.Message);
            }
            finally
            {
                ToggleControls(true);
                RestoreDelAllButton();
            }
        }

        private void RestoreDelAllButton()
        {
            btnDelAll.Text = "删除全部";
            ApplyUPnPButtonTheme(btnDelAll);
        }

        #endregion

        #region 辅助工具与初始化

        private void comboNIC_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_updatingIpLists) return;
            ResetServerDiscovery();
        }

        private void ResetServerDiscovery()
        {
            _mappingReadCancellation?.Cancel();
            _discoveryCancellation?.Cancel();
            _discoveryGeneration++;
            _isDiscovering = false;
            _device = null;
            ApplyAutoRefreshSetting();
            _isConfirmingDelete = _isConfirmingDeleteAll = false;
            _updatingServerSelection = true;
            comboUPnPServer.Items.Clear();
            comboUPnPServer.Items.Add("尚未扫描");
            comboUPnPServer.SelectedIndex = 0;
            _updatingServerSelection = false;
            btnRefresh.Text = "获取映射";
            ShowServerPrompt("请选择网卡，再点击“获取映射”扫描 UPnP 服务器。");
            UpdateServerControls();
        }

        private void UPnP_Load(object sender, EventArgs e)
        {
            this.MinimumSize = this.Size;
            this.MouseDown += MyMouseDown;
            pictureBox1.MouseDown += MyMouseDown;
            ApplyUPnPTheme();
            DpiHelper.ApplyGridRowHeight(dataGridView1);
            dataGridView1.DpiChangedAfterParent += (s, args) => DpiHelper.ApplyGridRowHeight(dataGridView1);
            InitIpLists();
            ApplyAutoRefreshSetting();
            comboTime.SelectedIndex = 2;

            comboCilentIP.SelectedIndexChanged += (s, ea) => UpdateMappingName();
            comboTime.SelectedIndexChanged += (s, ea) => UpdateMappingName();

            LoadSettings();

            CloudControl.UsedTimesCounter("UPnP");
        }

        private void UpdateMappingName()
        {
            if (_suppressNameUpdate) return;

            string ip = comboCilentIP.Text;
            string intPort = numClientPort.Value.ToString();
            string extPort = numPublicPort.Value.ToString();
            string protocol = chkTCP.Checked
                ? (chkUDP.Checked ? "TCP_UDP" : "TCP")
                : (chkUDP.Checked ? "UDP" : "NONE");
            string time = comboTime.Text;

            txtName.Text = $"NICX_{ip}_{intPort}_{extPort}_{protocol}_{time}";
        }

        private void EnsureSelectedNICValid()
        {
            string selectedText = comboNIC.Text;
            // 日常读写不要重建下拉框，否则会丢失用户指定的服务器。
            if (!NicHelper.GetUsableIPAddresses(includeIPv6: false).Any(x => x.AddressText == selectedText))
                InitIpLists();
        }

        private void InitIpLists()
        {
            string previousNic = comboNIC.Text;
            string previousClient = comboCilentIP.Text;
            _updatingIpLists = true;
            _suppressNameUpdate = true;

            comboNIC.Items.Clear();
            comboCilentIP.Items.Clear();
            foreach (NicAddressInfo nicAddress in NicHelper.GetUsableIPAddresses(includeIPv6: false))
            {
                comboNIC.Items.Add(nicAddress.AddressText);
                comboCilentIP.Items.Add(nicAddress.AddressText);
            }
            if (comboNIC.Items.Count > 0) { comboNIC.SelectedIndex = 0; comboCilentIP.SelectedIndex = 0; }
            if (comboNIC.Items.Contains(previousNic)) comboNIC.SelectedItem = previousNic;
            IPAddress previousClientAddress;
            if (IPAddress.TryParse(previousClient, out previousClientAddress) &&
                previousClientAddress.AddressFamily == AddressFamily.InterNetwork &&
                !previousClientAddress.Equals(IPAddress.Any) && !previousClientAddress.Equals(IPAddress.Broadcast))
                comboCilentIP.Text = previousClient;

            _suppressNameUpdate = false;
            _updatingIpLists = false;
            ResetServerDiscovery();
        }

        private async void timer1_Tick(object sender, EventArgs e)
        {
            if (_isDiscovering || _controlsBusy || _device == null || AppSettings.UPnPRefreshSeconds == 0) return;
            _refreshCountdown--;
            UpdateAutoRefreshTitle();

            if (_refreshCountdown <= 0)
            {
                timer1.Stop();
                ToggleControls(false);
                try
                {
                    await RefreshListInternal();
                    if (IsDisposed || Disposing) return;
                    ApplyAutoRefreshSetting();
                }
                finally { if (!IsDisposed && !Disposing) ToggleControls(true); }
            }
        }

        internal void ApplyAutoRefreshSetting()
        {
            timer1.Stop();
            _refreshCountdown = AppSettings.UPnPRefreshSeconds;
            UpdateAutoRefreshTimer();
        }

        private void UpdateAutoRefreshTimer()
        {
            timer1.Enabled = _device != null && !_controlsBusy && !_isDiscovering && AppSettings.UPnPRefreshSeconds > 0;
            UpdateAutoRefreshTitle();
        }

        private void UpdateAutoRefreshTitle()
        {
            Text = AppSettings.UPnPRefreshSeconds == 0 ? WindowTitle + " | 自动刷新已关闭" :
                _device == null ? WindowTitle : $"{WindowTitle} | 自动刷新倒计时: {_refreshCountdown}秒";
        }

        private int GetLifetimeInSeconds(string s)
        {
            if (string.IsNullOrEmpty(s) || s == "0") return 0;

            try
            {
                int v = int.Parse(s.Substring(0, s.Length - 1));

                if (s.EndsWith("m")) return v * 60;
                if (s.EndsWith("h")) return v * 3600;
                if (s.EndsWith("d")) return v * 86400;

                return v;
            }
            catch
            {
                return 0;
            }
        }

        private void btnRefreshNIC_Click(object sender, EventArgs e) => InitIpLists();

        #endregion

        private void txtName_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                btnCreate.PerformClick();
            }
        }

        private void numPublicPort_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                btnCreate.PerformClick();
            }
        }

        private void numClientPort_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                btnCreate.PerformClick();
            }
        }

        private void UPnP_FormClosing(object sender, FormClosingEventArgs e)
        {
            SaveSettings();
            _mappingReadCancellation?.Cancel();
            _discoveryGeneration++;
            _discoveryCancellation?.Cancel();
            timer1.Stop();
            _scanSemaphore?.Dispose();
            _scanSemaphore = null;
        }

        private void lblUPnPServer_Click(object sender, EventArgs e)
        {

        }

        private void label2_Click(object sender, EventArgs e)
        {

        }

        private void label1_Click(object sender, EventArgs e)
        {

        }

        private void lblClientPort_Click(object sender, EventArgs e)
        {

        }

        private void comboTime_SelectedIndexChanged(object sender, EventArgs e)
        {

        }

        private void lblTime_Click(object sender, EventArgs e)
        {

        }

        private void lblName_Click(object sender, EventArgs e)
        {

        }

        private void txtName_TextChanged(object sender, EventArgs e)
        {

        }

        private void numPublicPort_ValueChanged(object sender, EventArgs e)
        {
            UpdateMappingName();
        }

        private void chkTCP_CheckedChanged(object sender, EventArgs e)
        {
            KeepOneProtocolSelected(chkTCP);
        }

        private void chkUDP_CheckedChanged(object sender, EventArgs e)
        {
            KeepOneProtocolSelected(chkUDP);
        }

        private void KeepOneProtocolSelected(CheckBox changedCheckBox)
        {
            if (_loadingSettings) return;
            if (!chkTCP.Checked && !chkUDP.Checked)
            {
                changedCheckBox.Checked = true;
                return;
            }

            UpdateMappingName();
        }

        private void numClientPort_ValueChanged(object sender, EventArgs e)
        {
            UpdateMappingName();
        }

        private void comboCilentIP_SelectedIndexChanged(object sender, EventArgs e)
        {

        }

        private void lblClientIP_Click(object sender, EventArgs e)
        {

        }

        private void lblPublicPort_Click(object sender, EventArgs e)
        {

        }
    }
}
