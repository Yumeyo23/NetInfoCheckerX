using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using EmbedIO;
using EmbedIO.Actions;

namespace NetInfoCheckerX
{
    public partial class LibreSpeed : Form
    {
        private WebServer _server;
        private ServerLog _log;
        private List<string> _testEndpoints;
        private bool _isServerRunning = false;
        private const int DefaultDownloadChunkMegabytes = 2;
        private const int MaxDownloadChunkMegabytes = 8;
        private const int MaxConcurrentTransfers = 32;
        private const int DownloadBlocksPerStream = 500;
        private const int MaxStreamResponseBytes = 1024 * 1024 * 1024;
        private static readonly byte[] SharedBuffer = CreateRandomBuffer(MaxDownloadChunkMegabytes * 1024 * 1024);
        private static readonly long ActiveClientTimeoutTicks = TimeSpan.FromSeconds(5).Ticks;
        private string _dlcFolder = null;
        private readonly ConcurrentDictionary<string, long> _activeClients = new ConcurrentDictionary<string, long>();
        private System.Windows.Forms.Timer _statusTimer;
        private long _bytesReceived;
        private long _bytesSent;
        private long _lastBytesReceived;
        private long _lastBytesSent;
        private ContextMenuStrip _statusContextMenu;

        private static byte[] CreateRandomBuffer(int size)
        {
            byte[] buffer = new byte[size];
            new Random().NextBytes(buffer);
            return buffer;
        }

        private string DlcSuffix => _dlcFolder != null ? " (OpenSpeedTest DLC已加载)" : "";

        private bool CheckDlc()
        {
            _dlcFolder = null;
            if (Global.isTemp) return false;
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string dlcFolder = Path.Combine(exeDir, "NICX_DLC_OpenSpeedTest");
            string indexPath = Path.Combine(dlcFolder, "index.html");

            if (!Directory.Exists(dlcFolder)) return false;
            if (!File.Exists(indexPath)) return false;

            string expectedMd5 = "144325934DBBE3209E4A4287CBBCAB8E";
            using (var md5 = MD5.Create())
            using (var stream = File.OpenRead(indexPath))
            {
                byte[] hash = md5.ComputeHash(stream);
                string actualMd5 = BitConverter.ToString(hash).Replace("-", "");
                if (!string.Equals(actualMd5, expectedMd5, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            _dlcFolder = dlcFolder;
            return true;
        }

        public LibreSpeed()
        {
            components = new System.ComponentModel.Container();
            InitializeComponent();
            GuideWindows.Bind(this, lnkGuide);
            InitializeStatusContextMenu();
            this.FormClosing += LibreSpeed_FormClosing;
        }

        private void InitializeStatusContextMenu()
        {
            _statusContextMenu = new ContextMenuStrip(components);
            ToolStripMenuItem copySelected = new ToolStripMenuItem("复制选中内容");
            copySelected.Click += (sender, e) =>
            {
                if (!string.IsNullOrEmpty(lblStatus.SelectedText))
                    ClipboardHelper.TrySetText(lblStatus.SelectedText);
            };
            ToolStripMenuItem copyAll = new ToolStripMenuItem("复制全部");
            copyAll.Click += (sender, e) =>
            {
                if (!string.IsNullOrEmpty(lblStatus.Text))
                    ClipboardHelper.TrySetText(lblStatus.Text);
            };
            _statusContextMenu.Items.Add(copySelected);
            _statusContextMenu.Items.Add(copyAll);
            _statusContextMenu.Opening += (sender, e) =>
            {
                copySelected.Enabled = lblStatus.SelectionLength > 0;
                copyAll.Enabled = !string.IsNullOrEmpty(lblStatus.Text);
            };
            lblStatus.ContextMenuStrip = _statusContextMenu;
        }
        private async Task ApplyLibreThemeAsync()
        {
            bool isLight = Global.isThemelight;
            Color windowBack = isLight ? Global.themeLight : Global.themeBlack;
            Color textBack = isLight ? Global.colorWhite : Global.themeBlack;

            Color baseContrastColor = isLight ? Color.Black : Color.White;
            Color yumeyoColor = isLight ? Global.Yumeyo : Global.Yumeyo2;
            Color btnDarkBack = Color.FromArgb(60, 60, 60);

            this.BackColor = windowBack;

            foreach (Control ctrl in this.Controls)
            {
                if (ctrl is Label && ctrl.Name.ToLower().StartsWith("label"))
                {
                    ctrl.ForeColor = yumeyoColor;
                    ctrl.BackColor = Color.Transparent;
                }

                else if (ctrl is TextBox || ctrl is ComboBox)
                {
                    ctrl.ForeColor = baseContrastColor;
                    ctrl.BackColor = textBack;

                    if (ctrl is TextBox tb)
                        tb.BorderStyle = isLight ? BorderStyle.Fixed3D : BorderStyle.FixedSingle;

                    if (ctrl is ComboBox cb)
                        cb.FlatStyle = isLight ? FlatStyle.Standard : FlatStyle.Flat;
                }

                else if (ctrl is Button btn)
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
                    }
                }

                else if (ctrl is RichTextBox statusBox)
                {
                    statusBox.ForeColor = baseContrastColor;
                    statusBox.BackColor = textBack;
                    statusBox.BorderStyle = isLight ? BorderStyle.Fixed3D : BorderStyle.FixedSingle;
                }
            }

            if (pictureBox1 != null) pictureBox1.BackColor = Color.Transparent;
        }
        private void EnsureSelectedNICValid()
        {
            string selectedText = comboServer.Text;
            ServerWindowControls.PopulateBindAddresses(comboServer, selectedText);
        }

        private void label1_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right || _isServerRunning) return;
            EnsureSelectedNICValid();
        }

