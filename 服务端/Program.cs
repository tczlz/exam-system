using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using ExamSystem.Common;

namespace ExamSystem.Server
{
    public class Config
    {
        public int Port = 8080;
        public string DataRoot;
        public string BackupRoot;
        public string DbConn;
        public string BakConn;
        public string ServerIp = "";
        public int SnapshotIntervalMinutes = 5;
    }

    public class TokenInfo
    {
        public string Role;
        public int StudentId;
        public int SessionId;
        public string StudentCode;
        public string Name;
        public DateTime Expire = DateTime.Now.AddHours(12);
    }

    public static class Auth
    {
        private static readonly Dictionary<string, TokenInfo> _tokens = new Dictionary<string, TokenInfo>();
        private static readonly object _lock = new object();

        public static string Issue(TokenInfo t)
        {
            var token = Guid.NewGuid().ToString("N");
            lock (_lock)
            {
                Cleanup();
                _tokens[token] = t;
            }
            return token;
        }

        public static TokenInfo Get(HttpListenerContext ctx)
        {
            string token = ctx.Request.Headers["X-Token"];
            if (string.IsNullOrEmpty(token)) token = ctx.Request.QueryString["token"];
            if (string.IsNullOrEmpty(token)) return null;
            lock (_lock)
            {
                TokenInfo t;
                if (!_tokens.TryGetValue(token, out t)) return null;
                if (t.Expire < DateTime.Now) { _tokens.Remove(token); return null; }
                return t;
            }
        }

        /// <summary>系统重置后让所有教师/学生令牌立即失效</summary>
        public static void Clear()
        {
            lock (_lock) _tokens.Clear();
        }

        /// <summary>重置某场考试后，只让该场考生令牌失效；教师端保持登录。</summary>
        public static void ClearSessionStudents(int sessionId)
        {
            lock (_lock)
            {
                var dead = new List<string>();
                foreach (var kv in _tokens)
                    if (kv.Value != null && kv.Value.Role == "student" && kv.Value.SessionId == sessionId)
                        dead.Add(kv.Key);
                foreach (var key in dead) _tokens.Remove(key);
            }
        }

        private static void Cleanup()
        {
            var dead = new List<string>();
            foreach (var kv in _tokens) if (kv.Value.Expire < DateTime.Now) dead.Add(kv.Key);
            foreach (var k in dead) _tokens.Remove(k);
        }
    }

    public static class Program
    {
        public static Config Cfg;
        private static HttpListener _listener;

        public static void Main(string[] args)
        {
            NativeBootstrap.Prepare();
            // Win7 的 cmd 默认使用 936 代码页，控制台字体也只稳定支持本地代码页。
            // 强制 UTF-8 会把中文显示成乱码，这里改用系统默认编码。
            try { Console.OutputEncoding = Encoding.Default; }
            catch { }
            Cfg = LoadConfig();
            Console.WriteLine("数据目录: " + Cfg.DataRoot);
            Console.WriteLine("备份目录: " + Cfg.BackupRoot);
            Directory.CreateDirectory(Cfg.DataRoot);
            Directory.CreateDirectory(Cfg.BackupRoot);

            Console.WriteLine("初始化数据库...");
            Db.Init(Cfg.DbConn, Cfg.BakConn);
            using (var c = Db.OpenMain()) Db.SeedTeacher(c);
            Console.WriteLine("数据库就绪: " + Db.MainDb + " / 备份副本: " + Db.BakDb);
            BackupSvc.MigrateLegacyRootSnapshots();

            // 必须在巡检线程启动前完成：否则重启瞬间就会先按旧结束时间把卷抢着收了
            CheckServerInterrupt();

            StartListener();

            var ticker = new Thread(TickerLoop) { IsBackground = true };
            ticker.Start();
            var snapshot = new Thread(SnapshotLoop) { IsBackground = true };
            snapshot.Start();
            var heartbeat = new Thread(HeartbeatLoop) { IsBackground = true };
            heartbeat.Start();

            AppDomain.CurrentDomain.ProcessExit += delegate { MarkCleanShutdown(); };
            Console.CancelKeyPress += delegate(object s, ConsoleCancelEventArgs e) { MarkCleanShutdown(); };

            Console.WriteLine();
            Console.WriteLine("================ 服务已启动 ================");
            Console.WriteLine("本机地址: " + ExamCode.GetLocalIp() + ":" + Cfg.Port);
            Console.WriteLine("教师端:   http://localhost:" + Cfg.Port + "/");
            Console.WriteLine("教师登录: 首次使用设置密码，之后仅输入密码登录");
            Console.WriteLine("按 Ctrl+C 退出");
            Console.WriteLine("===========================================");
            Thread.Sleep(Timeout.Infinite);
        }

