using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Cache;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NetInfoCheckerX.Extensions;

namespace NetInfoCheckerX
{
    public partial class SpeedTest : Form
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

        private const string ConfigFileName = "NICX_SpeedTest.nicxapi";
        private const string WikiUrl = "https://github.com/Yumeyo23/NetInfoCheckerX/wiki";
        private const string IniSection = "SpeedTest";
        private const int RequestTimeoutMilliseconds = 600000;
        private const int UploadRequestTimeoutMilliseconds = 30000;
        private const int DnsTimeoutMilliseconds = 5000;
        private const int UploadConnectionTimeoutMilliseconds = 10000;
        private const int UploadIdleTimeoutMilliseconds = 2000;
        private const int UploadResponseTimeoutMilliseconds = 5000;
        private const double MinimumDownloadSampleSeconds = 0.125D;
        private const double MinimumUploadSampleSeconds = 0.125D;
        private const int UploadSectionLogicalHeight = 85;
        private static readonly Color InactiveStatusColor = Color.FromArgb(128, 128, 128);

        private readonly List<string> _downloadUrls = new List<string>();
        private readonly List<string> _uploadUrls = new List<string>();
        private readonly object _activeRequestLock = new object();
        private readonly HashSet<HttpWebRequest> _activeDownloadRequests = new HashSet<HttpWebRequest>();
        private readonly HashSet<HttpWebRequest> _activeUploadRequests = new HashSet<HttpWebRequest>();
        private readonly ConcurrentDictionary<ServicePoint, byte> _downloadServicePoints =
            new ConcurrentDictionary<ServicePoint, byte>();
        private readonly ConcurrentDictionary<ServicePoint, byte> _uploadServicePoints =
            new ConcurrentDictionary<ServicePoint, byte>();
        private readonly ConcurrentDictionary<string, Lazy<Task<IPAddress[]>>> _addressCache =
            new ConcurrentDictionary<string, Lazy<Task<IPAddress[]>>>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Thread> _downloadWorkerThreads = new List<Thread>();
        private readonly List<Thread> _uploadWorkerThreads = new List<Thread>();
        private readonly Random _random = new Random();
        private CancellationTokenSource _downloadCts;
        private CancellationTokenSource _uploadCts;
        private Task _downloadRunTask;
        private Task _uploadRunTask;
        private string _downloadConnectionGroup;
        private string _uploadConnectionGroup;
        private Stopwatch _downloadWatch;
        private Stopwatch _uploadWatch;
        private long _downloadBytes;
        private long _uploadBytes;
        private SpeedSamples _downloadSamples;
        private SpeedSamples _uploadSamples;
        private bool _refreshSpeedStatistics;
        private bool _downloadRunning;
        private bool _uploadRunning;
        private bool _uploadPreparing;
        private bool? _uploadCyclesBeforeFixedServer;
        private int _downloadThreadCount;
        private int _uploadThreadCount;
        private bool _downloadCompleted;
        private bool _uploadCompleted;
        private bool _closing;
        private bool _skipSettingsSave;
        private bool _configurationLoaded;
        private string _configSnapshot;
        private string _extensionConfigSnapshot;
        private bool _configurationMonitoringReady;
        private string _tempRootDirectory;
        private string _tempDirectory;
        private Size _collapsedClientSize;
        private int _uploadSectionScaledHeight;

