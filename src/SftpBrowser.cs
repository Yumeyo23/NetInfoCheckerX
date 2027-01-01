using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Renci.SshNet.Common;

namespace NetInfoCheckerX
{
    public partial class SftpBrowser : UserControl
    {
        private TerminalSession session;
        private SftpChannel client;
        private CancellationTokenSource operation;
        private string folder, home;
        private string lastFailure;
        private int count;
        private RemoteEntry[] Selected => entries.SelectedItems.Cast<ListViewItem>().Where(i => i.Tag != null).Select(i => (RemoteEntry)i.Tag).ToArray();
        private bool Idle => session != null && operation == null;

        public SftpBrowser()
        {
            InitializeComponent();
            tasks.Changed += TaskChanged;
            UpdateActions();
        }

        internal Task InitialListing { get; private set; } = Task.CompletedTask;

        internal void Attach(TerminalSession current)
        {
            if (session == current) return;
            if (tasks.IsDisposed)
            {
                tasks = new SftpTasks();
                tasks.Changed += TaskChanged;
            }
            session = current;
            if (operation != null) return; // The cancelled listing will restart in its finally block.
            InitialListing = RunAsync("正在读取目录…", null);
        }

        internal void Detach()
        {
            if (session == null) { tasks.Stop(); return; }
            session = null;
            tasks.Stop();
            if (operation != null) operation.Cancel();
            else DisposeClient();
            if (!IsDisposed && !Disposing)
            {
                UpdateActions();
                status.Text = "断开";
            }
        }

        private void DisposeClient()
        {
            var old = client;
            client = null;
            if (old != null) Task.Run(() => old.Dispose());
        }

        private void UpdateActions()
        {
            bool ready = Idle && folder != null;
            reload.Enabled = address.Enabled = Idle;
            upload.Enabled = up.Enabled = ready;
            entries.LabelEdit = ready;
            var selected = Selected;
            get.Enabled = download.Enabled = remove.Enabled = ready && selected.Length > 0;
            rename.Enabled = properties.Enabled = ready && selected.Length == 1;
            editText.Enabled = rename.Enabled && selected[0].IsRegularFile && !selected[0].IsSymbolicLink;
        }

        private void SelectionChanged(object sender, EventArgs e) => UpdateActions();

        private void FitColumns(object sender, EventArgs e)
        {
            size.Width = 4 * entries.Font.Height;
            filename.Width = Math.Max(40, entries.ClientSize.Width - size.Width - 2);
            int side = Math.Max(16, entries.Font.Height);
            if (icons.Images.Count > 0 && icons.ImageSize.Width == side) return;
            icons.Images.Clear();
            icons.ColorDepth = ColorDepth.Depth32Bit;
            icons.ImageSize = new Size(side, side);
            // Materialize the native list before adding short-lived bitmaps.
            _ = icons.Handle;
            // Draw in a 16-unit grid so older Windows versions need no icon font.
            for (int index = 0; index < 3; index++)
            {
                using (var bitmap = new Bitmap(side, side))
                using (var g = Graphics.FromImage(bitmap))
                using (var pen = new Pen(index == 0 ? Color.Goldenrod : Color.LightSteelBlue, 1.35f))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.ScaleTransform(side / 16f, side / 16f);
                    pen.LineJoin = LineJoin.Round;
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    if (index == 0) // Folder
                    {
                        g.DrawPolygon(pen, new[] { new Point(1, 3), new Point(6, 3), new Point(8, 5),
                            new Point(15, 5), new Point(15, 13), new Point(1, 13) });
                        g.DrawLine(pen, 1, 7, 15, 7);
                    }
                    else if (index == 1) // Document with folded corner
                    {
                        g.DrawPolygon(pen, new[] { new Point(3, 1), new Point(9, 1), new Point(13, 5),
                            new Point(13, 15), new Point(3, 15) });
                        g.DrawLines(pen, new[] { new Point(9, 1), new Point(9, 5), new Point(13, 5) });
                    }
                    else // Symbolic link
                    {
                        g.TranslateTransform(8, 8);
                        g.RotateTransform(-45);
                        g.DrawArc(pen, -8, -3, 6, 6, 90, 180);
                        g.DrawArc(pen, 2, -3, 6, 6, -90, 180);
                        foreach (int y in new[] { -3, 3 })
                        {
                            g.DrawLine(pen, -5, y, -1, y);
                            g.DrawLine(pen, 1, y, 5, y);
                        }
                        g.DrawLine(pen, -4, 0, 4, 0);
                    }
                    icons.Images.Add(bitmap);
                }
            }
        }

