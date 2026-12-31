using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using EmbedIO;
using EmbedIO.Actions;

namespace NetInfoCheckerX
{
    public partial class IpEchoServerForm : Form
    {
        private const string SettingsSection = "IpEchoServer";
        private const string AppName = "NetInfoCheckerX";
        private const string AppChineseName = "网络综合查询器X";
        private static readonly Encoding Utf8WithoutBom = new UTF8Encoding(false);
        private WebServer _server;
        private UdpProbeEcho _udp;
        private RecentServerClients _clients;
        private ServerLog _log;
        private string[] _testUrls;
        private bool _transfersEnabled;
        private Action _refreshGeoProviders;

        public IpEchoServerForm()
        {
            InitializeComponent();
        }

        private void IpEchoServerForm_Load(object sender, EventArgs e)
        {
            CloudControl.UsedTimesCounter("IpEchoServer");
            MinimumSize = Size;
            ServerWindowControls.ApplyTheme(this, labelStatus);
            _refreshGeoProviders = CustomConfigurationUi.TrackGeoProviders(comboCNGEO, toolTip1);
            _refreshGeoProviders();
            LoadSettings();
            UpdateControls();
        }

        private void LoadSettings()
        {
            var read = ServerWindowControls.ReadSettings(SettingsSection);
            ServerWindowControls.PopulateBindAddresses(comboServer, read("BindIP", ""));
            ServerWindowControls.RestorePort(read, "Port", txtPort);
            chkClientIp.Checked = ServerWindowControls.ReadSwitch(read, "ReturnIp", chkClientIp.Checked);
            chkClientPort.Checked = ServerWindowControls.ReadSwitch(read, "ReturnPort", chkClientPort.Checked);
            chkClientLocation.Checked = ServerWindowControls.ReadSwitch(read, "ReturnLocation", chkClientLocation.Checked);
            if (int.TryParse(read("GeoProviderId", ""), out int providerId))
            {
                int index = Api2.GeoCN_Providers.FindIndex(provider => provider.ID == providerId);
                if (index >= 0) comboCNGEO.SelectedIndex = index;
            }
            bool json = ServerWindowControls.ReadSwitch(read, "ReturnJson", radioJson.Checked);
            radioPlainText.Checked = !json;
            radioJson.Checked = json;
            chkSmartReturn.Checked = ServerWindowControls.ReadSwitch(read, "SmartReturn", chkSmartReturn.Checked);
            chkUdpProbe.Checked = ServerWindowControls.ReadSwitch(read, "UdpProbe", chkUdpProbe.Checked);
            chkTransfers.Checked = ServerWindowControls.ReadSwitch(read, "Transfers", chkTransfers.Checked);
            numTransfers.Value = ServerWindowControls.ReadNumber(read, "TransferLimit", (int)numTransfers.Value,
                (int)numTransfers.Minimum, (int)numTransfers.Maximum);
        }

        private void MoveWindow_MouseDown(object sender, MouseEventArgs e)
        {
            ServerWindowControls.MoveWindowOnMouseDown(this, e);
        }

        private void IpEchoServerForm_Activated(object sender, EventArgs e)
        {
            if (_server != null) return;
            _refreshGeoProviders?.Invoke();
            UpdateControls();
        }

        internal void StartListening()
        {
            if (_server == null) btnStart.PerformClick();
        }