        private static Config LoadConfig()
        {
            var exeDir = AppDomain.CurrentDomain.BaseDirectory;
            var path = ExamSystem.Common.PathCompat.Combine(exeDir, "config.json");
            Config cfg;
            if (File.Exists(path))
            {
                cfg = Conv.Json.Deserialize<Config>(File.ReadAllText(path, Encoding.UTF8));
            }
            else
            {
                cfg = new Config();
                cfg.DataRoot = ExamSystem.Common.PathCompat.Combine(exeDir, "数据");
                cfg.BackupRoot = ExamSystem.Common.PathCompat.Combine(exeDir, "备份");
                cfg.DbConn = SqliteConn(cfg.DataRoot, "ExamSystem.db");
                cfg.BakConn = SqliteConn(cfg.DataRoot, "ExamSystem_Bak.db");
                File.WriteAllText(path, Conv.Json.Serialize(cfg), Encoding.UTF8);
            }
            if (string.IsNullOrEmpty(cfg.DataRoot)) cfg.DataRoot = ExamSystem.Common.PathCompat.Combine(exeDir, "数据");
            if (string.IsNullOrEmpty(cfg.BackupRoot)) cfg.BackupRoot = ExamSystem.Common.PathCompat.Combine(exeDir, "备份");
            // 旧版本可能留下 LocalDB 连接串；单文件版一律切到 DataRoot 下的 SQLite 文件。
            if (string.IsNullOrEmpty(cfg.DbConn) || cfg.DbConn.IndexOf("LocalDB", StringComparison.OrdinalIgnoreCase) >= 0 || cfg.DbConn.IndexOf("Initial Catalog", StringComparison.OrdinalIgnoreCase) >= 0)
                cfg.DbConn = SqliteConn(cfg.DataRoot, "ExamSystem.db");
            if (string.IsNullOrEmpty(cfg.BakConn) || cfg.BakConn.IndexOf("LocalDB", StringComparison.OrdinalIgnoreCase) >= 0 || cfg.BakConn.IndexOf("Initial Catalog", StringComparison.OrdinalIgnoreCase) >= 0)
                cfg.BakConn = SqliteConn(cfg.DataRoot, "ExamSystem_Bak.db");
            return cfg;
        }

        private static string SqliteConn(string dataRoot, string fileName)
        {
            var db = ExamSystem.Common.PathCompat.Combine(dataRoot, fileName);
            return "Data Source=" + db + ";Version=3;Journal Mode=WAL;Synchronous=Normal;";
        }

        /// <summary>把当前配置写回 exe 同目录 config.json</summary>
        public static void SaveConfig()
        {
            var path = ExamSystem.Common.PathCompat.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
            File.WriteAllText(path, Conv.Json.Serialize(Cfg), Encoding.UTF8);
        }

