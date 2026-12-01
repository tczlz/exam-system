using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace ExamSystem.Common
{
    /// <summary>考试码解码结果</summary>
    public class ExamCodeInfo
    {
        public int Version { get; set; }
        public int Session { get; set; }
        public string Ip { get; set; }
        public int Port { get; set; }

        public override string ToString()
        {
            return Ip + ":" + Port + " 考试编号" + Session;
        }
    }

    /// <summary>
    /// 考试码编解码。字段：版本1bit + 端口窗口1bit + 考试8bit + 服务器IP32bit + 端口12bit + 校验6bit = 60bit，
    /// 经固定位置换后按 base32 输出 12 字符，按四位分组显示。仅用于防误读，不作为安全加密。
    /// 端口 12bit 只能表示 0~4095，故用"端口窗口"位区分：窗口 0 → 端口 = 值；窗口 1 → 端口 = 值 + 4096（支持 4096~8191）。
    /// </summary>
    public static class ExamCode
    {
        public const int CurrentVersion = 1;
        private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

        // 37 与 60 互质，(i*37)%60 构成 60 位的定长置换
        private static readonly int[] Perm = BuildPerm();

        private static int[] BuildPerm()
        {
            var p = new int[60];
            for (int i = 0; i < 60; i++) p[i] = (i * 37) % 60;
            return p;
        }

        public static string Encode(int version, int session, string ip, int port)
        {
            uint ipn = IpToUInt(ip);
            int win = 0;
            int p = port;
            if (port >= 4096) { win = 1; p = port - 4096; }   // 端口高位窗口，兼容 8080 等常用端口
            if (p < 0 || p > 4095) throw new ArgumentException("端口超出考试码可表示范围（0~8191）: " + port);
            long data = ((long)(version & 0x1) << 53)
                      | ((long)(win & 0x1) << 52)
                      | ((long)(session & 0xFF) << 44)
                      | ((long)(ipn) << 12)
                      | (long)(p & 0xFFF);
            int cs = Checksum(data);
            long full = (data << 6) | (long)cs;

            long permuted = 0;
            for (int i = 0; i < 60; i++)
                if (((full >> i) & 1L) == 1L) permuted |= (1L << Perm[i]);

            var sb = new StringBuilder(14);
            for (int i = 0; i < 12; i++)
            {
                int shift = 55 - i * 5;
                sb.Append(Alphabet[(int)((permuted >> shift) & 0x1F)]);
                if (i == 3 || i == 7) sb.Append('-');
            }
            return sb.ToString();
        }

        /// <summary>解码失败返回 null（含字符非法、长度不符、校验位不符）</summary>
        public static ExamCodeInfo Decode(string code)
        {
            if (string.IsNullOrEmpty(code)) return null;
            var clean = new StringBuilder();
            foreach (char ch in code.Trim().ToUpperInvariant())
            {
                if (ch == '-' || ch == ' ' || ch == '\t') continue;
                if (Alphabet.IndexOf(ch) < 0) return null;
                clean.Append(ch);
            }
            if (clean.Length != 12) return null;

            long permuted = 0;
            for (int i = 0; i < 12; i++)
                permuted = (permuted << 5) | (long)Alphabet.IndexOf(clean[i]);

            long full = 0;
            for (int i = 0; i < 60; i++)
                if (((permuted >> Perm[i]) & 1L) == 1L) full |= (1L << i);

            long data = full >> 6;
            int cs = (int)(full & 0x3F);
            if (Checksum(data) != cs) return null;

            int win = (int)((data >> 52) & 0x1);
            int p = (int)(data & 0xFFF);
            return new ExamCodeInfo
            {
                Version = (int)((data >> 53) & 0x1),
                Session = (int)((data >> 44) & 0xFF),
                Ip = UIntToIp((uint)((data >> 12) & 0xFFFFFFFF)),
                Port = win == 1 ? p + 4096 : p
            };
        }

        private static int Checksum(long data)
        {
            int h = 0x2A;
            for (int i = 0; i < 54; i += 6)
            {
                h = (h * 31 + (int)((data >> i) & 0x3F)) & 0xFFFF;
            }
            return (h ^ (h >> 6) ^ (h >> 11)) & 0x3F;
        }

        public static uint IpToUInt(string ip)
        {
            var parts = ip.Split('.');
            if (parts.Length != 4) throw new ArgumentException("IP 格式不正确: " + ip);
            uint v = 0;
            for (int i = 0; i < 4; i++) v = (v << 8) | (uint)(int.Parse(parts[i]) & 0xFF);
            return v;
        }

        public static string UIntToIp(uint v)
        {
            return string.Format("{0}.{1}.{2}.{3}", (v >> 24) & 0xFF, (v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
        }

        /// <summary>网卡名称/描述是否像虚拟、VPN、蓝牙或系统隧道网卡</summary>
        public static bool IsVirtualAdapter(NetworkInterface ni)
        {
            if (ni == null) return true;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) return true;
            string text = ((ni.Name ?? "") + " " + (ni.Description ?? "")).ToLowerInvariant();
            string[] words = { "vmware", "virtual", "hyper-v", "hyperv", "vether", "vethernet",
                "vpn", "tap-", " tap", "tun", "wireguard", "docker", "wsl", "bluetooth",
                "wi-fi direct", "wifi direct", "npcap", "wan miniport", "zerotier", "tailscale",
                "clash", "sstap", "ppp" };
            foreach (var w in words) if (text.Contains(w)) return true;
            return false;
        }

        private static bool HasIPv4Gateway(NetworkInterface ni)
        {
            try
            {
                foreach (var g in ni.GetIPProperties().GatewayAddresses)
                {
                    if (g.Address != null && g.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !g.Address.Equals(IPAddress.Any)) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>取本机对考生可达的网卡地址：优先有默认网关的物理网卡，避免 VMware/Hyper-V/VPN 等虚拟网卡</summary>
        public static string GetLocalIp()
        {
            string best = null;
            int bestScore = int.MinValue;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                bool virtualAdapter = IsVirtualAdapter(ni);
                bool gateway = HasIPv4Gateway(ni);
                int baseScore = (gateway ? 100 : 0) + (virtualAdapter ? -500 : 60);
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet) baseScore += 15;
                else if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) baseScore += 10;
                try
                {
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();
                        if (ip.StartsWith("169.254.") || ip.StartsWith("127.")) continue;
                        int score = baseScore;
                        if (ip.StartsWith("192.168.") || ip.StartsWith("10.")) score += 8;
                        if (IsPrivate172(ip)) score += 5;
                        if (score > bestScore) { bestScore = score; best = ip; }
                    }
                }
                catch { }
            }
            return best ?? "127.0.0.1";
        }

        private static bool IsPrivate172(string ip)
        {
            if (!ip.StartsWith("172.")) return false;
            var parts = ip.Split('.');
            if (parts.Length != 4) return false;
            int second;
            return int.TryParse(parts[1], out second) && second >= 16 && second <= 31;
        }
    }
}