        private async void btnStart_Click(object sender, EventArgs e)
        {
            if (_server != null)
            {
                StopServer("服务已停止");
                return;
            }

            WebServer server = null;
            try
            {
                bool returnIp = chkClientIp.Checked;
                bool returnPort = chkClientPort.Checked;
                GeoProvider geoProvider = null;
                if (chkClientLocation.Checked)
                {
                    _refreshGeoProviders?.Invoke();
                    geoProvider = comboCNGEO.SelectedItem as GeoProvider;
                    if (geoProvider == null) throw new ArgumentException("请选择地理位置查询接口。");
                }
                bool returnJson = radioJson.Checked;
                bool smartReturn = chkSmartReturn.Checked;
                int transferLimit = chkTransfers.Checked ? (int)numTransfers.Value : 0;
                if (!returnIp && !returnPort && geoProvider == null)
                    throw new ArgumentException("请至少选择一项回显内容。");
                int port = ServerWindowControls.ReadPort(txtPort, "HTTP：");
                if (string.IsNullOrWhiteSpace(comboServer.Text))
                    throw new ArgumentException("请选择监听网卡 IP。");
                ServerWindowControls.PopulateBindAddresses(comboServer, comboServer.Text, preserveTypedText: true);
                string bindValue = ServerWindowControls.ResolveBindValue(comboServer);
                IPAddress address = bindValue == "+" ? null : ServerWindowControls.ReadAddress(bindValue, "监听 IP：");
                if (address?.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0)
                    throw new ArgumentException("带接口编号的 IPv6 地址请选择「Any (全部网卡)」监听。");
                string prefix;
                if (address == null)
                    prefix = $"http://+:{port}/";
                else
                {
                    // EmbedIO compares its prefix literally with System.Uri.Host.
                    string host = new Uri(FormatUrl(address, port)).Host;
                    prefix = $"http://{host}:{port}/";
                }
                _testUrls = address == null
                    ? NicHelper.GetUsableIPAddresses()
                        .Select(item => FormatUrl(item.Address, port))
                        .Distinct().ToArray()
                    : new[] { FormatUrl(address, port) };

                _clients = new RecentServerClients();
                if (chkUdpProbe.Checked) _udp = new UdpProbeEcho(address, port, _clients);
                _transfersEnabled = transferLimit > 0;
                if (_transfersEnabled)
                {
                    _testUrls = _testUrls.SelectMany(url => new[]
                    {
                        url,
                        url.TrimEnd('/') + IpEchoTransfers.DownloadPath,
                        url.TrimEnd('/') + IpEchoTransfers.UploadPath
                    }).ToArray();
                }
                _log = ServerLog.Open(ServerLogFeature.IpEcho);
                server = CreateServer(prefix, returnIp, returnPort, returnJson, smartReturn, geoProvider, _clients, _log, transferLimit);
                _server = server;
                UpdateControls();
                statusTimer.Start();
                _log?.Write("start", $"{prefix} udp={_udp != null} transfers={transferLimit}");
                await server.RunAsync();
                if (_server == server) StopServer("服务已停止");
            }
            catch (Exception ex)
            {
                if (server == null || _server == server)
                {
                    _log?.Write("error", ex.Message);
                    StopServer("开服失败：" + ex.Message);
                }
            }
        }

        private static WebServer CreateServer(string prefix, bool returnIp, bool returnPort, bool returnJson,
            bool smartReturn, GeoProvider geoProvider, RecentServerClients clients, ServerLog log, int transferLimit)
        {
            var server = new WebServer(options => options.WithUrlPrefix(prefix).WithMode(HttpListenerMode.EmbedIO));
            if (log != null) server.WithModule(new HttpServerLogModule(log));
            if (transferLimit > 0) new IpEchoTransfers(transferLimit, clients).Attach(server);
            return server.WithModule(new ActionModule("/", HttpVerbs.Get,
                    ctx => SendEchoAsync(ctx, returnIp, returnPort, returnJson, smartReturn, geoProvider, clients)));
        }