        private static void StartListener()
        {
            // 依次尝试：通配（需管理员或 urlacl）→ 回环多前缀 → 单前缀
            var plans = new List<string[]>
            {
                new[] { "http://+:" + Cfg.Port + "/" },
                new[] { "http://localhost:" + Cfg.Port + "/", "http://127.0.0.1:" + Cfg.Port + "/", "http://[::1]:" + Cfg.Port + "/" },
                new[] { "http://localhost:" + Cfg.Port + "/" }
            };
            Exception last = null;
            foreach (var prefixes in plans)
            {
                HttpListener attempt = null;
                try
                {
                    attempt = new HttpListener();
                    foreach (var p in prefixes) attempt.Prefixes.Add(p);
                    attempt.Start();
                    _listener = attempt;
                    Console.WriteLine("监听: " + string.Join("  ", prefixes));
                    break;
                }
                catch (Exception ex)
                {
                    last = ex;
                    try { if (attempt != null) attempt.Close(); } catch { }
                }
            }
            if (_listener == null || !_listener.IsListening)
            {
                Console.WriteLine("监听失败: " + (last == null ? "未知" : last.Message));
                Console.WriteLine("请以管理员身份运行，或执行: netsh http add urlacl url=http://+:" + Cfg.Port + "/ user=Everyone");
                return;
            }
            var th = new Thread(() =>
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = _listener.GetContext(); } catch { break; }
                    ThreadPool.QueueUserWorkItem(_ => Serve(ctx));
                }
            }) { IsBackground = true };
            th.Start();
        }

        private static void Serve(HttpListenerContext ctx)
        {
            try
            {
                var path = (ctx.Request.Url.AbsolutePath ?? "/").ToLowerInvariant();
                if (path.StartsWith("/api/")) Api.Handle(ctx);
                else
                {
                    if (path == "/") path = "/index.html";
                    Static(ctx, path);
                }
            }
            catch (Exception ex)
            {
                Db.Log("请求异常 " + ctx.Request.Url + " : " + ex);
                try { Api.Fail(ctx, "服务器内部错误: " + ex.Message, 500); } catch { }
            }
        }

        private static void Static(HttpListenerContext ctx, string path)
        {
            // 静态资源已嵌入 exe：www/index.html、app.js、style.css 与模板文件。
            // 模板子目录按文件名访问，避免依赖外部 www 目录。
            var name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(name)) name = "index.html";
            var ext = Path.GetExtension(name).ToLowerInvariant();
            string ct = "application/octet-stream";
            switch (ext)
            {
                case ".html": ct = "text/html; charset=utf-8"; break;
                case ".js": ct = "application/javascript; charset=utf-8"; break;
                case ".css": ct = "text/css; charset=utf-8"; break;
                case ".json": ct = "application/json; charset=utf-8"; break;
                case ".png": ct = "image/png"; break;
                case ".jpg":
                case ".jpeg": ct = "image/jpeg"; break;
                case ".svg": ct = "image/svg+xml"; break;
                case ".xls": ct = "application/vnd.ms-excel"; break;
                case ".xlsx": ct = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"; break;
            }
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("www/" + name))
            {
                if (s == null) { ctx.Response.StatusCode = 404; ctx.Response.Close(); return; }
                var bytes = new byte[s.Length];
                s.Read(bytes, 0, bytes.Length);
                ctx.Response.ContentType = ct;
                ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
                ctx.Response.Headers["Pragma"] = "no-cache";
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.Close();
            }
        }

        /// <summary>
        /// 启动时比对最后一次心跳，判断服务端是否曾经中断（崩溃、断电、被关掉）。
        /// 中断过就把当时进行中的场次挂起：结束时间作废，等教师确定后才收卷。
        /// 判定阈值：上次是正常退出（有 clean 标记）5 秒，非正常退出 30 秒。
        /// </summary>
        private static void CheckServerInterrupt()
        {
            try
            {
                var last = Db.Query("SELECT At,COALESCE(Clean,0) Clean FROM ServerTicks ORDER BY Id DESC LIMIT 1");
                var now = DateTime.Now;
                if (last.Count > 0)
                {
                    DateTime from;
                    int clean = Db.Val<int>(last[0], "Clean");
                    if (DateTime.TryParse(Db.Val<string>(last[0], "At"), out from))
                    {
                        double gap = (now - from).TotalSeconds;
                        double limit = clean == 1 ? 5 : 30;
                        if (gap > limit) ApplyInterrupt(from, (int)gap);
                    }
                }
                using (var c = Db.OpenMain())
                    Db.Exec(c, "INSERT INTO ServerTicks(At,Clean) VALUES(GETDATE(),0)");
            }
            catch (Exception ex) { Db.Log("中断检测失败: " + ex.Message); }
        }

        private static void ApplyInterrupt(DateTime from, int seconds)
        {
            var affected = Db.Query("SELECT Id,Status,CONVERT(NVARCHAR(20),StartAt,120) StartAt FROM Sessions WHERE Status IN ('running','paused','scheduled')");
            var ids = new List<string>();
            foreach (var r in affected)
            {
                int id = Db.Val<int>(r, "Id");
                string st = Db.Val<string>(r, "Status");
                if (st == "scheduled")
                {
                    // 中断期间到了开考时间的场次也一并挂起，避免一恢复就自动开考
                    DateTime startAt;
                    if (!DateTime.TryParse(Db.Val<string>(r, "StartAt"), out startAt) || startAt > DateTime.Now) continue;
                }
                ids.Add(id.ToString());
                using (var c = Db.OpenMain())
                    Db.Exec(c, @"UPDATE Sessions SET EndPending=1, EndHoldSince=GETDATE(), EndHoldReason=@p0
                        WHERE Id=@p1 AND COALESCE(EndPending,0)=0",
                        "服务端中断 " + (seconds / 60) + " 分 " + (seconds % 60) + " 秒，结束时间待教师确认", id);
            }
            using (var c = Db.OpenMain())
                Db.Exec(c, "INSERT INTO ServerInterrupts(FromAt,ToAt,Seconds,Sessions) VALUES(@p0,@p1,@p2,@p3)",
                    from.ToString("yyyy-MM-dd HH:mm:ss"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    seconds, string.Join(",", ids.ToArray()));
            Db.Log("检测到服务端中断 " + seconds + " 秒，挂起场次: " + (ids.Count == 0 ? "无" : string.Join(",", ids.ToArray())));
        }

        /// <summary>每 5 秒落一次心跳，给下次启动判断“中断了多久”提供依据。</summary>
        private static void HeartbeatLoop()
        {
            int n = 0;
            while (true)
            {
                try
                {
                    using (var c = Db.OpenMain())
                        Db.Exec(c, "INSERT INTO ServerTicks(At,Clean) VALUES(GETDATE(),0)");
                    if (++n % 240 == 0)
                        using (var c = Db.OpenMain())
                            Db.Exec(c, "DELETE FROM ServerTicks WHERE Id <= (SELECT MAX(Id)-1200 FROM ServerTicks)");
                }
                catch (Exception ex) { Db.Log("心跳写入失败: " + ex.Message); }
                Thread.Sleep(5000);
            }
        }

        /// <summary>正常退出打标记：下次启动按 5 秒阈值判断是否算中断。</summary>
        private static void MarkCleanShutdown()
        {
            try
            {
                using (var c = Db.OpenMain())
                    Db.Exec(c, "INSERT INTO ServerTicks(At,Clean) VALUES(GETDATE(),1)");
            }
            catch { }
        }

        /// <summary>后台巡检：到时自动开考、到点自动收卷</summary>
        private static void TickerLoop()
        {
            while (true)
            {
                try
                {
                    var now = DateTime.Now;
                    var list = Db.Query("SELECT Id,Status,StartAt,EndAt,COALESCE(EndPending,0) EndPending FROM Sessions WHERE Status IN ('scheduled','running','paused','finished','archived')");
                    foreach (var row in list)
                    {
                        int id = Db.Val<int>(row, "Id");
                        string st = Db.Val<string>(row, "Status");
                        bool endPending = Db.Val<int>(row, "EndPending") != 0;
                        if (st == "finished" || st == "archived")
                        {
                            // 断联补传后如果已答数变多，自动生成第 2 版归档
                            Api.RebuildArchivesIfNeeded(id);
                        }
                        if (st == "archived")
                        {
                            Api.TryAutoReviewArchive(id);
                            continue;
                        }
                        if (st == "scheduled")
                        {
                            // 中断挂起中：不自动开考，等教师点开始
                            if (endPending) continue;
                            var startAt = DateTime.Parse(Db.Val<string>(row, "StartAt"));
                            if (startAt <= now) Api.StartSession(id);
                        }
                        else
                        {
                            // 开考30分钟缺考判定 + 全员完成后自动归档
                            Api.TryAutoCompleteExam(id);
                            if (st != "running") continue;
                            // 服务端中断过：不按旧结束时间收卷，等教师确定结束时间
                            if (endPending) continue;
                            string endAtS = Db.Val<string>(row, "EndAt");
                            if (!string.IsNullOrEmpty(endAtS) && DateTime.Parse(endAtS) <= now) Api.FinishSession(id);
                        }
                    }
                }
                catch (Exception ex) { Db.Log("巡检异常: " + ex.Message); }
                Thread.Sleep(3000);
            }
        }

        private static void SnapshotLoop()
        {
            while (true)
            {
                try
                {
                    BackupSvc.DbSnapshot("", DateTime.Now.ToString("yyyyMMdd_HHmm"));
                }
                catch (Exception ex) { Db.Log("定时快照异常: " + ex.Message); }
                Thread.Sleep(Math.Max(1, Cfg.SnapshotIntervalMinutes) * 60000);
            }
        }
    }
}
