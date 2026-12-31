using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Windows.Forms;

namespace NetInfoCheckerX
{
    public partial class StunServerForm : Form
    {
        private const int TlsPort = 5349;
        private const int AlternateTlsPort = 5350;
        private const string DisabledEndpoint = "(不使用)";
        private const string SettingsSection = "StunServer";
        private StunServer _server;
        private ServerLog _log;
        private string _startupTitle;

        public StunServerForm()
        {
            InitializeComponent();
        }

        private void StunServerForm_Load(object sender, EventArgs e)
        {
            CloudControl.UsedTimesCounter("StunServer");
            MinimumSize = Size;
            ServerWindowControls.ApplyTheme(this, labelStatus);
            LoadSettings();
            UpdateControls();
        }

        private void LoadSettings()
        {
            var read = ServerWindowControls.ReadSettings(SettingsSection);
            ServerWindowControls.PopulateBindAddresses(comboPrimary, read("PrimaryBindIP", ""), allowAll: false);
            ServerWindowControls.PopulateBindAddresses(comboAlternate, read("AlternateBindIP", ""),
                allowAll: false, disabledText: DisabledEndpoint);
            chkUdp.Checked = ServerWindowControls.ReadSwitch(read, "Udp", true);
            chkTcp.Checked = ServerWindowControls.ReadSwitch(read, "Tcp", false);
            chkTls.Checked = ServerWindowControls.ReadSwitch(read, "Tls", false);
            ServerWindowControls.RestorePort(read, "PrimaryPort", txtPrimaryPort);
            ServerWindowControls.RestorePort(read, "AlternatePort", txtAlternatePort);
            txtPrimaryPublic.Text = read("PrimaryAdvertisedIp", txtPrimaryPublic.Text);
            txtAlternatePublic.Text = read("AlternateAdvertisedIp", txtAlternatePublic.Text);
            chkPrimarySmart.Checked = ServerWindowControls.ReadSwitch(read, "PrimarySmart", chkPrimarySmart.Checked);
            chkAlternateSmart.Checked = ServerWindowControls.ReadSwitch(read, "AlternateSmart", chkAlternateSmart.Checked);
        }

        private void MoveWindow_MouseDown(object sender, MouseEventArgs e)
        {
            ServerWindowControls.MoveWindowOnMouseDown(this, e);
        }

        private bool HasAlternateAddress => !string.IsNullOrWhiteSpace(comboAlternate.Text) &&
            comboAlternate.Text.Trim() != DisabledEndpoint;

        private void comboAlternate_TextChanged(object sender, EventArgs e)
        {
            UpdateControls();
        }

        private void comboAlternate_SelectionChangeCommitted(object sender, EventArgs e)
        {
            if (comboAlternate.SelectedIndex == 0)
                comboAlternate.Text = DisabledEndpoint;
        }

        private void SmartAdvertise_CheckedChanged(object sender, EventArgs e) => UpdateControls();

        private void Protocol_CheckedChanged(object sender, EventArgs e) => UpdateControls();

        private bool UsePlainPorts => chkUdp.Checked || chkTcp.Checked;

        private void UpdateControls()
        {
            bool stopped = _server == null;
            btnStart.Text = stopped ? "开服" : "关服";
            chkUdp.Enabled = chkTcp.Enabled = chkTls.Enabled = stopped;
            txtPrimaryPort.Enabled = stopped && UsePlainPorts;
            comboPrimary.Enabled = chkPrimarySmart.Enabled = comboAlternate.Enabled = stopped;
            txtPrimaryPublic.Enabled = stopped && !chkPrimarySmart.Checked;
            bool configureAlternate = stopped && HasAlternateAddress;
            txtAlternatePort.Enabled = configureAlternate && UsePlainPorts;
            chkAlternateSmart.Enabled = configureAlternate;
            txtAlternatePublic.Enabled = configureAlternate && !chkAlternateSmart.Checked;
        }

        private static IPAddress ReadAdvertisedAddress(TextBox box, IPAddress local, bool smart)
        {
            if (smart || string.IsNullOrWhiteSpace(box.Text)) return local;
            IPAddress address = ServerWindowControls.ReadAddress(box.Text, "通告 IP：");
            if (address.AddressFamily != local.AddressFamily)
                throw new ArgumentException("通告 IP 与对应的监听 IP 必须使用相同地址族。");
            return address;
        }

        internal void StartListening()
        {
            if (_server == null) btnStart.PerformClick();
        }