        private string ConfigFilePath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ConfigFileName);
        private string IniPath => Path.Combine(Application.StartupPath, "NetInfoCheckerX.ini");

        private sealed class NicSelection
        {
            public string DisplayText { get; set; }
            public IPAddress Address { get; set; }
            public override string ToString() => DisplayText;
        }

        private sealed class SpeedTestConfiguration
        {
            public List<string> DownloadUrls { get; } = new List<string>();
            public List<string> UploadUrls { get; } = new List<string>();
        }

        private sealed class SpeedSamples
        {
            private readonly double _minimumInterval;
            private readonly SortedSet<(double Speed, int Index)> _samples = new SortedSet<(double, int)>();
            private long _lastBytes;
            private double _lastSeconds;
            private double _lastSpeed;
            private long _lastSampleStartBytes;
            private double _lastSampleStartSeconds;

            public SpeedSamples(double minimumInterval)
            {
                _minimumInterval = minimumInterval;
            }

            //最高百分比计算
            public double HighTenPercentAverage
            {
                get
                {
                    const double topPercent = 5D;
                    int count = (int)Math.Ceiling(_samples.Count * topPercent / 100D);
                    return count == 0 ? 0 : _samples.Reverse().Take(count).Average(sample => sample.Speed);
                }
            }

            public double Sample(long bytes, double elapsedSeconds, bool finalSample = false)
            {
                double interval = elapsedSeconds - _lastSeconds;
                if (interval <= 0)
                    return _lastSpeed;

                long startBytes = _lastBytes;
                double startSeconds = _lastSeconds;
                if (finalSample && interval < _minimumInterval && _samples.Count > 0)
                {
                    // 用合并后的区间替换上一条样本，避免短尾段产生虚高速度或重复计数。
                    _samples.Remove((_lastSpeed, _samples.Count - 1));
                    startBytes = _lastSampleStartBytes;
                    startSeconds = _lastSampleStartSeconds;
                }

                _lastSpeed = Math.Max(0, bytes - startBytes) / (elapsedSeconds - startSeconds);
                _samples.Add((_lastSpeed, _samples.Count));
                _lastSampleStartBytes = startBytes;
                _lastSampleStartSeconds = startSeconds;
                _lastBytes = bytes;
                _lastSeconds = elapsedSeconds;
                return _lastSpeed;
            }
        }

        // 单次测试共享节点健康状态；优先使用空闲节点，故障节点本次不再重试。
        private sealed class UploadNodePool
        {
            private readonly object _sync = new object();
            private readonly List<string> _nodes;
            private readonly HashSet<string> _failed = new HashSet<string>();
            private readonly Dictionary<string, int> _users = new Dictionary<string, int>();

            public UploadNodePool(IEnumerable<string> nodes)
            {
                _nodes = nodes.Distinct().ToList();
                foreach (string node in _nodes)
                    _users[node] = 0;
            }

            public string Acquire()
            {
                lock (_sync)
                {
                    string node = null;
                    int fewestUsers = int.MaxValue;
                    foreach (string candidate in _nodes)
                    {
                        if (_failed.Contains(candidate) || _users[candidate] >= fewestUsers)
                            continue;

                        node = candidate;
                        fewestUsers = _users[candidate];
                    }
                    if (node != null)
                        _users[node]++;
                    return node;
                }
            }

            public void Release(string node, bool failed)
            {
                lock (_sync)
                {
                    _users[node]--;
                    if (failed)
                        _failed.Add(node);
                }
            }

            public bool IsFailed(string node)
            {
                lock (_sync)
                    return _failed.Contains(node);
            }
        }


        public SpeedTest()
        {
            InitializeComponent();
            GuideWindows.Bind(this, lnkGuide, applyTheme: false);
        }

        private void label6_MouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right || _closing)
                return;

            RefreshNetworkAdapters(preserveSelection: true);
            toolTip1.Show("网卡列表已刷新", label6, 0, label6.Height, 800);
        }

        private void SpeedTest_Load(object sender, EventArgs e)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.SystemDefault;
            _collapsedClientSize = ClientSize;
            _uploadSectionScaledHeight = CalculateUploadSectionHeight();
            ApplySpeedTestTheme();
            ResetResultValues(false);
            ResetResultValues(true);
            label4.Text = FormatLiveSpeed(0, 0, "--", "已下载", "--");
            label9.Text = FormatLiveSpeed(0, 0, "--", "已上传", "--");
            ResetFinishTime(lblFinishTimeDl);
            ResetFinishTime(lblFinishTimeUp);
            lblVersion.Text = Global.exeName + " " + Global.Version;
            UpdateStatusLabelColors();
            InitializeNetworkAdapters();
            SetUploadSectionVisible(false);

            bool configurationLoaded = LoadConfiguration();
            if (_closing || IsDisposed || Disposing) return;
            LoadSettings();
            _configurationMonitoringReady = true;
            if (!configurationLoaded) return;

            CloudControl.ApplyDevTitle(this);
            if (ExtensionEnabled)
                _extensionCatalogRefreshTask = RefreshExtensionCatalogAsync(comboServerIP.Text);
            CloudControl.UsedTimesCounter("SpeedTest");
        }

        private void ApplySpeedTestTheme()
        {
            bool isLight = Global.isThemelight;
            Color contrastColor = isLight ? Color.Black : Color.White;
            Color textBack = isLight ? Global.colorWhite : Global.themeBlack;
            Color accentColor = isLight ? Global.Yumeyo : Global.Yumeyo2;
            Color buttonDarkBack = Color.FromArgb(60, 60, 60);

            BackColor = isLight ? Global.themeLight : Global.themeBlack;

            Control[] accentControls =
            {
                lblTitleDl, lblResultDl, lblResultDl2, lblTitleUp, lblResultUp,
                lblResultUp2, lblVersion
            };
            foreach (Control control in accentControls)
            {
                if (control != null)
                    control.ForeColor = accentColor;
            }

            Control[] contrastControls =
            {
                label1, label14, label2, label4, label6, lblFinishTimeDl,
                lblFinishTimeUp, lblResultDlTXT, lblResultDl2TXT, lblResultUpTXT,
                lblResultUp2TXT, label9, label15, label3, label5, label11,
                radioModeFixTime, radioModeFixSize, radioFixFile, chkWriteToDisk,
                radioModeFixTimeUpload, radioModeFixCycleUpload, label10
            };
            foreach (Control control in contrastControls)
            {
                if (control == null)
                    continue;
                control.ForeColor = contrastColor;
                control.BackColor = BackColor;
            }

            Control[] editControls =
            {
                comboServerIP, comboNIC, txtThread, txtFixTime, txtFixSize,
                txtUpSize, txtUpThread, txtUpLoop, txtFixTimeUpload, txtLogUp
            };
            foreach (Control control in editControls)
            {
                if (control == null)
                    continue;

                control.ForeColor = contrastColor;
                control.BackColor = textBack;

                TextBox textBox = control as TextBox;
                if (textBox != null)
                    textBox.BorderStyle = isLight ? BorderStyle.Fixed3D : BorderStyle.FixedSingle;

                UpDownBase upDown = control as UpDownBase;
                if (upDown != null)
                    upDown.BorderStyle = isLight ? BorderStyle.Fixed3D : BorderStyle.FixedSingle;

                ComboBox comboBox = control as ComboBox;
                if (comboBox != null)
                    comboBox.FlatStyle = isLight ? FlatStyle.Standard : FlatStyle.Flat;
            }

            Button[] buttons = { btnStartDl, btnStartUp };
            foreach (Button button in buttons)
            {
                if (button == null)
                    continue;

                if (isLight)
                {
                    button.ForeColor = Color.Black;
                    button.BackColor = SystemColors.Control;
                    button.UseVisualStyleBackColor = true;
                    button.FlatStyle = FlatStyle.Standard;
                }
                else
                {
                    button.UseVisualStyleBackColor = false;
                    button.ForeColor = Color.White;
                    button.BackColor = buttonDarkBack;
                    button.FlatStyle = FlatStyle.Flat;
                    button.FlatAppearance.BorderColor = Color.DimGray;
                    button.FlatAppearance.MouseOverBackColor = accentColor;
                }
            }

            LinkLabel[] links = { linkEdit, linkUpload, lnkGuide };
            foreach (LinkLabel link in links)
            {
                if (link == null)
                    continue;
                link.BackColor = BackColor;
                link.LinkColor = accentColor;
                link.ActiveLinkColor = isLight ? Global.Yumeyo2 : Color.White;
                link.VisitedLinkColor = accentColor;
            }

            UpdateStatusLabelColors();
        }

        private void UpdateStatusLabelColors()
        {
            Color activeColor = Global.isThemelight ? Color.Black : Color.White;
            label4.ForeColor = _downloadRunning ? activeColor : InactiveStatusColor;
            lblFinishTimeDl.ForeColor = _downloadCompleted ? activeColor : InactiveStatusColor;
            label9.ForeColor = _uploadRunning ? activeColor : InactiveStatusColor;
            lblFinishTimeUp.ForeColor = _uploadCompleted ? activeColor : InactiveStatusColor;
        }

        private void InitializeNetworkAdapters()
        {
            RefreshNetworkAdapters(preserveSelection: false);
        }

        private void RefreshNetworkAdapters(bool preserveSelection)
        {
            NicSelection previousSelection = preserveSelection ? comboNIC.SelectedItem as NicSelection : null;
            IPAddress previousAddress = previousSelection?.Address;
            string previousText = preserveSelection ? comboNIC.Text : null;

            comboNIC.Items.Clear();
            comboNIC.Items.Add(new NicSelection { DisplayText = "0.0.0.0 (Any)", Address = IPAddress.Any });
            comboNIC.Items.Add(new NicSelection { DisplayText = ":: (IPv6 Any)", Address = IPAddress.IPv6Any });
            comboNIC.Items.Add(new NicSelection { DisplayText = "系统默认 (兼容模式)", Address = null });

            try
            {
                foreach (NicAddressInfo nicAddress in NicHelper.GetUsableIPAddresses())
                {
                    comboNIC.Items.Add(new NicSelection
                    {
                        DisplayText = nicAddress.DisplayText,
                        Address = nicAddress.Address
                    });
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("获取网卡列表失败：" + ex.Message, "速度测试",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            if (preserveSelection)
            {
                for (int i = 0; i < comboNIC.Items.Count; i++)
                {
                    NicSelection item = comboNIC.Items[i] as NicSelection;
                    if (item != null && ((previousAddress != null && previousAddress.Equals(item.Address)) ||
                                        (previousAddress == null && item.DisplayText == previousText)))
                    {
                        comboNIC.SelectedIndex = i;
                        return;
                    }
                }
            }

            if (comboNIC.Items.Count > 0)
                comboNIC.SelectedIndex = 0;
        }

        private void EnsureSelectedNICValid()
        {
            NicSelection selection = comboNIC.SelectedItem as NicSelection;
            if (selection == null || selection.Address == null ||
                selection.Address.Equals(IPAddress.Any) || selection.Address.Equals(IPAddress.IPv6Any))
                return;

            if (NicHelper.IsUsableLocalAddress(selection.Address))
                return;

            comboNIC.Text = "0.0.0.0 (Any)";
            RefreshNetworkAdapters(preserveSelection: false);
        }

        private void SaveSettings()
        {
            try
            {
                ISpeedTestNode node = GetSelectedExtensionNode();
                if (node == null && (!ExtensionEnabled || IsDownloadUrl(comboServerIP.Text.Trim(), out _)))
                    IniFileHelper.WritePrivateProfileString(IniSection, "DownloadUrl", comboServerIP.Text.Trim(), IniPath);
                if (ExtensionEnabled)
                    IniFileHelper.WritePrivateProfileString(IniSection, "DeveloperDownloadTarget", node?.Display, IniPath);
                IniFileHelper.WritePrivateProfileString(IniSection, "DownloadThreads",
                    txtThread.Value.ToString(CultureInfo.InvariantCulture), IniPath);
                IniFileHelper.WritePrivateProfileString(IniSection, "DownloadMode",
                    radioFixFile.Checked ? "CompleteFile" :
                    (radioModeFixSize.Checked ? "FixedSize" : "FixedTime"), IniPath);
                IniFileHelper.WritePrivateProfileString(IniSection, "DownloadDuration",
                    txtFixTime.Value.ToString(CultureInfo.InvariantCulture), IniPath);
                IniFileHelper.WritePrivateProfileString(IniSection, "DownloadTotalMb",
                    txtFixSize.Text.Trim(), IniPath);
                IniFileHelper.WritePrivateProfileString(IniSection, "UploadSizeMb", txtUpSize.Text.Trim(), IniPath);
                IniFileHelper.WritePrivateProfileString(IniSection, "UploadNodes",
                    txtUpThread.Value.ToString(CultureInfo.InvariantCulture), IniPath);
                IniFileHelper.WritePrivateProfileString(IniSection, "UploadLoops",
                    txtUpLoop.Value.ToString(CultureInfo.InvariantCulture), IniPath);
                IniFileHelper.WritePrivateProfileString(IniSection, "UploadMode",
                    (_uploadCyclesBeforeFixedServer ?? radioModeFixCycleUpload.Checked) ? "Cycles" : "FixedTime", IniPath);
                IniFileHelper.WritePrivateProfileString(IniSection, "UploadDuration",
                    txtFixTimeUpload.Value.ToString(CultureInfo.InvariantCulture), IniPath);
                IniFileHelper.WritePrivateProfileString(IniSection, "DownloadWriteToDisk",
                    chkWriteToDisk.Checked.ToString(), IniPath);
                IniFileHelper.WritePrivateProfileString(IniSection, "DownloadErrorLog", null, IniPath);
                IniFileHelper.WritePrivateProfileString(IniSection, "UploadExpanded", null, IniPath);
            }
            catch
            {
            }
        }

        private void LoadSettings()
        {
            try
            {
                string value = ReadIniValue("DownloadUrl", string.Empty);
                if (!string.IsNullOrWhiteSpace(value))
                    comboServerIP.Text = value;
                if (ExtensionEnabled)
                    RestoreExtensionSelection(comboServerIP.Text, null, ReadIniValue("DeveloperDownloadTarget", string.Empty));

                SetIntegerTextIfValid(txtThread, ReadIniValue("DownloadThreads", string.Empty), 1, 64);
                SetIntegerTextIfValid(txtFixTime, ReadIniValue("DownloadDuration", string.Empty), 0, 99999);
                SetIntegerTextIfValid(txtFixSize, ReadIniValue("DownloadTotalMb", string.Empty), 1, 9999);
                SetDoubleTextIfValid(txtUpSize, ReadIniValue("UploadSizeMb", string.Empty), 0.1D, 99D);
                SetIntegerTextIfValid(txtUpThread, ReadIniValue("UploadNodes", string.Empty), 0, 32);
                SetIntegerTextIfValid(txtUpLoop, ReadIniValue("UploadLoops", string.Empty), 0, 999);
                SetIntegerTextIfValid(txtFixTimeUpload, ReadIniValue("UploadDuration", string.Empty), 0, 99999);

                string mode = ReadIniValue("DownloadMode", "FixedTime");
                radioFixFile.Checked = mode.Equals("CompleteFile", StringComparison.OrdinalIgnoreCase);
                radioModeFixSize.Checked = mode.Equals("FixedSize", StringComparison.OrdinalIgnoreCase);
                radioModeFixTime.Checked = !radioFixFile.Checked && !radioModeFixSize.Checked;

                string uploadMode = ReadIniValue("UploadMode", "FixedTime");
                bool uploadCycles = uploadMode.Equals("Cycles", StringComparison.OrdinalIgnoreCase);
                if (GetSelectedExtensionNode() != null)
                    _uploadCyclesBeforeFixedServer = uploadCycles;
                else if (uploadCycles)
                    radioModeFixCycleUpload.Checked = true;
                else
                    radioModeFixTimeUpload.Checked = true;

                bool boolValue;
                if (bool.TryParse(ReadIniValue("DownloadWriteToDisk", "False"), out boolValue))
                    chkWriteToDisk.Checked = boolValue;
            }
            catch
            {
            }
        }

        private string ReadIniValue(string key, string defaultValue)
        {
            StringBuilder buffer = new StringBuilder(2048);
            IniFileHelper.GetPrivateProfileString(IniSection, key, defaultValue,
                buffer, buffer.Capacity, IniPath);
            return buffer.ToString();
        }

        private static void SetIntegerTextIfValid(NumericUpDown numericUpDown, string value,
            int minimum, int maximum)
        {
            int number;
            if (int.TryParse(value, out number) && number >= minimum && number <= maximum)
                numericUpDown.Value = number;
        }

        private static void SetIntegerTextIfValid(TextBox textBox, string value,
            int minimum, int maximum)
        {
            int number;
            if (int.TryParse(value, out number) && number >= minimum && number <= maximum)
                textBox.Text = number.ToString(CultureInfo.InvariantCulture);
        }

        private static void SetDoubleTextIfValid(TextBox textBox, string value, double minimum, double maximum)
        {
            double number;
            if ((double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out number) ||
                 double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)) &&
                number >= minimum && number <= maximum)
                textBox.Text = value;
        }

        private string _configurationError;
        private bool LoadConfiguration()
        {
            _configSnapshot = CustomConfigurationUi.ReadRevision(ConfigFileName);


            SpeedTestConfiguration configuration;
            string error;
            _extensionCatalogCts?.Cancel();
            _extensionCatalogRefreshTask = null;
            _extensionProvider = PrivateExtension.Current?.CreateSpeedTestProvider();
            string listFile = _extensionProvider?.NodeListFile;
            _extensionConfigSnapshot = listFile == null ? null : CustomConfigurationUi.ReadRevision(listFile);
            bool configurationValid = TryReadConfiguration(out configuration, out error);
            _configurationLoaded = configurationValid;
            if (!configurationValid)
            {
                _downloadUrls.Clear();
                _uploadUrls.Clear();
                comboServerIP.Items.Clear();
                btnStartDl.Enabled = false;
                btnStartUp.Enabled = false;

                _configurationError = error;
                if (_checkingConfiguration)
                    CustomConfigurationUi.ShowApiError(this, ConfigFileName + "\r\n" + error,
                        OpenConfigurationEditor, OpenWiki);
                return false;
            }

            _configurationError = null;
            CustomConfigurationUi.ClearApiError(this);
            _downloadUrls.Clear();
            _downloadUrls.AddRange(configuration.DownloadUrls);
            _uploadUrls.Clear();
            _uploadUrls.AddRange(configuration.UploadUrls);

            comboServerIP.BeginUpdate();
            try
            {
                comboServerIP.Items.Clear();
                foreach (string url in _downloadUrls)
                    comboServerIP.Items.Add(url);
                AddExtensionChoices();
                if (_downloadUrls.Count > 0)
                    comboServerIP.SelectedIndex = 0;
                else if (HasDownloadChoices())
                    comboServerIP.SelectedItem = comboServerIP.Items.OfType<ISpeedTestNode>().First();
            }
            finally
            {
                comboServerIP.EndUpdate();
            }

            btnStartDl.Enabled = HasDownloadChoices();
            btnStartUp.Enabled = lblTitleUp.Visible && (_uploadUrls.Count > 0 || GetSelectedExtensionNode() != null);
            return true;
        }

        private bool TryReadConfiguration(out SpeedTestConfiguration configuration, out string error)
        {
            configuration = new SpeedTestConfiguration();
            error = null;

            if (!File.Exists(ConfigFilePath))
            {
                error = "程序旁未找到自定义配置文件 " + ConfigFileName;
                return false;
            }

            string[] lines;
            try
            {
                lines = File.ReadAllLines(ConfigFilePath, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                error = "读取配置失败：" + ex.Message;
                return false;
            }

            string currentSection = null;
            HashSet<string> downloadSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> uploadSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _extensionProvider?.LoadConfiguration(lines);

            for (int index = 0; index < lines.Length; index++)
            {
                string line = lines[index].Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";") ||
                    CustomConfigurationUi.IsConfigComment(line))
                    continue;

                if (line.Equals("[Download]", StringComparison.OrdinalIgnoreCase))
                {
                    currentSection = "Download";
                    continue;
                }

                if (line.Equals("[Upload]", StringComparison.OrdinalIgnoreCase))
                {
                    currentSection = "Upload";
                    continue;
                }

                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    // Optional providers handle their own sections. Public URLs remain usable without a provider.
                    currentSection = string.Empty;
                    continue;
                }

                if (currentSection == null)
                {
                    error = "第 " + (index + 1) + " 行不在 [Download] 或 [Upload] 节中";
                    return false;
                }

                if (currentSection.Length == 0) continue;

                Uri uri;
                if (!Uri.TryCreate(line, UriKind.Absolute, out uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    error = "第 " + (index + 1) + " 行不是有效的 HTTP/HTTPS 地址";
                    return false;
                }

                if (currentSection == "Download")
                {
                    if (downloadSet.Add(uri.AbsoluteUri))
                        configuration.DownloadUrls.Add(uri.AbsoluteUri);
                }
                else if (uploadSet.Add(uri.AbsoluteUri))
                {
                    configuration.UploadUrls.Add(uri.AbsoluteUri);
                }
            }

            if (configuration.DownloadUrls.Count == 0 && configuration.UploadUrls.Count == 0 &&
                !ExtensionEnabled)
            {
                error = "配置中没有有效的下载直链或上传节点";
                return false;
            }

            return true;
        }


        private async void btnStartDl_Click(object sender, EventArgs e)
        {
            CheckConfigurationChanged();
            if (_downloadRunning)
            {
                CancelDownload();
                return;
            }

            EnsureSelectedNICValid();

            ISpeedTestNode extensionNode = GetSelectedExtensionNode();
            Uri downloadUri;
            int threadCount;
            int durationSeconds;
            long targetBytes;
            if (!TryGetDownloadSettings(extensionNode, out downloadUri, out threadCount,
                    out durationSeconds, out targetBytes))
                return;

            bool repeatDownloads = radioModeFixTime.Checked || radioModeFixSize.Checked;
            bool writeToDisk = chkWriteToDisk.Checked;
            if (writeToDisk && !EnsureTempDirectory())
                return;

            btnStartDl.Enabled = false;
            IPAddress localAddress;
            try
            {
                AddressFamily? requiredFamily = GetSelectedAddressFamily();
                if (!await EnsureTargetsSupportFamilyAsync(new[] { downloadUri }, requiredFamily,
                        "下载速度测试"))
                    return;
                localAddress = await ResolveLocalAddressForTestAsync(downloadUri);
            }
            finally
            {
                if (!_closing)
                    btnStartDl.Enabled = true;
            }
            if (_closing)
                return;

            _downloadRunning = true;
            _downloadThreadCount = threadCount;
            _downloadCompleted = false;
            _downloadCts = new CancellationTokenSource();
            _downloadConnectionGroup = "NICX-SpeedTest-Download-" + Guid.NewGuid().ToString("N");
            _downloadServicePoints.Clear();
            _downloadWorkerThreads.Clear();
            if (extensionNode == null && durationSeconds > 0)
                _downloadCts.CancelAfter(TimeSpan.FromSeconds(durationSeconds));

            Interlocked.Exchange(ref _downloadBytes, 0);
            _downloadSamples = new SpeedSamples(MinimumDownloadSampleSeconds);
            _downloadWatch = extensionNode == null ? Stopwatch.StartNew() : null;
            ResetResultValues(false);
            label4.Text = FormatLiveSpeed(0, _downloadThreadCount, "--", "已下载", "--");
            ResetFinishTime(lblFinishTimeDl);
            UpdateStatusLabelColors();
            SetDownloadControlsEnabled(false);
            btnStartDl.Enabled = true;
            btnStartDl.Text = "停止";
            speedTimer.Start();

            ConcurrentQueue<string> errors = new ConcurrentQueue<string>();
            string sessionKey = null;
            string connectionGroup = _downloadConnectionGroup;

            try
            {
                if (extensionNode != null)
                {
                    CancellationToken token = _downloadCts.Token;
                    Task<string> session = Task.Run(() => extensionNode.OpenSession(CreateRequest, localAddress,
                        connectionGroup, false, token));
                    _downloadRunTask = session;
                    sessionKey = await session;
                    token.ThrowIfCancellationRequested();
                    _downloadWatch = Stopwatch.StartNew();
                    if (durationSeconds > 0)
                        _downloadCts.CancelAfter(TimeSpan.FromSeconds(durationSeconds));
                }
                List<Task> workers = new List<Task>(threadCount);
                for (int workerIndex = 0; workerIndex < threadCount; workerIndex++)
                {
                    int capturedWorkerIndex = workerIndex;
                    Task workerTask;
                    bool started = TryStartWorkerThread(
                        "NICX 下载测速 " + (capturedWorkerIndex + 1),
                        () => DownloadWorker(capturedWorkerIndex, downloadUri, localAddress,
                            repeatDownloads, targetBytes, writeToDisk, errors,
                            connectionGroup, threadCount, _downloadCts, extensionNode, sessionKey),
                        ex =>
                        {
                            string message = "线程 " + (capturedWorkerIndex + 1) +
                                             " 创建或运行失败：" + GetUsefulExceptionMessage(ex);
                            errors.Enqueue(message);
                        },
                        out workerTask, out Thread workerThread);

                    if (!started)
                    {
                        CancelDownload();
                        break;
                    }

                    workers.Add(workerTask);
                    _downloadWorkerThreads.Add(workerThread);
                }

                _downloadRunTask = Task.WhenAll(workers);
                await _downloadRunTask;
            }
            catch (Exception ex)
            {
                if (!_closing && !IsCancellationException(ex, _downloadCts.Token))
                {
                    errors.Enqueue(ex.Message);
                }
            }
            finally
            {
                if (_downloadCts != null && !_downloadCts.IsCancellationRequested)
                    _downloadCts.Cancel();
                AbortDownloadRequests();
                if (_downloadWatch != null)
                    _downloadWatch.Stop();
                if (extensionNode != null)
                    await extensionNode.ReleaseSessionAsync(CreateRequest, sessionKey, localAddress, connectionGroup, false);
                CloseConnectionGroup(false, connectionGroup);
                _downloadConnectionGroup = null;
                WaitForWorkerThreads(_downloadWorkerThreads, 2000);
                _downloadWorkerThreads.Clear();
                _downloadRunning = false;
                if (!_closing)
                    FinishDownloadUi(extensionNode != null && !errors.IsEmpty &&
                        Interlocked.Read(ref _downloadBytes) == 0);
                CleanupTestFiles();
                if (!_uploadRunning)
                    speedTimer.Stop();
                if (_downloadCts != null)
                {
                    _downloadCts.Dispose();
                    _downloadCts = null;
                }
                _downloadRunTask = null;
                if (!_closing)
                    UpdateSharedControlsEnabled();
            }

            if (!_closing && !errors.IsEmpty)
            {
                string[] errorItems = errors.Distinct().Take(8).ToArray();
                string details = string.Join("\r\n\r\n", errorItems);
                int hiddenCount = errors.Count - errorItems.Length;
                if (hiddenCount > 0)
                    details += "\r\n\r\n另有 " + hiddenCount + " 条重复或额外错误。";

                MessageBox.Show("下载测速发生异常：\r\n\r\n" + details,
                    "下载速度测试", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static bool IsDownloadUrl(string text, out Uri uri)
        {
            return Uri.TryCreate(text, UriKind.Absolute, out uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        private bool TryGetDownloadSettings(ISpeedTestNode extensionNode, out Uri downloadUri, out int threadCount,
            out int durationSeconds, out long targetBytes)
        {
            downloadUri = null;
            threadCount = 0;
            durationSeconds = 0;
            targetBytes = 0;

            string urlText = comboServerIP.Text.Trim();
            if (extensionNode != null)
                downloadUri = extensionNode.DownloadUri;
            else if (!IsDownloadUrl(urlText, out downloadUri))
            {
                MessageBox.Show("请选择或输入有效的 HTTP/HTTPS 下载直链", "下载速度测试",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            threadCount = Decimal.ToInt32(txtThread.Value);

            if (radioModeFixTime.Checked)
                durationSeconds = Decimal.ToInt32(txtFixTime.Value);

            if (radioModeFixSize.Checked)
            {
                int targetMegabytes;
                if (!int.TryParse(txtFixSize.Text.Trim(), out targetMegabytes) ||
                    targetMegabytes < 1 || targetMegabytes > 9999)
                {
                    MessageBox.Show("下载总量请输入 1 到 9999 MB 之间的整数。", "下载速度测试",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                targetBytes = targetMegabytes * 1024L * 1024L;
            }

            return true;
        }

        private void DownloadWorker(int workerIndex, Uri uri, IPAddress localAddress,
            bool repeatDownloads, long targetBytes, bool writeToDisk,
            ConcurrentQueue<string> errors, string connectionGroup, int connectionLimit,
            CancellationTokenSource cancellationSource, ISpeedTestNode extensionNode, string sessionKey)
        {
            CancellationToken token = cancellationSource.Token;
            string tempFile = writeToDisk ? Path.Combine(_tempDirectory,
                "download_" + workerIndex + "_" + Guid.NewGuid().ToString("N") + ".tmp") : null;
            int completedDownloads = 0;
            byte[] buffer = new byte[131072];

            try
            {
                while (!token.IsCancellationRequested && (repeatDownloads || completedDownloads == 0))
                {
                    try
                    {
                        Uri target = extensionNode == null ? uri : extensionNode.GetDownloadUri(sessionKey);
                        DownloadOnce(target, localAddress, tempFile, buffer, connectionGroup,
                            connectionLimit, targetBytes, cancellationSource, extensionNode);
                        completedDownloads++;
                    }
                    catch (Exception ex)
                    {
                        if (token.IsCancellationRequested || IsCancellationException(ex, token))
                            break;

                        string phase = extensionNode == null ? "" : "下载传输失败，";
                        string message = phase + "线程 " + (workerIndex + 1) + "：" + GetUsefulExceptionMessage(ex);
                        errors.Enqueue(message);
                        WebException webException = ex as WebException;
                        if (webException != null && webException.Response != null)
                            webException.Response.Dispose();
                        break;
                    }
                }
            }
            finally
            {
                TryDeleteFile(tempFile);
            }
        }

        private void DownloadOnce(Uri originalUri, IPAddress localAddress, string tempFile,
            byte[] buffer,
            string connectionGroup, int connectionLimit, long targetBytes,
            CancellationTokenSource cancellationSource, ISpeedTestNode extensionNode)
        {
            CancellationToken token = cancellationSource.Token;
            Uri currentUri = originalUri;
            for (int redirectCount = 0; redirectCount <= 10; redirectCount++)
            {
                HttpWebRequest request = null;
                HttpWebResponse response = null;
                CancellationTokenRegistration cancellationRegistration = default(CancellationTokenRegistration);
                try
                {
                    token.ThrowIfCancellationRequested();
                    request = CreateRequest(currentUri, "GET", localAddress,
                        connectionGroup, connectionLimit, false, token);
                    if (extensionNode == null)
                        request.CachePolicy = new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
                    else
                        extensionNode.PrepareDownload(request);
                    RegisterActiveRequest(request, false);
                    cancellationRegistration = token.Register(() => AbortRequest(request));
                    response = (HttpWebResponse)request.GetResponse();
                    extensionNode?.ValidateDownload(response);

                    if (IsRedirectStatus(response.StatusCode))
                    {
                        string location = response.Headers[HttpResponseHeader.Location];
                        if (string.IsNullOrWhiteSpace(location))
                            throw new WebException("下载服务器返回重定向，但未提供 Location 地址");
                        currentUri = new Uri(currentUri, location);
                        continue;
                    }

                    long receivedBytes = 0;
                    using (Stream input = response.GetResponseStream())
                    using (Stream output = tempFile == null ? Stream.Null :
                               new FileStream(tempFile, FileMode.Create, FileAccess.Write,
                                   FileShare.Read, 131072, FileOptions.SequentialScan))
                    {
                        while (!token.IsCancellationRequested)
                        {
                            int count = input.Read(buffer, 0, buffer.Length);
                            if (count <= 0)
                                break;

                            receivedBytes += count;
                            long downloadedBytes = Interlocked.Add(ref _downloadBytes, count);
                            output.Write(buffer, 0, count);

                            if (targetBytes > 0 &&
                                downloadedBytes >= targetBytes)
                            {
                                cancellationSource.Cancel();
                                return;
                            }
                        }
                    }
                    if (!token.IsCancellationRequested && receivedBytes == 0)
                        throw new InvalidDataException("下载地址返回空内容，已停止当前线程，避免反复请求空文件。");
                    return;
                }
                finally
                {
                    if (response != null)
                        response.Dispose();
                    cancellationRegistration.Dispose();
                    UnregisterActiveRequest(request, false);
                }
            }

            throw new WebException("下载地址重定向次数超过 10 次。");
        }

        private static bool IsRedirectStatus(HttpStatusCode statusCode)
        {
            int status = (int)statusCode;
            return status == 301 || status == 302 || status == 303 || status == 307 || status == 308;
        }

        private async void btnStartUp_Click(object sender, EventArgs e)
        {
            CheckConfigurationChanged();
            if (_uploadPreparing)
                return;
            if (_uploadRunning)
            {
                CancelUpload();
                return;
            }

            EnsureSelectedNICValid();

            ISpeedTestNode extensionNode = GetSelectedExtensionNode();
            long payloadSize;
            int nodeCount;
            int loopCount;
            int durationSeconds;
            if (!TryGetUploadSettings(extensionNode != null, out payloadSize, out nodeCount, out loopCount, out durationSeconds))
                return;

            List<string> selectedEndpoints = extensionNode == null ? PickRandomEndpoints(nodeCount) : null;
            if (extensionNode == null && selectedEndpoints.Count == 0)
            {
                MessageBox.Show("配置中没有可用的上传节点", "上传速度测试",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            int threadCount = extensionNode == null ? selectedEndpoints.Count : Math.Max(1, nodeCount);
            _uploadPreparing = true;
            btnStartUp.Enabled = false;
            IPAddress localAddress;
            try
            {
                Uri uploadUri = extensionNode == null ? new Uri(selectedEndpoints[0]) :
                    extensionNode.UploadUri;
                if (extensionNode != null && !await EnsureTargetsSupportFamilyAsync(new[] { uploadUri },
                        GetSelectedAddressFamily(), "上传速度测试"))
                    return;
                localAddress = await ResolveLocalAddressForTestAsync(uploadUri);
            }
            finally
            {
                _uploadPreparing = false;
                if (!_closing)
                    SetUploadControlsEnabled(true);
            }
            if (_closing)
                return;

            _uploadRunning = true;
            _uploadThreadCount = extensionNode == null && nodeCount > 0 ? nodeCount : threadCount;
            _uploadCompleted = false;
            _uploadCts = new CancellationTokenSource();
            _uploadConnectionGroup = "NICX-SpeedTest-Upload-" + Guid.NewGuid().ToString("N");
            _uploadServicePoints.Clear();
            _uploadWorkerThreads.Clear();
            Interlocked.Exchange(ref _uploadBytes, 0);
            _uploadSamples = new SpeedSamples(MinimumUploadSampleSeconds);
            _uploadWatch = extensionNode == null ? Stopwatch.StartNew() : null;
            txtLogUp.Clear();
            ResetResultValues(true);
            label9.Text = FormatLiveSpeed(0, _uploadThreadCount, "--", "已上传", "--");
            ResetFinishTime(lblFinishTimeUp);
            UpdateStatusLabelColors();
            SetUploadControlsEnabled(false);
            btnStartUp.Enabled = true;
            btnStartUp.Text = "停止";
            speedTimer.Start();

            string sessionKey = null;
            string connectionGroup = _uploadConnectionGroup;
            int failedWorkers = 0;
            bool uploadFailed = false;
            try
            {
                if (extensionNode != null)
                {
                    CancellationToken token = _uploadCts.Token;
                    Task<string> session = Task.Run(() => extensionNode.OpenSession(CreateRequest, localAddress,
                        connectionGroup, true, token));
                    _uploadRunTask = session;
                    sessionKey = await session;
                    token.ThrowIfCancellationRequested();
                    _uploadWatch = Stopwatch.StartNew();
                }
                if (durationSeconds > 0)
                    _uploadCts.CancelAfter(TimeSpan.FromSeconds(durationSeconds));
                // 线程数保持用户设置；配置中未被首轮选中的节点作为故障替补。
                var nodePool = extensionNode == null
                    ? new UploadNodePool(selectedEndpoints.Concat(PickRandomEndpoints(int.MaxValue))) : null;
                CancellationToken workerToken = _uploadCts.Token;
                List<Task> workers = new List<Task>(threadCount);
                for (int workerIndex = 0; workerIndex < threadCount; workerIndex++)
                {
                    int capturedWorkerIndex = workerIndex;
                    Task workerTask;
                    bool started = TryStartWorkerThread(
                        "NICX 上传测速 " + (capturedWorkerIndex + 1),
                        () =>
                        {
                            if (extensionNode == null)
                                UploadWorker(nodePool, payloadSize, loopCount, localAddress,
                                    connectionGroup, threadCount, workerToken);
                            else
                                extensionNode.Upload(sessionKey, loopCount, localAddress,
                                    count => Interlocked.Add(ref _uploadBytes, count), workerToken);
                        },
                        ex =>
                        {
                            if (extensionNode == null || !workerToken.IsCancellationRequested)
                            {
                                Interlocked.Increment(ref failedWorkers);
                                AppendUploadLog("节点线程 " + (capturedWorkerIndex + 1) +
                                    " 创建或运行失败：" + GetUsefulExceptionMessage(ex));
                            }
                        },
                        out workerTask, out Thread workerThread);

                    if (!started)
                    {
                        uploadFailed = true;
                        CancelUpload();
                        break;
                    }

                    workers.Add(workerTask);
                    _uploadWorkerThreads.Add(workerThread);
                }

                _uploadRunTask = Task.WhenAll(workers);
                await _uploadRunTask;
                if (extensionNode != null)
                {
                    uploadFailed |= failedWorkers == threadCount || Interlocked.Read(ref _uploadBytes) == 0;
                    if (uploadFailed && failedWorkers == 0 && !_closing)
                        AppendUploadLog("上传未传输有效数据。");
                }
            }
            catch (Exception ex)
            {
                if (!_closing && !IsCancellationException(ex, _uploadCts.Token))
                {
                    uploadFailed = true;
                    AppendUploadLog("上传任务异常：" + GetUsefulExceptionMessage(ex));
                }
            }
            finally
            {
                if (_uploadCts != null && !_uploadCts.IsCancellationRequested)
                    _uploadCts.Cancel();
                AbortUploadRequests();
                if (_uploadWatch != null)
                    _uploadWatch.Stop();
                if (extensionNode != null)
                    await extensionNode.ReleaseSessionAsync(CreateRequest, sessionKey, localAddress, connectionGroup, true);
                CloseConnectionGroup(true, connectionGroup);
                _uploadConnectionGroup = null;
                WaitForWorkerThreads(_uploadWorkerThreads, 2000);
                _uploadWorkerThreads.Clear();
                _uploadRunning = false;
                if (!_closing)
                    FinishUploadUi(extensionNode != null && uploadFailed);
                if (!_downloadRunning)
                    speedTimer.Stop();
                if (_uploadCts != null)
                {
                    _uploadCts.Dispose();
                    _uploadCts = null;
                }
                _uploadRunTask = null;
                if (!_closing)
                    UpdateSharedControlsEnabled();
            }
        }

        private bool TryGetUploadSettings(bool fixedPayload, out long payloadSize, out int nodeCount,
            out int loopCount, out int durationSeconds)
        {
            payloadSize = 0;
            nodeCount = Decimal.ToInt32(txtUpThread.Value);
            bool fixedTime = fixedPayload || radioModeFixTimeUpload.Checked;
            loopCount = fixedTime ? 0 : Decimal.ToInt32(txtUpLoop.Value);
            durationSeconds = fixedTime ? Decimal.ToInt32(txtFixTimeUpload.Value) : 0;
            if (fixedPayload)
                return true;

            double sizeMb;
            if ((!double.TryParse(txtUpSize.Text.Trim(), NumberStyles.Float,
                     CultureInfo.CurrentCulture, out sizeMb) &&
                 !double.TryParse(txtUpSize.Text.Trim(), NumberStyles.Float,
                     CultureInfo.InvariantCulture, out sizeMb)) ||
                double.IsNaN(sizeMb) || double.IsInfinity(sizeMb) || sizeMb < 0.1D || sizeMb > 99D)
            {
                MessageBox.Show("上传文件大小请输入 0.1 到 99 MB 之间的数值。",
                    "上传速度测试", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            payloadSize = Math.Max(1024L,
                (long)Math.Round(sizeMb * 1024D * 1024D));
            return true;
        }

        private List<string> PickRandomEndpoints(int count)
        {
            List<string> candidates = new List<string>(_uploadUrls);
            int requestedCount = count == 0 ? 32 : count;
            int takeCount = Math.Min(requestedCount, candidates.Count);

            for (int i = 0; i < takeCount; i++)
            {
                int swapIndex = _random.Next(i, candidates.Count);
                string temp = candidates[i];
                candidates[i] = candidates[swapIndex];
                candidates[swapIndex] = temp;
            }

            return candidates.Take(takeCount).ToList();
        }

        private void UploadWorker(UploadNodePool nodePool, long payloadSize, int loopCount,
            IPAddress localAddress, string connectionGroup, int connectionLimit,
            CancellationToken token)
        {
            string endpoint = null;
            byte[] buffer = new byte[65536];
            // 少线程时允许上一轮等待响应和下一轮发送重叠，每个节点最多保留两个请求。
            int pipelineDepth = connectionLimit <= 4 ? 2 : 1;
            var pending = new Queue<Task>(pipelineDepth);
            using (RandomNumberGenerator random = RandomNumberGenerator.Create())
                random.GetBytes(buffer);

            try
            {
                long completedLoops = 0;
                while (!token.IsCancellationRequested &&
                       (loopCount == 0 || completedLoops < loopCount))
                {
                    if (endpoint != null && pending.Count == 0 && nodePool.IsFailed(endpoint))
                    {
                        nodePool.Release(endpoint, false);
                        endpoint = null;
                    }
                    if (endpoint == null)
                        endpoint = nodePool.Acquire();
                    if (endpoint == null)
                    {
                        AppendUploadLog("所有上传节点均已失败，停止当前线程；可更新节点配置后重试。");
                        return;
                    }

                    Uri uri = new Uri(endpoint);
                    try
                    {
                        while (pending.Count < pipelineDepth &&
                               (loopCount == 0 || completedLoops + pending.Count < loopCount) &&
                               (pending.Count == 0 || (!pending.Peek().IsCompleted && !nodePool.IsFailed(endpoint))))
                        {
                            pending.Enqueue(UploadOnceAsync(uri, payloadSize, buffer, localAddress,
                                connectionGroup, connectionLimit * pipelineDepth, token));
                        }
                        pending.Dequeue().GetAwaiter().GetResult();
                        token.ThrowIfCancellationRequested();
                        completedLoops++;
                    }
                    catch (Exception ex)
                    {
                        if (token.IsCancellationRequested)
                            break;

                        // 换节点前结算已经发出的请求，成功的循环只计一次。
                        while (pending.Count > 0)
                        {
                            try
                            {
                                pending.Dequeue().GetAwaiter().GetResult();
                                completedLoops++;
                            }
                            catch (Exception pendingError) { Debug.WriteLine(pendingError.Message); }
                        }
                        if (token.IsCancellationRequested)
                            break;
                        nodePool.Release(endpoint, true);
                        endpoint = null;
                        AppendUploadLog("节点 " + GetEndpointDisplay(uri) + "：" +
                            GetUsefulExceptionMessage(ex) + "；本次跳过该节点并尝试替补。");
                    }
                }
            }
            finally
            {
                if (pending.Count > 0)
                {
                    try { Task.WhenAll(pending).GetAwaiter().GetResult(); }
                    catch (Exception ex) { Debug.WriteLine(ex.Message); }
                }
                if (endpoint != null)
                    nodePool.Release(endpoint, false);
            }
        }

        private async Task UploadOnceAsync(Uri originalUri, long payloadSize, byte[] buffer,
            IPAddress localAddress, string connectionGroup, int connectionLimit,
            CancellationToken token)
        {
            Uri currentUri = originalUri;
            string method = "POST";

            for (int redirectCount = 0; redirectCount <= 10; redirectCount++)
            {
                HttpWebRequest request = null;
                HttpWebResponse response = null;
                CancellationTokenRegistration cancellationRegistration = default(CancellationTokenRegistration);
                System.Threading.Timer idleTimer = null;
                long lastProgress = Stopwatch.GetTimestamp();
                int idleTimedOut = 0;
                // 0：建立连接；1：发送数据；2：等待响应。
                int requestStage = 0;
                try
                {
                    token.ThrowIfCancellationRequested();
                    request = CreateRequest(currentUri, method, localAddress,
                        connectionGroup, connectionLimit, true, token);
                    if (method == "POST")
                    {
                        request.ContentType = "application/octet-stream";
                        request.ContentLength = payloadSize;
                        request.AllowWriteStreamBuffering = false;
                        request.SendChunked = false;
                        request.ServicePoint.Expect100Continue = false;
                    }

                    RegisterActiveRequest(request, true);
                    cancellationRegistration = token.Register(() => AbortRequest(request));
                    Interlocked.Exchange(ref lastProgress, Stopwatch.GetTimestamp());
                    idleTimer = new System.Threading.Timer(state =>
                    {
                        double idleMilliseconds = (Stopwatch.GetTimestamp() -
                            Interlocked.Read(ref lastProgress)) * 1000D / Stopwatch.Frequency;
                        int stage = Volatile.Read(ref requestStage);
                        int timeout = GetUploadStageTimeout(stage);
                        if (idleMilliseconds >= timeout &&
                            Interlocked.CompareExchange(ref idleTimedOut, stage + 1, 0) == 0)
                            AbortRequest(request);
                    }, null, 250, 250);

                    if (method == "POST")
                    {
                        Stream requestStream = request.GetRequestStream();
                        Interlocked.Exchange(ref lastProgress, Stopwatch.GetTimestamp());
                        Volatile.Write(ref requestStage, 1);
                        using (requestStream)
                        {
                            long remaining = payloadSize;
                            while (remaining > 0 && !token.IsCancellationRequested)
                            {
                                int count = (int)Math.Min(buffer.Length, remaining);
                                requestStream.Write(buffer, 0, count);
                                Interlocked.Exchange(ref lastProgress, Stopwatch.GetTimestamp());
                                Interlocked.Add(ref _uploadBytes, count);
                                remaining -= count;
                            }
                        }
                    }

                    if (token.IsCancellationRequested)
                        return;

                    Interlocked.Exchange(ref lastProgress, Stopwatch.GetTimestamp());
                    Volatile.Write(ref requestStage, 2);
                    try
                    {
                        response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false);
                    }
                    catch (WebException ex)
                    {
                        response = ex.Response as HttpWebResponse;
                        if (response == null)
                            throw;
                    }

                    // 与浏览器 fetch 一致处理重定向，同时确保每个新连接继续使用所选地址族和网卡。
                    if (IsRedirectStatus(response.StatusCode))
                    {
                        string location = response.Headers[HttpResponseHeader.Location];
                        if (string.IsNullOrWhiteSpace(location))
                            throw new WebException("上传节点返回重定向，但未提供 Location 地址");

                        int status = (int)response.StatusCode;
                        if (status == 301 || status == 302 || status == 303)
                            method = "GET";
                        currentUri = new Uri(currentUri, location);
                        continue;
                    }

                    if ((int)response.StatusCode >= 400)
                        throw new WebException("上传节点返回 HTTP " + (int)response.StatusCode);
                    return;
                }
                catch (Exception ex)
                {
                    AbortRequest(request);
                    int timeoutStage = Volatile.Read(ref idleTimedOut) - 1;
                    if (!token.IsCancellationRequested && timeoutStage >= 0)
                    {
                        string phase = timeoutStage == 0 ? "建立连接" :
                            (timeoutStage == 1 ? "上传数据" : "等待响应");
                        throw new TimeoutException(phase + "连续" +
                            (GetUploadStageTimeout(timeoutStage) / 1000) + "秒没有进展", ex);
                    }
                    throw;
                }
                finally
                {
                    if (idleTimer != null)
                        idleTimer.Dispose();
                    if (response != null)
                        response.Dispose();
                    cancellationRegistration.Dispose();
                    UnregisterActiveRequest(request, true);
                }
            }

            throw new WebException("上传节点重定向次数超过 10 次");
        }

        private static int GetUploadStageTimeout(int stage)
        {
            return stage == 0 ? UploadConnectionTimeoutMilliseconds :
                (stage == 1 ? UploadIdleTimeoutMilliseconds : UploadResponseTimeoutMilliseconds);
        }

        private HttpWebRequest CreateRequest(Uri uri, string method, IPAddress localAddress,
            string connectionGroup, int connectionLimit, bool uploadRequest, CancellationToken token)
        {
            string originalHostHeader;
            AddressFamily? requiredFamily = localAddress == null
                ? (AddressFamily?)null
                : localAddress.AddressFamily;
            Uri requestUri = GetRequestUriForFamily(uri, requiredFamily, out originalHostHeader, token);
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(requestUri);
            request.Method = method;
            if (!string.IsNullOrEmpty(originalHostHeader))
                request.Host = originalHostHeader;
            // 手动处理下载重定向，确保跳转后的连接也继续绑定所选 IPv4。
            request.AllowAutoRedirect = false;
            request.AutomaticDecompression = DecompressionMethods.None;
            request.Headers[HttpRequestHeader.AcceptEncoding] = "identity";
            request.KeepAlive = true;
            request.Timeout = uploadRequest
                ? UploadRequestTimeoutMilliseconds
                : RequestTimeoutMilliseconds;
            request.ReadWriteTimeout = uploadRequest
                ? UploadRequestTimeoutMilliseconds
                : RequestTimeoutMilliseconds;
            request.ConnectionGroupName = connectionGroup;
            // 测速直连目标，避免系统代理改变协议族或绕过所选网卡。
            request.Proxy = null;

            ServicePoint servicePoint = request.ServicePoint;
            if (servicePoint.ConnectionLimit < connectionLimit)
                servicePoint.ConnectionLimit = connectionLimit;
            if (uploadRequest)
                _uploadServicePoints.TryAdd(servicePoint, 0);
            else
                _downloadServicePoints.TryAdd(servicePoint, 0);

            // 兼容模式不指定本地端点；出口与协议族均交给系统选择。
            if (localAddress != null)
            {
                servicePoint.BindIPEndPointDelegate = delegate (ServicePoint currentServicePoint,
                    IPEndPoint remoteEndPoint, int retryCount)
                {
                    // 防止地址族不匹配或绑定失败时返回同一端点形成高速重试循环。
                    if (remoteEndPoint.AddressFamily != localAddress.AddressFamily || retryCount > 0)
                        return null;

                    // Any 只限定地址族；明确地址则保证每条连接都从所选网卡发出。
                    return new IPEndPoint(localAddress, 0);
                };
            }

            return request;
        }

        private Uri GetRequestUriForFamily(Uri originalUri, AddressFamily? requiredFamily,
            out string originalHostHeader, CancellationToken token)
        {
            originalHostHeader = null;

            IPAddress literalAddress;
            if (IPAddress.TryParse(originalUri.DnsSafeHost, out literalAddress))
            {
                if (requiredFamily.HasValue && literalAddress.AddressFamily != requiredFamily.Value)
                    throw new WebException("测速节点不支持所选的 " +
                                           GetAddressFamilyName(requiredFamily.Value));
                return originalUri;
            }

            if (!requiredFamily.HasValue)
            {
                // 兼容模式也先进行有等待上限的 DNS 查询；请求仍保留域名，
                // 不强制指定地址族或本地网卡，由系统选择连接目标和出口。
                ResolveHostAddresses(originalUri.DnsSafeHost, token);
                return originalUri;
            }

            IPAddress resolvedAddress = ResolveHostAddress(originalUri.DnsSafeHost,
                requiredFamily.Value, token);
            if (resolvedAddress == null)
                throw new WebException("测速节点不支持所选的 " +
                                       GetAddressFamilyName(requiredFamily.Value) + "：" +
                                       originalUri.DnsSafeHost);

            originalHostHeader = originalUri.IsDefaultPort
                ? originalUri.Host
                : originalUri.Authority;
            UriBuilder builder = new UriBuilder(originalUri)
            {
                Host = resolvedAddress.ToString()
            };
            return builder.Uri;
        }

        private IPAddress ResolveHostAddress(string host, AddressFamily family,
            CancellationToken token = default(CancellationToken))
        {
            return ResolveHostAddresses(host, token)
                .FirstOrDefault(address => address.AddressFamily == family);
        }

        private IPAddress[] ResolveHostAddresses(string host, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Lazy<Task<IPAddress[]>> resolution = _addressCache.GetOrAdd(host,
                key => new Lazy<Task<IPAddress[]>>(() =>
                {
                    Task<IPAddress[]> lookup = Dns.GetHostAddressesAsync(key);
                    // DNS 无法在系统层面取消，超时返回后仍需观察后台查询的异常。
                    lookup.ContinueWith(task => { var ignored = task.Exception; },
                        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted |
                        TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    return lookup;
                },
                    LazyThreadSafetyMode.ExecutionAndPublication));
            Task<IPAddress[]> addressesTask = resolution.Value;
            if (!addressesTask.IsCompleted)
            {
                using (CancellationTokenSource waitCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    Task timeout = Task.Delay(DnsTimeoutMilliseconds, waitCts.Token);
                    Task completed = Task.WhenAny(addressesTask, timeout).GetAwaiter().GetResult();
                    waitCts.Cancel();
                    token.ThrowIfCancellationRequested();
                    if (completed != addressesTask)
                        throw new TimeoutException("解析测速节点域名超过" +
                            (DnsTimeoutMilliseconds / 1000) + "秒：" + host);
                }
            }

            try
            {
                return addressesTask.GetAwaiter().GetResult();
            }
            catch
            {
                // 失败的 DNS 结果不在窗口整个生命周期内永久缓存。
                Lazy<Task<IPAddress[]>> ignored;
                _addressCache.TryRemove(host, out ignored);
                throw;
            }
        }

        private IPAddress GetSelectedLocalAddress()
        {
            NicSelection selection = comboNIC.SelectedItem as NicSelection;
            return selection == null ? null : selection.Address;
        }

        private AddressFamily? GetSelectedAddressFamily()
        {
            IPAddress selectedAddress = GetSelectedLocalAddress();
            return selectedAddress == null
                ? (AddressFamily?)null
                : selectedAddress.AddressFamily;
        }

        private async Task<bool> EnsureTargetsSupportFamilyAsync(IEnumerable<Uri> targets,
            AddressFamily? requiredFamily, string messageTitle)
        {
            if (!requiredFamily.HasValue)
                return true;

            try
            {
                Uri unsupportedTarget = await Task.Run(() => targets.FirstOrDefault(target =>
                {
                    IPAddress literalAddress;
                    if (IPAddress.TryParse(target.DnsSafeHost, out literalAddress))
                        return literalAddress.AddressFamily != requiredFamily.Value;

                    return ResolveHostAddress(target.DnsSafeHost, requiredFamily.Value) == null;
                }));

                if (unsupportedTarget == null)
                    return true;

                MessageBox.Show("测速节点不支持所选的 " +
                                GetAddressFamilyName(requiredFamily.Value) + "：\r\n" +
                                unsupportedTarget.Host,
                    messageTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            catch (Exception ex)
            {
                MessageBox.Show("检查测速节点的 " + GetAddressFamilyName(requiredFamily.Value) +
                                " 支持情况失败：\r\n" + GetUsefulExceptionMessage(ex),
                    messageTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        private static string GetAddressFamilyName(AddressFamily family)
        {
            return family == AddressFamily.InterNetworkV6 ? "IPv6" : "IPv4";
        }

        private async Task<IPAddress> ResolveLocalAddressForTestAsync(Uri targetUri)
        {
            IPAddress selectedAddress = GetSelectedLocalAddress();

            // “系统默认（兼容模式）”不指定具体网卡或协议族。
            if (selectedAddress == null)
                return null;

            // 选择了明确地址时，后续每个 HTTP 请求都强制绑定该地址及协议族。
            bool isAnyAddress = selectedAddress.Equals(IPAddress.Any) ||
                                selectedAddress.Equals(IPAddress.IPv6Any);
            if (!isAnyAddress)
                return selectedAddress;

            AddressFamily family = selectedAddress.AddressFamily;
            IPAddress detectedAddress = await Task.Run(() =>
                GetLocalAddressForTarget(targetUri, family));
            if (detectedAddress == null || IPAddress.IsLoopback(detectedAddress))
                return selectedAddress;

            SelectDetectedLocalAddress(detectedAddress);
            return detectedAddress;
        }

        private IPAddress GetLocalAddressForTarget(Uri targetUri, AddressFamily family)
        {
            try
            {
                IPAddress targetAddress;
                if (!IPAddress.TryParse(targetUri.DnsSafeHost, out targetAddress) ||
                    targetAddress.AddressFamily != family)
                {
                    targetAddress = ResolveHostAddress(targetUri.DnsSafeHost, family);
                }

                if (targetAddress == null)
                    return null;

                // UDP Connect 只查询对应协议族的系统路由，不发送测试数据。
                using (Socket socket = new Socket(family,
                           SocketType.Dgram, ProtocolType.Udp))
                {
                    socket.Connect(targetAddress, targetUri.Port > 0 ? targetUri.Port : 65530);
                    IPEndPoint localEndPoint = socket.LocalEndPoint as IPEndPoint;
                    return localEndPoint == null ? null : localEndPoint.Address;
                }
            }
            catch
            {
                return null;
            }
        }

        private void SelectDetectedLocalAddress(IPAddress detectedAddress)
        {
            for (int i = 2; i < comboNIC.Items.Count; i++)
            {
                NicSelection selection = comboNIC.Items[i] as NicSelection;
                if (selection != null && detectedAddress.Equals(selection.Address))
                {
                    comboNIC.SelectedIndex = i;
                    return;
                }
            }

            comboNIC.Items.Insert(2, new NicSelection
            {
                DisplayText = detectedAddress.ToString(),
                Address = detectedAddress
            });
            comboNIC.SelectedIndex = 2;
        }

        private static bool TryStartWorkerThread(string name, Action worker,
            Action<Exception> failureHandler, out Task completionTask, out Thread workerThread)
        {
            TaskCompletionSource<object> completion = new TaskCompletionSource<object>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            completionTask = completion.Task;
            workerThread = null;

            try
            {
                Thread thread = new Thread(() =>
                {
                    try
                    {
                        worker();
                    }
                    catch (Exception ex)
                    {
                        failureHandler(ex);
                    }
                    finally
                    {
                        completion.TrySetResult(null);
                    }
                })
                {
                    IsBackground = true,
                    Name = name
                };
                thread.Start();
                workerThread = thread;
                return true;
            }
            catch (Exception ex)
            {
                failureHandler(ex);
                completion.TrySetResult(null);
                return false;
            }
        }

        private static void WaitForWorkerThreads(IEnumerable<Thread> workerThreads,
            int totalTimeoutMilliseconds)
        {
            Thread[] threads = workerThreads.Where(thread => thread != null).ToArray();
            Stopwatch waitWatch = Stopwatch.StartNew();
            foreach (Thread thread in threads)
            {
                if (thread == Thread.CurrentThread || !thread.IsAlive)
                    continue;

                int remaining = totalTimeoutMilliseconds - (int)waitWatch.ElapsedMilliseconds;
                if (remaining <= 0)
                    break;

                try { thread.Join(remaining); }
                catch (ThreadStateException) { }
            }
        }

        private void RegisterActiveRequest(HttpWebRequest request, bool uploadRequest)
        {
            if (request == null)
                return;
            lock (_activeRequestLock)
            {
                if (uploadRequest)
                    _activeUploadRequests.Add(request);
                else
                    _activeDownloadRequests.Add(request);
            }
        }

        private void UnregisterActiveRequest(HttpWebRequest request, bool uploadRequest)
        {
            if (request == null)
                return;
            lock (_activeRequestLock)
            {
                if (uploadRequest)
                    _activeUploadRequests.Remove(request);
                else
                    _activeDownloadRequests.Remove(request);
            }
        }

        private static void AbortRequest(HttpWebRequest request)
        {
            if (request == null)
                return;
            try { request.Abort(); } catch { }
        }

        private void AbortDownloadRequests()
        {
            HttpWebRequest[] requests;
            lock (_activeRequestLock)
                requests = _activeDownloadRequests.ToArray();
            foreach (HttpWebRequest request in requests)
                AbortRequest(request);
        }

        private void AbortUploadRequests()
        {
            HttpWebRequest[] requests;
            lock (_activeRequestLock)
                requests = _activeUploadRequests.ToArray();
            foreach (HttpWebRequest request in requests)
                AbortRequest(request);
        }

        private void AbortAllRequests()
        {
            AbortDownloadRequests();
            AbortUploadRequests();
        }

        private void CloseConnectionGroup(bool uploadRequest, string connectionGroup)
        {
            if (string.IsNullOrEmpty(connectionGroup))
                return;

            ConcurrentDictionary<ServicePoint, byte> servicePoints = uploadRequest
                ? _uploadServicePoints
                : _downloadServicePoints;
            foreach (ServicePoint servicePoint in servicePoints.Keys)
            {
                try { servicePoint.CloseConnectionGroup(connectionGroup); }
                catch { }
            }
            servicePoints.Clear();
        }

        private void CancelDownload()
        {
            if (_downloadCts != null && !_downloadCts.IsCancellationRequested)
                _downloadCts.Cancel();
            AbortDownloadRequests();
            btnStartDl.Enabled = false;
            btnStartDl.Text = "停止中";
        }

        private void CancelUpload()
        {
            if (_uploadCts != null && !_uploadCts.IsCancellationRequested)
                _uploadCts.Cancel();
            AbortUploadRequests();
            btnStartUp.Enabled = false;
            btnStartUp.Text = "停止中";
        }

        private void SpeedTimer_Tick(object sender, EventArgs e)
        {
            _refreshSpeedStatistics = !_refreshSpeedStatistics;
            if (_downloadRunning && _downloadWatch != null && _downloadWatch.IsRunning)
            {
                long bytes = Interlocked.Read(ref _downloadBytes);
                double elapsed = _downloadWatch.Elapsed.TotalSeconds;
                double speed = _downloadSamples.Sample(bytes, elapsed);
                double average = elapsed > 0 ? bytes / elapsed : 0;
                label4.Text = FormatLiveSpeed(_downloadWorkerThreads.Count(thread => thread.IsAlive),
                    _downloadThreadCount, FormatSpeed(speed), "已下载", FormatBytes(bytes));
                if (_refreshSpeedStatistics)
                    SetResultValues(false, average, _downloadSamples.HighTenPercentAverage);
            }

            if (_uploadRunning && _uploadWatch != null && _uploadWatch.IsRunning)
            {
                long bytes = Interlocked.Read(ref _uploadBytes);
                double elapsed = _uploadWatch.Elapsed.TotalSeconds;
                double speed = _uploadSamples.Sample(bytes, elapsed);
                double average = elapsed > 0 ? bytes / elapsed : 0;
                label9.Text = FormatLiveSpeed(_uploadWorkerThreads.Count(thread => thread.IsAlive),
                    _uploadThreadCount, FormatSpeed(speed), "已上传", FormatBytes(bytes));
                if (_refreshSpeedStatistics)
                    SetResultValues(true, average, _uploadSamples.HighTenPercentAverage);
            }
        }

        private void FinishDownloadUi(bool failed)
        {
            long bytes = Interlocked.Read(ref _downloadBytes);
            double elapsed = _downloadWatch == null ? 0 : _downloadWatch.Elapsed.TotalSeconds;
            _downloadSamples.Sample(bytes, elapsed, true);
            double average = elapsed > 0 ? bytes / elapsed : 0;
            SetFinishTime(lblFinishTimeDl, elapsed, failed);
            _downloadCompleted = true;
            btnStartDl.Text = "启动";
            label4.Text = FormatLiveSpeed(0, _downloadThreadCount, "--", "已下载", FormatBytes(bytes));
            if (failed)
                ResetResultValues(false);
            else
                SetResultValues(false, average, _downloadSamples.HighTenPercentAverage);
            UpdateStatusLabelColors();
            SetDownloadControlsEnabled(true);
        }

        private void FinishUploadUi(bool failed)
        {
            long bytes = Interlocked.Read(ref _uploadBytes);
            double elapsed = _uploadWatch == null ? 0 : _uploadWatch.Elapsed.TotalSeconds;
            _uploadSamples.Sample(bytes, elapsed, true);
            double average = elapsed > 0 ? bytes / elapsed : 0;
            SetFinishTime(lblFinishTimeUp, elapsed, failed);
            _uploadCompleted = true;
            btnStartUp.Text = "启动";
            label9.Text = FormatLiveSpeed(0, _uploadThreadCount, "--", "已上传", FormatBytes(bytes));
            if (failed && bytes == 0)
                ResetResultValues(true);
            else
                SetResultValues(true, average, _uploadSamples.HighTenPercentAverage);
            UpdateStatusLabelColors();
            SetUploadControlsEnabled(true);
        }

        private void SetResultValues(bool upload, double averageBytesPerSecond,
            double highTenPercentBytesPerSecond)
        {
            Label averageLabel = upload ? lblResultUpTXT : lblResultDlTXT;
            Label highTenPercentLabel = upload ? lblResultUp2TXT : lblResultDl2TXT;
            averageLabel.Text = FormatSpeed(averageBytesPerSecond) +
                                " (" + FormatMbps(averageBytesPerSecond) + " Mbps)";
            highTenPercentLabel.Text = FormatSpeed(highTenPercentBytesPerSecond) +
                                       " (" + FormatMbps(highTenPercentBytesPerSecond) + " Mbps)";
        }

        private static string FormatLiveSpeed(int activeThreads, int totalThreads, string speed,
            string transferLabel, string total)
        {
            return $"实时速度({activeThreads}/{totalThreads}): {speed}, {transferLabel} {total}";
        }

        private void ResetResultValues(bool upload)
        {
            (upload ? lblResultUpTXT : lblResultDlTXT).Text = "-- (-- Mbps)";
            (upload ? lblResultUp2TXT : lblResultDl2TXT).Text = "-- (-- Mbps)";
        }

        private void ResetFinishTime(Label label)
        {
            label.Text = "等待测试";
            toolTip1.SetToolTip(label, string.Empty);
        }

        private void SetFinishTime(Label label, double elapsedSeconds, bool failed)
        {
            string title = failed ? "测试失败" : "测试完成";
            label.Text = title + " (" + FormatElapsedTime(elapsedSeconds) + "):\r\n" +
                         DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            toolTip1.SetToolTip(label, string.Empty);
        }

        internal static string FormatMbps(double bytesPerSecond)
        {
            return (bytesPerSecond * 8D / 1000000D).ToString("0.##",
                CultureInfo.InvariantCulture);
        }

        private static string FormatElapsedTime(double elapsedSeconds)
        {
            long totalSeconds = Math.Max(0L, (long)Math.Round(elapsedSeconds));
            if (totalSeconds < 60L)
                return totalSeconds + "秒";

            return (totalSeconds / 60L) + "分" + (totalSeconds % 60L) + "秒";
        }

        internal static string FormatSpeed(double bytesPerSecond)
        {
            if (bytesPerSecond >= 1024D * 1024D * 1024D)
                return (bytesPerSecond / 1024D / 1024D / 1024D).ToString("0.00") + " GB/s";
            if (bytesPerSecond >= 1024D * 1024D)
                return (bytesPerSecond / 1024D / 1024D).ToString("0.00") + " MB/s";
            return (bytesPerSecond / 1024D).ToString("0.00") + " KB/s";
        }

        internal static string FormatBytes(long bytes)
        {
            if (bytes >= 1024L * 1024L * 1024L)
                return (bytes / 1024D / 1024D / 1024D).ToString("0.00") + " GB";
            if (bytes >= 1024L * 1024L)
                return (bytes / 1024D / 1024D).ToString("0.00") + " MB";
            return (bytes / 1024D).ToString("0.00") + " KB";
        }

        private void SetDownloadControlsEnabled(bool enabled)
        {
            comboServerIP.Enabled = enabled;
            txtThread.Enabled = enabled;
            txtFixTime.Enabled = enabled;
            txtFixSize.Enabled = enabled;
            radioModeFixTime.Enabled = enabled;
            radioModeFixSize.Enabled = enabled;
            radioFixFile.Enabled = enabled;
            chkWriteToDisk.Enabled = enabled;
            btnStartDl.Enabled = enabled && HasDownloadChoices();
            UpdateSharedControlsEnabled();
        }

        private void SetUploadControlsEnabled(bool enabled)
        {
            bool sectionVisible = lblTitleUp.Visible;
            bool fixedServer = GetSelectedExtensionNode() != null;
            if (fixedServer)
            {
                if (!_uploadCyclesBeforeFixedServer.HasValue)
                    _uploadCyclesBeforeFixedServer = radioModeFixCycleUpload.Checked;
                radioModeFixTimeUpload.Checked = true;
            }
            else if (_uploadCyclesBeforeFixedServer.HasValue)
            {
                bool restoreCycles = _uploadCyclesBeforeFixedServer.Value;
                _uploadCyclesBeforeFixedServer = null;
                if (restoreCycles)
                    radioModeFixCycleUpload.Checked = true;
            }
            txtUpSize.Enabled = sectionVisible && enabled && !fixedServer;
            txtUpThread.Enabled = sectionVisible && enabled;
            txtUpLoop.Enabled = sectionVisible && enabled && !fixedServer && radioModeFixCycleUpload.Checked;
            txtFixTimeUpload.Enabled = sectionVisible && enabled && radioModeFixTimeUpload.Checked;
            radioModeFixTimeUpload.Enabled = sectionVisible && enabled;
            radioModeFixCycleUpload.Enabled = sectionVisible && enabled && !fixedServer;
            btnStartUp.Enabled = sectionVisible &&
                (_uploadRunning || (enabled && !_uploadPreparing && (_uploadUrls.Count > 0 || fixedServer)));
            UpdateSharedControlsEnabled();
        }

        private void UploadMode_CheckedChanged(object sender, EventArgs e)
        {
            SetUploadControlsEnabled(!_uploadRunning);
        }

        private void DownloadTarget_TextChanged(object sender, EventArgs e)
        {
            if (ExtensionEnabled && !_closing && !_uploadRunning && !_uploadPreparing)
                SetUploadControlsEnabled(true);
        }

        private void UpdateSharedControlsEnabled()
        {
            bool enabled = !_downloadRunning && !_uploadRunning;
            comboNIC.Enabled = enabled;
            linkEdit.Enabled = enabled;
        }

        private void AppendUploadLog(string message)
        {
            if (_closing || IsDisposed || Disposing)
                return;

            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string>(AppendUploadLog), message); }
                catch (InvalidOperationException) { }
                return;
            }

            txtLogUp.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message + "\r\n");
        }

        private static string GetUsefulExceptionMessage(Exception exception)
        {
            WebException webException = exception as WebException;
            if (webException != null)
            {
                HttpWebResponse response = webException.Response as HttpWebResponse;
                if (response != null)
                    return "HTTP " + (int)response.StatusCode + " " + response.StatusDescription;
                return webException.Status + " - " + webException.Message;
            }
            return exception.Message;
        }

        private static bool IsCancellationException(Exception exception, CancellationToken token)
        {
            if (exception is OperationCanceledException || token.IsCancellationRequested)
                return true;
            WebException webException = exception as WebException;
            return webException != null && webException.Status == WebExceptionStatus.RequestCanceled;
        }

        private static string GetEndpointDisplay(Uri uri) => uri.Host + uri.AbsolutePath;

        private bool EnsureTempDirectory()
        {
            if (!string.IsNullOrEmpty(_tempDirectory) && Directory.Exists(_tempDirectory))
                return true;
            return PrepareTempDirectory();
        }

        private bool PrepareTempDirectory()
        {
            string systemRoot = Path.Combine(Path.GetTempPath(), "NetInfoCheckerX", "Temp");
            if (TryCreateSessionDirectory(systemRoot))
                return true;

            MessageBox.Show("系统临时目录 %Temp% 无法访问，将把本次下载测速的临时目录改到程序旁！",
                "速度测试", MessageBoxButtons.OK, MessageBoxIcon.Warning);

            string executableRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Temp");
            if (TryCreateSessionDirectory(executableRoot))
                return true;

            MessageBox.Show("无法在 系统临时目录 或 程序旁 创建下载测速临时文件！", "速度测试",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        private bool TryCreateSessionDirectory(string root)
        {
            try
            {
                Directory.CreateDirectory(root);
                string session = "SpeedTest_" + Process.GetCurrentProcess().Id + "_" +
                                 Guid.NewGuid().ToString("N");
                string directory = Path.Combine(root, session);
                Directory.CreateDirectory(directory);

                string probe = Path.Combine(directory, ".write_test");
                File.WriteAllText(probe, "ok", Encoding.ASCII);
                File.Delete(probe);

                _tempRootDirectory = root;
                _tempDirectory = directory;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void CleanupTestFiles()
        {
            string directory = _tempDirectory;
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return;

            try
            {
                foreach (string file in Directory.GetFiles(directory))
                    TryDeleteFile(file);
                foreach (string childDirectory in Directory.GetDirectories(directory))
                {
                    try { Directory.Delete(childDirectory, true); } catch { }
                }
            }
            catch { }
        }

        private void CleanupTempDirectory()
        {
            CleanupTestFiles();
            string directory = _tempDirectory;
            string root = _tempRootDirectory;
            _tempDirectory = null;
            _tempRootDirectory = null;

            try
            {
                if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                    Directory.Delete(directory, true);
            }
            catch { }

            try
            {
                if (!string.IsNullOrEmpty(root) && Directory.Exists(root) &&
                    !Directory.EnumerateFileSystemEntries(root).Any())
                    Directory.Delete(root, false);
            }
            catch { }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch { }
        }

        private void linkEdit_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            OpenConfigurationEditor();
        }

        private void OpenConfigurationEditor()
        {
            try
            {
                if (!File.Exists(ConfigFilePath))
                {
                    File.WriteAllText(ConfigFilePath, "[Download]\r\n\r\n[Upload]\r\n",
                        new UTF8Encoding(false));
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = "notepad.exe",
                    Arguments = "\"" + ConfigFilePath + "\"",
                    UseShellExecute = true
                });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // 用户取消了系统操作或记事本无法启动。
            }
            catch (Exception ex)
            {
                MessageBox.Show("打开配置文件失败：" + ex.Message, "速度测试配置",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void SpeedTest_Activated(object sender, EventArgs e) => CheckConfigurationChanged();

        private bool _checkingConfiguration;

        private void CheckConfigurationChanged()
        {
            if (!_configurationMonitoringReady || _checkingConfiguration ||
                _downloadRunning || _uploadRunning || _uploadPreparing || _closing) return;
            bool changed = CustomConfigurationUi.HasChanged(ConfigFileName, ref _configSnapshot,
                reportFirstObservation: false);
            string listFile = _extensionProvider?.NodeListFile;
            if (listFile != null)
                changed |= CustomConfigurationUi.HasChanged(listFile, ref _extensionConfigSnapshot,
                    reportFirstObservation: false);
            if (!changed) return;
            _checkingConfiguration = true;
            try
            {
                if (_configurationError != null || MessageBox.Show(this, "检测到配置文件有修改，是否重新载入？",
                    "自定义配置", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    string currentTarget = comboServerIP.Text;
                    ISpeedTestNode selected = GetSelectedExtensionNode();
                    if (LoadConfiguration() && ExtensionEnabled)
                    {
                        RestoreExtensionSelection(currentTarget, selected, string.Empty);
                        _extensionCatalogRefreshTask = RefreshExtensionCatalogAsync(comboServerIP.Text);
                    }
                }
            }
            finally { _checkingConfiguration = false; }
        }

        private void linkUpload_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            SetUploadSectionVisible(!lblTitleUp.Visible);
        }

        private void SetUploadSectionVisible(bool visible)
        {
            Control[] uploadControls =
            {
                lblTitleUp, label9, btnStartUp, lblResultUp, lblResultUpTXT,
                lblResultUp2, lblResultUp2TXT, lblFinishTimeUp,
                txtUpSize, label3, txtUpThread, label11, txtUpLoop,
                txtLogUp, label10, panelUploadMode,
                radioModeFixTimeUpload, radioModeFixCycleUpload, txtFixTimeUpload
            };

            foreach (Control control in uploadControls)
            {
                control.Visible = visible;
                control.Enabled = visible;
            }

            if (visible)
                SetUploadControlsEnabled(!_uploadRunning);

            linkUpload.Text = visible ? "收起" : "上传";

            // 先解除旧的最小尺寸约束，否则从展开状态收起时无法缩小窗口。
            if (_collapsedClientSize.Width <= 0 || _collapsedClientSize.Height <= 0)
                _collapsedClientSize = ClientSize;
            _uploadSectionScaledHeight = CalculateUploadSectionHeight();

            Size targetClientSize = new Size(_collapsedClientSize.Width,
                _collapsedClientSize.Height + (visible ? _uploadSectionScaledHeight : 0));

            MinimumSize = Size.Empty;
            ClientSize = targetClientSize;
            MinimumSize = Size;
        }

        private int CalculateUploadSectionHeight()
        {
            if (_collapsedClientSize.Height <= 0 || lblTitleUp == null ||
                lblResultUp == null || lblFinishTimeUp == null)
            {
                return Math.Max(1,
                    (int)Math.Round(UploadSectionLogicalHeight * DeviceDpi / 96D));
            }

            // 使用 DPI 自动缩放后的真实控件位置反推展开高度，避免部分系统上
            // DeviceDpi 仍报告 96，导致窗口只增加 85 个物理像素。
            int scaledBottomMargin = Math.Max(1, lblTitleUp.Height / 3);
            int requiredClientHeight = Math.Max(
                                           Math.Max(lblResultUp.Bottom, lblResultUpTXT.Bottom),
                                           Math.Max(lblResultUp2.Bottom,
                                               Math.Max(lblResultUp2TXT.Bottom, lblFinishTimeUp.Bottom))) +
                                       scaledBottomMargin;
            return Math.Max(1, requiredClientHeight - _collapsedClientSize.Height);
        }

        private void linkWiki_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            OpenWiki();
        }

        private void OpenWiki()
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = WikiUrl, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show("打开 Wiki 失败：" + ex.Message, "速度测试",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void SpeedTest_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_skipSettingsSave && _configurationMonitoringReady && _configurationLoaded)
                SaveSettings();
            _closing = true;
            _extensionCatalogCts?.Cancel();
            if (_downloadCts != null)
                _downloadCts.Cancel();
            if (_uploadCts != null)
                _uploadCts.Cancel();
            AbortAllRequests();
            speedTimer.Stop();

            Task[] tasks = new[] { _downloadRunTask, _uploadRunTask }
                .Where(task => task != null).ToArray();
            if (tasks.Length > 0)
            {
                try { Task.WaitAll(tasks, 2000); } catch { }
            }

            WaitForWorkerThreads(_downloadWorkerThreads, 2000);
            WaitForWorkerThreads(_uploadWorkerThreads, 2000);
            CloseConnectionGroup(false, _downloadConnectionGroup);
            CloseConnectionGroup(true, _uploadConnectionGroup);
            _downloadConnectionGroup = null;
            _uploadConnectionGroup = null;
            _downloadWorkerThreads.Clear();
            _uploadWorkerThreads.Clear();

            CleanupTempDirectory();
        }

        private void label14_DoubleClick(object sender, EventArgs e)
        {
            ComboItemPicker.SelectItem(comboServerIP, "下载节点", _extensionCatalogRefreshTask);
        }
    }
}
