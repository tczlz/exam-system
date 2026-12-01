using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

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

        /// <summary>本机局域网 IPv4；登录界面显示并随截图留存。</summary>
        public static string LocalIPv4
        {
            get
            {
                try
                {
                    var nics = NetworkInterface.GetAllNetworkInterfaces()
                        .Where(n => n.OperationalStatus == OperationalStatus.Up
                            && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                            && !IsVirtualAdapter(n.Name))
                        .OrderBy(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : 1);
                    foreach (var nic in nics)
                    {
                        var ip = nic.GetIPProperties().UnicastAddresses
                            .Select(a => a.Address)
                            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
                        if (ip != null) return ip.ToString();
                    }
                }
                catch { }
                return "未识别";
            }
        }

        /// <summary>按服务器地址选择实际出口网卡的 IPv4。</summary>
        public static string LocalIPv4ForUrl(string url)
        {
            try
            {
                var uri = new Uri(url);
                using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    socket.Connect(uri.Host, uri.Port);
                    var ep = socket.LocalEndPoint as IPEndPoint;
                    if (ep != null && !IPAddress.IsLoopback(ep.Address)) return ep.Address.ToString();
                }
            }
            catch { }
            return LocalIPv4;
        }

        private static bool IsVirtualAdapter(string name)
        {
            var n = (name ?? "").ToLowerInvariant();
            return n.Contains("vmware") || n.Contains("virtualbox") || n.Contains("vethernet")
                || n.Contains("hyper-v") || n.Contains("tap") || n.Contains("loopback")
                || n.Contains("bluetooth") || n.Contains("vpn");
        }

        /// <summary>按当前屏幕原始分辨率截屏并压缩为 JPEG（Base64），左上角写入取证信息。</summary>
        public static string CaptureBase64(string reason, string studentName, string studentCode, long quality = 55)
        {
            try
            {
                var bounds = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                using (var full = new Bitmap(bounds.Width, bounds.Height))
                {
                    using (var g = Graphics.FromImage(full))
                    {
                        g.CopyFromScreen(bounds.X, bounds.Y, 0, 0, bounds.Size);
                        DrawCaptureStamp(g, reason, studentName, studentCode);
                    }

                    using (var ms = new MemoryStream())
                    {
                        var codec = GetJpegCodec();
                        var encParams = new EncoderParameters(1);
                        encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                        if (codec != null) full.Save(ms, codec, encParams);
                        else full.Save(ms, ImageFormat.Jpeg);
                        return Convert.ToBase64String(ms.ToArray());
                    }
                }
            }
            catch
            {
                return null; // 取证失败不阻断考试
            }
        }

        /// <summary>在截图左上角写入计算机 IP、学生姓名学号、截图原因和时间；无背景色。</summary>
        private static void DrawCaptureStamp(Graphics g, string reason, string studentName, string studentCode)
        {
            try
            {
                string[] lines =
                {
                    "IP地址：" + LocalIPv4,
                    "学生：" + (studentName ?? "") + "　学号：" + (studentCode ?? ""),
                    "截图原因：" + (reason ?? ""),
                    "截图时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                };
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (var font = new Font("Microsoft YaHei", 24f, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    int pad = 8;
                    int lineH = (int)Math.Ceiling(font.GetHeight(g)) + 2;
                    using (var shadow = new SolidBrush(Color.FromArgb(180, 0, 0, 0)))
                    using (var brush = new SolidBrush(Color.White))
                    {
                        for (int i = 0; i < lines.Length; i++)
                        {
                            float y = pad + i * lineH;
                            g.DrawString(lines[i], font, shadow, pad + 1, y + 1);
                            g.DrawString(lines[i], font, brush, pad, y);
                        }
                    }
                }
            }
            catch { }
        }

        private static ImageCodecInfo GetJpegCodec()
        {
            foreach (var c in ImageCodecInfo.GetImageEncoders())
                if (c.FormatID == ImageFormat.Jpeg.Guid) return c;
            return null;
        }
    }
}