        private string ItemCount => count + "项" + (session?.UseShellFiles == true ? "(SSH)" : "");

        private void Report(string message)
        {
            status.Text = operation != null ? "…" : message.StartsWith("失败") ? "失败" : ItemCount;
            status.ToolTipText = (session?.UseShellFiles == true ? "SSH 文件浏览兼容模式（通过远程命令操作）\n" : "") + message +
                (tasks.Active > 0 ? "\n正在处理 " + tasks.Active + " 项" : "") +
                (lastFailure == null ? "\n点击查看后台任务" : "\n点击查看诊断信息");
        }

        private static bool CanReconnect(Exception ex)
        {
            if (ex is SshAuthenticationException || ex is SftpPermissionDeniedException ||
                ex is SftpPathNotFoundException || ex is OperationCanceledException) return false;
            string message = ex.Message.ToLowerInvariant();
            if (message.Contains("host key") || message.Contains("fingerprint") || message.Contains("subsystem")) return false;
            return ex is SshConnectionException || ex is SshOperationTimeoutException ||
                ex is System.Net.Sockets.SocketException || ex is EndOfStreamException ||
                message.Contains("channel was closed") || message.Contains("channel is closed") ||
                message.Contains("connection was closed") || message.Contains("not connected");
        }

        private void DiscardConnection()
        {
            var previous = client;
            client = null;
            try { previous?.Dispose(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        // Serialize SFTP requests; the shell continues reading and writing independently.
        private async Task<bool> RunAsync(string message, Func<SftpChannel, CancellationToken, IProgress<string>, Task> work,
            string destination = null, string renamedFrom = null, string renamedTo = null)
        {
            if (!Idle) return false;
            var current = session;
            var source = operation = new CancellationTokenSource();
            var token = source.Token;
            UpdateActions();
            Report(message);
            IProgress<string> progress = new Progress<string>(s =>
            {
                if (operation == source && session == current) Report(s);
            });
            string result = null;
            string step = "连接", firstFailure = null, cwd = null;
            bool workStarted = false, workCompleted = false, delayed = false;
            lastFailure = null;
            try
            {
                var items = await Task.Run(async () =>
                {
                    for (int attempt = 0; ; attempt++)
                    {
                        token.ThrowIfCancellationRequested();
                        bool connecting = false;
                        try
                        {
                            if (client == null || !client.IsConnected)
                            {
                                DiscardConnection();
                                connecting = true;
                                client = current.CreateSftpClient(delayed);
                                step = current.UseShellFiles ? "打开 SSH 文件浏览兼容模式" : "建立 SFTP 独立连接";
                                await client.ConnectAsync(token).ConfigureAwait(false);
                                connecting = false;
                                if (delayed) current.RememberSftpDelay();
                                home = client.WorkingDirectory;
                            }
                            token.ThrowIfCancellationRequested();
                            string path = destination == "~" ? home : destination ?? folder ?? home;
                            // ChangeDirectory opens and closes a directory handle. Avoid the extra
                            // handle for the home directory, refreshes and post-operation reads.
                            if (path != client.WorkingDirectory)
                            {
                                step = "切换目录";
                                client.ChangeDirectory(path);
                            }
                            cwd = client.WorkingDirectory;
                            if (work != null && !workStarted)
                            {
                                step = message.TrimEnd('…');
                                workStarted = true;
                                await work(client, token, progress).ConfigureAwait(false);
                                workCompleted = true;
                            }
                            token.ThrowIfCancellationRequested();
                            step = current.UseShellFiles ? "通过 SSH 读取目录列表" : "读取目录列表";
                            return client.ListDirectory(cwd).Where(f => f.Name != "." && f.Name != ".." &&
                                f.FullName == SftpTransfer.Child(cwd, f.Name)).OrderByDescending(f => f.IsDirectory)
                                .ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                        }
                        catch (Exception ex)
                        {
                            bool transient = CanReconnect(ex);
                            bool authenticated = connecting && TerminalSession.SftpAuthenticated(client?.Native);
                            if (authenticated)
                            {
                                step = delayed ? "认证后启动 SFTP（延时模式）" : "认证后启动 SFTP";
                                var frames = new System.Diagnostics.StackTrace(ex).GetFrames();
                                if (frames != null && frames.Any(f => f.GetMethod()?.Name.Contains("RealPath") == true))
                                    step += "\n子步骤：解析主目录";
                                step += "\n服务端：" + client.Native.ConnectionInfo.ServerVersion;
                            }
                            delayed = transient && authenticated;
                            bool tryShell = attempt == 1 && authenticated && !workStarted &&
                                client.Native.ConnectionInfo.ServerVersion.IndexOf("dropbear", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                ex.Message.IndexOf("Channel was closed", StringComparison.OrdinalIgnoreCase) >= 0;
                            if (transient || connecting) DiscardConnection();
                            if (connecting && current.UseShellFiles) current.UseShellFiles = false;
                            if (tryShell && !token.IsCancellationRequested)
                            {
                                current.UseShellFiles = true;
                                delayed = false;
                                progress.Report("正在尝试 SSH 文件浏览…");
                                continue;
                            }
                            if (!transient || attempt != 0 || token.IsCancellationRequested ||
                                (workStarted && !workCompleted)) throw;
                            firstFailure = step + "\n原因：" + ex.Message;
                            progress.Report(delayed ? "正在尝试延时启动 SFTP…" : "通道中断，正在重连…");
                            await Task.Delay(900, token).ConfigureAwait(false);
                        }
                    }
                }, token);
                if (session != current || IsDisposed) return false;
                bool sameDirectory = folder == cwd;
                folder = cwd;
                address.Text = folder;
                address.SelectionStart = address.TextLength;
                RefreshEntries(items, sameDirectory, renamedFrom, renamedTo);
                result = ItemCount;
                return true;
            }
            catch (Exception ex)
            {
                if (session != current || IsDisposed) return false;
                string detail = ex.Message;
                if (detail.IndexOf("Host key", StringComparison.OrdinalIgnoreCase) >= 0)
                    detail = "主机指纹验证失败，已拒绝连接。";
                if (workCompleted) detail = "操作已完成，仅刷新失败。 " + detail;
                else if (workStarted) detail = "请先刷新并确认操作结果。 " + detail;
                if (firstFailure != null) detail += "\n\n首次失败：" + firstFailure;
                result = token.IsCancellationRequested ? "已取消" : "失败步骤：" + step + "\n异常类型：" +
                    ex.GetType().Name + "\n原因：" + detail;
                if (!token.IsCancellationRequested) lastFailure = result;
                address.Text = folder ?? "";
                if (work != null && !token.IsCancellationRequested)
                    MessageBox.Show(this, result, "SFTP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            finally
            {
                operation = null;
                source.Dispose();
                if (session != current || IsDisposed)
                {
                    DisposeClient();
                    if (session != null && !IsDisposed) InitialListing = RunAsync("正在读取目录…", null);
                }
                else
                {
                    Report(result);
                    UpdateActions();
                }
            }
        }

        private void RefreshEntries(RemoteEntry[] files, bool sameDirectory, string renamedFrom, string renamedTo)
        {
            var top = sameDirectory ? entries.TopItem : null;
            int topIndex = top?.Index ?? 0;
            var focused = sameDirectory ? entries.FocusedItem : null;
            int selectedIndex = sameDirectory && entries.SelectedIndices.Count > 0 ? entries.SelectedIndices[0] : -1;
            var selected = entries.SelectedItems.Cast<ListViewItem>().ToArray();
            entries.BeginUpdate();
            try
            {
                count = files.Length;
                if (!sameDirectory || entries.Items.Count == 0)
                {
                    entries.Items.Clear();
                    entries.Items.Add(new ListViewItem("...", 0) { ToolTipText = "返回上级目录" });
                    foreach (var file in files) entries.Items.Add(CreateEntry(file));
                    return;
                }

                // Reuse surviving rows, including the one that moved after a rename.
                var names = new System.Collections.Generic.HashSet<string>(files.Select(f => f.Name), StringComparer.Ordinal);
                ListViewItem moved = null;
                for (int i = entries.Items.Count - 1; i > 0; i--)
                {
                    var row = entries.Items[i];
                    if (row.Text == renamedFrom)
                    {
                        moved = row;
                        row.Remove();
                    }
                    else if (!names.Contains(row.Text)) row.Remove();
                }
                for (int i = 0; i < files.Length; i++)
                {
                    var file = files[i];
                    int index = i + 1;
                    if (file.Name == renamedTo && moved != null)
                    {
                        moved.Text = file.Name;
                        UpdateEntry(moved, file);
                        entries.Items.Insert(index, moved);
                    }
                    else if (index < entries.Items.Count && entries.Items[index].Text == file.Name)
                        UpdateEntry(entries.Items[index], file);
                    else entries.Items.Insert(index, CreateEntry(file));
                }
                while (entries.Items.Count > files.Length + 1) entries.Items.RemoveAt(entries.Items.Count - 1);
                foreach (var item in selected)
                    if (item.ListView == entries) item.Selected = true;
                if (focused?.ListView == entries) focused.Focused = true;
                if (selectedIndex > 0 && entries.SelectedItems.Count == 0 && files.Length > 0)
                {
                    var neighbor = entries.Items[Math.Min(files.Length, selectedIndex)];
                    neighbor.Selected = neighbor.Focused = true;
                }
            }
            finally
            {
                entries.EndUpdate();
                FitColumns(this, EventArgs.Empty);
                if (sameDirectory && entries.Items.Count > 0)
                    entries.TopItem = top?.ListView == entries ? top : entries.Items[Math.Min(topIndex, entries.Items.Count - 1)];
            }
        }

        private static ListViewItem CreateEntry(RemoteEntry file)
        {
            var row = new ListViewItem(file.Name);
            row.SubItems.Add("");
            UpdateEntry(row, file);
            return row;
        }

        private static void UpdateEntry(ListViewItem row, RemoteEntry file)
        {
            row.Tag = file;
            int image = file.IsSymbolicLink ? 2 : file.IsDirectory ? 0 : 1;
            if (row.ImageIndex != image) row.ImageIndex = image;
            row.ToolTipText = file.Name + "\n" + file.LastWriteTime + "   " + SftpPropertiesForm.Mode(file);
            string length = file.IsDirectory ? "" : file.IsSymbolicLink ? "链接" : FormatSize(file.Length);
            if (row.SubItems[1].Text != length) row.SubItems[1].Text = length;
        }

        private static string FormatSize(long bytes)
        {
            double value = bytes;
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            while (value >= 1024 && i < units.Length - 1) { value /= 1024; i++; }
            return value.ToString("0.#") + " " + units[i];
        }

        private async void Navigate(string path) => await RunAsync("正在读取目录…", null, path);
        private void UpClick(object sender, EventArgs e) => Navigate(SftpParent());
        private string SftpParent() => folder.Substring(0, Math.Max(1, folder.LastIndexOf('/')));
        private void RefreshClick(object sender, EventArgs e) => Navigate(folder);

        private void AddressKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter && e.KeyCode != Keys.Escape) return;
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Escape) address.Text = folder;
            else
            {
                string path = address.Text;
                if (path.Length == 0) path = "~";
                if (path != "~" && !path.StartsWith("/")) path = (folder ?? ".").TrimEnd('/') + "/" + path;
                Navigate(path);
            }
        }

        private void OpenEntry(object sender, EventArgs e)
        {
            if (Idle && entries.SelectedItems.Count == 1 && Selected.Length == 0) { UpClick(sender, e); return; }
            if (!Idle || Selected.Length != 1) return;
            var item = Selected[0];
            if (item.IsDirectory || item.IsSymbolicLink) Navigate(item.FullName);
            else if (item.IsRegularFile && item.Length <= 1024 * 1024) EditText(sender, e);
            else DownloadClick(sender, e);
        }

        private void FilesKeyDown(object sender, KeyEventArgs e)
        {
            if (!Idle) return;
            switch (e.KeyData)
            {
                case Keys.Back: UpClick(sender, e); break;
                case Keys.F5: RefreshClick(sender, e); break;
                case Keys.F2: RenameClick(sender, e); break;
                case Keys.Delete: DeleteClick(sender, e); break;
                case Keys.Alt | Keys.Enter: PropertiesClick(sender, e); break;
                default: return;
            }
            e.SuppressKeyPress = true;
        }

        private void RenameClick(object sender, EventArgs e)
        {
            if (Idle && Selected.Length == 1) entries.SelectedItems.Cast<ListViewItem>().First(i => i.Tag != null).BeginEdit();
        }

        private void BeforeRename(object sender, LabelEditEventArgs e) => e.CancelEdit = entries.Items[e.Item].Tag == null;

        private void AfterRename(object sender, LabelEditEventArgs e)
        {
            e.CancelEdit = true;
            if (e.Label == null || !Idle) return;
            var file = (RemoteEntry)entries.Items[e.Item].Tag;
            string name = e.Label;
            if (name == file.Name) return;
            BeginInvoke(new Action(async () =>
            {
                await RunAsync("正在重命名…", (s, token, progress) =>
                {
                    string target = SftpTransfer.Child(folder, name);
                    if (s.Exists(target)) throw new IOException("已存在同名项目。");
                    return s.RenameFileAsync(file.FullName, target, token);
                }, renamedFrom: file.Name, renamedTo: name);
            }));
        }

        private async void DeleteClick(object sender, EventArgs e)
        {
            var files = Selected;
            if (!Idle || files.Length == 0) return;
            string names = string.Join("\n", files.Take(5).Select(f => f.Name));
            if (files.Length > 5) names += "\n…";
            if (MessageBox.Show(this, "永久删除以下 " + files.Length + " 项\n\n" + names,
                "SFTP 删除", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            await RunAsync("正在删除…", async (s, token, progress) =>
            {
                foreach (var file in files)
                {
                    token.ThrowIfCancellationRequested();
                    await SftpTransfer.DeleteTree(s, s.Get(file.FullName), token);
                }
            });
        }

        private async void PropertiesClick(object sender, EventArgs e)
        {
            if (!Idle || Selected.Length != 1) return;
            var file = Selected[0];
            using (var dialog = new SftpPropertiesForm(file))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                short mode = dialog.Permissions;
                await RunAsync("正在修改权限…", (s, token, progress) =>
                {
                    var current = s.Get(file.FullName);
                    if (current.IsSymbolicLink) throw new IOException("不修改符号链接的权限。");
                    s.SetMode(current, mode);
                    return Task.CompletedTask;
                });
            }
        }

        private void FilesDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = Idle && folder != null && e.Data.GetDataPresent(DataFormats.FileDrop)
                ? e.AllowedEffect & DragDropEffects.Copy : DragDropEffects.None;
        }

        private void FilesDropped(object sender, DragEventArgs e)
        {
            if (Idle && folder != null && e.Data.GetData(DataFormats.FileDrop) is string[] paths) Upload(paths);
        }

        private void UploadClick(object sender, EventArgs e)
        {
            using (var picker = new OpenFileDialog { Multiselect = true, Title = "上传到 " + folder })
                if (picker.ShowDialog(this) == DialogResult.OK) Upload(picker.FileNames);
        }

    }
}
