using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace NetInfoCheckerX
{
    public partial class FindMAC : Form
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
        public FindMAC()
        {
            InitializeComponent();
        }

        private string GetCleanMAC()
        {
            string raw = txtMAC.Text.Trim().ToUpper();
            return Regex.Replace(raw, @"[^0-9A-F]", "");
        }

        private CancellationTokenSource _searchCts;

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _searchCts?.Cancel();
            base.OnFormClosed(e);
        }

        private void chkTop_CheckedChanged(object sender, EventArgs e)
        {
            this.TopMost = chkTop.Checked;
            if (chkTop.Checked)
            {
                chkTop.Text = "已顶";
            }
            else
            {
                chkTop.Text = "置顶";
            }
        }
        private async Task ApplyFindMACThemeAsync()
        {

            bool isLight = Global.isThemelight;
            Color contrastColor = isLight ? Color.Black : Color.White;
            Color textBack = isLight ? Global.colorWhite : Global.themeBlack;
            Color yumeyoColor = isLight ? Global.Yumeyo : Global.Yumeyo2;
            Color btnDarkBack = Color.FromArgb(60, 60, 60);

            this.BackColor = isLight ? Global.themeLight : Global.themeBlack;

            if (lblTip != null)
            {
                lblTip.ForeColor = yumeyoColor;
            }

            Control[] textBoxes = { txtMAC, txtResult };
            foreach (var t in textBoxes)
            {
                if (t != null)
                {
                    t.ForeColor = contrastColor;
                    t.BackColor = textBack;
                }
            }

            Control[] buttons = { btnOK, btnPaste };
            foreach (var b in buttons)
            {
                if (b != null && b is Button btn)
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
                        btn.FlatAppearance.MouseOverBackColor = Global.Yumeyo2;
                    }
                }
            }

            if (chkTop != null)
            {
                chkTop.ForeColor = contrastColor;
                chkTop.BackColor = Color.Transparent;
            }
        }
        private void FindMAC_Load(object sender, EventArgs e)
        {
            this.MinimumSize = this.Size;
            this.MouseDown += MyMouseDown;
            lblTip.MouseDown += MyMouseDown;

            _ = ApplyFindMACThemeAsync();
        }

        private void btnPaste_Click(object sender, EventArgs e)
        {
            if (ClipboardHelper.TryGetText(out string clipText) && !string.IsNullOrEmpty(clipText))
            {
                clipText = Regex.Replace(clipText, @"[^0-9a-fA-F\-\:]", "");

                txtMAC.Text = clipText;
                lblTip.Text = $"已从剪贴板粘贴";
            }
        }
        private void btnOK_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                DoMacSearch(true);
            }
            else if (e.Button == MouseButtons.Right)
            {
                DoMacSearch(false);
            }
        }

        private void DoMacSearch(bool useCsv)
        {
            string cleanMac = GetCleanMAC();
            if (string.IsNullOrWhiteSpace(cleanMac) || cleanMac.Length < 6)
            {
                lblTip.Text = "内容无效（至少需要6位）";
                return;
            }

            if (useCsv)
            {
                RunMACSearch("oui.csv", cleanMac, true);
            }
            else
            {
                RunMACSearch("oui.txt", cleanMac, false);
            }
        }

        private async void RunMACSearch(string fileName, string cleanMac, bool isCSV)
        {
            _searchCts?.Cancel();
            string filePath = Path.Combine(Application.StartupPath, fileName);
            if (!File.Exists(filePath))
            {
                lblTip.Text = $"找不到数据库文件: {fileName}";
                return;
            }

            int dbId = isCSV ? 1 : 2;
            lblTip.Text = $"正在查询 [{dbId}]: {cleanMac}";
            txtResult.Clear();
            txtResult.Text = "请等待...";

            var cts = new CancellationTokenSource();
            _searchCts = cts;
            try
            {
                string resultLine = await Task.Run(() => IPv4ScanVendorDatabase.LookupFile(filePath, isCSV, cleanMac.Substring(0, Math.Min(12, cleanMac.Length))));
                if (cts.IsCancellationRequested || IsDisposed) return;

                if (!string.IsNullOrEmpty(resultLine))
                {
                    txtResult.Text = resultLine.Trim();
                    lblTip.Text = $"查询结果 [{dbId}]: {cleanMac}";
                }
                else
                {
                    txtResult.Text = "数据库中未找到该 MAC 地址。";
                    lblTip.Text = $"查询完毕(未命中)";
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (cts.IsCancellationRequested || IsDisposed) return;
                lblTip.Text = "查询出错啦~";
                txtResult.Text = ex.Message;
            }
            finally
            {
                if (ReferenceEquals(_searchCts, cts)) _searchCts = null;
                cts.Dispose();
            }
        }

        private void txtMAC_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                string cleanMac = GetCleanMAC();

                if (string.IsNullOrWhiteSpace(cleanMac) || cleanMac.Length < 6)
                {
                    lblTip.Text = "内容无效（至少需要6位）";
                    return;
                }

                RunMACSearch("oui.csv", cleanMac, true);
            }
        }

        private void btnPaste_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                string cleanMac = GetCleanMAC();

                if (string.IsNullOrWhiteSpace(cleanMac) || cleanMac.Length < 6)
                {
                    lblTip.Text = "内容无效（至少需要6位）";
                    return;
                }

                RunMACSearch("oui.csv", cleanMac, true);
            }
        }

    }
}
