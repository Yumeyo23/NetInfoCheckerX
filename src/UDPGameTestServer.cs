using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace NetInfoCheckerX
{
    public partial class UDPGameTestServer : Form
    {
        private sealed class BindItem
        {
            public string Text;
            public IPAddress Address;
            public bool AllInterfaces;
            public override string ToString() { return Text; }
        }

        private sealed class ClientSession
        {
            public uint Id;
            public uint Nonce;
            public EndPoint RemoteEndPoint;
            public UdpGameServerTransport Transport;
            public UdpGameServerTransport.ReplyRoute ReplyRoute;
            public int Load;
            public int BufferTicks;
            public long LastSeenMicroseconds;
            public long LatestClientSendMicroseconds;
            public long LatestServerReceiveMicroseconds;
            public volatile bool HasUpstreamData;
            public uint DownPacketSequence;
            public uint DownTickSequence;
            public Random Random;
            public UdpGameDirectionTracker UpstreamTracker;
        }

        private readonly object _sessionsLock = new object();
        private readonly Dictionary<string, ClientSession> _sessions = new Dictionary<string, ClientSession>();
        private readonly Random _sessionRandom = new Random();
        private const int SioUdpConnReset = unchecked((int)0x9800000C);
        private UdpGameServerTransport[] _transports = new UdpGameServerTransport[0];
        private CancellationTokenSource _cts;
        private Task _receiveTask;
        private Task _sendTask;
        private System.Windows.Forms.Timer _statusTimer;
        private bool _running;
        private volatile string _lastNetworkError;
        private string _lastLoggedNetworkError;
        private ServerLog _log;
        private long _bytesReceived;
        private long _bytesSent;
        private long _lastBytesReceived;
        private long _lastBytesSent;
        private Task _runtimeWarmupTask;

        [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
        private static extern uint TimeBeginPeriod(uint period);

        [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
        private static extern uint TimeEndPeriod(uint period);

        public UDPGameTestServer()
        {
            components = new System.ComponentModel.Container();
            InitializeComponent();
            btnStart.Click += btnStart_Click;
            FormClosing += UDPGameTestServer_FormClosing;
        }

        private void ApplyServerTheme()
        {
            bool isLight = Global.isThemelight;
            Color windowBack = isLight ? Global.themeLight : Global.themeBlack;
            Color textBack = isLight ? Global.colorWhite : Global.themeBlack;
            Color baseContrastColor = isLight ? Color.Black : Color.White;
            Color yumeyoColor = isLight ? Global.Yumeyo : Global.Yumeyo2;
            Color btnDarkBack = Color.FromArgb(60, 60, 60);

            BackColor = windowBack;

            Label[] titleLabels = { label5 };
            foreach (Label label in titleLabels)
            {
                if (label == null) continue;
                label.ForeColor = yumeyoColor;
                label.BackColor = Color.Transparent;
            }

            if (comboServer != null)
            {
                comboServer.ForeColor = baseContrastColor;
                comboServer.BackColor = textBack;
                comboServer.FlatStyle = isLight ? FlatStyle.Standard : FlatStyle.Flat;
            }

            if (txtPort != null)
            {
                txtPort.ForeColor = baseContrastColor;
                txtPort.BackColor = textBack;
                txtPort.BorderStyle = isLight ? BorderStyle.Fixed3D : BorderStyle.FixedSingle;
            }

            if (lblStatus != null)
            {
                lblStatus.ForeColor = baseContrastColor;
                lblStatus.BackColor = textBack;
                lblStatus.BorderStyle = isLight ? BorderStyle.Fixed3D : BorderStyle.FixedSingle;
            }

            if (btnStart != null)
            {
                if (isLight)
                {
                    btnStart.ForeColor = Color.Black;
                    btnStart.BackColor = SystemColors.Control;
                    btnStart.UseVisualStyleBackColor = true;
                    btnStart.FlatStyle = FlatStyle.Standard;
                }
                else
                {
                    btnStart.ForeColor = Color.White;
                    btnStart.BackColor = btnDarkBack;
                    btnStart.UseVisualStyleBackColor = false;
                    btnStart.FlatStyle = FlatStyle.Flat;
                    btnStart.FlatAppearance.BorderColor = Color.DimGray;
                    btnStart.FlatAppearance.MouseOverBackColor = yumeyoColor;
                }
            }

            if (pictureBox1 != null)
                pictureBox1.BackColor = Color.Transparent;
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
        private void UDPGameTestServer_Load(object sender, EventArgs e)
        {
            this.MinimumSize = this.Size;
            this.MouseDown += MyMouseDown;
            pictureBox1.MouseDown += MyMouseDown;
            ApplyServerTheme();
            var read = ServerWindowControls.ReadSettings("UdpGameServer");
            ServerWindowControls.RestorePort(read, "Port", txtPort);
            PopulateBindAddresses(read("BindIP", ""));
            comboServer.DropDownStyle = ComboBoxStyle.DropDown;
            lblStatus.Multiline = true;
            lblStatus.WordWrap = true;
            CloudControl.UsedTimesCounter("PingUDPGameServer");
            lblStatus.Text = "服务未启动\r\n";
            _runtimeWarmupTask = Task.Run(() => UdpGameRuntimeWarmup.Run(typeof(UDPGameTestServer)));
            _statusTimer = new System.Windows.Forms.Timer(components) { Interval = 1000 };
            _statusTimer.Tick += StatusTimer_Tick;
            _statusTimer.Start();
        }

        private void PopulateBindAddresses(string preferredText = null)
        {
            string preferredValue = ExtractBindValue(preferredText);
            comboServer.Items.Clear();
            comboServer.Items.Add(new BindItem { Text = "Any (全部网卡)", AllInterfaces = true });
            comboServer.Items.Add(new BindItem { Text = "0.0.0.0 (Any)", Address = IPAddress.Any });
            comboServer.Items.Add(new BindItem { Text = ":: (IPv6 Any)", Address = IPAddress.IPv6Any });
            foreach (NicAddressInfo nic in NicHelper.GetUsableIPAddresses())
                comboServer.Items.Add(new BindItem { Text = nic.DisplayText, Address = nic.Address });

            foreach (BindItem item in comboServer.Items)
            {
                string itemValue = item.AllInterfaces ? "+" : item.Address?.ToString();
                if ((!string.IsNullOrEmpty(preferredText) && item.Text == preferredText) ||
                    (!string.IsNullOrEmpty(preferredValue) && itemValue == preferredValue))
                {
                    comboServer.SelectedItem = item;
                    return;
                }
            }
            if (comboServer.Items.Count > 0) comboServer.SelectedIndex = 0;
        }

        private static string ExtractBindValue(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            text = text.Trim();
            if (text.StartsWith("Any", StringComparison.OrdinalIgnoreCase) || text == "+") return "+";
            int descriptionIndex = text.IndexOf(" (", StringComparison.Ordinal);
            if (descriptionIndex > 0) text = text.Substring(0, descriptionIndex);
            IPAddress address;
            return IPAddress.TryParse(text, out address) ? address.ToString() : null;
        }

        private void label1_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right && !_running)
                PopulateBindAddresses(comboServer.Text);
        }

        internal void StartListening()
        {
            if (!_running) btnStart.PerformClick();
        }

        private async void btnStart_Click(object sender, EventArgs e)
        {
            if (_running) StopServer();
            else
            {
                btnStart.Enabled = false;
                try { if (_runtimeWarmupTask != null) await _runtimeWarmupTask; } catch { }
                btnStart.Enabled = true;
                if (!IsDisposed) StartServer();
            }
        }

        private void StartServer()
        {
            int port;
            if (!int.TryParse(txtPort.Text.Trim(), out port) || port < 1 || port > 65535)
            {
                MessageBox.Show("请输入 1-65535 之间的端口", "端口无效了", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            PopulateBindAddresses(comboServer.Text);
            BindItem item = comboServer.SelectedItem as BindItem;
            if (item == null)
            {
                MessageBox.Show("请选择有效的监听网卡 IP。", "监听地址无效",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            IPAddress selectedAddress = item.Address;
            if (!item.AllInterfaces && (selectedAddress.Equals(IPAddress.Any) ||
                                        selectedAddress.Equals(IPAddress.IPv6Any)))
            {
                IPAddress detected = NicHelper.GetDefaultLocalAddress(selectedAddress.AddressFamily);
                if (detected == null)
                {
                    MessageBox.Show(selectedAddress.AddressFamily == AddressFamily.InterNetworkV6
                            ? "未找到可用的系统默认 IPv6 出口网卡。"
                            : "未找到可用的系统默认 IPv4 出口网卡。",
                        "监听地址不可用", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                selectedAddress = detected;
            }
            Socket[] sockets = null;
            try
            {
                _log = ServerLog.Open(ServerLogFeature.UdpGame);
                sockets = CreateBoundSockets(item.AllInterfaces ? null : selectedAddress, port);
                foreach (Socket socket in sockets)
                {
                    socket.ReceiveTimeout = 500;
                    socket.SendTimeout = 500;
                }
                string heading = "测试入口：";
                if (item.AllInterfaces)
                    heading += "\n" + string.Join("\n", sockets.Select(DescribeListeningSocket));
                lblStatus.SetAddresses(FormatStatus(0, 0, 0), heading, GetClientEndpoints(sockets));
                _transports = sockets.Select(socket => new UdpGameServerTransport(socket)).ToArray();
                _lastNetworkError = null;
                _lastLoggedNetworkError = null;
                _cts = new CancellationTokenSource();
                CancellationToken serverToken = _cts.Token;
                lock (_sessionsLock) _sessions.Clear();
                Interlocked.Exchange(ref _bytesReceived, 0);
                Interlocked.Exchange(ref _bytesSent, 0);
                _lastBytesReceived = _lastBytesSent = 0;
                _running = true;
                TimeBeginPeriod(1);
                btnStart.Text = "关服";
                comboServer.Enabled = false;
                txtPort.Enabled = false;
                ServerLog log = _log;
                log?.Write("start", string.Join(", ", sockets.Select(DescribeListeningSocket)));
                _receiveTask = Task.WhenAll(_transports.Select(transport =>
                    Task.Run(() => ReceiveLoop(transport, serverToken, log))));
                _sendTask = Task.Run(() => SendLoop(serverToken, log));
            }
            catch (Exception ex)
            {
                _log?.Write("error", ex.Message);
                _log?.Close();
                _log = null;
                foreach (UdpGameServerTransport transport in _transports) transport.Dispose();
                _transports = new UdpGameServerTransport[0];
                if (sockets != null)
                    foreach (Socket socket in sockets) socket.Dispose();
                lblStatus.Text = "服务启动失败";
                MessageBox.Show("服务启动失败：\r\n" + ex.Message, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static Socket[] CreateBoundSockets(IPAddress address, int port)
        {
            if (address != null) return new[] { BindUdpSocket(address, port) };
            var sockets = new List<Socket>();
            try
            {
                // 分开两种协议，避免 net472 双栈 ReceiveMessageFrom 混淆 IP_PKTINFO。
                foreach (IPAddress any in new[] { IPAddress.IPv6Any, IPAddress.Any })
                {
                    if (any.AddressFamily == AddressFamily.InterNetworkV6 ? !Socket.OSSupportsIPv6 : !Socket.OSSupportsIPv4)
                        continue;
                    try
                    {
                        Socket socket = BindUdpSocket(any, port);
                        sockets.Add(socket);
                        if (port == 0) port = ((IPEndPoint)socket.LocalEndPoint).Port;
                    }
                    catch (SocketException ex) when (IsProtocolUnavailable(ex)) { }
                }
                if (sockets.Count == 0) throw new SocketException((int)SocketError.AddressFamilyNotSupported);
                return sockets.ToArray();
            }
            catch
            {
                foreach (Socket socket in sockets) socket.Dispose();
                throw;
            }
        }

        private static bool IsProtocolUnavailable(SocketException ex)
        {
            return ex.SocketErrorCode == SocketError.AddressFamilyNotSupported ||
                   ex.SocketErrorCode == SocketError.ProtocolNotSupported ||
                   ex.SocketErrorCode == SocketError.ProtocolOption ||
                   ex.SocketErrorCode == SocketError.OperationNotSupported ||
                   ex.SocketErrorCode == SocketError.AddressNotAvailable;
        }

        private static Socket BindUdpSocket(IPAddress address, int port)
        {
            Socket socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                socket.ExclusiveAddressUse = true;
                if (address.AddressFamily == AddressFamily.InterNetworkV6) socket.DualMode = false;
                // 单个客户端异常退出产生的 ICMP 通知不能干扰其他客户端的接收。
                socket.IOControl(SioUdpConnReset, new byte[4], null);
                socket.Bind(new IPEndPoint(address, port));
                return socket;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        private static string DescribeListeningSocket(Socket socket)
        {
            var endpoint = (IPEndPoint)socket.LocalEndPoint;
            string scope = endpoint.Address.Equals(IPAddress.IPv6Any)
                ? "IPv6 全部网卡"
                : endpoint.Address.Equals(IPAddress.Any) ? "IPv4 全部网卡" : "指定网卡";
            return "监听：" + endpoint + "（" + scope + "）";
        }

        private static IEnumerable<string> GetClientEndpoints(IEnumerable<Socket> sockets)
        {
            var endpoints = new List<string>();
            foreach (Socket socket in sockets)
            {
                var local = (IPEndPoint)socket.LocalEndPoint;
                if (local.Address.Equals(IPAddress.Any) || local.Address.Equals(IPAddress.IPv6Any))
                {
                    endpoints.AddRange(NicHelper.GetUsableIPAddresses()
                        .Where(nic => nic.Address.AddressFamily == local.AddressFamily)
                        .Select(nic => new IPEndPoint(nic.Address, local.Port).ToString()));
                }
                else
                {
                    endpoints.Add(local.ToString());
                }
            }
            return endpoints.Distinct();
        }

        private void ReceiveLoop(UdpGameServerTransport transport, CancellationToken token, ServerLog log)
        {
            byte[] buffer = new byte[2048];
            while (!token.IsCancellationRequested)
            {
                try
                {
                    EndPoint remote = transport.AddressFamily == AddressFamily.InterNetworkV6
                        ? new IPEndPoint(IPAddress.IPv6Any, 0)
                        : new IPEndPoint(IPAddress.Any, 0);
                    IPPacketInformation local;
                    int length = transport.Receive(buffer, ref remote, out local);
                    if (token.IsCancellationRequested) break;
                    long receivedAt = UdpGameProtocol.NowMicroseconds();
                    Interlocked.Add(ref _bytesReceived, length);

                    UdpGamePacket packet;
                    if (!UdpGameProtocol.TryParse(buffer, length, out packet)) continue;
                    if (packet.Type == UdpGameMessageType.Hello)
                    {
                        HandleHello(transport, packet, remote, local, token, log);
                        continue;
                    }

                    ClientSession session = GetSession(remote, local, packet.SessionId);
                    if (session == null) continue;
                    session.LastSeenMicroseconds = receivedAt;

                    if (packet.Type == UdpGameMessageType.Goodbye)
                    {
                        RemoveSession(remote, local, packet.SessionId, log);
                    }
                    else if (packet.Type == UdpGameMessageType.UpstreamData)
                    {
                        session.HasUpstreamData = true;
                        session.LatestClientSendMicroseconds = packet.SendMicroseconds;
                        session.LatestServerReceiveMicroseconds = receivedAt;
                        session.UpstreamTracker.Add(packet, receivedAt);
                    }
                }
                catch (SocketException ex)
                {
                    if (token.IsCancellationRequested || ex.SocketErrorCode == SocketError.Interrupted || ex.SocketErrorCode == SocketError.OperationAborted) break;
                    if (ex.SocketErrorCode != SocketError.TimedOut)
                    {
                        _lastNetworkError = ex.Message;
                        Thread.Sleep(20);
                    }
                }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested)
                    {
                        _lastNetworkError = ex.Message;
                        Thread.Sleep(20);
                    }
                }
            }
        }

        private void HandleHello(UdpGameServerTransport transport, UdpGamePacket packet, EndPoint remote,
            IPPacketInformation local, CancellationToken token, ServerLog log)
        {
            string key = SessionKey(remote, local);
            ClientSession session;
            lock (_sessionsLock)
            {
                if (token.IsCancellationRequested) return;
                if (!_sessions.TryGetValue(key, out session) || session.Nonce != packet.Nonce)
                {
                    uint id = NextSessionId();
                    int load = Math.Max(1, Math.Min(8, (int)packet.Load));
                    int bufferTicks = Math.Max(0, Math.Min(2, (int)packet.BufferTicks));
                    session = new ClientSession
                    {
                        Id = id,
                        Nonce = packet.Nonce,
                        RemoteEndPoint = remote,
                        Transport = transport,
                        ReplyRoute = transport.CreateReplyRoute((IPEndPoint)remote, local),
                        Load = load,
                        BufferTicks = bufferTicks,
                        LastSeenMicroseconds = UdpGameProtocol.NowMicroseconds(),
                        Random = new Random(unchecked((int)(id ^ packet.Nonce))),
                        UpstreamTracker = new UdpGameDirectionTracker(bufferTicks)
                    };
                    _sessions[key] = session;
                    log?.Write("join", $"{remote} session={id} load={load} buffer={bufferTicks}");
                }
                else
                {
                    session.LastSeenMicroseconds = UdpGameProtocol.NowMicroseconds();
                }
            }

            UdpGamePacket welcome = new UdpGamePacket
            {
                Type = UdpGameMessageType.Welcome,
                SessionId = session.Id,
                Load = (byte)session.Load,
                BufferTicks = (byte)session.BufferTicks,
                Nonce = session.Nonce,
                SendMicroseconds = UdpGameProtocol.NowMicroseconds()
            };
            SendTo(UdpGameProtocol.CreatePacket(welcome, UdpGameProtocol.HeaderSize, null), session);
        }

        private void SendLoop(CancellationToken token, ServerLog log)
        {
            long interval = Math.Max(1, System.Diagnostics.Stopwatch.Frequency / UdpGameProtocol.TickRate);
            long next = System.Diagnostics.Stopwatch.GetTimestamp();
            while (!token.IsCancellationRequested)
            {
                next += interval;
                ClientSession[] sessions = GetActiveSessions(log);
                foreach (ClientSession session in sessions)
                {
                    if (token.IsCancellationRequested) break;
                    if (!session.HasUpstreamData) continue;
                    try { SendGameTick(session); }
                    catch (SocketException ex) { _lastNetworkError = ex.Message; }
                    catch (ObjectDisposedException) { return; }
                }

                long afterSend = System.Diagnostics.Stopwatch.GetTimestamp();
                if (afterSend - next > interval * 4) next = afterSend;

                while (!token.IsCancellationRequested)
                {
                    long remaining = next - System.Diagnostics.Stopwatch.GetTimestamp();
                    if (remaining <= 0) break;
                    double milliseconds = remaining * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                    if (milliseconds > 2) Thread.Sleep(Math.Max(1, (int)milliseconds - 1));
                    else Thread.SpinWait(80);
                }
            }
        }

        private void SendGameTick(ClientSession session)
        {
            long sendAt = UdpGameProtocol.NowMicroseconds();
            UdpGameDirectionSnapshot up = session.UpstreamTracker.Snapshot(sendAt);
            int[] sizes = UdpGameProtocol.GetDownstreamPacketSizes(session.Load, session.Random);
            uint tick = ++session.DownTickSequence;
            for (int part = 0; part < sizes.Length; part++)
            {
                UdpGamePacket packet = new UdpGamePacket
                {
                    Type = UdpGameMessageType.DownstreamData,
                    SessionId = session.Id,
                    PacketSequence = ++session.DownPacketSequence,
                    TickSequence = tick,
                    PartIndex = (ushort)part,
                    PartCount = (ushort)sizes.Length,
                    SendMicroseconds = UdpGameProtocol.NowMicroseconds(),
                    EchoClientMicroseconds = session.LatestClientSendMicroseconds,
                    ServerReceiveMicroseconds = session.LatestServerReceiveMicroseconds,
                    UpMissPercent = (float)up.MissPercent,
                    UpLossPercent = (float)up.LossPercent,
                    UpJitterMs = (float)up.JitterMs,
                    Load = (byte)session.Load,
                    BufferTicks = (byte)session.BufferTicks
                };
                SendTo(UdpGameProtocol.CreatePacket(packet, sizes[part], session.Random), session);
            }
        }

        private void SendTo(byte[] bytes, ClientSession session)
        {
            int sent = session.Transport.Send(bytes, session.ReplyRoute);
            Interlocked.Add(ref _bytesSent, sent);
        }

        private ClientSession[] GetActiveSessions(ServerLog log)
        {
            long now = UdpGameProtocol.NowMicroseconds();
            lock (_sessionsLock)
            {
                foreach (string key in _sessions.Where(kv => now - kv.Value.LastSeenMicroseconds > 5000000L).Select(kv => kv.Key).ToArray())
                {
                    ClientSession expired = _sessions[key];
                    _sessions.Remove(key);
                    log?.Write("timeout", $"{expired.RemoteEndPoint} session={expired.Id}");
                }
                return _sessions.Values.ToArray();
            }
        }

        private ClientSession GetSession(EndPoint remote, IPPacketInformation local, uint id)
        {
            ClientSession session;
            lock (_sessionsLock)
                return _sessions.TryGetValue(SessionKey(remote, local), out session) && session.Id == id ? session : null;
        }

        private void RemoveSession(EndPoint remote, IPPacketInformation local, uint id, ServerLog log)
        {
            string key = SessionKey(remote, local);
            lock (_sessionsLock)
            {
                ClientSession session;
                if (_sessions.TryGetValue(key, out session) && session.Id == id)
                {
                    _sessions.Remove(key);
                    log?.Write("leave", $"{remote} session={id}");
                }
            }
        }

        private uint NextSessionId()
        {
            byte[] bytes = new byte[4];
            uint value;
            do { _sessionRandom.NextBytes(bytes); value = BitConverter.ToUInt32(bytes, 0); } while (value == 0);
            return value;
        }

        private static string SessionKey(EndPoint remote, IPPacketInformation local)
        {
            IPAddress address = local.Address.IsIPv4MappedToIPv6 ? local.Address.MapToIPv4() : local.Address;
            return EndPointKey(remote) + "|" + address + "|" + local.Interface;
        }

        private static string EndPointKey(EndPoint endpoint)
        {
            IPEndPoint ip = endpoint as IPEndPoint;
            if (ip == null) return endpoint.ToString();
            IPAddress address = ip.Address.IsIPv4MappedToIPv6 ? ip.Address.MapToIPv4() : ip.Address;
            return address + "|" + ip.Port;
        }

        private void StatusTimer_Tick(object sender, EventArgs e)
        {
            if (!_running) return;
            long received = Interlocked.Read(ref _bytesReceived);
            long sent = Interlocked.Read(ref _bytesSent);
            long receiveRate = received - _lastBytesReceived;
            long sendRate = sent - _lastBytesSent;
            _lastBytesReceived = received;
            _lastBytesSent = sent;
            int online;
            lock (_sessionsLock)
            {
                online = _sessions.Values.Count(session => session.HasUpstreamData);
            }
            string status = FormatStatus(online, sendRate, receiveRate);
            string error = _lastNetworkError;
            if (!string.IsNullOrEmpty(error))
            {
                status += "\r\n最近收发错误：" + error;
                if (_log != null && error != _lastLoggedNetworkError)
                {
                    _log.Write("error", error);
                    _lastLoggedNetworkError = error;
                }
            }
            lblStatus.UpdateStatus(status);
        }

        private string FormatStatus(int online, long sendRate, long receiveRate)
        {
            return $"服务已开启 {ServerLog.StatusLine(_log)}\n" + string.Format("在线客户端：{0}    ↑ {1}/s    ↓ {2}/s",
                online, FormatRate(sendRate), FormatRate(receiveRate));
        }

        private static string FormatRate(long bytes)
        {
            if (bytes >= 1024 * 1024) return (bytes / 1024d / 1024d).ToString("0.00") + " MB";
            return (bytes / 1024d).ToString("0.0") + " KB";
        }

        private void StopServer()
        {
            if (!_running) return;
            _running = false;
            try { if (_cts != null) _cts.Cancel(); } catch { }
            foreach (UdpGameServerTransport transport in _transports)
                try { transport.Dispose(); } catch { }
            _transports = new UdpGameServerTransport[0];
            TimeEndPeriod(1);
            lock (_sessionsLock) _sessions.Clear();
            _log?.Close($"received={Interlocked.Read(ref _bytesReceived)} sent={Interlocked.Read(ref _bytesSent)}");
            _log = null;
            btnStart.Text = "开服";
            comboServer.Enabled = true;
            txtPort.Enabled = true;
            lblStatus.Text = "服务已停止\r\n";
        }

        private void UDPGameTestServer_FormClosing(object sender, FormClosingEventArgs e)
        {
            ServerWindowControls.SaveSettings("UdpGameServer", new Dictionary<string, string>
            {
                { "Port", txtPort.Text.Trim() },
                { "BindIP", (comboServer.SelectedItem as BindItem)?.Address?.ToString() ?? ExtractBindValue(comboServer.Text) }
            });
            if (_statusTimer != null) _statusTimer.Stop();
            StopServer();
        }
    }
}