        private void btnStart_Click(object sender, EventArgs e)
        {
            if (_server != null)
            {
                StopServer("服务已停止。");
                return;
            }

            try
            {
                if (!UsePlainPorts && !chkTls.Checked)
                    throw new ArgumentException("请至少选择一种协议。");
                IPAddress primaryIp = ReadBindAddress(comboPrimary, "服务器 1：");
                var primary = new IPEndPoint(primaryIp, UsePlainPorts ? ServerWindowControls.ReadPort(txtPrimaryPort, "服务器 1：") : TlsPort);
                IPAddress primaryAdvertised = ReadAdvertisedAddress(txtPrimaryPublic, primaryIp, chkPrimarySmart.Checked);
                IPEndPoint alternate = null;
                IPAddress alternateAdvertised = null;
                if (HasAlternateAddress)
                {
                    IPAddress alternateIp = ReadBindAddress(comboAlternate, "服务器 2：", DisabledEndpoint);
                    alternate = new IPEndPoint(alternateIp, UsePlainPorts ? ServerWindowControls.ReadPort(txtAlternatePort, "服务器 2：") : AlternateTlsPort);
                    alternateAdvertised = ReadAdvertisedAddress(txtAlternatePublic, alternateIp, chkAlternateSmart.Checked);
                }

                _log = ServerLog.Open(ServerLogFeature.Stun);
                _server = new StunServer(primary, primaryAdvertised, alternate, alternateAdvertised,
                    chkPrimarySmart.Checked, chkAlternateSmart.Checked, _log,
                    chkUdp.Checked, chkTcp.Checked, chkTls.Checked, TlsPort, AlternateTlsPort);
                _startupTitle = alternate == null
                    ? "服务器已开启(仅支持回显地址)"
                    : "服务器已开启(支持回显地址和NAT类型测试)";
                var endpoints = new List<string>();
                string plain = chkUdp.Checked ? (chkTcp.Checked ? "UDP/TCP" : "UDP") : "TCP";
                if (UsePlainPorts)
                {
                    endpoints.Add(new IPEndPoint(primaryAdvertised, primary.Port).ToString());
                    if (alternate != null) endpoints.Add(new IPEndPoint(alternateAdvertised, alternate.Port).ToString());
                }
                if (chkTls.Checked)
                {
                    endpoints.Add(new IPEndPoint(primaryAdvertised, TlsPort).ToString());
                    if (alternate != null) endpoints.Add(new IPEndPoint(alternateAdvertised, AlternateTlsPort).ToString());
                }
                string protocols = UsePlainPorts ? plain + (chkTls.Checked ? "、TLS" : "") : "TLS";
                lblStatus.SetAddresses(FormatStatus(), "测试入口（" + protocols + "）：", endpoints);
                UpdateControls();
                statusTimer.Start();
            }
            catch (Exception ex)
            {
                _log?.Write("error", ex.Message);
                StopServer("开服失败\n" + SplitErrorLines(ex.Message));
            }
        }

        private static IPAddress ReadBindAddress(ComboBox combo, string label, string disabledText = null)
        {
            if (string.IsNullOrWhiteSpace(combo.Text))
                throw new ArgumentException(label + "请选择监听网卡 IP。");
            ServerWindowControls.PopulateBindAddresses(combo, combo.Text,
                allowAll: false, preserveTypedText: true, disabledText: disabledText);
            return ServerWindowControls.ReadAddress(ServerWindowControls.ResolveBindValue(combo, allowAll: false), label);
        }

        private void statusTimer_Tick(object sender, EventArgs e)
        {
            if (_server == null) return;
            string failure = _server.Failure;
            if (failure != null)
                StopServer("监听中断\n" + SplitErrorLines(failure));
            else
                lblStatus.UpdateStatus(FormatStatus());
        }

        private string FormatStatus() =>
            $"{_startupTitle} {ServerLog.StatusLine(_log)}\n在线客户端：{_server.CountActiveClients()}";

        private static string SplitErrorLines(string message)
        {
            var result = new StringBuilder(message.Length);
            int width = 0;
            foreach (char character in message)
            {
                if (character == '\r') continue;
                if (character == '\n')
                {
                    if (width > 0) result.Append('\n');
                    width = 0;
                    continue;
                }
                if (width == 0 && char.IsWhiteSpace(character)) continue;
                int columns = character <= 127 ? 1 : 2;
                if (width + columns > 48)
                {
                    result.Append('\n');
                    width = 0;
                }
                result.Append(character);
                width += columns;
                if ("。；！？".IndexOf(character) >= 0)
                {
                    result.Append('\n');
                    width = 0;
                }
            }
            return result.ToString().TrimEnd();
        }

        private void StunServerForm_FormClosed(object sender, FormClosedEventArgs e)
        {
            StopServer("服务已停止。");
            ServerWindowControls.SaveSettings(SettingsSection, new Dictionary<string, string>
            {
                { "PrimaryBindIP", ServerWindowControls.ExtractBindValue(comboPrimary.Text) },
                { "AlternateBindIP", ServerWindowControls.ExtractBindValue(comboAlternate.Text) ?? "" },
                { "Udp", chkUdp.Checked.ToString() },
                { "Tcp", chkTcp.Checked.ToString() },
                { "Tls", chkTls.Checked.ToString() },
                { "PrimaryPort", txtPrimaryPort.Text.Trim() },
                { "AlternatePort", txtAlternatePort.Text.Trim() },
                { "PrimaryAdvertisedIp", txtPrimaryPublic.Text.Trim() },
                { "AlternateAdvertisedIp", txtAlternatePublic.Text.Trim() },
                { "PrimarySmart", chkPrimarySmart.Checked.ToString() },
                { "AlternateSmart", chkAlternateSmart.Checked.ToString() }
            });
        }

        private void StopServer(string status)
        {
            statusTimer.Stop();
            _server?.Dispose();
            _server = null;
            _log?.Close();
            _log = null;
            lblStatus.Text = status;
            UpdateControls();
        }
    }
}
