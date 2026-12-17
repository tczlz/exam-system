using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using ExamSystem.Common;

namespace ExamSystem.Client
{
    public class ApiException : Exception
    {
        public ApiException(string msg) : base(msg) { }
    }

    /// <summary>本机唯一标识：机器名 + 系统 MachineGuid（读不到时退化为网卡 MAC）</summary>
    public static class MachineId
    {
        private static string _cached;

        public static string Get()
        {
            if (_cached != null) return _cached;
            var id = "";
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography", false))
                {
                    if (k != null) id = (k.GetValue("MachineGuid") as string) ?? "";
                }
            }
            catch { }
            if (string.IsNullOrEmpty(id))
            {
                try
                {
                    foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                        var mac = ni.GetPhysicalAddress();
                        if (mac != null && mac.GetAddressBytes().Length >= 6) { id = mac.ToString(); break; }
                    }
                }
                catch { }
            }
            if (string.IsNullOrEmpty(id)) id = "unknown";
            _cached = Environment.MachineName.Trim() + "/" + id.Trim();
            return _cached;
        }
    }

    /// <summary>考生端与服务端的全部通信入口（HttpWebRequest + JavaScriptSerializer，无第三方依赖）</summary>
    public class ClientApi
    {
        public string BaseUrl { get; private set; }
        public string Token { get; private set; }
        public int SessionId { get; private set; }
        public string SessionName { get; private set; }
        public string StudentName { get; private set; }
        public string StudentCode { get; private set; }
        public ExamCodeInfo CodeInfo { get; private set; }

        

        /// <summary>用考试码定位服务器并完成身份校验</summary>
        public Dictionary<string, object> Connect(string examCode, string studentCode, string pwd, string machine)
        {
            CodeInfo = ExamCode.Decode(examCode);
            if (CodeInfo == null) throw new ApiException("考试码不正确，请核对 15 位字符（旧版 12 位也可）");
            if (CodeInfo.Version != ExamCode.CurrentVersion && CodeInfo.Version != ExamCode.LegacyVersion)
                throw new ApiException("考试码版本过旧，请联系监考教师");

            BaseUrl = "http://" + CodeInfo.Ip + ":" + CodeInfo.Port;
            var r = Post("/api/client/connect", new Dictionary<string, object>
            {
                { "code", examCode }, { "studentCode", studentCode }, { "pwd", pwd },
                { "machine", machine }, { "machineId", MachineId.Get() }
            });
            Token = S(r, "token");
            SessionId = I(r, "sessionId");
            SessionName = S(r, "sessionName");
            StudentName = S(r, "studentName");
            StudentCode = S(r, "studentCode");

            // 落盘续期凭证：服务端重启后令牌会全部失效，客户端凭它静默换新令牌，不打扰考生。
            var rk = S(r, "resumeKey");
            if (!string.IsNullOrEmpty(rk))
            {
                LocalCache.SaveResume(new Dictionary<string, object>
                {
                    { "sessionId", SessionId },
                    { "studentCode", StudentCode },
                    { "resumeKey", rk },
                    { "machineId", MachineId.Get() },
                    { "baseUrl", BaseUrl },
                    { "sessionName", SessionName }
                });
            }
            return r;
        }

        /// <summary>
        /// 令牌静默续期。只在「服务端重启丢令牌」或「令牌过期」时用；
        /// 返回 false 表示凭证也失效了（真的重置过考试），由调用方决定是否回登录页。
        /// </summary>
        public bool TryResume()
        {
            var r = LocalCache.LoadResume();
            if (r.Count == 0) return false;
            var rk = S(r, "resumeKey");
            if (string.IsNullOrEmpty(rk)) return false;
            int sid = I(r, "sessionId");
            if (sid <= 0 || (SessionId > 0 && sid != SessionId)) return false;
            var code = S(r, "studentCode");
            if (string.IsNullOrEmpty(code)) code = StudentCode;
            if (string.IsNullOrEmpty(BaseUrl)) BaseUrl = S(r, "baseUrl");
            if (string.IsNullOrEmpty(BaseUrl)) return false;

            var d = Post("/api/client/resume", new Dictionary<string, object>
            {
                { "sessionId", sid },
                { "studentCode", code },
                { "resumeKey", rk },
                { "machineId", MachineId.Get() }
            });
            var t = S(d, "token");
            if (string.IsNullOrEmpty(t)) return false;
            Token = t;
            if (SessionId <= 0) SessionId = sid;
            return true;
        }

        public Dictionary<string, object> GetState() { return Get("/api/client/state"); }
        public Dictionary<string, object> GetPaper() { return Get("/api/client/paper"); }

        public Dictionary<string, object> SaveAnswer(int questionId, object answer, string answerText)
        {
            return Post("/api/client/answer", new Dictionary<string, object>
            {
                { "questionId", questionId }, { "answer", answer },
                { "text", answerText }, { "clientTs", DateTime.Now.Ticks }
            });
        }

        public Dictionary<string, object> Heartbeat(List<object> violations)
        {
            return Post("/api/client/heartbeat", new Dictionary<string, object> { { "violations", violations } });
        }

        public Dictionary<string, object> ReportViolation(string type, string detail, string screenshotBase64)
        {
            return Post("/api/client/violation", new Dictionary<string, object>
            {
                { "type", type }, { "detail", detail }, { "screenshot", screenshotBase64 ?? "" }
            });
        }

        /// <summary>一次异常的四张定时截图一起上传；客户端本地已另存。</summary>
        public Dictionary<string, object> ReportViolationBatch(string type, string detail, List<object> screenshots)
        {
            return Post("/api/client/violation", new Dictionary<string, object>
            {
                { "type", type }, { "detail", detail }, { "screenshots", screenshots }
            });
        }

        public Dictionary<string, object> Unlock(string pwd)
        {
            return Post("/api/client/unlock", new Dictionary<string, object> { { "pwd", pwd ?? "" } });
        }

        /// <summary>第一次成功登录时上传登录界面（含服务器 IP），服务端按考试+机器只保留第一张。</summary>
        public Dictionary<string, object> ReportLoginShot(string screenshotBase64, string clientPath)
        {
            return Post("/api/client/login-shot", new Dictionary<string, object>
            {
                { "screenshot", screenshotBase64 ?? "" }, { "clientPath", clientPath ?? "" }
            });
        }

        /// <summary>中途登录别人账号时补传登录界面截图 2 张，与初始截图组成 3 张证据。</summary>
        public Dictionary<string, object> ReportLoginAnomalyShots(int behaviorId, List<object> screenshots)
        {
            return Post("/api/client/login-anomaly", new Dictionary<string, object>
            {
                { "behaviorId", behaviorId }, { "screenshots", screenshots }
            });
        }

        public Dictionary<string, object> Submit(int answered, string digest)
        {
            return Post("/api/client/submit", new Dictionary<string, object> { { "answered", answered }, { "digest", digest } });
        }

        public Dictionary<string, object> UploadImage(int questionId, byte[] bytes, string ext)
        {
            return Post("/api/client/image", new Dictionary<string, object>
            {
                { "questionId", questionId }, { "ext", ext }, { "base64", Convert.ToBase64String(bytes) }
            });
        }

        /// <summary>主观题作答图片：传媒体库，返回 {id,url}</summary>
        public Dictionary<string, object> UploadAnswerImage(int questionId, byte[] bytes, string ext, string name)
        {
            return Post("/api/client/media", new Dictionary<string, object>
            {
                { "questionId", questionId }, { "ext", ext }, { "name", name ?? ("answer" + ext) },
                { "base64", Convert.ToBase64String(bytes) }
            });
        }

        /// <summary>下载题目/作答图片原始字节</summary>
        public byte[] DownloadMedia(int mediaId)
        {
            if (string.IsNullOrEmpty(BaseUrl)) throw new ApiException("尚未连接服务器");
            var req = (HttpWebRequest)WebRequest.Create(BaseUrl + "/api/media/" + mediaId + "?token=" + Uri.EscapeDataString(Token ?? ""));
            req.Method = "GET";
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var ms = new MemoryStream())
            {
                using (var s = resp.GetResponseStream()) s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        public Dictionary<string, object> ClearReceipt(bool ok, string reason)
        {
            return Post("/api/client/clearreceipt", new Dictionary<string, object> { { "ok", ok }, { "reason", reason ?? "" } });
        }

        // ---------- 传输层 ----------
        private Dictionary<string, object> Get(string path)
        {
            return Request(path, "GET", null);
        }

        private Dictionary<string, object> Post(string path, object body)
        {
            return Request(path, "POST", Json.Stringify(body));
        }

        private Dictionary<string, object> Request(string path, string method, string body)
        {
            if (string.IsNullOrEmpty(BaseUrl)) throw new ApiException("尚未连接服务器");
            var req = (HttpWebRequest)WebRequest.Create(BaseUrl + path);
            req.Method = method;
            req.Timeout = 10000;
            req.ReadWriteTimeout = 10000;
            req.ContentType = "application/json; charset=utf-8";
            req.UserAgent = "ExamSystemClient/1.0";
            if (!string.IsNullOrEmpty(Token)) req.Headers["X-Token"] = Token;

            if (body != null)
            {
                var bytes = Encoding.UTF8.GetBytes(body);
                req.ContentLength = bytes.Length;
                using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
            }

            string text;
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    text = sr.ReadToEnd();
            }
            catch (WebException wex)
            {
                var resp = wex.Response as HttpWebResponse;
                if (resp == null) throw new ApiException("无法连接考试服务器，请检查网络或考试码");
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    text = sr.ReadToEnd();
            }

            Dictionary<string, object> d;
            try { d = (Dictionary<string, object>)Json.Parse(text); }
            catch { throw new ApiException("服务器返回内容无法识别"); }

            if (d.ContainsKey("ok") && !Convert.ToBoolean(d["ok"]))
                throw new ApiException(S(d, "msg", "操作失败") + (d.ContainsKey("code") && Convert.ToInt32(d["code"]) == 401 ? "|401" : ""));
            return d;
        }

        // ---------- JSON 取值 ----------
        public static string S(Dictionary<string, object> d, string key, string def = "")
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return def;
            return Convert.ToString(d[key]);
        }

        public static int I(Dictionary<string, object> d, string key, int def = 0)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return def;
            return Convert.ToInt32(d[key]);
        }

        public static long L(Dictionary<string, object> d, string key, long def = 0)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return def;
            return Convert.ToInt64(d[key]);
        }

        public static bool B(Dictionary<string, object> d, string key, bool def = false)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return def;
            return Convert.ToBoolean(d[key]);
        }

        public static object O(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return null;
            return d[key];
        }

        public static List<object> Arr(Dictionary<string, object> d, string key)
        {
            var list = new List<object>();
            if (d == null || !d.ContainsKey(key) || d[key] == null) return list;
            var v = d[key] as System.Collections.IList;
            if (v == null) return list;
            foreach (var o in v) list.Add(o);
            return list;
        }

        public static List<Dictionary<string, object>> ListOf(Dictionary<string, object> d, string key)
        {
            var list = new List<Dictionary<string, object>>();
            var v = O(d, key);
            if (v == null) return list;
            var arr = v as System.Collections.IList;   // Json 解析出的数组是 List<object>
            if (arr != null)
            {
                foreach (var o in arr)
                {
                    var row = o as Dictionary<string, object>;
                    if (row != null) list.Add(row);
                }
                return list;
            }
            var one = v as Dictionary<string, object>;
            if (one != null) list.Add(one);
            return list;
        }
    }
}
