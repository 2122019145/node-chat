using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace NodeChat
{
    /// <summary>
    /// 头像缓存：用户名 + data URL 指纹 -> 圆形位图。
    /// 避免每帧都解码 base64（消息多时会让滚动卡顿）。
    /// 图片编解码的公用实现在仓库 shared/ImageTools.cs（cli 与 desktop 共用）。
    /// </summary>
    internal static class AvatarCache
    {
        private static readonly Dictionary<string, Image> cache =
            new Dictionary<string, Image>();
        private static readonly Dictionary<string, string> keys =
            new Dictionary<string, string>();

        public static Image Get(string user, string dataUrl, int size)
        {
            if (string.IsNullOrEmpty(user)) user = "?";
            string key = size + "|" + (dataUrl == null ? "" : dataUrl.Length + ":" + dataUrl.GetHashCode().ToString());
            string id = user + "@" + size;
            Image hit;
            if (cache.TryGetValue(id, out hit))
            {
                string old;
                if (keys.TryGetValue(id, out old) && old == key) return hit;
            }

            Image img = null;
            if (!string.IsNullOrEmpty(dataUrl))
            {
                Image raw = ImageTools.FromDataUrl(dataUrl, size * 2, size * 2);
                if (raw != null) img = ImageTools.Square(raw, size);
            }
            cache[id] = img;
            keys[id] = key;
            if (hit != null && !ReferenceEquals(hit, img)) { try { hit.Dispose(); } catch { } }
            return img;
        }
    }

    /// <summary>“另存图片”对话框：大图查看与消息右键共用同一套流程</summary>
    internal static class ImageSave
    {
        /// <param name="flattenOnWhite">JPEG 分支是否先铺白底重编码（大图查看器保持原行为）</param>
        public static void Save(IWin32Window owner, string dataUrl, Image image, bool flattenOnWhite)
        {
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Filter = "PNG 图片|*.png|JPEG 图片|*.jpg";
                dlg.FileName = "node-chat-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png";
                if (dlg.ShowDialog(owner) != DialogResult.OK) return;
                try
                {
                    if (dlg.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                    {
                        if (image == null) throw new FormatException("图片已失效");
                        if (flattenOnWhite)
                        {
                            using (Bitmap bmp = new Bitmap(image.Width, image.Height))
                            {
                                using (Graphics g = Graphics.FromImage(bmp))
                                {
                                    g.Clear(Color.White);
                                    g.DrawImage(image, 0, 0, image.Width, image.Height);
                                }
                                bmp.Save(dlg.FileName, ImageFormat.Jpeg);
                            }
                        }
                        else
                        {
                            image.Save(dlg.FileName, ImageFormat.Jpeg);
                        }
                    }
                    else
                    {
                        ImageTools.SaveDataUrl(dataUrl, dlg.FileName);
                    }
                    MessageBox.Show(owner, "图片已保存", "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(owner, ex.Message, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
    }
}
