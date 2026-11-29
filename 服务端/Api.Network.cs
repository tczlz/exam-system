using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ExamSystem.Common;

namespace ExamSystem.Server
{
    public static partial class Api
    {
        /// <summary>教师端网络设置：查看本机网卡并选择考试码使用的服务器地址</summary>
        private static void NetworkApi(HttpListenerContext ctx)
        {
            var token = Auth.Get(ctx);
            if (token == null) { Fail(ctx, "未登录或会话已过期，请重新登录", 401); return; }
            if (token.Role != "teacher") { Fail(ctx, "只有教师端可以修改网络设置", 403); return; }

            if (string.Equals(ctx.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
                NetworkSave(ctx);
            else
                NetworkGet(ctx);
        }

        private static void NetworkGet(HttpListenerContext ctx)
        {
            var autoIp = ExamCode.GetLocalIp();
            var effectiveIp = string.IsNullOrEmpty(Cfg.ServerIp) ? autoIp : Cfg.ServerIp;
            var adapters = ListAdapters(Cfg.ServerIp, effectiveIp);

            var pending = Convert.ToInt32(Db.Query(
                "SELECT COUNT(1) n FROM Sessions WHERE Code IS NOT NULL AND Code<>'' AND Status IN ('prep','scheduled')")[0]["n"]);
            var active = Convert.ToInt32(Db.Query(
                "SELECT COUNT(1) n FROM Sessions WHERE Status IN ('running','paused')")[0]["n"]);

            Ok(ctx, new Dictionary<string, object>
            {
                { "current", new Dictionary<string, object> {
                    { "serverIp", Cfg.ServerIp ?? "" },
                    { "effectiveIp", effectiveIp },
                    { "autoIp", autoIp },
                    { "port", Cfg.Port },
                    { "mode", string.IsNullOrEmpty(Cfg.ServerIp) ? "auto" : "manual" },
                    { "hostName", Environment.MachineName }
                } },
                { "adapters", adapters },
                { "sessions", new Dictionary<string, object> {
                    { "pendingCodes", pending },
                    { "active", active }
                } }
            });
        }

        private static void NetworkSave(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var ip = (Conv.Get<string>(b, "serverIp", "") ?? "").Trim();
            IPAddress parsed;
            if (!IPAddress.TryParse(ip, out parsed) || parsed.AddressFamily != AddressFamily.InterNetwork)
            {
                Fail(ctx, "请选择有效的 IPv4 地址");
                return;
            }
            if (!IsSelectableLocalIPv4(ip))
            {
                Fail(ctx, "该地址不是本机已启用的物理网卡地址，不能用于考试码");
                return;
            }

            bool refreshCodes = Conv.Get<bool>(b, "refreshCodes", true);
            string oldIp = Cfg.ServerIp;
            Cfg.ServerIp = ip;
            try
            {
                Program.SaveConfig();
            }
            catch (Exception ex)
            {
                Cfg.ServerIp = oldIp;
                Fail(ctx, "保存 config.json 失败：" + ex.Message);
                return;
            }

            int refreshed = 0, skipped = 0;
            if (refreshCodes)
            {
                var pending = Db.Query("SELECT Id FROM Sessions WHERE Code IS NOT NULL AND Code<>'' AND Status IN ('prep','scheduled')");
                using (var c = Db.OpenMain())
                {
                    foreach (var row in pending)
                    {
                        int id = Db.Val<int>(row, "Id");
                        if (id > 255) { skipped++; continue; }
                        var code = ExamCode.Encode(ExamCode.CurrentVersion, id, ip, Cfg.Port);
                        Db.Exec(c, "UPDATE Sessions SET Code=@p0 WHERE Id=@p1", code, id);
                        refreshed++;
                    }
                }
            }

            var active = Convert.ToInt32(Db.Query(
                "SELECT COUNT(1) n FROM Sessions WHERE Status IN ('running','paused')")[0]["n"]);
            Db.Log("网络地址改为 " + ip + (refreshCodes ? "，重算未开始考试码 " + refreshed + " 场" : ""));
            Ok(ctx, new Dictionary<string, object>
            {
                { "current", new Dictionary<string, object> {
                    { "serverIp", Cfg.ServerIp },
                    { "effectiveIp", Cfg.ServerIp },
                    { "autoIp", ExamCode.GetLocalIp() },
                    { "port", Cfg.Port },
                    { "mode", "manual" },
                    { "hostName", Environment.MachineName }
                } },
                { "refreshed", refreshed },
                { "skipped", skipped },
                { "active", active },
                { "msg", "网络地址已保存" }
            });
        }

        private static bool IsSelectableLocalIPv4(string ip)
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ExamCode.IsVirtualAdapter(ni)) continue;
                try
                {
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (string.Equals(ua.Address.ToString(), ip, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                }
                catch { }
            }
            return false;
        }

        private static List<Dictionary<string, object>> ListAdapters(string configuredIp, string effectiveIp)
        {
            var list = new List<Dictionary<string, object>>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                bool virtualAdapter = ExamCode.IsVirtualAdapter(ni);
                bool up = ni.OperationalStatus == OperationalStatus.Up;
                bool hasGateway = HasIPv4Gateway(ni);
                string[] gateways = GetIPv4Gateways(ni);
                try
                {
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();
                        if (ip.StartsWith("169.254.") || ip.StartsWith("127.")) continue;
                        int score = (hasGateway ? 100 : 0) + (virtualAdapter ? -500 : 60);
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                            ni.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet) score += 15;
                        else if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) score += 10;
                        if (ip.StartsWith("192.168.") || ip.StartsWith("10.")) score += 8;
                        list.Add(new Dictionary<string, object>
                        {
                            { "name", ni.Name },
                            { "description", ni.Description },
                            { "type", ni.NetworkInterfaceType.ToString() },
                            { "status", ni.OperationalStatus.ToString() },
                            { "ip", ip },
                            { "prefixLength", ua.PrefixLength },
                            { "gateway", gateways.Length > 0 ? string.Join(", ", gateways) : "" },
                            { "isVirtual", virtualAdapter },
                            { "isUp", up },
                            { "canUse", up && !virtualAdapter },
                            { "isCurrent", string.Equals(ip, configuredIp, StringComparison.OrdinalIgnoreCase) },
                            { "isEffective", string.Equals(ip, effectiveIp, StringComparison.OrdinalIgnoreCase) },
                            { "score", score }
                        });
                    }
                }
                catch { }
            }

            int bestScore = int.MinValue;
            string recommendedIp = null;
            foreach (var a in list)
            {
                if (!Convert.ToBoolean(a["canUse"])) continue;
                int score = Convert.ToInt32(a["score"]);
                if (score > bestScore) { bestScore = score; recommendedIp = Convert.ToString(a["ip"]); }
            }
            foreach (var a in list)
            {
                a["isRecommended"] = string.Equals(Convert.ToString(a["ip"]), recommendedIp, StringComparison.OrdinalIgnoreCase);
                a.Remove("score");
            }
            list.Sort((x, y) =>
            {
                int c = Convert.ToBoolean(y["canUse"]).CompareTo(Convert.ToBoolean(x["canUse"]));
                if (c != 0) return c;
                c = Convert.ToBoolean(y["isRecommended"]).CompareTo(Convert.ToBoolean(x["isRecommended"]));
                if (c != 0) return c;
                return string.Compare(Convert.ToString(x["name"]), Convert.ToString(y["name"]), StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        private static bool HasIPv4Gateway(NetworkInterface ni)
        {
            return GetIPv4Gateways(ni).Length > 0;
        }

        private static string[] GetIPv4Gateways(NetworkInterface ni)
        {
            var list = new List<string>();
            try
            {
                foreach (var g in ni.GetIPProperties().GatewayAddresses)
                {
                    if (g.Address != null && g.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !g.Address.Equals(IPAddress.Any)) list.Add(g.Address.ToString());
                }
            }
            catch { }
            return list.ToArray();
        }
    }
}