        private static async Task SendEchoAsync(IHttpContext ctx, bool returnIp, bool returnPort, bool returnJson,
            bool smartReturn, GeoProvider geoProvider, RecentServerClients clients)
        {
            string path = ctx.Request.Url.AbsolutePath;
            if (path != "/" && !path.Equals("/getIP", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = 404;
                return;
            }

            IPEndPoint client = ctx.RemoteEndPoint;
            IPAddress address = client.Address.IsIPv4MappedToIPv6 ? client.Address.MapToIPv4() : client.Address;
            clients.Record(address);
            if ((returnIp || geoProvider != null) && smartReturn && IanaReservedIP.IsLocal(address))
                address = Global.GetDomesticPublicAddress(address.AddressFamily) ?? address;

            string ip = address.ToString();
            GeoResult geo = geoProvider == null ? null : await QueryLocationAsync(geoProvider, ip, ctx.CancellationToken);
            ctx.Response.Headers["Cache-Control"] = "no-store";
            string qqGroup = (Volatile.Read(ref Global.qqGroup) ?? "").Trim();

            if (returnJson)
            {
                var fields = new Dictionary<string, object>();
                if (returnIp) fields.Add("ip", ip);
                if (returnPort) fields.Add("port", client.Port);
                if (geo != null)
                {
                    fields.Add("geo", geo.Loc);
                    fields.Add("as", geo.AS);
                }
                fields.Add("app", AppName);
                fields.Add("app_cn", AppChineseName);
                fields.Add("url", Global.ProjectUrl);
                fields.Add("qqgroup", qqGroup);
                string json = new JavaScriptSerializer().Serialize(fields);
                await ctx.SendStringAsync(json, "application/json", Utf8WithoutBom);
                return;
            }

            ctx.Response.Headers["X-NICX-App"] = AppName;
            ctx.Response.Headers["X-NICX-App-Cn"] = Uri.EscapeDataString(AppChineseName);
            ctx.Response.Headers["X-NICX-Url"] = Global.ProjectUrl;
            ctx.Response.Headers["X-NICX-QQGroup"] = Uri.EscapeDataString(qqGroup);

            var lines = new List<string>(4);
            if (returnIp) lines.Add(ip);
            if (returnPort) lines.Add(client.Port.ToString(CultureInfo.InvariantCulture));
            if (geo != null)
            {
                lines.Add(geo.Loc);
                lines.Add(geo.AS);
            }
            string text = string.Join("\n", lines);
            await ctx.SendStringAsync(text, "text/plain", Utf8WithoutBom);
        }

        private static async Task<GeoResult> QueryLocationAsync(GeoProvider provider, string ip, CancellationToken token)
        {
            try
            {
                return await GeoLookupCache.QueryAsync(provider, ip, token)
                    ?? new GeoResult { Loc = "地理位置接口未返回结果。" };
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                string prefix = ex is OperationCanceledException || ex is TimeoutException
                    ? "地理位置查询超时：" : "地理位置查询失败：";
                return new GeoResult { Loc = prefix + ex.Message };
            }
        }

        private static string FormatUrl(IPAddress address, int port)
        {
            string host = address.AddressFamily == AddressFamily.InterNetworkV6
                ? "[" + address + "]" : address.ToString();
            return $"http://{host}:{port}/";
        }

        private void statusTimer_Tick(object sender, EventArgs e)
        {
            string udpFailure = _udp?.Failure;
            if (udpFailure != null)
            {
                _log?.Write("error", udpFailure);
                StopServer("UDP 监听中断：" + udpFailure);
                return;
            }
            if (_server?.State != WebServerState.Listening) return;
            string status = $"服务已开启 {ServerLog.StatusLine(_log)}\n在线客户端：{_clients.CountActive()}";
            if (_udp != null) status += "\nTCP / UDP 探测使用同一端口";
            if (_testUrls != null)
            {
                string heading = "已绑定到下列网卡，可在浏览器中发起测试：";
                if (_transfersEnabled) heading += "\n测速节点：GET /download，POST /upload";
                lblStatus.SetAddresses(status, heading, _testUrls, ShowAddressQr,
                    url => url.EndsWith("/", StringComparison.Ordinal));
                _testUrls = null;
            }
            else
            {
                lblStatus.UpdateStatus(status);
            }
        }

        private void ShowAddressQr(string url)
        {
            if (_server != null)
                ServerAddressQr.Show(this, "IP 回显测试二维码", url);
        }

        private void IpEchoServerForm_FormClosed(object sender, FormClosedEventArgs e)
        {
            StopServer("服务已停止");
            ServerWindowControls.SaveSettings(SettingsSection, new Dictionary<string, string>
            {
                { "BindIP", ServerWindowControls.ExtractBindValue(comboServer.Text) },
                { "Port", txtPort.Text.Trim() },
                { "ReturnIp", chkClientIp.Checked.ToString() },
                { "ReturnPort", chkClientPort.Checked.ToString() },
                { "ReturnLocation", chkClientLocation.Checked.ToString() },
                { "GeoProviderId", (comboCNGEO.SelectedItem as GeoProvider)?.ID.ToString(CultureInfo.InvariantCulture) },
                { "ReturnJson", radioJson.Checked.ToString() },
                { "SmartReturn", chkSmartReturn.Checked.ToString() },
                { "UdpProbe", chkUdpProbe.Checked.ToString() },
                { "Transfers", chkTransfers.Checked.ToString() },
                { "TransferLimit", numTransfers.Value.ToString(CultureInfo.InvariantCulture) }
            });
        }

        private void StopServer(string status)
        {
            statusTimer.Stop();
            WebServer server = _server;
            _server = null;
            _udp?.Dispose();
            _udp = null;
            _clients = null;
            _testUrls = null;
            try { server?.Dispose(); }
            catch (Exception ex) { _log?.Write("error", ex.Message); }
            _log?.Close();
            _log = null;
            lblStatus.Text = status;
            UpdateControls();
        }

        private void UpdateControls()
        {
            bool stopped = _server == null;
            btnStart.Text = stopped ? "开服" : "关服";
            comboServer.Enabled = txtPort.Enabled = chkClientIp.Enabled = chkClientPort.Enabled = stopped;
            radioPlainText.Enabled = radioJson.Enabled = stopped;
            chkClientLocation.Enabled = stopped;
            comboCNGEO.Enabled = stopped && comboCNGEO.Items.Count != 0;
            chkSmartReturn.Enabled = stopped;
            chkUdpProbe.Enabled = chkTransfers.Enabled = stopped;
            numTransfers.Enabled = stopped && chkTransfers.Checked;
        }

        private void chkTransfers_CheckedChanged(object sender, EventArgs e) => UpdateControls();
    }
}
