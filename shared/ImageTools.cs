using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace NodeChat
{
    /// <summary>
    /// 图片压缩 / data URL 互转。cli 与 desktop 共用同一份底层实现：
    /// · ToDataUrl(path, maxLen, maxDim)     —— cli 设置头像：小图直传，大图缩放 + JPEG 压缩，限制 data URL 总长
    /// · ToAvatarDataUrl(path, maxDim, maxB64) —— desktop 更换头像：缩放 + JPEG 压缩，限制 base64 长度
    /// </summary>
    internal static class ImageTools
    {
        /// <summary>cli 语义：把本地图片压成 data URL，保证总长度不超过 maxLen</summary>
        public static string ToDataUrl(string path, int maxLen, int maxDim)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("图片文件不存在：" + path, path);
            byte[] raw = File.ReadAllBytes(path);
            string direct = "data:" + MimeOf(path) + ";base64," + Convert.ToBase64String(raw);
            if (direct.Length <= maxLen) return direct;

            using (Image img = Image.FromFile(path))
            {
                int dim = maxDim;
                for (int round = 0; round < 6; round++)
                {
                    using (Bitmap scaled = Resize(img, dim))
                    {
                        foreach (int quality in new[] { 82, 72, 62, 50 })
                        {
                            string url = "data:image/jpeg;base64," +
                                         Convert.ToBase64String(EncodeJpeg(scaled, quality));
                            if (url.Length <= maxLen) return url;
                        }
                    }
                    dim = Math.Max(96, dim * 3 / 4);
                }
            }
            throw new ArgumentException("图片压到最小仍超过 " + maxLen + " 字符，请换一张小一点的图");
        }

        /// <summary>desktop 语义：把本地图片压成 data URL，保证 base64 长度不超过 maxB64</summary>
        public static string ToAvatarDataUrl(string path, int maxDim, int maxB64)
        {
            byte[] raw = File.ReadAllBytes(path);
            using (MemoryStream ms = new MemoryStream(raw))
            using (Image src = Image.FromStream(ms))
            {
                int dim = maxDim;
                while (true)
                {
                    using (Bitmap bmp = Scale(src, dim, dim))
                    {
                        for (int q = 88; q >= 30; q -= 6)
                        {
                            byte[] jpeg = EncodeJpeg(bmp, q);
                            string b64 = Convert.ToBase64String(jpeg);
                            if (b64.Length <= maxB64) return "data:image/jpeg;base64," + b64;
                        }
                    }
                    if (dim <= 240) break;
                    dim = dim * 2 / 3;
                }
            }
            throw new InvalidOperationException("图片太大，压缩后仍超过上限，请换一张小一点的图");
        }

        private static string MimeOf(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".gif": return "image/gif";
                case ".webp": return "image/webp";
                case ".bmp": return "image/bmp";
                default: return "image/png";
            }
        }

        private static Bitmap Resize(Image src, int maxDim)
        {
            double scale = Math.Min(1.0, (double)maxDim / Math.Max(src.Width, src.Height));
            int w = Math.Max(1, (int)Math.Round(src.Width * scale));
            int h = Math.Max(1, (int)Math.Round(src.Height * scale));
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.White);
                g.DrawImage(src, 0, 0, w, h);
            }
            return bmp;
        }

        public static Bitmap Scale(Image src, int maxW, int maxH)
        {
            double sw = src.Width;
            double sh = src.Height;
            double k = Math.Min(1.0, Math.Min(maxW / sw, maxH / sh));
            int w = Math.Max(1, (int)Math.Round(sw * k));
            int h = Math.Max(1, (int)Math.Round(sh * k));
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.White);
                g.DrawImage(src, 0, 0, w, h);
            }
            return bmp;
        }

        public static byte[] EncodeJpeg(Bitmap bmp, int quality)
        {
            ImageCodecInfo jpeg = null;
            foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders())
            {
                if (c.FormatID == ImageFormat.Jpeg.Guid) { jpeg = c; break; }
            }
            using (EncoderParameters p = new EncoderParameters(1))
            {
                p.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality);
                using (MemoryStream ms = new MemoryStream())
                {
                    if (jpeg != null) bmp.Save(ms, jpeg, p);
                    else bmp.Save(ms, ImageFormat.Jpeg);
                    return ms.ToArray();
                }
            }
        }

        /// <summary>data URL → 缩放后的图片（失败返回 null）</summary>
        public static Image FromDataUrl(string url, int maxW, int maxH)
        {
            try
            {
                if (string.IsNullOrEmpty(url)) return null;
                int comma = url.IndexOf(',');
                if (comma < 0) return null;
                byte[] bytes = Convert.FromBase64String(url.Substring(comma + 1));
                using (MemoryStream ms = new MemoryStream(bytes))
                using (Image img = Image.FromStream(ms))
                {
                    return Scale(img, maxW, maxH);
                }
            }
            catch { return null; }
        }

        public static void SaveDataUrl(string url, string path)
        {
            int comma = url.IndexOf(',');
            if (comma < 0) throw new FormatException("不是有效的图片数据");
            byte[] bytes = Convert.FromBase64String(url.Substring(comma + 1));
            File.WriteAllBytes(path, bytes);
        }

        /// <summary>按最长边缩放并居中裁成正方形（头像用）</summary>
        public static Bitmap Square(Image src, int size)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                double k = Math.Max((double)size / src.Width, (double)size / src.Height);
                int w = (int)Math.Ceiling(src.Width * k);
                int h = (int)Math.Ceiling(src.Height * k);
                g.DrawImage(src, new Rectangle((size - w) / 2, (size - h) / 2, w, h));
            }
            return bmp;
        }
    }
}
