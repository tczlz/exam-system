using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ExamSystem.Client
{
    /// <summary>一次环境监控命中的行为。</summary>
    public sealed class ActivityHit
    {
        public string Type { get; set; }
        public string Detail { get; set; }
        public string Signature { get; set; }
    }

    /// <summary>
    /// 考试期间持续检查可见窗口和常驻进程。
    /// 浏览器/文档只按“有可见窗口”判定，避免把 Chrome 等后台进程误报为作弊；
    /// 远程控制、通讯、虚拟机、人工智能客户端按进程存在判定，因为这些程序常驻托盘也可能作弊。
    /// </summary>
    public static class ActivityMonitor
    {
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        private const uint GW_OWNER = 4;

        private static readonly string[] BrowserNames =
        {
            "chrome", "msedge", "firefox", "iexplore", "opera", "opera_gx", "brave",
            "360se", "360chrome", "360chromex", "qqbrowser", "sogouexplorer", "ucbrowser",
            "maxthon", "vivaldi", "chromium", "thorium", "arc", "waterfox", "palemoon",
            "yandex", "epic", "sidekick", "whale", "coccoc", "liebao", "2345explorer",
            "baidubrowser", "quark", "duckduckgo"
        };

        private static readonly string[] BrowserDisplay =
        {
            "Chrome 浏览器", "Edge 浏览器", "Firefox 浏览器", "Internet Explorer", "Opera 浏览器",
            "Opera GX", "Brave 浏览器", "360 安全浏览器", "360 极速浏览器", "360 极速浏览器",
            "QQ 浏览器", "搜狗浏览器", "UC 浏览器", "傲游浏览器", "Vivaldi 浏览器", "Chromium 浏览器",
            "Thorium 浏览器", "Arc 浏览器", "Waterfox 浏览器", "Pale Moon 浏览器", "Yandex 浏览器",
            "Epic 浏览器", "Sidekick 浏览器", "Whale 浏览器", "Coc Coc 浏览器", "猎豹浏览器",
            "2345 浏览器", "百度浏览器", "夸克浏览器", "DuckDuckGo 浏览器"
        };

        private static readonly string[] RemoteNames =
        {
            "teamviewer", "anydesk", "todesk", "sunloginclient", "sunloginremote", "rustdesk",
            "mstsc", "quickassist", "vncviewer", "winvnc", "parsec", "splashtop", "screenconnect",
            "ammyyadmin", "awesun", "raylink", "gotohttp", "logmein", "remoteutilities", "supremo",
            "dwservice", "zohoassist", "remoting_host"
        };

        private static readonly string[] RemoteDisplay =
        {
            "TeamViewer", "AnyDesk", "ToDesk", "向日葵", "向日葵", "RustDesk", "远程桌面连接",
            "快速助手", "VNC", "VNC", "Parsec", "Splashtop", "ScreenConnect", "Ammyy Admin",
            "Awesun", "RayLink", "GoTo", "LogMeIn", "Remote Utilities", "Supremo", "DWService",
            "Zoho Assist", "Chrome 远程桌面"
        };

        private static readonly string[] ChatNames =
        {
            "wechat", "weixin", "qq", "qqnt", "tim", "dingtalk", "feishu", "lark", "wxwork",
            "wework", "telegram", "whatsapp", "discord", "skype", "zoom", "wemeetapp", "teams",
            "ms-teams", "slack", "signal", "line", "viber"
        };

        private static readonly string[] ChatDisplay =
        {
            "微信", "微信", "QQ", "QQ", "TIM", "钉钉", "飞书", "飞书", "企业微信", "企业微信",
            "Telegram", "WhatsApp", "Discord", "Skype", "Zoom", "腾讯会议", "Teams", "Teams",
            "Slack", "Signal", "LINE", "Viber"
        };

        private static readonly string[] VmNames =
        {
            "vmware", "vmware-vmx", "vmplayer", "virtualbox", "virtualboxvm", "vboxheadless",
            "qemu-system-x86_64", "qemu-system-i386", "qemu", "virtualpc"
        };

        private static readonly string[] VmDisplay =
        {
            "VMware", "VMware", "VMware Player", "VirtualBox", "VirtualBox", "VirtualBox",
            "QEMU", "QEMU", "QEMU", "Virtual PC"
        };

        // 桌面版人工智能客户端。网页版 AI 已由“打开浏览器”覆盖；这里补的是独立进程/托盘客户端。
        // 不包含 Windows 自带 Copilot，避免所有 Win11 机器被误判。
        private static readonly string[] AiNames =
        {
            "doubao", "chatgpt", "openai", "claude", "claude desktop", "kimi", "kimichat",
            "qwen", "qwenchat", "tongyi", "tongyichat", "ernie", "wenxin", "yiyan",
            "deepseek", "deepseekchat", "chatglm", "zhipu", "zhipuai", "yuanbao", "tencentyuanbao",
            "metaso", "hailuo", "chatbox", "cherry studio", "lm studio", "anythingllm",
            "cursor", "windsurf", "trae", "codeium", "perplexity", "poe", "monica",
            "gemini", "characterai", "jan", "msty", "gpt4all", "xinghuo", "sparkdesk"
        };

        private static readonly string[] AiDisplay =
        {
            "豆包", "ChatGPT", "OpenAI", "Claude", "Claude Desktop", "Kimi", "Kimi",
            "通义千问", "通义千问", "通义", "通义", "文心一言", "文心一言", "文心一言",
            "DeepSeek", "DeepSeek", "ChatGLM", "智谱清言", "智谱清言", "腾讯元宝", "腾讯元宝",
            "秘塔 AI", "海螺 AI", "Chatbox", "Cherry Studio", "LM Studio", "AnythingLLM",
            "Cursor", "Windsurf", "Trae", "Codeium", "Perplexity", "Poe", "Monica",
            "Gemini", "Character.AI", "Jan", "Msty", "GPT4All", "讯飞星火", "讯飞星火"
        };

        public static List<ActivityHit> Detect()
        {
            var hits = new Dictionary<string, ActivityHit>();
            var visibleWindows = new Dictionary<uint, string>();

            try
            {
                EnumWindows((hWnd, lParam) =>
                {
                    try
                    {
                        if (!IsWindowVisible(hWnd)) return true;
                        if (GetWindow(hWnd, GW_OWNER) != IntPtr.Zero) return true;
                        int len = GetWindowTextLength(hWnd);
                        if (len <= 0) return true;
                        uint pid = 0;
                        GetWindowThreadProcessId(hWnd, out pid);
                        if (pid == 0 || visibleWindows.ContainsKey(pid)) return true;
                        var sb = new StringBuilder(Math.Min(len + 1, 512));
                        GetWindowText(hWnd, sb, sb.Capacity);
                        var title = sb.ToString().Trim();
                        if (title.Length > 0) visibleWindows[pid] = title;
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }

            foreach (var kv in visibleWindows)
            {
                try
                {
                    using (var p = Process.GetProcessById((int)kv.Key))
                    {
                        var name = Normalize(p.ProcessName);
                        if (IsOwnProcess(name)) continue;
                        var hit = ClassifyVisibleWindow(name, kv.Value);
                        if (hit == null) continue;
                        hit.Signature = hit.Type + "|" + name + "|" + ProcessStamp(p);
                        if (!hits.ContainsKey(hit.Signature)) hits[hit.Signature] = hit;
                    }
                }
                catch { }
            }

            int currentSession = -1;
            try { currentSession = Process.GetCurrentProcess().SessionId; } catch { }

            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    var name = Normalize(p.ProcessName);
                    if (IsOwnProcess(name)) continue;
                    // 跳过服务会话中的常驻服务，避免把已安装但未使用的远程工具误判为正在远控。
                    if (currentSession >= 0 && p.SessionId != currentSession) continue;

                    var category = ClassifyResidentProcess(name);
                    if (category == null) continue;
                    var display = ResidentDisplay(name);
                    var hit = new ActivityHit
                    {
                        Type = category,
                        Detail = "检测到 " + display + " 正在运行 " + Now(),
                        Signature = category + "|" + name + "|" + ProcessStamp(p)
                    };
                    if (!hits.ContainsKey(hit.Signature)) hits[hit.Signature] = hit;
                }
                catch { }
                finally { p.Dispose(); }
            }

            return new List<ActivityHit>(hits.Values);
        }

        private static ActivityHit ClassifyVisibleWindow(string name, string title)
        {
            var browser = IndexOf(BrowserNames, name);
            if (browser >= 0)
            {
                return new ActivityHit
                {
                    Type = "打开浏览器",
                    Detail = "检测到 " + BrowserDisplay[browser] + " 窗口：" + ShortTitle(title) + " " + Now()
                };
            }

            string type = null;
            string display = null;
            if (name == "winword") { type = "打开Word文档"; display = "Word"; }
            else if (name == "wps") { type = "打开Word文档"; display = "WPS 文字"; }
            else if (name == "et" || name == "excel") { type = "打开电子表格"; display = name == "et" ? "WPS 表格" : "Excel"; }
            else if (name == "wpp" || name == "powerpnt") { type = "打开演示文档"; display = name == "wpp" ? "WPS 演示" : "PowerPoint"; }
            else if (name == "acrord32" || name == "acrobat" || name == "foxitreader"
                || name == "foxitphantompdf" || name == "sumatrapdf" || name == "pdfxcview"
                || name == "nitro_pdf")
            { type = "打开PDF文档"; display = "PDF 阅读器"; }
            else if (name == "notepad" || name == "notepad++" || name == "sublime_text"
                || name == "code" || name == "gvim" || name == "vim" || name == "ultraedit"
                || name == "emeditor" || name == "typora")
            { type = "打开文本文档"; display = "文本编辑器"; }

            if (type == null) return null;
            return new ActivityHit
            {
                Type = type,
                Detail = "检测到 " + display + " 窗口：" + ShortTitle(title) + " " + Now()
            };
        }

        private static string ClassifyResidentProcess(string name)
        {
            if (IndexOf(RemoteNames, name) >= 0) return "运行远程控制软件";
            if (IndexOf(ChatNames, name) >= 0) return "运行通讯软件";
            if (IndexOf(VmNames, name) >= 0) return "运行虚拟机";
            if (IsAiProcess(name)) return "运行人工智能客户端";
            return null;
        }

        private static string ResidentDisplay(string name)
        {
            var i = IndexOf(RemoteNames, name);
            if (i >= 0) return RemoteDisplay[i];
            i = IndexOf(ChatNames, name);
            if (i >= 0) return ChatDisplay[i];
            i = IndexOf(VmNames, name);
            if (i >= 0) return VmDisplay[i];
            i = IndexOf(AiNames, name);
            if (i >= 0) return AiDisplay[i];
            return name;
        }

        /// <summary>判断进程是否属于桌面版 AI 客户端，供前台窗口和常驻进程判定共用。</summary>
        public static bool IsAiProcess(string name)
        {
            return IndexOf(AiNames, Normalize(name)) >= 0;
        }

        private static int IndexOf(string[] list, string value)
        {
            for (int i = 0; i < list.Length; i++)
                if (list[i] == value) return i;
            return -1;
        }

        private static string Normalize(string name)
        {
            var n = (name ?? "").Trim().ToLowerInvariant();
            if (n.EndsWith(".exe")) n = n.Substring(0, n.Length - 4);
            return n;
        }

        private static bool IsOwnProcess(string name)
        {
            return name == "examsystem.client" || name == "exam system.client";
        }

        private static string ProcessStamp(Process p)
        {
            try { return p.StartTime.ToUniversalTime().Ticks.ToString(); }
            catch { return p.Id.ToString(); }
        }

        private static string ShortTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return "";
            title = title.Replace("\r", " ").Replace("\n", " ").Trim();
            return title.Length > 80 ? title.Substring(0, 80) + "…" : title;
        }

        private static string Now()
        {
            return DateTime.Now.ToString("HH:mm:ss");
        }
    }
}
