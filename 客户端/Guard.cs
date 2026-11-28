using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace ExamSystem.Client
{
    /// <summary>考试环境辅助：屏幕截屏取证、机器标识</summary>
    public static class Guard
    {
        public static string MachineName
        {
            get
            {
                try { return Environment.MachineName; }
                catch { return "unknown"; }
            }
        }

        /// <summary>截取当前屏幕并压缩为 JPEG（Base64），用于违规取证</summary>
        public static string CaptureBase64(int maxWidth = 1280, long quality = 55)
        {
            try
            {
                var bounds = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                using (var full = new Bitmap(bounds.Width, bounds.Height))
                {
                    using (var g = Graphics.FromImage(full))
                        g.CopyFromScreen(bounds.X, bounds.Y, 0, 0, bounds.Size);

                    double scale = bounds.Width > maxWidth ? (double)maxWidth / bounds.Width : 1.0;
                    int w = (int)(bounds.Width * scale), h = (int)(bounds.Height * scale);
                    using (var small = new Bitmap(w, h))
                    {
                        using (var g = Graphics.FromImage(small))
                            g.DrawImage(full, 0, 0, w, h);

                        using (var ms = new MemoryStream())
                        {
                            var codec = GetJpegCodec();
                            var encParams = new EncoderParameters(1);
                            encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                            if (codec != null) small.Save(ms, codec, encParams);
                            else small.Save(ms, ImageFormat.Jpeg);
                            return Convert.ToBase64String(ms.ToArray());
                        }
                    }
                }
            }
            catch
            {
                return null; // 取证失败不阻断考试
            }
        }

        private static ImageCodecInfo GetJpegCodec()
        {
            foreach (var c in ImageCodecInfo.GetImageEncoders())
                if (c.FormatID == ImageFormat.Jpeg.Guid) return c;
            return null;
        }
    }
}
