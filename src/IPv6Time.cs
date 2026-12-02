using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace NetInfoCheckerX
{
    public partial class IPv6Time : Form
    {
        public IPv6Time()
        {
            InitializeComponent();
        }

        private void IPv6Time_Load(object sender, EventArgs e)
        {
            using (Graphics g = this.CreateGraphics())
            {
                if (g.DpiX > 96)
                {
                    Font modernFont = new Font("Cascadia Mono", 10.5F, FontStyle.Regular);

                    richTextBox1.Font = modernFont;
                }
            }
            RefreshIPv6Info();
        }

        private bool _refreshing;

        private async void RefreshIPv6Info()
        {
            if (_refreshing) return;
            _refreshing = true;
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine($"    >>>> 刷新时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                sb.AppendLine("=".PadLeft(64, '='));

                await Task.Run(() => GetIPv6InfoFromNetsh(sb));
                if (!IsDisposed && !Disposing)
                    richTextBox1.Text = sb.ToString();
            }
            catch (Exception ex)
            {
                string errorMessage = $"获取IPv6信息时出错:\n{ex.Message}";
                if (!IsDisposed && !Disposing)
                    richTextBox1.Text = errorMessage;
            }
            finally
            {
                _refreshing = false;
            }
        }
        private void GetIPv6InfoFromNetsh(StringBuilder sb)
        {
            byte[] bytes = RunNetshCommand();
            string output;
            try { output = new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException) { output = Encoding.GetEncoding(936).GetString(bytes); }
            ParseNetshOutput(output.TrimStart('\uFEFF'), sb);
        }

        private byte[] RunNetshCommand()
        {
            try
            {
                using (Process process = new Process())
                {
                    process.StartInfo.FileName = "netsh";
                    process.StartInfo.Arguments = "interface ipv6 show addresses";
                    process.StartInfo.UseShellExecute = false;
                    process.StartInfo.RedirectStandardOutput = true;
                    process.StartInfo.CreateNoWindow = true;
                    process.Start();
                    using (var buffer = new MemoryStream())
                    {
                        process.StandardOutput.BaseStream.CopyTo(buffer);
                        process.WaitForExit();
                        return buffer.ToArray();
                    }
                }
            }
            catch
            {
                return Array.Empty<byte>();
            }
        }

        private void ParseNetshOutput(string output, StringBuilder sb)
        {
            string[] lines = output.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            string lastInterfaceName = "";
            bool interfaceHeaderPrinted = false;

            foreach (string line in lines)
            {
                string trimmedLine = line.Trim();
                if (string.IsNullOrEmpty(trimmedLine)) continue;

                if (trimmedLine.StartsWith("接口") || trimmedLine.StartsWith("Interface"))
                {
                    lastInterfaceName = trimmedLine;
                    interfaceHeaderPrinted = false;
                    continue;
                }

                if (trimmedLine.Contains("---") || trimmedLine.Contains("地址类型")) continue;

                if (trimmedLine.Contains(":") && !trimmedLine.Equals(lastInterfaceName))
                {
                    string normalized = System.Text.RegularExpressions.Regex.Replace(trimmedLine, @"\s+", " ");
                    string[] parts = normalized.Split(' ');

                    if (parts.Length >= 4)
                    {
                        string ipAddress = parts[parts.Length - 1];

                        if (ipAddress == "::1" || ipAddress.StartsWith("fe80", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (!interfaceHeaderPrinted && !string.IsNullOrEmpty(lastInterfaceName))
                        {
                            sb.AppendLine($"\r\n>>> {lastInterfaceName}");
                            interfaceHeaderPrinted = true;
                        }

                        string type = parts[0];
                        string status = parts[1];
                        string life = parts[2];

                        sb.AppendLine($"    [{type}] 状态: {status} | 寿命: {life}");
                        sb.AppendLine($"    └─ {ipAddress}");
                    }
                }
            }
        }

        private void timer1_Tick_1(object sender, EventArgs e)
        {
            RefreshIPv6Info();
        }

        private void IPv6Time_FormClosing(object sender, FormClosingEventArgs e)
        {
            timer1.Stop();
            this.Dispose();
        }
    }
}
