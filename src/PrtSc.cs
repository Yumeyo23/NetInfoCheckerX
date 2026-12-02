using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace NetInfoCheckerX
{
    internal class PrtSc
    {
        public static void CaptureScreen(Form form, bool showDialog = false)
        {
            try
            {
                Screen currentScreen = Screen.FromControl(form);
                Rectangle bounds = currentScreen.Bounds;

                using (Bitmap bitmap = new Bitmap(bounds.Width, bounds.Height))
                {
                    using (Graphics g = Graphics.FromImage(bitmap))
                    {
                        g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);

                        float fontSize = bounds.Height * 0.02f;
                        Font waterFont = new Font("微软雅黑", fontSize, FontStyle.Bold);
                        if (waterFont.Name != "微软雅黑")
                        {
                            waterFont.Dispose();
                            waterFont = new Font(FontFamily.GenericSansSerif, fontSize, FontStyle.Bold);
                        }

                        using (waterFont)
                        {
                            string text = Global.exeName + " " + Global.Version;
                            SizeF size = g.MeasureString(text, waterFont);
                            float x = (bounds.Width - size.Width) / 2;
                            float y = bounds.Height - size.Height - (bounds.Height * 0.03f);

                            const int padding = 3;
                            using (var watermark = new Bitmap((int)Math.Ceiling(size.Width) + padding * 2,
                                (int)Math.Ceiling(size.Height) + padding * 2, PixelFormat.Format32bppArgb))
                            using (Graphics layer = Graphics.FromImage(watermark))
                            using (var edgeBrush = new SolidBrush(Color.FromArgb(180, Color.White)))
                            using (var shadowBrush = new SolidBrush(Color.FromArgb(120, Color.White)))
                            using (var mainBrush = new SolidBrush(Global.Yumeyo))
                            using (var opacity = new ImageAttributes())
                            {
                                layer.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                                layer.DrawString(text, waterFont, shadowBrush, padding + 1.5f, padding + 1.5f);
                                layer.DrawString(text, waterFont, edgeBrush, padding - 1, padding - 1);
                                layer.DrawString(text, waterFont, edgeBrush, padding + 1, padding + 1);
                                layer.DrawString(text, waterFont, mainBrush, padding, padding);
                                // 合成后再统一降低不透明度，避免描边和阴影叠加处超过 34%。
                                opacity.SetColorMatrix(new ColorMatrix { Matrix33 = 0.34f });
                                var destination = new Rectangle((int)Math.Round(x) - padding,
                                    (int)Math.Round(y) - padding, watermark.Width, watermark.Height);
                                g.DrawImage(watermark, destination, 0, 0, watermark.Width, watermark.Height,
                                    GraphicsUnit.Pixel, opacity);
                            }
                        }
                    }

                    DateTime capturedAt = DateTime.Now;
                    string fileName = ScreenshotNoteDialog.BuildFileName(Environment.MachineName, string.Empty, capturedAt);
                    string fullPath = "";

                    if (showDialog)
                    {
                        using (SaveFileDialog sfd = new SaveFileDialog())
                        {
                            sfd.FileName = fileName;
                            sfd.Filter = "PNG图片|*.png";
                            sfd.Title = "请选择保存位置";

                            if (sfd.ShowDialog() == DialogResult.OK)
                            {
                                fullPath = sfd.FileName;
                            }
                            else
                            {
                                return;
                            }
                        }
                    }
                    else
                    {
                        using (var noteDialog = new ScreenshotNoteDialog(capturedAt))
                        {
                            noteDialog.TopMost = form.TopMost;
                            noteDialog.ShowDialog(form);
                            if (noteDialog.CancelScreenshot) return;
                            fileName = noteDialog.FileName;
                        }
                        string desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                        fullPath = Path.Combine(desktopPath, fileName);
                    }

                    bitmap.Save(fullPath, System.Drawing.Imaging.ImageFormat.Png);
                    MessageBox.Show($"截图成功！已存至：\n{fullPath}", "截图成功了", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"截图失败：{ex.Message}", "截图出错了", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
