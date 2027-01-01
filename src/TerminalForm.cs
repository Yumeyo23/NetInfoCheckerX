using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace NetInfoCheckerX
{
    public partial class TerminalForm : Form
    {
        private readonly TerminalScreen screen;
        private readonly List<ToolStripButton> quickButtons = new List<ToolStripButton>();
        private int firstCommand;
        private CancellationTokenSource monitoring;
        private readonly Queue<float> samples = new Queue<float>();
        private List<string[]> presets;
        private readonly string commandProfile;
        private string sessionTitle;
        private TerminalSession session;
        private bool online => session != null;
        internal bool OpenSftp { get; set; } = true;
        private bool isTelnet, disconnected;
        private string connectionHost, connectionUser, connectionPassword;
        private int connectionPort;
        private string telnetUser, telnetPassword, prompt = "";

        public TerminalForm()
        {
            InitializeComponent();
            InitializeMetrics();
            screen = new TerminalScreen(historyScroll) { Dock = DockStyle.Fill };
            terminalPanel.Controls.Add(screen);
            screen.Input += Send;
            screen.LocalShortcut = HandleShortcut;
            screen.Resize += ScreenResized;
            terminalPanel.BackColor = metrics.BackColor = ThemeColorSettings.DarkSection;
            TerminalTheme.Apply(this);
        }

        private void HistoryScrolled(object sender, ScrollEventArgs e)
        {
            screen.ScrollTo(e.NewValue);
            screen.Focus();
        }

        private void ScreenResized(object sender, EventArgs e)
        {
            if (!online) return;
            try { session.Resize(screen.Columns, screen.Rows); }
            catch (Exception ex) { End(ex.Message); }
        }

        private void LoginTimeoutTick(object sender, EventArgs e) => StopLogin();
        private void PreviousCommand(object sender, EventArgs e) { firstCommand--; LayoutCommands(); }
        private void NextCommand(object sender, EventArgs e) { firstCommand++; LayoutCommands(); }
        private void CommandsResized(object sender, EventArgs e) => LayoutCommands();
        private int monitorExtension;
        private bool layoutReady;
        private void MonitoringChanged(object sender, EventArgs e)
        {
            if (layoutReady) ToggleMonitoring();
        }

        private void SetMonitorVisible(bool visible)
        {
            if (metrics.Visible == visible) return;
            SuspendLayout();
            try
            {
                if (WindowState == FormWindowState.Normal)
                {
                    var area = Screen.FromControl(this).WorkingArea;
                    if (visible)
                    {
                        monitorExtension = Math.Max(0, Math.Min(metrics.Height, area.Height - Height));
                        int height = Height + monitorExtension;
                        SetBounds(Left, Math.Max(area.Top, Math.Min(Top, area.Bottom - height)), Width, height);
                    }
                    else Height = Math.Max(MinimumSize.Height, Height - monitorExtension);
                }
                if (!visible) monitorExtension = 0;
                metrics.Visible = visible;
            }
            finally { ResumeLayout(true); }
        }
        private void MetricsResized(object sender, EventArgs e) => FitMetrics();
        private void TerminalHandleCreated(object sender, EventArgs e) => WindowCaptionTheme.Apply(this);
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!e.Cancel && e.CloseReason == CloseReason.UserClosing && fileBrowser.Transferring &&
                MessageBox.Show(this, "还有未完成的 SFTP 任务。取消这些任务并关闭终端？", "SFTP",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                e.Cancel = true;
            if (!e.Cancel && !fileBrowser.CloseEditors()) e.Cancel = true;
            base.OnFormClosing(e);
        }

        private void TerminalClosed(object sender, FormClosedEventArgs e)
        {
            connectionPassword = null;
            ReleasePending();
            End(null);
            if (e.CloseReason == CloseReason.UserClosing &&
                !Application.OpenForms.OfType<TerminalForm>().Any(f => f != this))
            {
                var login = Application.OpenForms.OfType<TerminalLoginForm>().FirstOrDefault();
                if (login == null) new TerminalLoginForm().Show();
                else { login.WindowState = FormWindowState.Normal; login.Activate(); }
            }
        }

        internal TerminalForm(TerminalSession active, string title, string profile, string host, int port, bool ssh, string user,
            string password, bool monitorOnLogin) : this()
        {
            monitor.Checked = monitorOnLogin;
            session = active;
            connectionHost = host;
            connectionPort = port;
            connectionUser = user;
            connectionPassword = password;
            sessionTitle = title;
            Text = sessionTitle + TerminalTheme.TitleSuffix;
            commandProfile = profile;
            machine.Tag = host;
            machine.Invalidate();
            hints.SetToolTip(machine, Text);
            FitMetrics();
            isTelnet = !ssh;
        }

        private void PrintFontNotice()
        {
            if (AppSettings.DisableHighDpiFontOptimization && DpiHelper.GetScale(this) > 1f)
                PrintLocal("\x1b[33m[提示] 当前已设置 高分屏时不优化字体\x1b[0m\r\n");
        }

        private async void Start(object sender, EventArgs e)
        {
            ReloadCommands();
            PrintFontNotice();
            if (temporary) await ConnectTemporaryAsync();
            if (session != null) await RunSessionAsync(session);
        }

        private async Task RunSessionAsync(TerminalSession current)
        {
            Text = sessionTitle + TerminalTheme.TitleSuffix;
            EnableCommands();
            filesToggle.Enabled = !isTelnet;
            if (isTelnet)
            {
                telnetUser = connectionUser;
                telnetPassword = connectionPassword;
                SetUnavailable("Telnet 无独立监控通道");
            }
            else
            {
                fileBrowser.ReconnectEditors(current);
                if (filesToggle.Checked) fileBrowser.Attach(current);
            }
            try
            {
                current.Resize(screen.Columns, screen.Rows);
                screen.Focus();
                if (!string.IsNullOrEmpty(telnetUser) || !string.IsNullOrEmpty(telnetPassword)) loginTimeout.Start();
                ToggleMonitoring();
                var reader = Task.Run(() => current.ReadAsync(data => Invoke(new Action(() =>
                {
                    if (session != current) return;
                    screen.Feed(data);
                    if (loginTimeout.Enabled) HandlePrompt(data);
                }))));
                // A broken SSH transport may leave ShellStream.Read blocked until disposal.
                await Task.WhenAny(reader, current.Failure);
                if (reader.IsCompleted) await reader;
                else _ = reader.ContinueWith(t => System.Diagnostics.Debug.WriteLine(t.Exception),
                    TaskContinuationOptions.OnlyOnFaulted);
                if (session == current) End(current.DisconnectReason ?? "Connection closed by remote host.");
            }
            catch (Exception ex) { if (session == current) End(current.DisconnectReason ?? ex.GetBaseException().Message); }
        }

        // Telnet has no standard login handshake. Only answer familiar, explicit prompts once.
        private void HandlePrompt(byte[] data)
        {
            prompt += Encoding.UTF8.GetString(data);
            if (prompt.Length > 512) prompt = prompt.Substring(prompt.Length - 512);
            string line = Regex.Replace(prompt, @"\x1B\[[0-9;?]*[a-zA-Z]", "").TrimEnd(' ', '\t');
            line = line.Substring(line.LastIndexOf('\n') + 1).Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(telnetUser) && Regex.IsMatch(line, @"(?:^|\s)(?:login|username|user name|用户名)[:：]$"))
            {
                string name = telnetUser;
                telnetUser = null;
                prompt = "";
                if (string.IsNullOrEmpty(telnetPassword)) StopLogin();
                Write(name + "\r");
            }
            else if (!string.IsNullOrEmpty(telnetPassword) && Regex.IsMatch(line, @"^(?:password|密码)[:：]$"))
            {
                string secret = telnetPassword;
                StopLogin();
                Write(secret + "\r");
            }
        }

        private void StopLogin()
        {
            loginTimeout.Stop();
            telnetPassword = telnetUser = prompt = null;
        }

        private void End(string reason)
        {
            StopLogin();
            monitoring?.Cancel();
            monitoring = null;
            var old = session;
            session = null;
            filesToggle.Enabled = false;
            fileBrowser.Detach();
            if (old != null) Task.Run(() =>
            {
                try { old.Dispose(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            });
            if (reason == null) return;
            EnableCommands();
            SetUnavailable(reason);
            ShowDisconnected(reason);
        }

        private void ShowDisconnected(string reason)
        {
            disconnected = true;
            Text = sessionTitle + " ✧ 连接已断开" + TerminalTheme.TitleSuffix;
            screen.PrepareLocalOutput();
            // Keep exception messages from being interpreted as remote VT commands.
            string detail = new string(reason.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
            PrintLocal("\r\n\x1b[91m" + detail + "\x1b[0m\r\n" +
                new string('-', Math.Min(48, screen.Columns - 1)) + "\r\n" +
                "按 \x1b[96mEnter\x1b[0m 关闭终端\r\n" +
                "按 \x1b[96mR\x1b[0m 重新连接\r\n" +
                "按 \x1b[96mS\x1b[0m 保存终端输出到文件\r\n");
            screen.Focus();
        }

        private bool HandleShortcut(Keys keyData)
        {
            if (disconnected)
            {
                switch (keyData)
                {
                    case Keys.Enter:
                        Close();
                        return true;
                    case Keys.R:
                    case Keys.Shift | Keys.R:
                        Reconnect();
                        return true;
                    case Keys.S:
                    case Keys.Shift | Keys.S:
                        SaveOutput();
                        return true;
                }
            }
            return false;
        }

        private void SaveOutput()
        {
            using (var dialog = new SaveFileDialog
            {
                Title = "保存终端输出",
                Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
                FileName = "NICX_" + (isTelnet ? "Telnet_" : "SSH_") + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt"
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllText(dialog.FileName, screen.OutputText(), Encoding.UTF8); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, dialog.Title, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        }

        private async Task<bool> ConnectEndpointAsync(string message)
        {
            string endpoint = "[" + connectionHost.ToLowerInvariant() + "]:" + connectionPort;
            PrintLocal(message + " " + endpoint + " …\r\n");
            bool declined = false;
            var next = new TerminalSession(connectionHost, connectionPort, isTelnet ? null : connectionUser,
                connectionPassword, key => (bool)Invoke(new Func<bool>(() =>
                {
                    declined = connecting == null || !HostKeyDialog.Verify(this, endpoint, key, temporary);
                    return !declined;
                })));
            connecting = next;
            int cols = screen.Columns, rows = screen.Rows;
            try { await Task.Run(() => next.ConnectAsync(cols, rows)); }
            catch (Exception) when (declined) { throw new OperationCanceledException(); }
            if (connecting != next || IsDisposed) return false;
            connecting = null;
            session = next;
            return true;
        }

        private async void Reconnect()
        {
            disconnected = false;
            screen.ScrollToBottom();
            try
            {
                if (!await ConnectEndpointAsync("正在重新连接")) return;
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing) return;
                ReleasePending();
                ShowDisconnected(ex is OperationCanceledException ? "Reconnect cancelled." : ex.GetBaseException().Message);
                return;
            }
            PrintLocal("\x1b[92m已重新连接\x1b[0m\r\n");
            await RunSessionAsync(session);
        }

        private void Send(string data)
        {
            if (temporary && !online)
            {
                HandleLocalInput(data);
                return;
            }
            if (loginTimeout.Enabled) StopLogin();
            Write(data);
        }

        private async void Write(string data)
        {
            var current = session;
            if (current == null) return;
            try { await current.SendAsync(data); }
            catch (Exception ex) { if (session == current) End(current.DisconnectReason ?? ex.GetBaseException().Message); }
        }

        private async void ToggleMonitoring()
        {
            monitoring?.Cancel();
            monitoring = null;
            SetMonitorVisible(monitor.Checked);
            if (!online || !monitor.Checked) return;
            if (isTelnet) return;
            SetUnavailable("正在采集");
            var current = session;
            using (var source = new CancellationTokenSource())
            {
                monitoring = source;
                samples.Clear();
                IProgress<TerminalMetrics> progress = new Progress<TerminalMetrics>(data =>
                {
                    if (session == current && monitoring == source) UpdateMetrics(data);
                });
                await Task.WhenAny(fileBrowser.InitialListing, Task.Delay(5000, source.Token));
                if (source.IsCancellationRequested || current != session) return;
                await Task.Run(() => current.MonitorAsync(progress.Report, source.Token));
                if (monitoring == source) monitoring = null;
            }
        }

        private void InitializeMetrics()
        {
            foreach (Label field in metrics.Controls.OfType<Label>())
            {
                field.Text = "";
                field.Margin = Padding.Empty;
            }
            hints.SetToolTip(history, "CPU使用率，最近30次采样");
            SetUnavailable("正在采集");
        }

        private void SetUnavailable(string reason)
        {
            foreach (Label field in metrics.Controls.OfType<Label>())
            {
                if (field == machine) continue;
                field.Tag = "—";
                hints.SetToolTip(field, reason);
            }
            samples.Clear();
            FitMetrics();
        }

        private void UpdateMetrics(TerminalMetrics snapshot)
        {
            if (snapshot == null)
            {
                SetUnavailable("监控需要 Linux /proc、awk 和 SSH 命令执行权限");
                return;
            }
            void Set(Label field, string name, string value)
            {
                field.Tag = value.Replace(" ", "");
                field.AccessibleName = name + " " + value;
                hints.SetToolTip(field, field.AccessibleName);
            }
            Set(machine, "主机名", snapshot.Host);
            Set(cpu, "CPU", snapshot.Cpu.HasValue ? snapshot.Cpu.Value.ToString("0.#") + "%" : "—");
            Set(memory, "内存 已用 / 总量", snapshot.Memory);
            Set(upload, "发送总速度", snapshot.SendRate);
            Set(download, "接收总速度", snapshot.ReceiveRate);
            Set(processes, "进程数", snapshot.Processes);
            Set(uptime, "开机时长", snapshot.Uptime);
            if (snapshot.Cpu.HasValue)
            {
                if (samples.Count == 30) samples.Dequeue();
                samples.Enqueue((float)snapshot.Cpu.Value);
            }
            FitMetrics();
        }

        private const TextFormatFlags MetricFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;

        private string MetricText(Label field)
        {
            string text = field.Tag as string ?? "";
            if (metrics.ClientSize.Width >= 46 * metrics.Font.Height) return text;
            if (field == uptime && text.Length >= 8) return text.Substring(0, text.Length - 3);
            if (field == memory || field == upload || field == download)
                return text.Replace("GB", "G").Replace("MB", "M").Replace("KB", "K");
            return text;
        }

        private int MetricWidth(Label field) => TextRenderer.MeasureText(MetricText(field), field.Font,
            new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
            TextFormatFlags.NoPadding).Width;

        private float layoutScale = 1f;

        protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
        {
            if ((specified & BoundsSpecified.Width) != 0) layoutScale *= factor.Width;
            base.ScaleControl(factor, specified);
        }

        private int Px(int value) => (int)Math.Round(value * layoutScale);

        private void FitMetrics()
        {
            metrics.SuspendLayout();
            int unit = metrics.Font.Height;
            int available = metrics.ClientSize.Width;
            foreach (Label field in metrics.Controls.OfType<Label>())
            {
                if (field == machine) continue;
                var column = metrics.ColumnStyles[metrics.GetColumn(field)];
                column.SizeType = SizeType.Absolute;
                int width = MetricWidth(field) + unit + Px(8);
                column.Width = width;
                available -= width;
            }
            metrics.ColumnStyles[2].SizeType = SizeType.Absolute;
            metrics.ColumnStyles[2].Width = Math.Max(unit * 2, Math.Min(unit * 6, (available - MetricWidth(machine) - unit - Px(8)) / 2));
            metrics.ResumeLayout();
            metrics.Invalidate(true);
        }

        private void DrawMetric(object sender, PaintEventArgs e)
        {
            var field = (Label)sender;
            string text = MetricText(field);
            int size = field.Font.Height;
            int width = MetricWidth(field);
            int left = Math.Max(1, (field.Width - size - Px(4) - width) / 2);
            var g = e.Graphics;
            var state = g.Save();
            g.TranslateTransform(left, (field.Height - size) / 2);
            g.ScaleTransform(size / 16f, size / 16f);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var p = new Pen(field.ForeColor, 1.3f))
            {
                if (field == machine)
                {
                    g.DrawRectangle(p, 1, 2, 14, 10);
                    g.DrawLine(p, 8, 12, 8, 15);
                    g.DrawLine(p, 4, 15, 12, 15);
                }
                else if (field == cpu)
                {
                    g.DrawRectangle(p, 3, 3, 10, 10);
                    g.DrawRectangle(p, 6, 6, 4, 4);
                    for (int i = 5; i <= 11; i += 3)
                    {
                        g.DrawLine(p, i, 0, i, 3);
                        g.DrawLine(p, i, 13, i, 16);
                        g.DrawLine(p, 0, i, 3, i);
                        g.DrawLine(p, 13, i, 16, i);
                    }
                }
                else if (field == memory)
                {
                    g.DrawRectangle(p, 1, 4, 14, 8);
                    for (int i = 4; i <= 12; i += 4)
                    {
                        g.DrawLine(p, i, 6, i, 10);
                        g.DrawLine(p, i, 12, i, 14);
                    }
                }
                else if (field == processes)
                {
                    for (int i = 4; i <= 12; i += 4)
                    {
                        g.DrawLine(p, 1, i, 3, i);
                        g.DrawLine(p, 5, i, 15, i);
                    }
                }
                else if (field == uptime)
                {
                    g.DrawEllipse(p, 1, 1, 14, 14);
                    g.DrawLine(p, 8, 4, 8, 8);
                    g.DrawLine(p, 8, 8, 11, 10);
                }
                else
                {
                    int tip = field == upload ? 2 : 14;
                    g.DrawLine(p, 8, 2, 8, 14);
                    g.DrawLine(p, 3, 8, 8, tip);
                    g.DrawLine(p, 13, 8, 8, tip);
                }
            }
            g.Restore(state);
            int x = left + size + Px(4);
            TextRenderer.DrawText(g, text, field.Font, new Rectangle(x, 0, Math.Max(0, field.Width - x), field.Height),
                field.ForeColor, MetricFlags);
        }

        private void DrawHistory(object sender, PaintEventArgs e)
        {
            if (samples.Count == 0) return;
            var bounds = history.ClientRectangle;
            int inset = Px(2), baselineY = bounds.Height - Px(3);
            float step = (bounds.Width - 2 * inset) / (float)Math.Max(1, samples.Count - 1);
            var points = samples.Select((v, i) => new PointF(inset + i * step,
                baselineY - (bounds.Height - Px(6)) * v / 100)).ToArray();
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var baseline = new Pen(Color.FromArgb(55, cpu.ForeColor), layoutScale))
                e.Graphics.DrawLine(baseline, 0, baselineY, bounds.Width, baselineY);
            using (var pen = new Pen(cpu.ForeColor, 1.6f * layoutScale))
            {
                if (points.Length > 1) e.Graphics.DrawLines(pen, points);
                else e.Graphics.DrawEllipse(pen, points[0].X - inset / 2f, points[0].Y - inset / 2f, inset, inset);
            }
        }


        private void EnableCommands()
        {
            monitor.Enabled = online;
            foreach (var button in quickButtons) button.Enabled = online;
        }

        internal static void RefreshCommands()
        {
            foreach (var window in Application.OpenForms.OfType<TerminalForm>().ToArray())
                window.ReloadCommands();
        }

        private void ReloadCommands()
        {
            try { presets = TerminalStorage.CommandsFor(commandProfile); }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "读取快捷指令失败");
                return;
            }
            commands.SuspendLayout();
            foreach (var button in quickButtons) button.Dispose();
            quickButtons.Clear();
            foreach (var row in presets)
            {
                var button = new ToolStripButton(row[0].Replace("&", "&&"), null, QuickSend_Click)
                {
                    ToolTipText = row[1],
                    Tag = row[1],
                    DisplayStyle = ToolStripItemDisplayStyle.Text
                };
                quickButtons.Add(button);
                commands.Items.Add(button);
            }
            firstCommand = 0;
            EnableCommands();
            LayoutCommands();
            commands.ResumeLayout();
        }

        private void LayoutCommands()
        {
            int WidthOf(ToolStripItem item) => item.GetPreferredSize(Size.Empty).Width + item.Margin.Horizontal;
            int space = commands.DisplayRectangle.Width - (filesToggle.Available ? WidthOf(filesToggle) : 0) - (edit.Available ? WidthOf(edit) : 0) - WidthOf(monitor) - WidthOf(separator) - Px(6);
            bool overflow = quickButtons.Sum(WidthOf) > space;
            commands.SuspendLayout();
            previous.Available = next.Available = overflow;
            if (overflow) space -= WidthOf(previous) + WidthOf(next);
            firstCommand = overflow ? Math.Max(0, Math.Min(firstCommand, quickButtons.Count - 1)) : 0;
            int end = firstCommand;
            int available = space;
            while (end < quickButtons.Count)
            {
                int width = WidthOf(quickButtons[end]);
                if (width > available && end != firstCommand) break;
                available -= width;
                end++;
            }
            while (end == quickButtons.Count && firstCommand > 0 && WidthOf(quickButtons[firstCommand - 1]) <= available)
                available -= WidthOf(quickButtons[--firstCommand]);
            for (int i = 0; i < quickButtons.Count; i++)
            {
                var button = quickButtons[i];
                button.Available = i >= firstCommand && i < end;
                if (!button.Available) continue;
                int width = Math.Max(1, space - button.Margin.Horizontal);
                button.AutoSize = WidthOf(button) <= space;
                if (!button.AutoSize) button.Width = width;
            }
            previous.Enabled = firstCommand > 0;
            next.Enabled = end < quickButtons.Count;
            commands.ResumeLayout();
        }

        private void TerminalForm_Load(object sender, EventArgs e)
        {
            filesToggle.Available = !isTelnet;
            filesToggle.Checked = !isTelnet && OpenSftp;
            fileBrowser.Visible = fileSplitter.Visible = filesToggle.Checked;
            metrics.Visible = false;
            FitTerminalLayout();
            Height += 2 * screen.CellHeight;
            TerminalTheme.FitWorkingArea(this);
            MinimumSize = Size;
            layoutReady = true;
            if (filesToggle.Checked)
            {
                var area = Screen.FromControl(this).WorkingArea;
                Width = Math.Min(area.Width, Width + fileBrowser.Width + fileSplitter.Width);
                Left = area.Left + (area.Width - Width) / 2;
            }
        }

        private void LimitFileBrowser(object sender, EventArgs e)
        {
            if (fileBrowser.Visible && ClientSize.Width > 0)
                fileBrowser.Width = Math.Min(fileBrowser.Width, Math.Max(fileSplitter.MinSize,
                    ClientSize.Width - fileSplitter.MinExtra - fileSplitter.Width));
        }

        private void ToggleFiles(object sender, EventArgs e)
        {
            fileBrowser.Visible = fileSplitter.Visible = filesToggle.Checked;
            if (filesToggle.Checked && online && !isTelnet) fileBrowser.Attach(session);
            LimitFileBrowser(this, EventArgs.Empty);
            screen.Focus();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed) return;
                FitTerminalLayout();
                ScreenResized(screen, EventArgs.Empty);
            }));
        }

        private void FitTerminalLayout()
        {
            fileSplitter.MinSize = Px(202);
            fileSplitter.MinExtra = Px(300);
            screen.ConfigureFonts(DpiHelper.GetScale(this));
            commands.Height = Math.Max(Px(30), monitor.GetPreferredSize(Size.Empty).Height + monitor.Margin.Vertical + commands.Padding.Vertical);
            LayoutCommands();
            FitMetrics();
        }

        private void QuickSend_Click(object sender, EventArgs e)
        {
            if (!online) return;
            screen.ScrollToBottom();
            Send(((ToolStripItem)sender).Tag + "\r");
            screen.Focus();
        }

        private void Edit_Click(object sender, EventArgs e)
        {
            if (temporary) return;
            if (presets == null) ReloadCommands();
            if (presets == null) return;
            using (var dialog = new TerminalCommandsForm(presets, commandProfile, sessionTitle))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    TerminalStorage.SaveCommands(commandProfile, dialog.Result);
                    RefreshCommands();
                }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "保存失败"); }
            }
        }
    }
}