        private void MyMouseDown(object sender, MouseEventArgs e)
        {
            ServerWindowControls.MoveWindowOnMouseDown(this, e);
        }
        private void LibreSpeed_Load(object sender, EventArgs e)
        {
            this.MinimumSize = this.Size;
            this.MouseDown += MyMouseDown;
            pictureBox1.MouseDown += MyMouseDown;
            _ = ApplyLibreThemeAsync();
            comboServer.DropDownStyle = ComboBoxStyle.DropDown;

            try
            {
                var read = ServerWindowControls.ReadSettings("LibreSpeedServer");
                ServerWindowControls.RestorePort(read, "Port", txtPort);
                ServerWindowControls.PopulateBindAddresses(comboServer, read("BindIP", ""));
                CheckDlc();
                lblStatus.Text = "初始化完成, 等待开服" + DlcSuffix;
            }
            catch (Exception ex)
            {
                lblStatus.Text = ex.Message;

            }

            CloudControl.UsedTimesCounter("LibreSpeed");

            _statusTimer = new System.Windows.Forms.Timer(components) { Interval = 1000 };
            _statusTimer.Tick += StatusTimer_Tick;
            _statusTimer.Start();
        }

        internal void StartListening()
        {
            if (!_isServerRunning) btnStart.PerformClick();
        }

        private async void btnStart_Click(object sender, EventArgs e)
        {
            if (_isServerRunning) { StopServer(); return; }

            CheckDlc();
            EnsureSelectedNICValid();

            WebServer server = null;
            try
            {
                if (!int.TryParse(txtPort.Text, out int portInt)) { portInt = 9123; }

                string selectedValue = ServerWindowControls.ResolveBindValue(comboServer);

                _activeClients.Clear();
                Interlocked.Exchange(ref _bytesReceived, 0);
                Interlocked.Exchange(ref _bytesSent, 0);
                _lastBytesReceived = 0;
                _lastBytesSent = 0;

                _testEndpoints = GetTestEndpoints(selectedValue, portInt);
                _log = ServerLog.Open(ServerLogFeature.LibreSpeed);
                server = CreateServer(selectedValue, portInt, _log);
                _server = server;

                _isServerRunning = true;
                btnStart.Text = "关服";
                comboServer.Enabled = false;
                txtPort.Enabled = false;

                lblStatus.Text = "正在启动 HTTP 服务…";
                _log?.Write("start", $"{selectedValue}:{portInt}");
                await server.RunAsync();
                if (_server == server) StopServer();
            }
            catch (Exception ex)
            {
                if (server == null || _server == server)
                {
                    _log?.Write("error", ex.Message);
                    StopServer();
                    lblStatus.Text = $"{ex.Message}\n{ex.StackTrace}";
                }
            }
        }

        private void LibreSpeed_FormClosing(object sender, FormClosingEventArgs e)
        {
            ServerWindowControls.SaveSettings("LibreSpeedServer", new Dictionary<string, string>
            {
                { "Port", txtPort.Text.Trim() },
                { "BindIP", ServerWindowControls.ExtractBindValue(comboServer.Text) }
            });
            if (_statusTimer != null) _statusTimer.Stop();
            if (_isServerRunning)
            {
                StopServer();
            }
        }

        private void StopServer()
        {
            WebServer server = _server;
            _server = null;
            _isServerRunning = false;
            _testEndpoints = null;
            try { server?.Dispose(); }
            catch (Exception ex) { _log?.Write("error", ex.Message); }
            _log?.Close();
            _log = null;
            _activeClients.Clear();
            btnStart.Text = "开启";
            lblStatus.Text = "服务已停止" + DlcSuffix;
            comboServer.Enabled = true;
            txtPort.Enabled = true;
        }

