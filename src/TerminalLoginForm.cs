using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace NetInfoCheckerX
{
    public partial class TerminalLoginForm : Form
    {
        private const int TemporaryIndex = 1;
        private const int FirstHostIndex = 2;
        private bool IsTemporary => sites.SelectedIndex == TemporaryIndex;

        private void ResetSiteList()
        {
            sites.Items.Clear();
            sites.Items.Add("＋ 新建连接");
            sites.Items.Add("＋ 临时连接");
        }

        private TerminalSession pending;
        private bool loading;
        private bool savedPassword;

        [System.Reflection.Obfuscation(Exclude = true)]
        private sealed class HostProfile
        {
            public bool Ssh { get; set; }
            public bool SftpOnLogin { get; set; } = true;
            public bool MonitorOnLogin { get; set; } = true;
            public string Host { get; set; }
            public int Port { get; set; }
            public string User { get; set; }
            public string Remark { get; set; }
            public string Secret { get; set; }

            public override string ToString() => (string.IsNullOrWhiteSpace(Remark) ? "" : Remark + "  ") + (Ssh ? "[SSH] " : "[Telnet] ") +
                (string.IsNullOrEmpty(User) ? "" : User + "@") + (Host.Contains(":") ? "[" + Host + "]" : Host) + ":" + Port;

            internal string CommandProfile => TerminalStorage.ProfileKey(Ssh, Host, Port, User);

            internal bool Matches(HostProfile other) => other != null && Ssh == other.Ssh && Port == other.Port &&
                string.Equals(Host, other.Host, StringComparison.OrdinalIgnoreCase) && User == other.User;

            private byte[] Context() => Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(
                new object[] { Ssh, Host, Port, User }));

            internal void Protect(string value) => Secret = TerminalStorage.Encrypt(value, Context());
            internal string Reveal() => TerminalStorage.Decrypt(Secret, Context());
        }

        public TerminalLoginForm()
        {
            InitializeComponent();
            TerminalTheme.Apply(this);
        }

        private void LoginHandleCreated(object sender, EventArgs e) => WindowCaptionTheme.Apply(this);
        private void LoginActivated(object sender, EventArgs e) => TerminalTheme.Apply(this);

        private void LoginShown(object sender, EventArgs e)
        {
            CloudControl.UsedTimesCounter("SshTelnet");
            ResetSiteList();
            try
            {
                foreach (var item in ReadSites()) sites.Items.Add(item);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "读取主机失败"); }
            sites.SelectedIndex = 0;
            host.Focus();
        }

        private void LoginClosed(object sender, FormClosedEventArgs e)
        {
            password.Clear();
            var current = pending;
            pending = null;
            if (current != null) Task.Run(() => current.Dispose());
        }

        private HostProfile draggedSite;
        private Rectangle dragThreshold;
        private bool sorting;

        private void BeginSiteDrag(object sender, MouseEventArgs e)
        {
            int index = sites.IndexFromPoint(e.Location);
            draggedSite = index >= FirstHostIndex && e.Button == MouseButtons.Left ? sites.Items[index] as HostProfile : null;
            Size size = SystemInformation.DragSize;
            dragThreshold = new Rectangle(e.X - size.Width / 2, e.Y - size.Height / 2, size.Width, size.Height);
        }

        private void DragSite(object sender, MouseEventArgs e)
        {
            if (draggedSite == null || e.Button != MouseButtons.Left || dragThreshold.Contains(e.Location)) return;
            sorting = true;
            try { sites.DoDragDrop(draggedSite, DragDropEffects.Move); }
            finally
            {
                sites.SelectedItem = draggedSite;
                sorting = false;
                draggedSite = null;
            }
        }

        private int TargetIndex(DragEventArgs e)
        {
            var point = sites.PointToClient(new Point(e.X, e.Y));
            int target = sites.IndexFromPoint(point);
            return target < 0 ? sites.Items.Count - 1 : Math.Max(FirstHostIndex, target);
        }

        private void PreviewSiteDrop(object sender, DragEventArgs e)
        {
            if (!sorting || !ReferenceEquals(e.Data.GetData(typeof(HostProfile)), draggedSite)) return;
            e.Effect = DragDropEffects.Move;
            int index = TargetIndex(e);
            sites.SelectedIndex = index;
            int visible = Math.Max(1, sites.ClientSize.Height / sites.ItemHeight);
            if (index <= sites.TopIndex && sites.TopIndex > 0) sites.TopIndex--;
            else if (index >= sites.TopIndex + visible - 1 && index < sites.Items.Count - 1) sites.TopIndex++;
        }

        private void DropSite(object sender, DragEventArgs e)
        {
            if (!sorting || !ReferenceEquals(e.Data.GetData(typeof(HostProfile)), draggedSite)) return;
            int target = TargetIndex(e);
            int source = sites.Items.IndexOf(draggedSite);
            if (source < FirstHostIndex || source == target) return;
            var list = sites.Items.OfType<HostProfile>().ToList();
            list.RemoveAt(source - FirstHostIndex);
            list.Insert(target - FirstHostIndex, draggedSite);
            try
            {
                TerminalStorage.Save(TerminalStorage.Hosts, new JavaScriptSerializer().Serialize(list));
                sites.Items.RemoveAt(source);
                sites.Items.Insert(target, draggedSite);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "保存主机顺序失败"); }
        }

        private static List<HostProfile> ReadSites()
        {
            if (!File.Exists(TerminalStorage.Hosts)) return new List<HostProfile>();
            var list = new JavaScriptSerializer().Deserialize<List<HostProfile>>(File.ReadAllText(TerminalStorage.Hosts));
            if (list == null || list.Any(x => x == null || string.IsNullOrWhiteSpace(x.Host) || x.Port < 1 || x.Port > 65535))
                throw new InvalidDataException("主机列表格式无效。");
            return list;
        }

        private void ProtocolChanged(object sender, EventArgs e)
        {
            sftpOnLogin.Enabled = ssh.Checked;
            port.Value = ssh.Checked ? 22 : 23;
            UpdateNotice();
            if (!loading) password.Clear();
        }

        private void UpdateNotice()
        {
            notice.Text = IsTemporary
                ? (ssh.Checked ? "留空可直接进入终端，不会保存配置和设备指纹到本机" : "Telnet明文传输。留空可直接进入终端，不保存配置")
                : (ssh.Checked ? "" : "Telnet明文传输。留空可直接进入终端");
        }

        private void EndpointChanged(object sender, EventArgs e)
        {
            if (loading || !savedPassword) return;
            password.Clear();
            savedPassword = remember.Checked = false;
        }

        private void SelectSite(object sender, EventArgs e)
        {
            if (sorting || sites.SelectedIndex < 0) return;
            var site = sites.SelectedItem as HostProfile;
            loading = true;
            try
            {
                remove.Enabled = site != null;
                save.Enabled = remember.Enabled = editCommands.Enabled = !IsTemporary;
                remark.Enabled = remarkLabel.Enabled = !IsTemporary;
                login.Text = IsTemporary ? "进入终端" : "登录";
                ssh.Checked = site == null || site.Ssh;
                telnet.Checked = !ssh.Checked;
                host.Text = site?.Host ?? "";
                port.Value = site?.Port ?? 22;
                remark.Text = site?.Remark ?? "";
                user.Text = site?.User ?? "";
                sftpOnLogin.Enabled = ssh.Checked;
                sftpOnLogin.Checked = site?.SftpOnLogin ?? true;
                monitorOnLogin.Checked = site?.MonitorOnLogin ?? !IsTemporary;
                UpdateNotice();
                password.Clear();
                savedPassword = remember.Checked = !string.IsNullOrEmpty(site?.Secret);
                if (savedPassword) password.Text = site.Reveal();
            }
            catch (Exception)
            {
                savedPassword = remember.Checked = false;
                MessageBox.Show(this, "无法读取保存的密码，请重新输入并保存。", "登录");
            }
            finally { loading = false; }
        }

        private void OpenSite(object sender, EventArgs e)
        {
            if (IsTemporary || sites.SelectedItem is HostProfile) login.PerformClick();
            else host.Focus();
        }

        private HostProfile CurrentSite()
        {
            string address = host.Text.Trim();
            if (address.StartsWith("[") && address.EndsWith("]")) address = address.Substring(1, address.Length - 2);
            if ((!IsTemporary && address.Length == 0) || address.Any(char.IsWhiteSpace))
            {
                host.Focus();
                return null;
            }
            return new HostProfile
            {
                Ssh = ssh.Checked,
                Host = address,
                Port = (int)port.Value,
                User = user.Text.Trim(),
                Remark = remark.Text.Trim(),
                SftpOnLogin = sftpOnLogin.Checked,
                MonitorOnLogin = monitorOnLogin.Checked
            };
        }

        private void UpdateSites(HostProfile site, bool deleting)
        {
            try
            {
                var list = ReadSites();
                int index = list.FindIndex(site.Matches);
                if (deleting)
                {
                    if (index >= 0) list.RemoveAt(index);
                }
                else
                {
                    if (remember.Checked && password.TextLength > 0) site.Protect(password.Text);
                    if (index < 0) { index = list.Count; list.Add(site); }
                    else list[index] = site;
                }
                string json = new JavaScriptSerializer().Serialize(list);
                if (deleting)
                {
                    TerminalStorage.DeleteHost(site.CommandProfile, json);
                    TerminalForm.RefreshCommands();
                }
                else TerminalStorage.Save(TerminalStorage.Hosts, json);
                ResetSiteList();
                foreach (var item in list) sites.Items.Add(item);
                sites.SelectedIndex = deleting ? 0 : index + FirstHostIndex;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "保存主机失败");
            }
        }

        private void EditCommands_Click(object sender, EventArgs e)
        {
            try
            {
                var profiles = sites.Items.OfType<HostProfile>().ToDictionary(p => p.CommandProfile, p => p.ToString());
                string selected = (sites.SelectedItem as HostProfile)?.CommandProfile;
                using (var dialog = new TerminalCommandsForm(TerminalStorage.ReadCommands(), profiles, selected))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    TerminalStorage.SaveAllCommands(dialog.Result);
                    TerminalForm.RefreshCommands();
                }
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "编辑快捷指令失败"); }
        }

        private void Save_Click(object sender, EventArgs e)
        {
            var site = CurrentSite();
            if (!IsTemporary && site != null) UpdateSites(site, false);
        }

        private void Remove_Click(object sender, EventArgs e)
        {
            if (sites.SelectedItem is HostProfile site && MessageBox.Show(this, "删除 " + site + " 及其保存的密码和专属快捷指令？",
                "删除主机", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                UpdateSites(site, true);
        }

        private void Cancel_Click(object sender, EventArgs e) => Close();

        private async void Login_Click(object sender, EventArgs e)
        {
            var site = CurrentSite();
            if (site == null || pending != null) return;
            if (IsTemporary)
            {
                var terminal = new TerminalForm(site.Ssh, site.Host, site.Port, site.User, password.Text, site.MonitorOnLogin) { OpenSftp = site.SftpOnLogin };
                terminal.Show();
                Close();
                return;
            }
            if (site.Ssh && site.User.Length == 0) { user.Focus(); return; }
            string endpoint = "[" + site.Host.ToLowerInvariant() + "]:" + site.Port;
            settings.Enabled = sites.Enabled = editCommands.Enabled = save.Enabled = remove.Enabled = login.Enabled = false;
            login.Text = "连接中…";
            if (AppSettings.DisableHighDpiFontOptimization && DpiHelper.GetScale(this) > 1f)
                notice.Text = "[提示] 当前已设置 高分屏时不优化字体";
            bool declined = false;
            try
            {
                var session = new TerminalSession(site.Host, site.Port, site.Ssh ? site.User : null, password.Text,
                    key => (bool)Invoke(new Func<bool>(() =>
                    {
                        declined = pending == null || !HostKeyDialog.Verify(this, endpoint, key, false);
                        return !declined;
                    })));
                pending = session;
                await Task.Run(() => session.ConnectAsync(120, 28));
                if (pending != session) return;
                string telnetPassword = site.Ssh ? null : password.Text;
                var selected = sites.SelectedItem as HostProfile;
                if (remember.Checked || (savedPassword && site.Matches(selected)))
                    UpdateSites(site, false);
                else if (site.Matches(selected) && (selected.SftpOnLogin != site.SftpOnLogin || selected.MonitorOnLogin != site.MonitorOnLogin || selected.Remark != site.Remark))
                {
                    selected.Remark = site.Remark;
                    selected.SftpOnLogin = site.SftpOnLogin;
                    selected.MonitorOnLogin = site.MonitorOnLogin;
                    UpdateSites(selected, false);
                }
                var window = new TerminalForm(session, site.ToString(), site.CommandProfile, site.Host, site.User, telnetPassword, site.MonitorOnLogin) { OpenSftp = site.SftpOnLogin };
                window.Show();
                pending = null;
                Close();
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                var failed = pending;
                pending = null;
                if (failed != null) await Task.Run(() => failed.Dispose());
                if (IsDisposed) return;
                settings.Enabled = sites.Enabled = editCommands.Enabled = save.Enabled = login.Enabled = true;
                remove.Enabled = sites.SelectedItem is HostProfile;
                login.Text = "登录";
                UpdateNotice();
                if (declined) return;
                MessageBox.Show(this, ex.GetBaseException().Message, "连接失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                password.Focus();
                password.SelectAll();
            }
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (sitePanel == null || remove == null || editCommands == null || sitePanel.Parent == null) return;
            int bottom = Math.Min(remove.Top, editCommands.Top) - Math.Max(4, Font.Height / 4);
            sitePanel.Height = Math.Max(1, bottom - sitePanel.Top);
        }

        private void TerminalLoginForm_Load(object sender, EventArgs e)
        {
            MinimumSize = Size;
        }
    }
}