        private void RecordClientActivity(IHttpContext ctx)
        {
            if (ctx == null || ctx.RemoteEndPoint == null) return;
            IPAddress address = ctx.RemoteEndPoint.Address;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            _activeClients[address.ToString()] = DateTime.UtcNow.Ticks;
        }

        private void StatusTimer_Tick(object sender, EventArgs e)
        {
            if (_server?.State != WebServerState.Listening) return;

            long now = DateTime.UtcNow.Ticks;
            foreach (var client in _activeClients)
            {
                if (now - client.Value <= ActiveClientTimeoutTicks) continue;
                long lastSeen;
                _activeClients.TryRemove(client.Key, out lastSeen);
            }

            long received = Interlocked.Read(ref _bytesReceived);
            long sent = Interlocked.Read(ref _bytesSent);
            long receiveRate = Math.Max(0, received - _lastBytesReceived);
            long sendRate = Math.Max(0, sent - _lastBytesSent);
            _lastBytesReceived = received;
            _lastBytesSent = sent;
            string status = FormatStatus(sendRate, receiveRate);
            if (_testEndpoints != null)
            {
                lblStatus.SetAddresses(status, "已绑定到下列网卡，可在浏览器中发起测试：",
                    _testEndpoints, ShowAddressQr);
                _testEndpoints = null;
            }
            else
            {
                lblStatus.UpdateStatus(status);
            }
        }

        private string FormatStatus(long sendRate, long receiveRate)
        {
            return $"服务已开启 {ServerLog.StatusLine(_log)}\n" + string.Format(
                "在线客户端：{0}    ↑ {1}/s    ↓ {2}/s",
                _activeClients.Count,
                FormatRate(sendRate),
                FormatRate(receiveRate));
        }

        private List<string> GetTestEndpoints(string selectedAddress, int port)
        {
            var endpoints = new List<string>();
            var uniqueEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (selectedAddress == "+" || selectedAddress == "Any")
            {
                try
                {
                    foreach (NicAddressInfo nicAddress in NicHelper.GetUsableIPAddresses())
                        AddTestEndpoint(nicAddress.Address, port, endpoints, uniqueEndpoints);
                }
                catch { }
            }
            else
            {
                IPAddress address;
                if (IPAddress.TryParse(selectedAddress, out address))
                    AddTestEndpoint(address, port, endpoints, uniqueEndpoints);
            }

            return endpoints;
        }

        private void ShowAddressQr(string endpoint)
        {
            if (!_isServerRunning) return;
            ServerAddressQr.Show(this, "LibreSpeed 测试二维码", "http://" + endpoint + "/");
        }

        private static void AddTestEndpoint(IPAddress address, int port, List<string> endpoints, HashSet<string> uniqueEndpoints)
        {
            if (address == null) return;
            string ip = address.ToString();
            int scopeIndex = ip.IndexOf('%');
            if (scopeIndex >= 0) ip = ip.Substring(0, scopeIndex);
            string endpoint = address.AddressFamily == AddressFamily.InterNetworkV6
                ? string.Format("[{0}]:{1}", ip, port)
                : string.Format("{0}:{1}", ip, port);
            if (uniqueEndpoints.Add(endpoint)) endpoints.Add(endpoint);
        }

        private static string FormatRate(long bytes)
        {
            if (bytes >= 1024 * 1024) return (bytes / 1024d / 1024d).ToString("0.00") + " MB";
            return (bytes / 1024d).ToString("0.0") + " KB";
        }

        private async Task CopyUploadAsync(IHttpContext ctx)
        {
            byte[] buffer = new byte[81920];
            int count;
            while (!ctx.CancellationToken.IsCancellationRequested &&
                   (count = await ctx.Request.InputStream.ReadAsync(buffer, 0, buffer.Length, ctx.CancellationToken)) > 0)
            {
                Interlocked.Add(ref _bytesReceived, count);
                RecordClientActivity(ctx);
            }
        }

        private static int GetDownloadChunkSize(IHttpContext ctx)
        {
            int megabytes;
            string value = ctx.Request.QueryString["ckSize"];
            if (!int.TryParse(value, out megabytes) || megabytes < 1 || megabytes > MaxDownloadChunkMegabytes)
                megabytes = DefaultDownloadChunkMegabytes;
            return megabytes * 1024 * 1024;
        }

        private static async Task ServeEmbeddedResourceAsync(IHttpContext ctx, string resourceName, string mimeType)
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var stream = asm.GetManifestResourceStream(resourceName))
            {
                if (stream != null)
                {
                    ctx.Response.ContentType = mimeType + "; charset=UTF-8";
                    ctx.Response.StatusCode = 200;
                    await stream.CopyToAsync(ctx.Response.OutputStream);
                }
                else
                {
                    ctx.Response.StatusCode = 404;
                }
            }
        }

        private static void SetNoCacheHeaders(IHttpContext ctx)
        {
            ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
            ctx.Response.Headers["Pragma"] = "no-cache";
            ctx.Response.Headers["Expires"] = "0";
        }

        private WebServer CreateServer(string ip, int port, ServerLog log)
        {
            string url;
            if (ip == "Any" || ip == "+")
                url = $"http://+:{port}/";
            else if (ip.Contains(":"))
                url = $"http://[{ip}]:{port}/";
            else
                url = $"http://{ip}:{port}/";

            var transferSlots = new SemaphoreSlim(MaxConcurrentTransfers);
            var server = new WebServer(o => o
                    .WithUrlPrefix(url)
                    .WithMode(HttpListenerMode.EmbedIO));
            if (log != null) server.WithModule(new HttpServerLogModule(log));
            server.WithCors("*")
                .WithModule(new ActionModule("/getIP", HttpVerbs.Get, async ctx =>
                {
                    RecordClientActivity(ctx);
                    SetNoCacheHeaders(ctx);
                    var remoteIp = ctx.RemoteEndPoint.Address;
                    string clientIp = remoteIp.IsIPv4MappedToIPv6
                        ? remoteIp.MapToIPv4().ToString()
                        : remoteIp.ToString();
                    await ctx.SendStringAsync(clientIp, "text/plain", Encoding.UTF8);
                }))
                .WithModule(new ActionModule("/empty", HttpVerbs.Get | HttpVerbs.Post, async ctx =>
                {
                    RecordClientActivity(ctx);
                    SetNoCacheHeaders(ctx);
                    if (ctx.Request.HttpMethod == "POST")
                    {
                        if (!transferSlots.Wait(0))
                        {
                            ctx.Response.StatusCode = 503;
                            return;
                        }

                        try { await CopyUploadAsync(ctx); }
                        catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested) { return; }
                        finally { transferSlots.Release(); }
                    }
                    await ctx.SendStringAsync("", "text/plain", Encoding.UTF8);
                }))
                .WithModule(new ActionModule("/garbage", HttpVerbs.Get, async ctx =>
                {
                    RecordClientActivity(ctx);
                    ctx.Response.Headers.Add("Access-Control-Allow-Origin", "*");
                    SetNoCacheHeaders(ctx);
                    if (!transferSlots.Wait(0))
                    {
                        ctx.Response.StatusCode = 503;
                        return;
                    }

                    try
                    {
                        ctx.Response.ContentType = "application/octet-stream";
                        ctx.Response.SendChunked = true;
                        int blockSize = GetDownloadChunkSize(ctx);
                        int remaining = ctx.Request.QueryString["stream"] == "1"
                            ? (int)Math.Min((long)blockSize * DownloadBlocksPerStream, MaxStreamResponseBytes)
                            : blockSize;
                        var cancellationToken = ctx.CancellationToken;
                        while (remaining > 0 && !cancellationToken.IsCancellationRequested)
                        {
                            int count = Math.Min(remaining, blockSize);
                            await ctx.Response.OutputStream.WriteAsync(SharedBuffer, 0, count, cancellationToken);
                            remaining -= count;
                            Interlocked.Add(ref _bytesSent, count);
                            RecordClientActivity(ctx);
                        }
                    }
                    catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested) { }
                    catch (IOException) { }
                    catch (HttpListenerException) { }
                    catch (ObjectDisposedException) { }
                    finally { transferSlots.Release(); }
                }));

            if (_dlcFolder != null)
            {
                server.WithStaticFolder("/", _dlcFolder, true);
            }
            else
            {
                server
                    .WithModule(new ActionModule("/speedtest_worker.js", HttpVerbs.Get, async ctx =>
                    {
                        await ServeEmbeddedResourceAsync(ctx, "NetInfoCheckerX.Resources.web.speedtest_worker.js", "application/javascript");
                    }))
                    .WithModule(new ActionModule("/speedtest.js", HttpVerbs.Get, async ctx =>
                    {
                        await ServeEmbeddedResourceAsync(ctx, "NetInfoCheckerX.Resources.web.speedtest.js", "application/javascript");
                    }))
                    .WithModule(new ActionModule("/index.html", HttpVerbs.Get, async ctx =>
                    {
                        await ServeEmbeddedResourceAsync(ctx, "NetInfoCheckerX.Resources.web.index.html", "text/html");
                    }))
                    .WithModule(new ActionModule("/", HttpVerbs.Get, async ctx =>
                    {
                        if (ctx.Request.Url.AbsolutePath == "/" || ctx.Request.Url.AbsolutePath == "")
                            await ServeEmbeddedResourceAsync(ctx, "NetInfoCheckerX.Resources.web.index.html", "text/html");
                    }));
            }

            return server;
        }
    }
}
