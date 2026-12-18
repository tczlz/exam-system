using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Data.SQLite;
using SqlConnection = System.Data.SQLite.SQLiteConnection;
using SqlTransaction = System.Data.SQLite.SQLiteTransaction;
using SqlCommand = System.Data.SQLite.SQLiteCommand;
using System.IO;
using System.Net;
using System.Text;
using ExamSystem.Common;

namespace ExamSystem.Server
{
    public static partial class Api
    {
        internal static Config Cfg { get { return Program.Cfg; } }

        // ==================== 基础设施 ====================

        public static void Ok(HttpListenerContext ctx, object data)
        {
            var dict = new Dictionary<string, object>();
            dict["ok"] = true;
            var d = data as Dictionary<string, object>;
            if (d != null) foreach (var kv in d) dict[kv.Key] = kv.Value;
            else if (data != null) dict["data"] = data;
            Write(ctx, dict, 200);
        }

        public static void Fail(HttpListenerContext ctx, string msg, int status = 200)
        {
            var d = new Dictionary<string, object> { { "ok", false }, { "msg", msg } };
            // 客户端靠 body 里的 code 判断 401（登录失效），必须带上
            if (status != 200) d["code"] = status;
            Write(ctx, d, status);
        }

        private static void Write(HttpListenerContext ctx, object obj, int status)
        {
            var json = Conv.ToJson(obj);
            var bytes = Encoding.UTF8.GetBytes(json);
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            ctx.Response.Headers["Pragma"] = "no-cache";
            ctx.Response.ContentEncoding = Encoding.UTF8;
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        public static Dictionary<string, object> Body(HttpListenerContext ctx)
        {
            try
            {
                using (var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                    return Conv.Obj(sr.ReadToEnd());
            }
            catch { return new Dictionary<string, object>(); }
        }

        private static Dictionary<string, object> Q(HttpListenerContext ctx, string key, string def = null)
        {
            var v = ctx.Request.QueryString[key];
            return new Dictionary<string, object>();
        }

        private static string Qs(HttpListenerContext ctx, string key, string def = "")
        {
            // HttpListener 用系统 ANSI 代码页解码查询串，中文会变成乱码；优先从 RawUrl 按 UTF-8 还原。
            var rawUrl = ctx.Request.RawUrl ?? "";
            var q = rawUrl.IndexOf('?');
            if (q >= 0)
            {
                foreach (var part in rawUrl.Substring(q + 1).Split('&'))
                {
                    var pair = part.Split(new[] { '=' }, 2);
                    if (pair.Length == 2 && pair[0] == key)
                    {
                        try { return Uri.UnescapeDataString(pair[1]); } catch { }
                    }
                }
            }
            var v = ctx.Request.QueryString[key];
            return string.IsNullOrEmpty(v) ? def : v;
        }

        private static int Qi(HttpListenerContext ctx, string key, int def = 0)
        {
            int v;
            return int.TryParse(Qs(ctx, key, ""), out v) ? v : def;
        }

        // ==================== 路由 ====================

        public static void Handle(HttpListenerContext ctx)
        {
            var path = ctx.Request.Url.AbsolutePath.ToLowerInvariant();

            if (path == "/api/login") { DoLogin(ctx); return; }
            if (path == "/api/auth/status") { AuthStatus(ctx); return; }
            if (path == "/api/auth/setup") { AuthSetup(ctx); return; }
            if (path.StartsWith("/api/client/")) { ClientHandle(ctx, path); return; }

            var token = Auth.Get(ctx);
            if (token == null) { Fail(ctx, "未登录或会话已过期，请重新登录", 401); return; }

            if (path.StartsWith("/api/media/") && path != "/api/media/upload") { MediaGet(ctx, path); return; }

            switch (path)
            {
                case "/api/overview": Overview(ctx); return;
                case "/api/behavior/page": BehaviorPage(ctx); return;
                case "/api/behavior/shot": BehaviorShot(ctx); return;
                case "/api/media/upload": MediaUpload(ctx); return;
                case "/api/q/list": QList(ctx); return;
                case "/api/q/create": QCreate(ctx); return;
                case "/api/q/update": QUpdate(ctx); return;
                case "/api/q/delete": QSoftDelete(ctx); return;
                case "/api/q/restore": QRestore(ctx); return;
                case "/api/q/purge": QPurge(ctx); return;
                case "/api/q/move": QMove(ctx); return;
                case "/api/folder/list": FolderList(ctx); return;
                case "/api/folder/create": FolderCreate(ctx); return;
                case "/api/folder/rename": FolderRename(ctx); return;
                case "/api/folder/delete": FolderDelete(ctx); return;
                case "/api/folder/restore": FolderRestore(ctx); return;
                case "/api/folder/purge": FolderPurge(ctx); return;
                case "/api/folder/move": FolderMove(ctx); return;
                case "/api/q/import": QImport(ctx); return;
                case "/api/q/template": QTemplate(ctx); return;
                case "/api/class/list": ClassList(ctx); return;
                case "/api/class/create": ClassCreate(ctx); return;
                case "/api/class/update": ClassUpdate(ctx); return;
                case "/api/class/archive": ClassArchive(ctx); return;
                case "/api/class/restore": ClassRestore(ctx); return;
                case "/api/class/delete": ClassDelete(ctx); return;
                case "/api/class/purge": ClassPurge(ctx); return;
                case "/api/student/list": StudentList(ctx); return;
                case "/api/student/create": StudentCreate(ctx); return;
                case "/api/student/update": StudentUpdate(ctx); return;
                case "/api/student/importfile": StudentImportFile(ctx); return;
                case "/api/student/template": StudentTemplate(ctx); return;
                case "/api/student/delete": StudentDelete(ctx); return;
                case "/api/student/restore": StudentRestore(ctx); return;
                case "/api/student/purge": StudentPurge(ctx); return;
                case "/api/student/transfer": StudentTransfer(ctx); return;
                case "/api/paper/create": PaperCreate(ctx); return;
                case "/api/paper/compose": PaperCompose(ctx); return;
                case "/api/paper/list": PaperList(ctx); return;
                case "/api/paper/detail": PaperDetail(ctx); return;
                case "/api/paper/meta": PaperMeta(ctx); return;
                case "/api/paper/export/package": PackageExport(ctx); return;
                case "/api/paper/export": PaperExport(ctx); return;
                case "/api/paper/section/rename": PaperSectionRename(ctx); return;
                case "/api/paper/section/meta": PaperSectionMeta(ctx); return;
                case "/api/paper/section/create": PaperSectionCreate(ctx); return;
                case "/api/paper/section/delete": PaperSectionDelete(ctx); return;
                case "/api/paper/section/balance": PaperSectionBalanceApi(ctx); return;
                case "/api/paper/section/move": PaperSectionMove(ctx); return;
                case "/api/paper/section/reorder": PaperSectionReorder(ctx); return;
                case "/api/paper/item/add": PaperItemAdd(ctx); return;
                case "/api/paper/item/delete": PaperItemDelete(ctx); return;
                case "/api/paper/item/score": PaperItemScore(ctx); return;
                case "/api/paper/item/move": PaperItemMove(ctx); return;
                case "/api/paper/validate": PaperValidateApi(ctx); return;
                case "/api/paper/publish": PaperPublish(ctx); return;
                case "/api/session/create": SessionCreate(ctx); return;
                case "/api/session/addstudents": SessionAddStudents(ctx); return;
                case "/api/session/list": SessionList(ctx); return;
                case "/api/session/code": SessionCode(ctx); return;
                case "/api/session/start": SessionStart(ctx); return;
                case "/api/session/schedule": SessionSchedule(ctx); return;
                case "/api/session/pause": SessionPauseApi(ctx); return;
                case "/api/session/resume": SessionResumeApi(ctx); return;
                case "/api/session/extend": SessionExtendApi(ctx); return;
                case "/api/session/endat": SessionEndAt(ctx); return;
                case "/api/session/lost": SessionLost(ctx); return;
                case "/api/session/finish": SessionFinish(ctx); return;
                case "/api/session/restart": SessionRestart(ctx); return;
                case "/api/session/force": SessionForce(ctx); return;
                case "/api/session/monitor": SessionMonitor(ctx); return;
                case "/api/session/student-behaviors": SessionStudentBehaviors(ctx); return;
                case "/api/session/student-lock": SessionStudentLock(ctx); return;
                case "/api/session/cheat-monitor": SessionCheatMonitor(ctx); return;
                case "/api/session/cheat-options": SessionCheatOptionsApi(ctx); return;
                case "/api/session/alert/ack": SessionAlertAck(ctx); return;
                case "/api/session/alert/ack-all": SessionAlertAckAll(ctx); return;
                case "/api/session/notices": SessionNoticesApi(ctx); return;
                case "/api/session/notice/ack": SessionNoticeAck(ctx); return;
                case "/api/session/archive": SessionArchiveApi(ctx); return;
                case "/api/session/verify": SessionVerifyApi(ctx); return;
                case "/api/session/clear": SessionClear(ctx); return;
                case "/api/session/clearstatus": SessionClearStatus(ctx); return;
                case "/api/review/list": ReviewList(ctx); return;
                case "/api/review/sheet": ReviewSheet(ctx); return;
                case "/api/review/score": ReviewScore(ctx); return;
                case "/api/review/submit": ReviewSubmit(ctx); return;
                case "/api/review/settings": ReviewSettings(ctx); return;
                case "/api/session/reviewer": SessionReviewer(ctx); return;
                case "/api/archive/list": ArchiveListApi(ctx); return;
                case "/api/archive/unlock": ArchiveUnlockApi(ctx); return;
                case "/api/archive/detail": ArchiveDetailApi(ctx); return;
                case "/api/archive/file": ArchiveFileApi(ctx); return;
                case "/api/archive/image": ArchiveImageApi(ctx); return;
                case "/api/archive/download": ArchiveDownloadApi(ctx); return;
                case "/api/system/reset": SystemReset(ctx); return;
                case "/api/network": NetworkApi(ctx); return;
                case "/api/export": ExportExcel(ctx); return;
                case "/api/file": FileApi(ctx); return;
                default: Fail(ctx, "接口不存在: " + path); return;
            }
        }

        // ==================== 登录与概览 ====================

        private static void AuthStatus(HttpListenerContext ctx)
        {
            var rows = Db.Query("SELECT TOP 1 Id,DisplayName,Pwd FROM Teachers ORDER BY Id");
            bool needsSetup = rows.Count == 0 || string.IsNullOrEmpty(Db.Val<string>(rows[0], "Pwd"));
            Ok(ctx, new Dictionary<string, object>
            {
                { "needsSetup", needsSetup },
                { "name", rows.Count > 0 ? (Db.Val<string>(rows[0], "DisplayName") ?? "管理员") : "管理员" }
            });
        }

        private static void AuthSetup(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var pwd = Conv.Get<string>(b, "pwd", "");
            if (pwd.Length < 6) { Fail(ctx, "密码至少 6 位"); return; }
            if (pwd.Length > 64) { Fail(ctx, "密码不能超过 64 位"); return; }

            var rows = Db.Query("SELECT TOP 1 Id,Pwd,DisplayName,Roles FROM Teachers ORDER BY Id");
            if (rows.Count > 0 && !string.IsNullOrEmpty(Db.Val<string>(rows[0], "Pwd")))
            {
                Fail(ctx, "密码已经设置，请直接登录");
                return;
            }

            string name = "管理员", roles = "命题/监考/阅卷/管理员";
            using (var c = Db.OpenMain())
            {
                if (rows.Count == 0)
                {
                    Db.Exec(c, "INSERT INTO Teachers(UserName,Pwd,DisplayName,Roles) VALUES('admin',@p0,@p1,@p2)", pwd, name, roles);
                }
                else
                {
                    name = Db.Val<string>(rows[0], "DisplayName") ?? name;
                    roles = Db.Val<string>(rows[0], "Roles") ?? roles;
                    Db.Exec(c, "UPDATE Teachers SET Pwd=@p0 WHERE Id=@p1", pwd, Db.Val<int>(rows[0], "Id"));
                }
            }
            var token = Auth.Issue(new TokenInfo { Role = "teacher", Name = name });
            Db.Log("首次设置教师登录密码");
            Ok(ctx, new Dictionary<string, object> { { "token", token }, { "name", name }, { "roles", roles } });
        }

        private static void DoLogin(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var pwd = Conv.Get<string>(b, "pwd", "");
            if (string.IsNullOrEmpty(pwd)) { Fail(ctx, "请输入密码", 401); return; }

            var rows = Db.Query("SELECT TOP 1 Id,DisplayName,Roles,Pwd FROM Teachers ORDER BY Id");
            if (rows.Count == 0 || string.IsNullOrEmpty(Db.Val<string>(rows[0], "Pwd")))
            {
                Fail(ctx, "系统尚未设置密码，请先完成首次设置", 401);
                return;
            }
            if (!string.Equals(Db.Val<string>(rows[0], "Pwd"), pwd, StringComparison.Ordinal))
            {
                Fail(ctx, "密码不正确", 401);
                return;
            }
            var token = Auth.Issue(new TokenInfo { Role = "teacher", Name = Db.Val<string>(rows[0], "DisplayName") });
            Ok(ctx, new Dictionary<string, object>
            {
                { "token", token },
                { "name", Db.Val<string>(rows[0], "DisplayName") },
                { "roles", Db.Val<string>(rows[0], "Roles") }
            });
        }

        /// <summary>按范围重置系统：exam / paper / students / questions / all</summary>
        private static void SystemReset(HttpListenerContext ctx)
        {
            if (!string.Equals(ctx.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                Fail(ctx, "重置需要通过界面确认后执行", 405);
                return;
            }
            var b = Body(ctx);
            var scope = Conv.Get<string>(b, "scope", "all").Trim().ToLowerInvariant();
            if (Array.IndexOf(new[] { "exam", "paper", "students", "questions", "all" }, scope) < 0)
            { Fail(ctx, "重置范围不正确"); return; }
            var pwd = Conv.Get<string>(b, "pwd", "");
            var teachers = Db.Query("SELECT Pwd FROM Teachers LIMIT 1");
            if (teachers.Count == 0) { Fail(ctx, "请先设置服务器登录密码"); return; }
            if (string.IsNullOrEmpty(pwd) || !string.Equals(Db.Val<string>(teachers[0], "Pwd"), pwd, StringComparison.Ordinal))
            { Fail(ctx, "服务器登录密码不正确，重置未执行"); return; }

            using (var c = Db.OpenMain())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    if (scope == "exam")
                    {
                        ClearResults(c, tx);
                        Db.Exec(c, tx, @"UPDATE SessionStudents SET Submitted=0,SubmitAt=NULL,TotalScore=NULL,
                            Reviewed=0,ReviewAt=NULL,SnapAnswered=0,SnapHash=NULL,LastSeen=NULL,MachineName=NULL,Status='joined',
                            Absent=0,AbsentAt=NULL,ArchiveAt=NULL,ArchivePhase=NULL");
                        Db.Exec(c, tx, @"UPDATE Sessions SET Status='prep',StartAt=NULL,EndAt=NULL,Code=NULL,CodeGen=0,CodeSalt=0,ClearStatus=NULL,PausedAt=NULL,PausedRemainingSec=NULL,ExtraMinutes=0,
                            ExamArchiveAt=NULL,ExamArchiveDir=NULL,ReviewArchiveAt=NULL,ReviewArchiveDir=NULL,ArchiveRun=NULL");
                    }
                    else
                    {
                        ClearResults(c, tx);
                        Db.Exec(c, tx, "DELETE FROM SessionStudents");
                        Db.Exec(c, tx, "DELETE FROM Sessions");
                        Db.Exec(c, tx, "DELETE FROM PaperItems");
                        Db.Exec(c, tx, "DELETE FROM PaperSections");
                        Db.Exec(c, tx, "DELETE FROM Papers");
                        if (scope == "students")
                        {
                            Db.Exec(c, tx, "DELETE FROM Students");
                            Db.Exec(c, tx, "DELETE FROM Classes");
                        }
                        else if (scope == "questions")
                        {
                            Db.Exec(c, tx, "DELETE FROM Questions");
                            Db.Exec(c, tx, "DELETE FROM Folders");
                        }
                        else if (scope == "all")
                        {
                            Db.Exec(c, tx, "DELETE FROM Questions");
                            Db.Exec(c, tx, "DELETE FROM Folders");
                            Db.Exec(c, tx, "DELETE FROM Students");
                            Db.Exec(c, tx, "DELETE FROM Classes");
                            Db.Exec(c, tx, "DELETE FROM Media");
                            Db.Exec(c, tx, "DELETE FROM BackupLogs");
                            Db.Exec(c, tx, "DELETE FROM OpLogs");
                            Db.Exec(c, tx, "UPDATE Teachers SET Pwd=''");
                        }
                    }
                    tx.Commit();
                }
                catch
                {
                    tx.Rollback();
                    throw;
                }
            }
            if (scope == "all") Auth.Clear();
            Db.Log("系统重置完成，范围：" + scope);
            Ok(ctx, new Dictionary<string, object> { { "scope", scope }, { "needsSetup", scope == "all" } });
        }

        private static void ClearResults(SqlConnection c, SqlTransaction tx)
        {
            Db.Exec(c, tx, "DELETE FROM Answers");
            Db.Exec(c, tx, "DELETE FROM Scores");
            Db.Exec(c, tx, "DELETE FROM Snapshots");
            Db.Exec(c, tx, "DELETE FROM Behaviors");
            Db.Exec(c, tx, "DELETE FROM ClearTasks");
            Db.Exec(c, tx, "DELETE FROM Attachments");
            Db.Exec(c, tx, "DELETE FROM Archives");
            Db.Exec(c, tx, "DELETE FROM SessionArchives");
            Db.Exec(c, tx, "DELETE FROM SessionNotices");
        }

        private static void Overview(HttpListenerContext ctx)
        {
            var q = Convert.ToInt32(Db.Query("SELECT COUNT(1) n FROM Questions WHERE Status='active'")[0]["n"]);
            var p = Convert.ToInt32(Db.Query("SELECT COUNT(1) n FROM Papers")[0]["n"]);
            var s = Convert.ToInt32(Db.Query("SELECT COUNT(1) n FROM Sessions")[0]["n"]);
            var running = Convert.ToInt32(Db.Query("SELECT COUNT(1) n FROM Sessions WHERE Status='running'")[0]["n"]);
            var scored = Convert.ToInt32(Db.Query("SELECT COUNT(1) n FROM Scores")[0]["n"]);
            var recent = Db.Query("SELECT TOP 5 Id,Name,Status,Mode,StartAt,EndAt FROM Sessions ORDER BY Id DESC");
            var paper = Db.Query("SELECT TOP 1 p.Id,p.Name,p.TotalScore,p.Status FROM Papers p JOIN Sessions s ON s.PaperId=p.Id ORDER BY s.Id DESC");
            if (paper.Count == 0) paper = Db.Query("SELECT TOP 1 Id,Name,TotalScore,Status FROM Papers ORDER BY Id DESC");
            var session = Db.Query("SELECT TOP 1 Id,PaperId,Name,Status,Mode,StartAt,EndAt,ReviewerText,ReviewerMediaId FROM Sessions ORDER BY Id DESC");
            int currentStudents = 0, currentSubmitted = 0;
            if (session.Count > 0)
            {
                currentStudents = Convert.ToInt32(Db.Query("SELECT COUNT(1) n FROM SessionStudents WHERE SessionId=@p0", session[0]["Id"])[0]["n"]);
                currentSubmitted = Convert.ToInt32(Db.Query("SELECT COUNT(1) n FROM SessionStudents WHERE SessionId=@p0 AND Submitted=1", session[0]["Id"])[0]["n"]);
            }
            Ok(ctx, new Dictionary<string, object>
            {
                { "questions", q }, { "papers", p }, { "sessions", s }, { "running", running },
                { "scores", scored }, { "recent", recent },
                { "currentPaper", paper.Count > 0 ? paper[0] : null },
                { "currentSession", session.Count > 0 ? session[0] : null },
                { "currentStudents", currentStudents }, { "currentSubmitted", currentSubmitted },
                { "serverIp", Cfg.ServerIp == "" ? ExamCode.GetLocalIp() : Cfg.ServerIp },
                { "port", Cfg.Port }
            });
        }

        // ==================== 题库 ====================

        private static readonly string[] ValidTypes = { "single", "multi", "fill", "judge", "term", "short", "essay", "solution", "calc" };

        /// <summary>主观作答题的细分题型，均需人工评分</summary>
        private static bool IsManualType(string type)
        {
            return type == "term" || type == "short" || type == "essay" || type == "solution" || type == "calc";
        }

        /// <summary>选择题、填空题、判断题由自动评卷处理</summary>
        private static bool IsObjectiveType(string type)
        {
            return type == "single" || type == "multi" || type == "fill" || type == "judge";
        }

        private static void QList(HttpListenerContext ctx)
        {
            string type = Qs(ctx, "type");
            string keyword = Qs(ctx, "keyword", "").Trim();
            int folderId = Qi(ctx, "folderId", -2);   // -2=全部，-1=根（未分目录），>0=指定文件夹（含子文件夹）
            int trash = Qi(ctx, "deleted", 0);

            var conds = new List<string> { trash == 1 ? "q.Status='deleted'" : "q.Status='active'" };
            if (!string.IsNullOrEmpty(type)) conds.Add("q.QType='" + type.Replace("'", "") + "'");
            if (!string.IsNullOrEmpty(keyword)) conds.Add("q.Stem LIKE @p0");
            if (folderId == -1) conds.Add("q.FolderId IS NULL");
            else if (folderId > 0)
            {
                List<int> subs;
                using (var c = Db.OpenMain()) subs = Folder.Descendants(c, folderId);
                conds.Add(subs.Count > 0 ? "q.FolderId IN (" + ExamSystem.Common.TextCompat.JoinInts(subs) + ")" : "q.FolderId=" + folderId);
            }

            var sql = @"SELECT q.Id,q.QType,q.DisplayName,q.Stem,q.OptionsJson,q.AnswerJson,q.Directory,q.Difficulty,
                q.Knowledge,q.Tags,q.Analysis,q.FolderId,q.Status,f.Name FolderName,q.TrashFolderPath,
                (SELECT COUNT(1) FROM PaperItems pi JOIN Sessions se ON se.PaperId=pi.PaperId WHERE pi.QuestionId=q.Id) UseCount,
                CONVERT(NVARCHAR(20),q.CreatedAt,120) CreatedAt,
                CONVERT(NVARCHAR(20),q.DeletedAt,120) DeletedAt
                FROM Questions q LEFT JOIN Folders f ON f.Id=q.FolderId
                WHERE " + string.Join(" AND ", conds.ToArray()) + " ORDER BY q.Id DESC";

            var rows = string.IsNullOrEmpty(keyword) ? Db.Query(sql) : Db.Query(sql, "%" + keyword + "%");
            var list = new List<Dictionary<string, object>>();
            foreach (var r in rows)
            {
                var optObj = Conv.Obj(Db.Val<string>(r, "OptionsJson"));
                r["options"] = (optObj != null && optObj.ContainsKey("list")) ? optObj["list"] : (object)new List<object>();
                r["answer"] = Conv.Obj(Db.Val<string>(r, "AnswerJson"));
                // 回收站里优先显示删除时记下的完整路径（原文件夹被彻底删掉也能看出原来在哪）
                string snapPath = Db.Val<string>(r, "TrashFolderPath");
                if (snapPath != null && string.Equals(Db.Val<string>(r, "Status"), "deleted", StringComparison.OrdinalIgnoreCase))
                    r["FolderName"] = snapPath;
                r.Remove("OptionsJson"); r.Remove("AnswerJson");
                list.Add(r);
            }
            Ok(ctx, new Dictionary<string, object> { { "list", list }, { "total", list.Count } });
        }

        private static void QCreate(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var type = Conv.Get<string>(b, "type", "");
            if (Array.IndexOf(ValidTypes, type) < 0) { Fail(ctx, "题型不正确"); return; }
            var stem = Conv.Get<string>(b, "stem", "").Trim();
            if (stem.Length == 0) { Fail(ctx, "题干不能为空"); return; }

            var options = b.ContainsKey("options") ? Conv.List(b, "options") : new List<Dictionary<string, object>>();
            var optionsDict = new Dictionary<string, object> { { "list", options } };

            object answer;
            if (type == "single" || type == "multi" || type == "judge")
            {
                var keys = Conv.StrArray(b, "keys");
                if (keys.Length == 0) { Fail(ctx, "标准答案不能为空"); return; }
                answer = new Dictionary<string, object> { { "keys", keys } };
                if (options.Count == 0 && type != "judge") { Fail(ctx, "选择题至少需要两个选项"); return; }
            }
            else if (type == "fill")
            {
                if (!b.ContainsKey("blanks")) { Fail(ctx, "填空题需要给出可接受答案"); return; }
                answer = new Dictionary<string, object>
                {
                    { "blanks", b["blanks"] },
                    { "ignoreCase", b.ContainsKey("ignoreCase") ? b["ignoreCase"] : new List<object>() },
                    { "ignoreOrder", b.ContainsKey("ignoreOrder") ? b["ignoreOrder"] : false },
                    { "manual", b.ContainsKey("manual") ? b["manual"] : false }
                };
            }
            else
            {
                answer = new Dictionary<string, object> { { "reference", Conv.Get<string>(b, "reference", "") } };
            }

            var display = Conv.Get<string>(b, "display", DefaultDisplay(type));
            int folderId = Conv.Get<int>(b, "folderId", 0);
            using (var c = Db.OpenMain())
            {
                Db.Exec(c, @"INSERT INTO Questions(QType,DisplayName,Stem,OptionsJson,AnswerJson,Score,ScopeTag,FolderId,Difficulty,Knowledge,Tags,Analysis)
                    VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11)",
                    type, display, stem, Conv.ToJson(optionsDict), Conv.ToJson(answer), DBNull.Value,
                    Conv.Get<string>(b, "scope", null), folderId > 0 ? (object)folderId : DBNull.Value,
                    Conv.Get<string>(b, "difficulty", null), Conv.Get<string>(b, "knowledge", null),
                    Conv.Get<string>(b, "tags", null), Conv.Get<string>(b, "analysis", null));
                var id = Convert.ToInt32(Db.Query(c, "SELECT MAX(Id) Id FROM Questions")[0]["Id"]);
                Ok(ctx, new Dictionary<string, object> { { "id", id } });
            }
        }

        private static string DefaultDisplay(string type)
        {
            switch (type)
            {
                case "single": return "单项选择题";
                case "multi": return "多项选择题";
                case "fill": return "填空题";
                case "judge": return "判断题";
                case "term": return "名词解释";
                case "short": return "简答题";
                case "essay": return "论述题";
                case "calc": return "计算题";
                default: return "解答题";
            }
        }

        private static void QDelete(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var ids = IDS(b);
            if (ids.Count == 0) { Fail(ctx, "请选择要删除的题目"); return; }
            using (var c = Db.OpenMain())
            {
                foreach (var id in ids)
                    Db.Exec(c, "UPDATE Questions SET Status='deleted', DeletedAt=GETDATE() WHERE Id=@p0", id);
            }
            Ok(ctx, new Dictionary<string, object> { { "deleted", ids.Count } });
        }

        // ==================== 考生（实现见 Api.Student.cs）====================

        // ==================== 组卷 ====================

        /// <summary>新建一张空白试卷并写入初始大题；题目进入试卷后再从题库选择</summary>
        private static void PaperCreate(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var name = Conv.Get<string>(b, "name", "").Trim();
            if (name.Length == 0) name = "试卷" + DateTime.Now.ToString("MMddHHmm");
            if (name.Length > 100) { Fail(ctx, "试卷名称不能超过 100 个字符"); return; }
            var sections = Conv.List(b, "sections");
            if (sections.Count == 0) { Fail(ctx, "请至少设置一个大题"); return; }

            var typeSet = new List<string>();
            var clean = new List<Dictionary<string, object>>();
            decimal total = 0m;
            foreach (var it in sections)
            {
                var type = Conv.Get<string>(it, "type", "").Trim();
                if (Array.IndexOf(ValidTypes, type) < 0) { Fail(ctx, "题型不正确: " + type); return; }
                if (typeSet.Contains(type)) { Fail(ctx, "同一题型只能设置一个大题"); return; }
                typeSet.Add(type);
                var secName = DefaultDisplay(type);
                decimal score = Conv.Get<decimal>(it, "score", 0m);
                if (score <= 0 || score > 999) { Fail(ctx, "大题总分需大于 0 且不超过 999"); return; }
                int itemCount = Conv.Get<int>(it, "count", 0);
                if (itemCount <= 0 || itemCount > 999) { Fail(ctx, "小题数量需为 1~999"); return; }
                total += score;
                clean.Add(new Dictionary<string, object>
                {
                    { "type", type }, { "name", secName }, { "score", score }, { "count", itemCount }
                });
            }

            int paperId;
            using (var c = Db.OpenMain())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var exists = Db.Query(c, tx, "SELECT COUNT(1) n FROM Papers");
                    if (Convert.ToInt32(exists[0]["n"]) > 0) { Fail(ctx, "已有试卷，请先重置试卷后再组卷"); return; }

                    Db.Exec(c, tx, "INSERT INTO Papers(Name,TotalScore,Status,Spec) VALUES(@p0,@p1,'draft',@p2)",
                        name, total, Conv.ToJson(clean));
                    paperId = Convert.ToInt32(Db.Query(c, tx, "SELECT last_insert_rowid() AS id")[0]["id"]);
                    int seq = 0;
                    foreach (var it in clean)
                    {
                        seq++;
                        Db.Exec(c, tx, "INSERT INTO PaperSections(PaperId,QType,Name,Seq,Score,ItemCount) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)",
                            paperId, Convert.ToString(it["type"]), Convert.ToString(it["name"]), seq, Convert.ToDecimal(it["score"]), Convert.ToInt32(it["count"]));
                    }
                    tx.Commit();
                }
                catch (Exception ex)
                {
                    tx.Rollback();
                    Fail(ctx, ex.Message);
                    return;
                }
            }
            Db.Log("组卷新建试卷：" + name + "（" + clean.Count + " 个大题，" + total + " 分）");
            Ok(ctx, new Dictionary<string, object> { { "paperId", paperId }, { "total", total } });
        }

        private static void PaperCompose(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var name = Conv.Get<string>(b, "name", "");
            if (name.Length == 0) name = "试卷" + DateTime.Now.ToString("MMddHHmm");
            decimal total = Conv.Get<decimal>(b, "total", 100m);
            var items = Conv.List(b, "items");
            if (items.Count == 0) { Fail(ctx, "请至少设置一种题型的题量"); return; }

            var spec = new List<Dictionary<string, object>>();
            foreach (var it in items)
            {
                var t = Conv.Get<string>(it, "type", "");
                if (Array.IndexOf(ValidTypes, t) < 0) { Fail(ctx, "题型不正确: " + t); return; }
                int cnt = Conv.Get<int>(it, "count", 0);
                decimal sc = Conv.Get<decimal>(it, "score", 0m);
                if (cnt <= 0 || sc <= 0) { Fail(ctx, "题量与单题分值都必须大于 0"); return; }
                spec.Add(new Dictionary<string, object> { { "type", t }, { "count", cnt }, { "score", sc } });
            }

            int paperId;
            using (var c = Db.OpenMain())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    Db.Exec(c, tx, "INSERT INTO Papers(Name,TotalScore,Status,Spec) VALUES(@p0,@p1,'draft',@p2)", name, total, Conv.ToJson(spec));
                    paperId = Convert.ToInt32(Db.Query(c, tx, "SELECT last_insert_rowid() AS id")[0]["id"]);

                    // 同一题型集中为一个大题，大题顺序按组卷时填写的顺序，生成后仍可调整/改名
                    int sectionSeq = 0;
                    var seenSections = new List<string>();
                    foreach (var it in spec)
                    {
                        var st = Convert.ToString(it["type"]);
                        if (seenSections.Contains(st)) continue;
                        seenSections.Add(st);
                        sectionSeq++;
                        decimal sectionScore = 0m;
                        int sectionCount = 0;
                        foreach (var si in spec)
                        {
                            if (Convert.ToString(si["type"]) != st) continue;
                            sectionScore += Convert.ToInt32(si["count"]) * Convert.ToDecimal(si["score"]);
                            sectionCount += Convert.ToInt32(si["count"]);
                        }
                        Db.Exec(c, tx, "INSERT INTO PaperSections(PaperId,QType,Name,Seq,Score,ItemCount) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)",
                            paperId, st, DefaultDisplay(st), sectionSeq, sectionScore, sectionCount);
                    }

                    int seq = 0;
                    foreach (var it in spec)
                    {
                        var t = Convert.ToString(it["type"]);
                        int cnt = Convert.ToInt32(it["count"]);
                        decimal sc = Convert.ToDecimal(it["score"]);
                        var picked = Db.Query(c, tx, "SELECT TOP (@p1) Id FROM Questions WHERE QType=@p0 AND Status='active' ORDER BY NEWID()", t, cnt);
                        if (picked.Count < cnt) throw new Exception("题型【" + DefaultDisplay(t) + "】题库中只有 " + picked.Count + " 题，不足 " + cnt + " 题");
                        foreach (var p in picked)
                        {
                            seq++;
                            Db.Exec(c, tx, "INSERT INTO PaperItems(PaperId,QuestionId,QType,Seq,Score) VALUES(@p0,@p1,@p2,@p3,@p4)",
                                paperId, Db.Val<int>(p, "Id"), t, seq, sc);
                        }
                    }
                    SyncPaperTotal(c, tx, paperId);
                    tx.Commit();
                }
                catch (Exception ex)
                {
                    tx.Rollback();
                    Fail(ctx, ex.Message);
                    return;
                }
            }

            var check = ValidatePaper(paperId);
            Ok(ctx, new Dictionary<string, object> { { "paperId", paperId }, { "checks", check.Checks }, { "actual", check.ActualTotal }, { "pass", check.Pass } });
        }

        private class PaperCheckResult
        {
            public decimal ActualTotal;
            public bool Pass;
            public List<Dictionary<string, object>> Checks = new List<Dictionary<string, object>>();
        }

        private static PaperCheckResult ValidatePaper(int paperId)
        {
            var res = new PaperCheckResult();
            var papers = Db.Query("SELECT Id,TotalScore FROM Papers WHERE Id=@p0", paperId);
            if (papers.Count == 0) { res.Checks.Add(new Dictionary<string, object> { { "name", "试卷存在" }, { "pass", false }, { "msg", "试卷不存在" } }); return res; }

            decimal expected = Convert.ToDecimal(papers[0]["TotalScore"]);
            var sections = Db.Query("SELECT Id,QType,Name,Score FROM PaperSections WHERE PaperId=@p0 ORDER BY Seq,Id", paperId);
            var stats = Db.Query("SELECT QType,COUNT(1) cnt,ISNULL(SUM(Score),0) actual FROM PaperItems WHERE PaperId=@p0 GROUP BY QType", paperId);

            decimal actualTotal = 0m, sectionTotal = 0m;
            bool sectionOk = sections.Count > 0;
            bool countOk = sections.Count > 0;
            string sectionMsg = sections.Count == 0 ? "试卷还没有大题" : "各大题分值已设置";
            string countMsg = sections.Count == 0 ? "试卷还没有大题" : "各大题均已选题";
            foreach (var s in sections)
            {
                var qt = Db.Val<string>(s, "QType");
                var name = Db.Val<string>(s, "Name");
                decimal need = Db.Val<decimal>(s, "Score");
                var stat = stats.Find(x => string.Equals(Convert.ToString(x["QType"]), qt, StringComparison.OrdinalIgnoreCase));
                int cnt = stat == null ? 0 : Convert.ToInt32(stat["cnt"]);
                decimal got = stat == null ? 0m : Convert.ToDecimal(stat["actual"]);
                sectionTotal += need;
                actualTotal += got;
                if (need <= 0) { sectionOk = false; sectionMsg = "【" + name + "】未设置大题总分"; }
                else if (Math.Abs(got - need) >= 0.01m) { sectionOk = false; sectionMsg = "【" + name + "】题目合计 " + got + " 分，大题总分 " + need + " 分"; }
                if (cnt == 0) { countOk = false; countMsg = "【" + name + "】还没有选题"; }
            }
            res.ActualTotal = actualTotal;
            res.Checks.Add(new Dictionary<string, object> { { "name", "大题分值" }, { "pass", sectionOk }, { "msg", sectionMsg } });
            res.Checks.Add(new Dictionary<string, object> { { "name", "大题题量" }, { "pass", countOk }, { "msg", countMsg } });

            var noScore = Db.Query("SELECT COUNT(1) n FROM PaperItems WHERE PaperId=@p0 AND Score<=0", paperId)[0]["n"];
            bool scoreOk = Convert.ToInt32(noScore) == 0;
            res.Checks.Add(new Dictionary<string, object> { { "name", "每题已设分值" }, { "pass", scoreOk }, { "msg", scoreOk ? "所有题目均设置了分值" : "有 " + noScore + " 题未设置分值" } });

            bool totalOk = Math.Abs(sectionTotal - expected) < 0.01m && Math.Abs(actualTotal - expected) < 0.01m;
            string totalMsg = totalOk ? "实际总分 " + actualTotal + " 与试卷总分一致"
                : "大题设定合计 " + sectionTotal + " 分，题目合计 " + actualTotal + " 分，试卷总分 " + expected + " 分";
            res.Checks.Add(new Dictionary<string, object> { { "name", "试卷总分" }, { "pass", totalOk }, { "msg", totalMsg } });

            var incomplete = Db.Query(@"SELECT COUNT(1) n FROM PaperItems pi JOIN Questions q ON q.Id=pi.QuestionId
                WHERE pi.PaperId=@p0 AND (LEN(LTRIM(q.Stem))=0 OR (q.QType NOT IN ('term','short','essay','solution','calc') AND ISNULL(q.AnswerJson,'')=''))", paperId)[0]["n"];
            bool contentOk = Convert.ToInt32(incomplete) == 0;
            res.Checks.Add(new Dictionary<string, object> { { "name", "题干与标准答案完整" }, { "pass", contentOk }, { "msg", contentOk ? "题干与标准答案均完整" : "有 " + incomplete + " 题缺题干或标准答案" } });

            res.Pass = sectionOk && countOk && scoreOk && totalOk && contentOk;
            return res;
        }

        private static void PaperValidateApi(HttpListenerContext ctx)
        {
            var r = ValidatePaper(Qi(ctx, "id"));
            Ok(ctx, new Dictionary<string, object> { { "checks", r.Checks }, { "actual", r.ActualTotal }, { "pass", r.Pass } });
        }

        private static void PaperPublish(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "id", 0);
            var r = ValidatePaper(id);
            if (!r.Pass) { Ok(ctx, new Dictionary<string, object> { { "pass", false }, { "checks", r.Checks }, { "msg", "校验未通过，不能发布" } }); return; }
            using (var c = Db.OpenMain())
                Db.Exec(c, "UPDATE Papers SET Status='published', PublishedAt=GETDATE() WHERE Id=@p0", id);
            Ok(ctx, new Dictionary<string, object> { { "pass", true }, { "checks", r.Checks } });
        }

        private static void PaperList(HttpListenerContext ctx)
        {
            var rows = Db.Query(@"SELECT p.Id,p.Name,p.TotalScore,p.Status,CONVERT(NVARCHAR(20),p.CreatedAt,120) CreatedAt,
                (SELECT COUNT(1) FROM PaperItems i WHERE i.PaperId=p.Id) Items,
                (SELECT ISNULL(SUM(Score),0) FROM PaperItems i WHERE i.PaperId=p.Id) Actual
                FROM Papers p ORDER BY p.Id DESC");
            Ok(ctx, new Dictionary<string, object> { { "list", rows } });
        }

        private static void PaperDetail(HttpListenerContext ctx)
        {
            int id = Qi(ctx, "id");
            var papers = Db.Query("SELECT Id,Name,TotalScore,Status,Spec,Reviewer FROM Papers WHERE Id=@p0", id);
            if (papers.Count == 0) { Fail(ctx, "试卷不存在"); return; }
            using (var c = Db.OpenMain()) Db.EnsurePaperSections(c, id);
            var items = Db.Query(@"SELECT pi.Seq,pi.QType,pi.Score,q.Id QuestionId,q.Stem,q.DisplayName,q.OptionsJson,q.AnswerJson
                FROM PaperItems pi JOIN Questions q ON q.Id=pi.QuestionId WHERE pi.PaperId=@p0 ORDER BY pi.Seq", id);
            foreach (var it in items)
            {
                var optObj = Conv.Obj(Db.Val<string>(it, "OptionsJson"));
                it["options"] = optObj.ContainsKey("list") ? (optObj["list"] ?? (object)new List<object>()) : (object)new List<object>();
                it["answer"] = Conv.Obj(Db.Val<string>(it, "AnswerJson"));
                it.Remove("OptionsJson"); it.Remove("AnswerJson");
            }
            var sections = Db.Query("SELECT Id,QType,Name,Seq,Score,ItemCount FROM PaperSections WHERE PaperId=@p0 ORDER BY Seq,Id", id);
            var secStats = Db.Query("SELECT QType,COUNT(1) cnt,ISNULL(SUM(Score),0) actual FROM PaperItems WHERE PaperId=@p0 GROUP BY QType", id);
            var itemsByType = new Dictionary<string, List<Dictionary<string, object>>>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in items)
            {
                string qt = Convert.ToString(it["QType"]);
                if (!itemsByType.ContainsKey(qt)) itemsByType[qt] = new List<Dictionary<string, object>>();
                itemsByType[qt].Add(it);
            }
            decimal itemTotal = 0m;
            foreach (var s in sections)
            {
                var qt = Db.Val<string>(s, "QType");
                s["items"] = itemsByType.ContainsKey(qt) ? itemsByType[qt] : new List<Dictionary<string, object>>();
                var stat = secStats.Find(x => string.Equals(Convert.ToString(x["QType"]), qt, StringComparison.OrdinalIgnoreCase));
                s["count"] = stat == null ? 0 : Convert.ToInt32(stat["cnt"]);
                s["actual"] = stat == null ? 0m : Convert.ToDecimal(stat["actual"]);
                itemTotal += Convert.ToDecimal(s["actual"]);
            }
            papers[0]["actual"] = itemTotal;
            Ok(ctx, new Dictionary<string, object> { { "paper", papers[0] }, { "sections", sections }, { "items", items } });
        }

        /// <summary>修改试卷标题和评卷人；标题会立即反映到导出抬头</summary>
        private static void PaperMeta(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int paperId = Conv.Get<int>(b, "paperId", 0);
            var name = Conv.Get<string>(b, "name", "").Trim();
            bool reviewerProvided = b != null && b.ContainsKey("reviewer");
            var reviewer = Conv.Get<string>(b, "reviewer", "xxx").Trim();
            if (name.Length == 0 || name.Length > 100) { Fail(ctx, "试卷标题需为 1~100 个字符"); return; }
            if (reviewer.Length > 50) { Fail(ctx, "评卷人需不超过 50 个字符"); return; }
            if (reviewer.Length == 0) reviewer = "xxx";
            using (var c = Db.OpenMain())
            {
                var p = Db.Query(c, "SELECT Id,Reviewer FROM Papers WHERE Id=@p0", paperId);
                if (p.Count == 0) { Fail(ctx, "试卷不存在"); return; }
                if (!reviewerProvided) reviewer = Db.Val<string>(p[0], "Reviewer") ?? "xxx";
                if (reviewerProvided)
                    Db.Exec(c, "UPDATE Papers SET Name=@p0,Reviewer=@p1 WHERE Id=@p2", name, reviewer, paperId);
                else
                    Db.Exec(c, "UPDATE Papers SET Name=@p0 WHERE Id=@p1", name, paperId);
                Db.Log("试卷 " + paperId + " 标题更新：" + name + (reviewerProvided ? " / 评卷人 " + reviewer : ""));
            }
            Ok(ctx, new Dictionary<string, object> { { "name", name }, { "reviewer", reviewer } });
        }

        /// <summary>修改大题名称和该大题总分；试卷总分同步为大题总分之和</summary>
        private static void PaperSectionMeta(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int paperId = Conv.Get<int>(b, "paperId", 0);
            int sectionId = Conv.Get<int>(b, "sectionId", 0);
            decimal score = Conv.Get<decimal>(b, "score", 0m);
            int itemCount = Conv.Get<int>(b, "count", 0);
            if (score <= 0 || score > 999) { Fail(ctx, "大题总分需大于 0 且不超过 999"); return; }
            if (itemCount <= 0 || itemCount > 999) { Fail(ctx, "小题数量需为 1~999"); return; }
            string secName = "";
            using (var c = Db.OpenMain())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var sec = Db.Query(c, tx, "SELECT QType FROM PaperSections WHERE Id=@p0 AND PaperId=@p1", sectionId, paperId);
                    if (sec.Count == 0) { Fail(ctx, "试卷大题不存在"); return; }
                    secName = DefaultDisplay(Db.Val<string>(sec[0], "QType"));
                    Db.Exec(c, tx, "UPDATE PaperSections SET Name=@p0,Score=@p1,ItemCount=@p2 WHERE Id=@p3", secName, score, itemCount, sectionId);
                    SyncPaperTotal(c, tx, paperId);
                    tx.Commit();
                }
                catch (Exception ex) { tx.Rollback(); Fail(ctx, ex.Message); return; }
            }
            Ok(ctx, new Dictionary<string, object> { { "name", secName }, { "score", score }, { "count", itemCount } });
        }

        /// <summary>新增大题；题型在试卷内唯一</summary>
        private static void PaperSectionCreate(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int paperId = Conv.Get<int>(b, "paperId", 0);
            var type = Conv.Get<string>(b, "type", "").Trim();
            var name = DefaultDisplay(type);
            decimal score = Conv.Get<decimal>(b, "score", 0m);
            int itemCount = Conv.Get<int>(b, "count", 0);
            if (Array.IndexOf(ValidTypes, type) < 0) { Fail(ctx, "题型不正确"); return; }
            if (name.Length > 50) { Fail(ctx, "大题名称不超过 50 个字符"); return; }
            if (score <= 0 || score > 999) { Fail(ctx, "大题总分需大于 0 且不超过 999"); return; }
            if (itemCount <= 0 || itemCount > 999) { Fail(ctx, "小题数量需为 1~999"); return; }
            int sectionId;
            using (var c = Db.OpenMain())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var p = Db.Query(c, tx, "SELECT COUNT(1) n FROM Papers WHERE Id=@p0", paperId);
                    if (Convert.ToInt32(p[0]["n"]) == 0) { Fail(ctx, "试卷不存在"); return; }
                    var dup = Db.Query(c, tx, "SELECT COUNT(1) n FROM PaperSections WHERE PaperId=@p0 AND QType=@p1", paperId, type);
                    if (Convert.ToInt32(dup[0]["n"]) > 0) { Fail(ctx, "该题型的大题已存在"); return; }
                    var maxSeq = Db.Query(c, tx, "SELECT ISNULL(MAX(Seq),0) s FROM PaperSections WHERE PaperId=@p0", paperId);
                    int seq = Convert.ToInt32(maxSeq[0]["s"]) + 1;
                    Db.Exec(c, tx, "INSERT INTO PaperSections(PaperId,QType,Name,Seq,Score,ItemCount) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)", paperId, type, name, seq, score, itemCount);
                    sectionId = Convert.ToInt32(Db.Query(c, tx, "SELECT last_insert_rowid() id")[0]["id"]);
                    SyncPaperTotal(c, tx, paperId);
                    tx.Commit();
                }
                catch (Exception ex) { tx.Rollback(); Fail(ctx, ex.Message); return; }
            }
            Ok(ctx, new Dictionary<string, object> { { "sectionId", sectionId } });
        }

        /// <summary>删除大题及其下所有小题</summary>
        private static void PaperSectionDelete(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int paperId = Conv.Get<int>(b, "paperId", 0);
            int sectionId = Conv.Get<int>(b, "sectionId", 0);
            int deleted = 0;
            using (var c = Db.OpenMain())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var s = Db.Query(c, tx, "SELECT QType FROM PaperSections WHERE Id=@p0 AND PaperId=@p1", sectionId, paperId);
                    if (s.Count == 0) { Fail(ctx, "试卷大题不存在"); return; }
                    var qt = Db.Val<string>(s[0], "QType");
                    var cntRow = Db.Query(c, tx, "SELECT COUNT(1) n FROM PaperItems WHERE PaperId=@p0 AND QType=@p1", paperId, qt);
                    deleted = Convert.ToInt32(cntRow[0]["n"]);
                    Db.Exec(c, tx, "DELETE FROM PaperItems WHERE PaperId=@p0 AND QType=@p1", paperId, qt);
                    Db.Exec(c, tx, "DELETE FROM PaperSections WHERE Id=@p0", sectionId);
                    var secs = Db.Query(c, tx, "SELECT Id,QType,Seq FROM PaperSections WHERE PaperId=@p0 ORDER BY Seq,Id", paperId);
                    for (int i = 0; i < secs.Count; i++)
                        Db.Exec(c, tx, "UPDATE PaperSections SET Seq=@p0 WHERE Id=@p1", i + 1, Convert.ToInt32(secs[i]["Id"]));
                    ResequencePaperItems(c, tx, paperId, secs);
                    SyncPaperTotal(c, tx, paperId);
                    tx.Commit();
                }
                catch (Exception ex) { tx.Rollback(); Fail(ctx, ex.Message); return; }
            }
            Ok(ctx, new Dictionary<string, object> { { "deletedItems", deleted } });
        }

        /// <summary>按大题总分平均分配该大题所有小题分值，余数计入最后一题</summary>
        private static void PaperSectionBalanceApi(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int paperId = Conv.Get<int>(b, "paperId", 0);
            int sectionId = Conv.Get<int>(b, "sectionId", 0);
            using (var c = Db.OpenMain())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var s = Db.Query(c, tx, "SELECT QType,Score FROM PaperSections WHERE Id=@p0 AND PaperId=@p1", sectionId, paperId);
                    if (s.Count == 0) { Fail(ctx, "试卷大题不存在"); return; }
                    var qt = Db.Val<string>(s[0], "QType");
                    decimal total = Db.Val<decimal>(s[0], "Score");
                    int count = BalanceSection(c, tx, paperId, qt, total);
                    tx.Commit();
                    Ok(ctx, new Dictionary<string, object> { { "count", count }, { "score", total } });
                }
                catch (Exception ex) { tx.Rollback(); Fail(ctx, ex.Message); return; }
            }
        }

        /// <summary>批量向大题添加题目；新加入后按大题总分平均分配分值</summary>
        private static void PaperItemAdd(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int paperId = Conv.Get<int>(b, "paperId", 0);
            int sectionId = Conv.Get<int>(b, "sectionId", 0);
            var ids = new List<int>();
            foreach (var s in Conv.StrArray(b, "questionIds"))
            {
                int id;
                if (int.TryParse(s, out id) && id > 0 && !ids.Contains(id)) ids.Add(id);
            }
            if (ids.Count == 0) { Fail(ctx, "请选择题目"); return; }
            int added = 0, skipped = 0;
            using (var c = Db.OpenMain())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var sec = Db.Query(c, tx, "SELECT QType,Score FROM PaperSections WHERE Id=@p0 AND PaperId=@p1", sectionId, paperId);
                    if (sec.Count == 0) { Fail(ctx, "试卷大题不存在"); return; }
                    var qt = Db.Val<string>(sec[0], "QType");
                    int seq = Convert.ToInt32(Db.Query(c, tx, "SELECT ISNULL(MAX(Seq),0) s FROM PaperItems WHERE PaperId=@p0", paperId)[0]["s"]);
                    foreach (var id in ids)
                    {
                        var q = Db.Query(c, tx, "SELECT QType,Status FROM Questions WHERE Id=@p0", id);
                        if (q.Count == 0) { skipped++; continue; }
                        if (!string.Equals(Db.Val<string>(q[0], "QType"), qt, StringComparison.OrdinalIgnoreCase) ||
                            Db.Val<string>(q[0], "Status") != "active") { skipped++; continue; }
                        var dup = Db.Query(c, tx, "SELECT COUNT(1) n FROM PaperItems WHERE PaperId=@p0 AND QuestionId=@p1", paperId, id);
                        if (Convert.ToInt32(dup[0]["n"]) > 0) { skipped++; continue; }
                        Db.Exec(c, tx, "INSERT INTO PaperItems(PaperId,QuestionId,QType,Seq,Score) VALUES(@p0,@p1,@p2,@p3,0)",
                            paperId, id, qt, ++seq);
                        added++;
                    }
                    if (added == 0) { tx.Rollback(); Fail(ctx, "所选题目均已在试卷中或不可用"); return; }
                    var secs = Db.Query(c, tx, "SELECT Id,QType,Seq FROM PaperSections WHERE PaperId=@p0 ORDER BY Seq,Id", paperId);
                    ResequencePaperItems(c, tx, paperId, secs);
                    SyncPaperSectionCounts(c, tx, paperId);
                    BalanceSection(c, tx, paperId, qt, Db.Val<decimal>(sec[0], "Score"));
                    tx.Commit();
                }
                catch (Exception ex) { tx.Rollback(); Fail(ctx, ex.Message); return; }
            }
            Ok(ctx, new Dictionary<string, object> { { "added", added }, { "skipped", skipped } });
        }

        /// <summary>批量删除已选题目</summary>
        private static void PaperItemDelete(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int paperId = Conv.Get<int>(b, "paperId", 0);
            int deleted = 0;
            var ids = new List<int>();
            foreach (var s in Conv.StrArray(b, "questionIds"))
            {
                int id;
                if (int.TryParse(s, out id) && id > 0 && !ids.Contains(id)) ids.Add(id);
            }
            if (ids.Count == 0) { Fail(ctx, "请选择题目"); return; }
            using (var c = Db.OpenMain())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    foreach (var id in ids)
                    {
                        var n = Db.Query(c, tx, "SELECT COUNT(1) n FROM PaperItems WHERE PaperId=@p0 AND QuestionId=@p1", paperId, id);
                        if (Convert.ToInt32(n[0]["n"]) == 0) continue;
                        Db.Exec(c, tx, "DELETE FROM PaperItems WHERE PaperId=@p0 AND QuestionId=@p1", paperId, id);
                        deleted++;
                    }
                    if (deleted > 0)
                    {
                        var secs = Db.Query(c, tx, "SELECT Id,QType,Seq FROM PaperSections WHERE PaperId=@p0 ORDER BY Seq,Id", paperId);
                        ResequencePaperItems(c, tx, paperId, secs);
                        SyncPaperSectionCounts(c, tx, paperId);
                    }
                    tx.Commit();
                }
                catch (Exception ex) { tx.Rollback(); Fail(ctx, ex.Message); return; }
            }
            Ok(ctx, new Dictionary<string, object> { { "deleted", deleted } });
        }

        /// <summary>修改单题分值</summary>
        private static void PaperItemScore(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int paperId = Conv.Get<int>(b, "paperId", 0);
            int questionId = Conv.Get<int>(b, "questionId", 0);
            decimal score = Conv.Get<decimal>(b, "score", 0m);
            if (score <= 0 || score > 999) { Fail(ctx, "题目分值需大于 0 且不超过 999"); return; }
            using (var c = Db.OpenMain())
            {
                var n = Db.Query(c, "SELECT COUNT(1) n FROM PaperItems WHERE PaperId=@p0 AND QuestionId=@p1", paperId, questionId);
                if (Convert.ToInt32(n[0]["n"]) == 0) { Fail(ctx, "试卷中没有这道题"); return; }
                Db.Exec(c, "UPDATE PaperItems SET Score=@p0 WHERE PaperId=@p1 AND QuestionId=@p2", score, paperId, questionId);
            }
            Ok(ctx, new Dictionary<string, object> { { "score", score } });
        }

        private static int BalanceSection(SqlConnection c, SqlTransaction tx, int paperId, string qtype, decimal total)
        {
            var items = Db.Query(c, tx, "SELECT Id FROM PaperItems WHERE PaperId=@p0 AND QType=@p1 ORDER BY Seq,Id", paperId, qtype);
            int n = items.Count;
            if (n == 0) return 0;
            decimal each = Math.Truncate((total / n) * 100m) / 100m;
            decimal assigned = 0m;
            for (int i = 0; i < n; i++)
            {
                decimal sc = i == n - 1 ? total - assigned : each;
                Db.Exec(c, tx, "UPDATE PaperItems SET Score=@p0 WHERE Id=@p1", sc, Convert.ToInt32(items[i]["Id"]));
                assigned += sc;
            }
            return n;
        }

        private static void SyncPaperSectionCounts(SqlConnection c, SqlTransaction tx, int paperId)
        {
            Db.Exec(c, tx, @"UPDATE PaperSections SET ItemCount=(
                SELECT COUNT(1) FROM PaperItems pi WHERE pi.PaperId=PaperSections.PaperId AND pi.QType=PaperSections.QType)
                WHERE PaperId=@p0", paperId);
        }

        private static void SyncPaperTotal(SqlConnection c, SqlTransaction tx, int paperId)
        {
            var s = Db.Query(c, tx, "SELECT ISNULL(SUM(Score),0) s FROM PaperSections WHERE PaperId=@p0", paperId);
            decimal total = s[0]["s"] == null ? 0m : Convert.ToDecimal(s[0]["s"]);
            Db.Exec(c, tx, "UPDATE Papers SET TotalScore=@p0 WHERE Id=@p1", total, paperId);
        }

        /// <summary>试卷大题改名</summary>
        private static void PaperSectionRename(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int paperId = Conv.Get<int>(b, "paperId", 0);
            int sectionId = Conv.Get<int>(b, "sectionId", 0);
            var name = Conv.Get<string>(b, "name", "").Trim();
            if (name.Length == 0 || name.Length > 50) { Fail(ctx, "大题名称需为 1~50 个字符"); return; }
            using (var c = Db.OpenMain())
            {
                var n = Db.Query(c, "SELECT COUNT(1) n FROM PaperSections WHERE Id=@p0 AND PaperId=@p1", sectionId, paperId);
                if (Convert.ToInt32(n[0]["n"]) == 0) { Fail(ctx, "试卷大题不存在"); return; }
                Db.Exec(c, "UPDATE PaperSections SET Name=@p0 WHERE Id=@p1", name, sectionId);
                Db.Log("试卷 " + paperId + " 大题改名：" + name);
            }
            Ok(ctx, null);
        }

        /// <summary>试卷大题上移/下移；同步重排题目的全局序号</summary>
        private static void PaperSectionMove(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int paperId = Conv.Get<int>(b, "paperId", 0);
            int sectionId = Conv.Get<int>(b, "sectionId", 0);
            int dir = Conv.Get<int>(b, "dir", 0);
            if (dir != -1 && dir != 1) { Fail(ctx, "移动方向不正确"); return; }
            using (var c = Db.OpenMain())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var rows = Db.Query(c, tx, "SELECT Id,Seq FROM PaperSections WHERE PaperId=@p0 ORDER BY Seq,Id", paperId);
                    int idx = -1;
                    for (int i = 0; i < rows.Count; i++) if (Convert.ToInt32(rows[i]["Id"]) == sectionId) { idx = i; break; }
                    if (idx < 0) { Fail(ctx, "试卷大题不存在"); return; }
                    int to = idx + dir;
                    if (to < 0 || to >= rows.Count) { tx.Rollback(); Ok(ctx, new Dictionary<string, object> { { "moved", false } }); return; }
                    var tmp = rows[idx]; rows[idx] = rows[to]; rows[to] = tmp;
                    for (int i = 0; i < rows.Count; i++)
                        Db.Exec(c, tx, "UPDATE PaperSections SET Seq=@p0 WHERE Id=@p1", i + 1, Convert.ToInt32(rows[i]["Id"]));
                    ResequencePaperItems(c, tx, paperId, rows);
                    tx.Commit();
                }
                catch (Exception ex) { tx.Rollback(); Fail(ctx, ex.Message); return; }
            }
            Ok(ctx, null);
        }

        /// <summary>按前端拖拽后的顺序重排试卷大题</summary>
        private static void PaperSectionReorder(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int paperId = Conv.Get<int>(b, "paperId", 0);
            var ids = new List<int>();
            foreach (var s in Conv.StrArray(b, "sectionIds"))
            {
                int id;
                if (int.TryParse(s, out id) && id > 0 && !ids.Contains(id)) ids.Add(id);
            }
            if (ids.Count == 0) { Fail(ctx, "大题顺序不能为空"); return; }

            using (var c = Db.OpenMain())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var sections = Db.Query(c, tx, "SELECT Id,QType,Seq FROM PaperSections WHERE PaperId=@p0 ORDER BY Seq,Id", paperId);
                    if (sections.Count != ids.Count) { Fail(ctx, "大题顺序数据不完整"); return; }
                    var ordered = new List<Dictionary<string, object>>();
                    foreach (int id in ids)
                    {
                        var row = sections.Find(x => Convert.ToInt32(x["Id"]) == id);
                        if (row == null) { Fail(ctx, "大题顺序中包含不属于本试卷的大题"); return; }
                        ordered.Add(row);
                    }
                    for (int i = 0; i < ordered.Count; i++)
                    {
                        ordered[i]["Seq"] = i + 1;
                        Db.Exec(c, tx, "UPDATE PaperSections SET Seq=@p0 WHERE Id=@p1", i + 1, Convert.ToInt32(ordered[i]["Id"]));
                    }
                    ResequencePaperItems(c, tx, paperId, ordered);
                    tx.Commit();
                }
                catch (Exception ex) { tx.Rollback(); Fail(ctx, ex.Message); return; }
            }
            Db.Log("试卷 " + paperId + " 按拖拽顺序重排大题");
            Ok(ctx, null);
        }

        /// <summary>同一大题内题目上移/下移</summary>
        private static void PaperItemMove(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int paperId = Conv.Get<int>(b, "paperId", 0);
            int questionId = Conv.Get<int>(b, "questionId", 0);
            int dir = Conv.Get<int>(b, "dir", 0);
            if (dir != -1 && dir != 1) { Fail(ctx, "移动方向不正确"); return; }
            using (var c = Db.OpenMain())
            using (var tx = c.BeginTransaction())
            {
                try
                {
                    var target = Db.Query(c, tx, "SELECT QType FROM PaperItems WHERE PaperId=@p0 AND QuestionId=@p1", paperId, questionId);
                    if (target.Count == 0) { Fail(ctx, "试卷中没有这道题"); return; }
                    var qt = Db.Val<string>(target[0], "QType");
                    var rows = Db.Query(c, tx, "SELECT Id,QuestionId,Seq FROM PaperItems WHERE PaperId=@p0 AND QType=@p1 ORDER BY Seq,Id", paperId, qt);
                    int idx = -1;
                    for (int i = 0; i < rows.Count; i++) if (Convert.ToInt32(rows[i]["QuestionId"]) == questionId) { idx = i; break; }
                    int to = idx + dir;
                    if (to < 0 || to >= rows.Count) { tx.Rollback(); Ok(ctx, new Dictionary<string, object> { { "moved", false } }); return; }
                    var tmp = rows[idx]; rows[idx] = rows[to]; rows[to] = tmp;
                    int seq = 0;
                    var sections = Db.Query(c, tx, "SELECT Id,QType,Name,Seq FROM PaperSections WHERE PaperId=@p0 ORDER BY Seq,Id", paperId);
                    foreach (var s in sections)
                    {
                        var st = Db.Val<string>(s, "QType");
                        List<Dictionary<string, object>> list = st == qt ? rows : Db.Query(c, tx,
                            "SELECT Id,QuestionId,Seq FROM PaperItems WHERE PaperId=@p0 AND QType=@p1 ORDER BY Seq,Id", paperId, st);
                        foreach (var r in list)
                            Db.Exec(c, tx, "UPDATE PaperItems SET Seq=@p0 WHERE Id=@p1", ++seq, Convert.ToInt32(r["Id"]));
                    }
                    tx.Commit();
                }
                catch (Exception ex) { tx.Rollback(); Fail(ctx, ex.Message); return; }
            }
            Ok(ctx, null);
        }

        /// <summary>按大题顺序重排 PaperItems.Seq，保证生成快照与卷面顺序一致</summary>
        private static void ResequencePaperItems(SqlConnection c, SqlTransaction tx, int paperId, List<Dictionary<string, object>> sections)
        {
            int seq = 0;
            foreach (var s in sections)
            {
                var qt = Db.Val<string>(s, "QType");
                var rows = Db.Query(c, tx, "SELECT Id FROM PaperItems WHERE PaperId=@p0 AND QType=@p1 ORDER BY Seq,Id", paperId, qt);
                foreach (var r in rows)
                    Db.Exec(c, tx, "UPDATE PaperItems SET Seq=@p0 WHERE Id=@p1", ++seq, Convert.ToInt32(r["Id"]));
            }
        }

        // ==================== 考试 ====================

        private static void SessionCreate(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int paperId = Conv.Get<int>(b, "paperId", 0);
            var paper = Db.Query("SELECT Id,Status,Name FROM Papers WHERE Id=@p0", paperId);
            if (paper.Count == 0) { Fail(ctx, "试卷不存在"); return; }
            if (Db.Val<string>(paper[0], "Status") != "published") { Fail(ctx, "试卷尚未发布，不能安排考试"); return; }

            var unfinished = Db.Query("SELECT TOP 1 Id,Name FROM Sessions WHERE Status IN ('prep','scheduled','running','paused') ORDER BY Id DESC");
            if (unfinished.Count > 0)
            {
                Fail(ctx, "系统为单次考试，当前考试尚未完成，不能再创建新的考试");
                return;
            }

            var name = Conv.Get<string>(b, "name", "考试");
            var mode = Conv.Get<string>(b, "mode", "manual");
            string startAt = Conv.Get<string>(b, "startAt", null);
            string endAt = Conv.Get<string>(b, "endAt", null);
            int duration = Conv.Get<int>(b, "duration", 0);
            bool shuffleSmall = Conv.Get<bool>(b, "shuffleSmall", false);
            // 选项打乱默认关闭：开启后选项会按随机顺序显示，字母仍是原顺序（暂不重排字母），
            // 为避免考场上出现 B、A、D、C 这种看着像出错的情况，默认不打乱，需要时显式传 true。
            bool shuffleOptions = Conv.Get<bool>(b, "shuffleOptions", false);

            bool explicitStudents = b != null && b.ContainsKey("studentIds");
            var selectedIds = new List<int>();
            if (explicitStudents)
            {
                foreach (var s in Conv.StrArray(b, "studentIds"))
                {
                    int id;
                    if (int.TryParse(s, out id) && id > 0 && !selectedIds.Contains(id)) selectedIds.Add(id);
                }
                if (selectedIds.Count == 0) { Fail(ctx, "请至少选择一名参考学生"); return; }
            }

            DateTime? st = ParseTime(startAt), en = ParseTime(endAt);
            if (mode == "window")
            {
                if (!st.HasValue || !en.HasValue) { Fail(ctx, "预设起止时间需要同时给出开始与结束时间"); return; }
                if (en.Value <= st.Value) { Fail(ctx, "结束时间必须晚于开始时间"); return; }
            }
            if (mode == "duration" && duration <= 0) { Fail(ctx, "指定考试时长必须大于 0 分钟"); return; }

            int sid;
            using (var c = Db.OpenMain())
            {
                var active = Db.Query(c, "SELECT Id FROM Students WHERE Status='active'");
                var target = new List<int>();
                foreach (var row in active)
                {
                    int id = Db.Val<int>(row, "Id");
                    if (!explicitStudents || selectedIds.Contains(id)) target.Add(id);
                }
                if (target.Count == 0) { Fail(ctx, explicitStudents ? "所选学生均不在有效名单中" : "没有可参加考试的考生"); return; }

                var s = new SessionRow();
                s.PaperId = paperId; s.Name = name; s.Mode = mode;
                s.StartAt = st; s.EndAt = en; s.DurationMin = duration > 0 ? duration : (int?)null;
                s.ShuffleSmall = shuffleSmall; s.ShuffleOptions = shuffleOptions;
                var status = mode == "window" ? "scheduled" : "prep";
                Db.Exec(c, "INSERT INTO Sessions(PaperId,Name,Mode,StartAt,EndAt,DurationMin,Status,ShuffleSmall,ShuffleOptions) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8)",
                    paperId, name, mode, (object)st ?? DBNull.Value, (object)en ?? DBNull.Value, (object)s.DurationMin ?? DBNull.Value, status, s.ShuffleSmall, s.ShuffleOptions);
                sid = Convert.ToInt32(Db.Query(c, "SELECT last_insert_rowid() id")[0]["id"]);

                // 考试白名单：只绑定本次选择的在册（未删除）考生
                foreach (int id in target)
                {
                    Db.Exec(c, "INSERT INTO SessionStudents(SessionId,StudentId,Seed,Status,JoinedAt) VALUES(@p0,@p1,@p2,'joined',GETDATE())",
                        sid, id, Shuffle.SeedOf(sid, id));
                }
            }
            Ok(ctx, new Dictionary<string, object> { { "sessionId", sid }, { "students", Convert.ToInt32(Db.Query("SELECT COUNT(1) n FROM SessionStudents WHERE SessionId=@p0", sid)[0]["n"]) } });
        }

        /// <summary>考试过程中追加考生；不改动考试开始/结束时间，新考生沿用本次考试时间</summary>
        private static void SessionAddStudents(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            if (id <= 0) { Fail(ctx, "考试不存在"); return; }
            var ids = new List<int>();
            foreach (var s in Conv.StrArray(b, "studentIds"))
            {
                int v;
                if (int.TryParse(s, out v) && v > 0 && !ids.Contains(v)) ids.Add(v);
            }
            if (ids.Count == 0) { Fail(ctx, "请至少选择一名学生"); return; }

            var sess = Db.Query("SELECT Id,Status FROM Sessions WHERE Id=@p0", id);
            if (sess.Count == 0) { Fail(ctx, "考试不存在"); return; }
            var status = Db.Val<string>(sess[0], "Status");
            if (status != "prep" && status != "scheduled" && status != "running" && status != "paused")
            { Fail(ctx, "本次考试已结束，不能再添加学生"); return; }

            int added = 0, skipped = 0;
            using (var c = Db.OpenMain())
            {
                foreach (int sid in ids)
                {
                    var stu = Db.Query(c, "SELECT Id FROM Students WHERE Id=@p0 AND Status='active'", sid);
                    if (stu.Count == 0) { skipped++; continue; }
                    var joined = Db.Query(c, "SELECT COUNT(1) n FROM SessionStudents WHERE SessionId=@p0 AND StudentId=@p1", id, sid);
                    if (Convert.ToInt32(joined[0]["n"]) > 0) { skipped++; continue; }
                    Db.Exec(c, "INSERT INTO SessionStudents(SessionId,StudentId,Seed,Status,JoinedAt) VALUES(@p0,@p1,@p2,'joined',GETDATE())",
                        id, sid, Shuffle.SeedOf(id, sid));
                    added++;
                }
            }
            if (added == 0) { Fail(ctx, "所选学生均已在名单或不可用"); return; }
            int total = Convert.ToInt32(Db.Query("SELECT COUNT(1) n FROM SessionStudents WHERE SessionId=@p0", id)[0]["n"]);
            Db.Log("考试 " + id + " 追加考生 " + added + " 人（考试时间不变）");
            Ok(ctx, new Dictionary<string, object> { { "added", added }, { "skipped", skipped }, { "students", total } });
        }

        private class SessionRow
        {
            public int PaperId; public string Name; public string Mode;
            public DateTime? StartAt; public DateTime? EndAt; public int? DurationMin;
            public bool ShuffleSmall; public bool ShuffleOptions;
        }

        private static DateTime? ParseTime(string s)
        {
            if (ExamSystem.Common.TextCompat.IsBlank(s)) return null;
            DateTime t;
            var formats = new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd" };
            foreach (var f in formats)
                if (DateTime.TryParseExact(s.Trim(), f, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t)) return t;
            if (DateTime.TryParse(s, out t)) return t;
            return null;
        }

        private static void SessionList(HttpListenerContext ctx)
        {
            var rows = Db.Query(@"SELECT TOP 1 s.Id,s.PaperId,s.Name,s.Mode,s.Status,s.Code,CONVERT(NVARCHAR(20),s.StartAt,120) StartAt,
                CONVERT(NVARCHAR(20),s.EndAt,120) EndAt,s.DurationMin,s.ClearStatus,p.Name PaperName,p.TotalScore,
                s.ShuffleSmall,s.ShuffleOptions,COALESCE(s.PausedRemainingSec,-1) PausedRemainingSec,
                COALESCE(s.CheatMonitorEnabled,1) CheatMonitorEnabled,
                CONVERT(NVARCHAR(20),s.PausedAt,120) PausedAt,COALESCE(s.ExtraMinutes,0) ExtraMinutes,
                CONVERT(NVARCHAR(20),s.ExamArchiveAt,120) ExamArchiveAt,CONVERT(NVARCHAR(20),s.ReviewArchiveAt,120) ReviewArchiveAt,s.ExamArchiveDir,s.ReviewArchiveDir,
                (SELECT COUNT(1) FROM SessionStudents ss WHERE ss.SessionId=s.Id) Students,
                (SELECT COUNT(1) FROM SessionStudents ss WHERE ss.SessionId=s.Id AND ss.Submitted=1 AND COALESCE(ss.Absent,0)=0) Submitted,
                (SELECT COUNT(1) FROM SessionStudents ss WHERE ss.SessionId=s.Id AND COALESCE(ss.Absent,0)=1) Absent
                FROM Sessions s JOIN Papers p ON p.Id=s.PaperId ORDER BY s.Id DESC");
            Ok(ctx, new Dictionary<string, object> { { "list", rows } });
        }

        private static void SessionCode(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            var rows = Db.Query("SELECT Id,Status FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) { Fail(ctx, "考试不存在"); return; }
            if (id > 255) { Fail(ctx, "考试编号超过考试码 8 位的容量（255）"); return; }
            var ip = ExamCodeServerIp();
            var code = RefreshSessionCode(id, false);
            Db.Log("生成考试码 考试" + id + " -> " + code);
            Ok(ctx, new Dictionary<string, object> { { "code", code }, { "ip", ip }, { "port", Cfg.Port }, { "sessionId", id }, { "version", ExamCode.CurrentVersion } });
        }

        private static string ExamCodeServerIp()
        {
            return string.IsNullOrEmpty(Cfg.ServerIp) ? ExamCode.GetLocalIp() : Cfg.ServerIp;
        }

        private static int RandomCodeSalt()
        {
            var bytes = new byte[4];
            var rng = System.Security.Cryptography.RandomNumberGenerator.Create();
            rng.GetBytes(bytes);
            int salt = (int)(BitConverter.ToUInt32(bytes, 0) & (uint)ExamCode.SaltMax);
            return salt == 0 ? 1 : salt;   // 0 表示旧库未生成过盐，新盐从 1 开始
        }

        /// <summary>读取当前考试码盐；旧版 12 位码没有盐时重新生成。重置考试会强制换盐。</summary>
        private static int CurrentCodeSalt(int id, string oldCode)
        {
            var rows = Db.Query("SELECT CodeSalt FROM Sessions WHERE Id=@p0", id);
            int salt = rows.Count == 0 ? 0 : Db.Val<int>(rows[0], "CodeSalt");
            if (salt > 0 && salt <= ExamCode.SaltMax) return salt;
            var info = ExamCode.Decode(oldCode);
            if (info != null && info.Version == ExamCode.CurrentVersion && info.Salt > 0) return info.Salt;
            return RandomCodeSalt();
        }

        /// <summary>生成/刷新当前考试码。rotateSalt=false 用于网络地址变化时沿用同一批次盐。</summary>
        private static string RefreshSessionCode(int id, bool rotateSalt)
        {
            var rows = Db.Query("SELECT Code,CodeSalt FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) throw new InvalidOperationException("考试不存在");
            string oldCode = Db.Val<string>(rows[0], "Code");
            int salt = rotateSalt ? RandomCodeSalt() : CurrentCodeSalt(id, oldCode);
            string code;
            int attempts = 0;
            do
            {
                code = ExamCode.EncodeV2(id, ExamCodeServerIp(), Cfg.Port, salt);
                if (!rotateSalt || !string.Equals(code, oldCode, StringComparison.OrdinalIgnoreCase)) break;
                salt = RandomCodeSalt();
            } while (++attempts < 64);
            using (var c = Db.OpenMain())
                Db.Exec(c, "UPDATE Sessions SET Code=@p0, CodeSalt=@p1 WHERE Id=@p2", code, salt, id);
            return code;
        }

        /// <summary>重置考试时生成新批次码，保证与旧码不同。</summary>
        private static string NewResetSessionCode(int id, string oldCode, out int salt)
        {
            string code;
            int attempts = 0;
            do
            {
                salt = RandomCodeSalt();
                code = ExamCode.EncodeV2(id, ExamCodeServerIp(), Cfg.Port, salt);
            } while (string.Equals(code, oldCode, StringComparison.OrdinalIgnoreCase) && ++attempts < 64);
            return code;
        }

        private static void SessionStart(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            var r = StartSession(id);
            if (!r.ok) { Fail(ctx, r.msg); return; }
            Ok(ctx, new Dictionary<string, object> { { "sessionId", id }, { "msg", "已开始" } });
        }

        /// <summary>设置考试开始/结束时间（未开始的考试可随时修改；保存后按开始时间自动开考）</summary>
        private static void SessionSchedule(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            string startText = Conv.Get<string>(b, "startAt", "");
            string endText = Conv.Get<string>(b, "endAt", "");
            if (id <= 0) { Fail(ctx, "尚未初始化考试"); return; }
            var start = ParseTime(startText);
            var end = ParseTime(endText);
            if (!start.HasValue || !end.HasValue) { Fail(ctx, "请同时填写开始时间和结束时间"); return; }
            if (end.Value <= start.Value) { Fail(ctx, "结束时间必须晚于开始时间"); return; }
            if (end.Value <= DateTime.Now) { Fail(ctx, "结束时间必须晚于当前时间"); return; }

            var rows = Db.Query("SELECT Id,Status FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) { Fail(ctx, "考试不存在"); return; }
            var st = Db.Val<string>(rows[0], "Status");
            if (st != "prep" && st != "scheduled")
            {
                Fail(ctx, "考试已开始，不能修改开始时间；如需延长请使用“延时”");
                return;
            }

            using (var c = Db.OpenMain())
                Db.Exec(c, @"UPDATE Sessions SET Mode='window',StartAt=@p0,EndAt=@p1,Status='scheduled',
                    PausedAt=NULL,PausedRemainingSec=NULL,ExtraMinutes=0 WHERE Id=@p2",
                    start.Value, end.Value, id);
            Db.Log("考试 " + id + " 设置考试时间 " + start.Value.ToString("yyyy-MM-dd HH:mm") + " → " + end.Value.ToString("yyyy-MM-dd HH:mm"));
            Ok(ctx, new Dictionary<string, object> {
                { "sessionId", id }, { "status", "scheduled" },
                { "startAt", start.Value.ToString("yyyy-MM-dd HH:mm:ss") },
                { "endAt", end.Value.ToString("yyyy-MM-dd HH:mm:ss") },
                { "msg", "考试时间已保存，到开始时间将自动开考" }
            });
        }

        private static void SessionPauseApi(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            var r = PauseSession(id);
            if (!r.ok) { Fail(ctx, r.msg); return; }
            Ok(ctx, new Dictionary<string, object> { { "sessionId", id }, { "msg", "考试已暂停" } });
        }

        internal static OpResult PauseSession(int id)
        {
            var rows = Db.Query("SELECT Id,Status,CONVERT(NVARCHAR(20),EndAt,120) EndAt FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) return new OpResult { ok = false, msg = "考试不存在" };
            var st = Db.Val<string>(rows[0], "Status");
            if (st != "running") return new OpResult { ok = false, msg = "只有进行中的考试可以暂停" };

            var now = DateTime.Now;
            int remaining = -1;
            var end = ParseTime(Db.Val<string>(rows[0], "EndAt"));
            if (end.HasValue)
            {
                int sec = (int)Math.Floor((end.Value - now).TotalSeconds);
                if (sec <= 0) return new OpResult { ok = false, msg = "考试已到结束时间，请直接结束考试" };
                remaining = sec;
            }
            using (var c = Db.OpenMain())
                Db.Exec(c, "UPDATE Sessions SET Status='paused',PausedAt=GETDATE(),PausedRemainingSec=@p0 WHERE Id=@p1", remaining, id);
            Db.Log("考试 " + id + " 已暂停，剩余 " + (remaining >= 0 ? remaining + " 秒" : "不限时"));
            return new OpResult { ok = true };
        }

        private static void SessionResumeApi(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            var r = ResumeSession(id);
            if (!r.ok) { Fail(ctx, r.msg); return; }
            Ok(ctx, new Dictionary<string, object> { { "sessionId", id }, { "msg", "考试已继续" } });
        }

        internal static OpResult ResumeSession(int id)
        {
            var rows = Db.Query("SELECT Id,Status,COALESCE(PausedRemainingSec,-1) PausedRemainingSec FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) return new OpResult { ok = false, msg = "考试不存在" };
            var st = Db.Val<string>(rows[0], "Status");
            if (st != "paused") return new OpResult { ok = false, msg = "当前不是暂停状态" };

            int remaining = Db.Val<int>(rows[0], "PausedRemainingSec");
            object newEnd = remaining >= 0 ? (object)DateTime.Now.AddSeconds(remaining) : DBNull.Value;
            using (var c = Db.OpenMain())
                Db.Exec(c, "UPDATE Sessions SET Status='running',EndAt=@p0,PausedAt=NULL,PausedRemainingSec=NULL WHERE Id=@p1", newEnd, id);
            Db.Log("考试 " + id + " 继续考试，剩余 " + (remaining >= 0 ? remaining + " 秒" : "不限时"));
            return new OpResult { ok = true };
        }

        private static void SessionExtendApi(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            int minutes = Conv.Get<int>(b, "minutes", 0);
            var r = ExtendSession(id, minutes);
            if (!r.ok) { Fail(ctx, r.msg); return; }
            Ok(ctx, new Dictionary<string, object> { { "sessionId", id }, { "minutes", minutes }, { "msg", "已延长 " + minutes + " 分钟" } });
        }

        internal static OpResult ExtendSession(int id, int minutes)
        {
            if (minutes < 1 || minutes > 600) return new OpResult { ok = false, msg = "延长分钟应在 1～600 之间" };
            var rows = Db.Query("SELECT Id,Status,CONVERT(NVARCHAR(20),EndAt,120) EndAt,COALESCE(PausedRemainingSec,-1) PausedRemainingSec FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) return new OpResult { ok = false, msg = "考试不存在" };
            var st = Db.Val<string>(rows[0], "Status");
            if (st != "running" && st != "paused") return new OpResult { ok = false, msg = "只有进行中或暂停中的考试可以延时" };

            var end = ParseTime(Db.Val<string>(rows[0], "EndAt"));
            if (!end.HasValue) return new OpResult { ok = false, msg = "本次考试未设置结束时间，不能延时" };
            int pausedRemaining = Db.Val<int>(rows[0], "PausedRemainingSec");
            if (st == "paused" && pausedRemaining < 0) return new OpResult { ok = false, msg = "本次考试为不限时考试，不能延时" };

            var now = DateTime.Now;
            var baseEnd = end.Value > now ? end.Value : now;
            var newEnd = baseEnd.AddMinutes(minutes);
            object newPaused = st == "paused" ? (object)(pausedRemaining + minutes * 60) : DBNull.Value;
            using (var c = Db.OpenMain())
            {
                Db.Exec(c, @"UPDATE Sessions SET EndAt=@p0,PausedRemainingSec=@p1,ExtraMinutes=COALESCE(ExtraMinutes,0)+@p2 WHERE Id=@p3",
                    newEnd, newPaused, minutes, id);
                // 教师定了新的结束时间，中断挂起随之解除，考试回到正常计时
                Db.Exec(c, "UPDATE Sessions SET EndPending=0, EndHoldSince=NULL, EndHoldReason=NULL WHERE Id=@p0", id);
            }
            Db.Log("考试 " + id + " 延长 " + minutes + " 分钟，新结束时间 " + newEnd.ToString("yyyy-MM-dd HH:mm"));
            return new OpResult { ok = true };
        }

        /// <summary>教师指定结束时刻：解除中断挂起，并按教师给出的时刻继续计时</summary>
        private static void SessionEndAt(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            var atS = Conv.Get<string>(b, "endAt", "");
            DateTime at;
            if (!DateTime.TryParse(atS, out at)) { Fail(ctx, "结束时间格式不正确"); return; }
            var rows = Db.Query("SELECT Status FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) { Fail(ctx, "考试不存在"); return; }
            var st = Db.Val<string>(rows[0], "Status");
            if (st != "running" && st != "paused") { Fail(ctx, "只有进行中或暂停中的考试可以指定结束时间"); return; }
            if (at <= DateTime.Now) { Fail(ctx, "结束时间必须晚于当前时间"); return; }

            using (var c = Db.OpenMain())
            {
                if (st == "paused")
                    Db.Exec(c, "UPDATE Sessions SET EndAt=@p0, PausedRemainingSec=@p1 WHERE Id=@p2",
                        at, (int)Math.Max(60, (at - DateTime.Now).TotalSeconds), id);
                else
                    Db.Exec(c, "UPDATE Sessions SET EndAt=@p0 WHERE Id=@p1", at, id);
                Db.Exec(c, "UPDATE Sessions SET EndPending=0, EndHoldSince=NULL, EndHoldReason=NULL WHERE Id=@p0", id);
            }
            Db.Log("考试 " + id + " 教师指定结束时间 " + at.ToString("yyyy-MM-dd HH:mm"));
            Ok(ctx, new Dictionary<string, object> { { "msg", "已设置结束时间 " + at.ToString("yyyy-MM-dd HH:mm") } });
        }

        /// <summary>
        /// 教师对失联考生下判决：
        /// submit = 按交卷处理（用服务端已收到的作答判分、归档、下发清除）；
        /// lost   = 按失联处理（同样按已收作答判分，但标记失联、不判违规，客户端凭证作废，证据保留不删）。
        /// </summary>
        private static void SessionLost(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            var action = Conv.Get<string>(b, "action", "");
            if (action != "submit" && action != "lost") { Fail(ctx, "处理方式不正确"); return; }

            var ids = new List<int>();
            object raw;
            if (b.TryGetValue("studentIds", out raw) && raw is List<object>)
                foreach (var o in (List<object>)raw)
                {
                    int v;
                    if (int.TryParse(Convert.ToString(o), out v) && v > 0) ids.Add(v);
                }
            if (ids.Count == 0)
            {
                int sid = Conv.Get<int>(b, "studentId", 0);
                if (sid > 0) ids.Add(sid);
            }
            if (ids.Count == 0) { Fail(ctx, "请选择要处理的考生"); return; }

            var sess = Db.Query("SELECT Status FROM Sessions WHERE Id=@p0", id);
            if (sess.Count == 0) { Fail(ctx, "考试不存在"); return; }
            if (Db.Val<string>(sess[0], "Status") == "cleared") { Fail(ctx, "本场考试已清除，不能再处理"); return; }

            int done = 0, skipped = 0;
            foreach (int sid in ids)
            {
                var ss = Db.Query("SELECT COALESCE(Submitted,0) Submitted, CASE WHEN LastSeen IS NULL THEN -1 ELSE CAST((julianday('now','localtime')-julianday(LastSeen))*86400 AS INTEGER) END OfflineSec FROM SessionStudents WHERE SessionId=@p0 AND StudentId=@p1", id, sid);
                if (ss.Count == 0 || Db.Val<int>(ss[0], "Submitted") != 0) continue;
                // 客户端刚恢复在线、还在补传时不允许判决，否则会把没传完的作答判成未答
                if (Db.Val<int>(ss[0], "OfflineSec") >= 0 && Db.Val<int>(ss[0], "OfflineSec") < 60) { skipped++; continue; }

                var cnt = Db.Query("SELECT COUNT(1) n FROM Answers WHERE SessionId=@p0 AND StudentId=@p1", id, sid);
                int answered = cnt.Count > 0 ? Db.Val<int>(cnt[0], "n") : 0;
                SubmitStudent(id, sid, answered, null, true);
                using (var c = Db.OpenMain())
                {
                    if (action == "lost")
                        Db.Exec(c, "UPDATE SessionStudents SET Lost=1, LostAt=GETDATE() WHERE SessionId=@p0 AND StudentId=@p1", id, sid);
                    Db.Exec(c, "UPDATE ClientResume SET Revoked=1 WHERE SessionId=@p0 AND StudentId=@p1", id, sid);
                }
                var archive = ArchiveStudentPhase(id, sid, ArchivePhaseSubmit);
                if (action == "submit" && archive != null && Convert.ToBoolean(archive["ok"]))
                    using (var c = Db.OpenMain())
                        Db.Exec(c, @"INSERT INTO ClearTasks(SessionId,StudentId,Status) VALUES(@p0,@p1,'pending')
                            ON CONFLICT(SessionId,StudentId) DO UPDATE SET Status='pending',ReceiptAt=NULL,Reason=NULL",
                            id, sid);
                done++;
            }
            Db.Log("考试 " + id + " 失联判决 " + action + "，处理 " + done + " 人，跳过（在线补传中）" + skipped + " 人");
            Ok(ctx, new Dictionary<string, object>
            {
                { "done", done },
                { "skipped", skipped },
                { "msg", "已处理 " + done + " 人" + (skipped > 0 ? "；" + skipped + " 人客户端已恢复在线，等补传完成后再判定" : "") }
            });
        }

        internal class OpResult { public bool ok; public string msg; }

        internal static OpResult StartSession(int id)
        {
            var rows = Db.Query("SELECT Id,Status,StartAt,EndAt,Mode,DurationMin FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) return new OpResult { ok = false, msg = "考试不存在" };
            var st = Db.Val<string>(rows[0], "Status");
            if (st != "prep" && st != "scheduled") return new OpResult { ok = false, msg = "当前状态不允许开始（" + st + "）" };

            var now = DateTime.Now;
            var mode = Db.Val<string>(rows[0], "Mode");
            DateTime? end;
            if (mode == "window")
            {
                end = ParseTime(Db.Val<string>(rows[0], "EndAt"));
                if (!end.HasValue) return new OpResult { ok = false, msg = "尚未设置考试结束时间，请先保存考试时间" };
                if (end.Value <= now) return new OpResult { ok = false, msg = "考试结束时间已到，请先修改考试时间" };
            }
            else if (mode == "duration")
            {
                int d = Db.Val<int>(rows[0], "DurationMin");
                end = now.AddMinutes(d);
            }
            else end = null;

            using (var c = Db.OpenMain())
            {
                // 试卷快照：下发瞬间固化题干、选项全文、标准答案与分值
                Db.Exec(c, "DELETE FROM Snapshots WHERE SessionId=@p0", id);
                Db.Exec(c, @"INSERT INTO Snapshots(SessionId,QuestionId,Seq,QType,DisplayName,SectionName,Stem,OptionsJson,AnswerJson,Score)
                    SELECT @p0, pi.QuestionId, pi.Seq, pi.QType, q.DisplayName, COALESCE(ps.Name,q.DisplayName), q.Stem, q.OptionsJson, q.AnswerJson, pi.Score
                    FROM PaperItems pi JOIN Questions q ON q.Id=pi.QuestionId
                    LEFT JOIN PaperSections ps ON ps.PaperId=pi.PaperId AND ps.QType=pi.QType
                    WHERE pi.PaperId=(SELECT PaperId FROM Sessions WHERE Id=@p0)", id);
                Db.Exec(c, "UPDATE Sessions SET Status='running', StartAt=GETDATE(), EndAt=@p0, PausedAt=NULL, PausedRemainingSec=NULL,ArchiveRun=@p2 WHERE Id=@p1",
                    end.HasValue ? (object)end.Value : DBNull.Value, id, DateTime.Now.ToString("yyyyMMdd_HHmmssfff"));
                // 开考后再添加的考生也使用本次 StartAt/EndAt，不修改本次考试时间
            }
            Db.Log("考试 " + id + " 开始，结束时间: " + (end.HasValue ? end.Value.ToString("yyyy-MM-dd HH:mm") : "手动"));
            return new OpResult { ok = true };
        }

        private static void SessionFinish(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            // 教师主动收卷：先解除“服务端中断挂起”，再由教师确认结束
            using (var c = Db.OpenMain())
                Db.Exec(c, "UPDATE Sessions SET EndPending=0, EndHoldSince=NULL, EndHoldReason=NULL WHERE Id=@p0", id);
            var r = FinishSession(id, true);
            if (!r.ok) { Fail(ctx, r.msg); return; }
            Ok(ctx, new Dictionary<string, object> { { "msg", "已收卷" } });
        }

        internal static OpResult FinishSession(int id) { return FinishSession(id, false); }

        internal static OpResult FinishSession(int id, bool byTeacher)
        {
            var rows = Db.Query("SELECT Id,Status,COALESCE(EndPending,0) EndPending FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) return new OpResult { ok = false, msg = "考试不存在" };
            var st = Db.Val<string>(rows[0], "Status");
            if (st != "running" && st != "paused") return new OpResult { ok = false, msg = "当前状态不允许收卷（" + st + "）" };
            // 服务端中断过：结束时间作废，必须等教师确认后才收卷
            if (!byTeacher && Db.Val<int>(rows[0], "EndPending") != 0)
                return new OpResult { ok = false, msg = "服务端中断过，结束时间等待教师确认" };

            var students = Db.Query("SELECT StudentId FROM SessionStudents WHERE SessionId=@p0 AND Submitted=0", id);
            foreach (var s in students)
            {
                int studentId = Db.Val<int>(s, "StudentId");
                // 强制收卷按服务端已收到的作答数记账，避免与主库答案条数不一致
                var cnt = Db.Query("SELECT COUNT(1) n FROM Answers WHERE SessionId=@p0 AND StudentId=@p1", id, studentId);
                int answered = cnt.Count > 0 ? Db.Val<int>(cnt[0], "n") : 0;
                SubmitStudent(id, studentId, answered, null, true);
                var archive = ArchiveStudentPhase(id, studentId, ArchivePhaseSubmit);
                if (archive != null && Convert.ToBoolean(archive["ok"]))
                    using (var c = Db.OpenMain())
                        Db.Exec(c, @"INSERT INTO ClearTasks(SessionId,StudentId,Status) VALUES(@p0,@p1,'pending')
                            ON CONFLICT(SessionId,StudentId) DO UPDATE SET Status='pending',ReceiptAt=NULL,Reason=NULL",
                            id, studentId);
            }

            using (var c = Db.OpenMain())
                Db.Exec(c, "UPDATE Sessions SET Status='finished', EndAt=GETDATE(), PausedAt=NULL, PausedRemainingSec=NULL WHERE Id=@p0", id);
            CleanupLoginShots(id);
            TryAutoCompleteExam(id);
            Db.Log("考试 " + id + " 已收卷，强制收卷 " + students.Count + " 人");
            return new OpResult { ok = true };
        }

        /// <summary>重置本次考试：清空作答、评分和快照，保留试卷与考生名单，回到未开始</summary>
        private static void SessionRestart(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            var rows = Db.Query("SELECT Id,Status FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) { Fail(ctx, "考试不存在"); return; }
            var st = Db.Val<string>(rows[0], "Status");
            if (st == "running") { Fail(ctx, "考试正在进行，请先结束并收卷"); return; }
            var before = Db.Query("SELECT Code,COALESCE(CodeGen,0) CodeGen FROM Sessions WHERE Id=@p0", id);
            string oldCode = before.Count == 0 ? "" : Db.Val<string>(before[0], "Code");
            int codeGen = before.Count == 0 ? 0 : Db.Val<int>(before[0], "CodeGen") + 1;
            int codeSalt;
            string newCode = NewResetSessionCode(id, oldCode, out codeSalt);

            using (var c = Db.OpenMain())
            {
                Db.Exec(c, "DELETE FROM Answers WHERE SessionId=@p0", id);
                Db.Exec(c, "DELETE FROM Scores WHERE SessionId=@p0", id);
                Db.Exec(c, "DELETE FROM Snapshots WHERE SessionId=@p0", id);
                Db.Exec(c, "DELETE FROM BehaviorShots WHERE BehaviorId IN (SELECT Id FROM Behaviors WHERE SessionId=@p0)", id);
                Db.Exec(c, "DELETE FROM BehaviorAlerts WHERE SessionId=@p0", id);
                Db.Exec(c, "DELETE FROM StudentLocks WHERE SessionId=@p0", id);
                Db.Exec(c, "DELETE FROM Behaviors WHERE SessionId=@p0", id);
                Db.Exec(c, "DELETE FROM ClearTasks WHERE SessionId=@p0", id);
                Db.Exec(c, "DELETE FROM Attachments WHERE SessionId=@p0", id);
                Db.Exec(c, "DELETE FROM Archives WHERE SessionId=@p0", id);
                Db.Exec(c, "DELETE FROM SessionArchives WHERE SessionId=@p0", id);
                Db.Exec(c, "DELETE FROM SessionNotices WHERE SessionId=@p0", id);
                Db.Exec(c, @"UPDATE SessionStudents SET Submitted=0,SubmitAt=NULL,TotalScore=NULL,Reviewed=0,ReviewAt=NULL,SnapAnswered=0,SnapHash=NULL,LastSeen=NULL,MachineName=NULL,Status='joined',Absent=0,AbsentAt=NULL,ArchiveAt=NULL,ArchivePhase=NULL WHERE SessionId=@p0", id);
                Db.Exec(c, @"UPDATE Sessions SET Status='prep',StartAt=NULL,EndAt=NULL,PausedAt=NULL,PausedRemainingSec=NULL,ExtraMinutes=0,
                    ExamArchiveAt=NULL,ExamArchiveDir=NULL,ReviewArchiveAt=NULL,ReviewArchiveDir=NULL,ArchiveRun=NULL,ClearStatus=NULL,
                    Code=@p0,CodeSalt=@p1,CodeGen=@p2 WHERE Id=@p3", newCode, codeSalt, codeGen, id);
            }
            Auth.ClearSessionStudents(id);
            ClearAllLoginShots(id);
            Db.Log("考试 " + id + " 已重新准备（清空作答、评分和快照），考试码批次 " + codeGen + " -> " + newCode);
            Ok(ctx, new Dictionary<string, object> { { "msg", "已重新准备，可以开始考试" }, { "code", newCode }, { "codeGen", codeGen } });
        }

        private static void SessionForce(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            var code = Conv.Get<string>(b, "code", "");
            var stu = Db.Query("SELECT St.Id studentId FROM SessionStudents ss JOIN Students st ON st.Id=ss.StudentId WHERE ss.SessionId=@p0 AND st.Code=@p1", id, code);
            if (stu.Count == 0) { Fail(ctx, "该考生不在本次考试"); return; }
            int sid = Db.Val<int>(stu[0], "studentId");
            SubmitStudent(id, sid, 0, null, true);
            var archive = ArchiveStudentPhase(id, sid, ArchivePhaseSubmit);
            if (archive != null && Convert.ToBoolean(archive["ok"]))
                using (var c = Db.OpenMain())
                    Db.Exec(c, @"INSERT INTO ClearTasks(SessionId,StudentId,Status) VALUES(@p0,@p1,'pending')
                        ON CONFLICT(SessionId,StudentId) DO UPDATE SET Status='pending',ReceiptAt=NULL,Reason=NULL",
                        id, sid);
            TryAutoCompleteExam(id);
            Ok(ctx, new Dictionary<string, object> { { "msg", "已强制收卷" } });
        }

        private static void SessionMonitor(HttpListenerContext ctx)
        {
            int id = Qi(ctx, "sessionId");
            var rows = Db.Query(@"SELECT ss.StudentId,st.Code,st.Name,st.Major,COALESCE(cl.Name,st.ClassName) ClassName,ss.Status,ss.Submitted,ss.TotalScore,
                COALESCE(ss.Absent,0) Absent,CONVERT(NVARCHAR(20),ss.AbsentAt,120) AbsentAt,
                CONVERT(NVARCHAR(20),ss.SubmitAt,120) SubmitAt,CONVERT(NVARCHAR(20),ss.LastSeen,120) LastSeen,
                CONVERT(NVARCHAR(20),ss.JoinedAt,120) JoinedAt,
                (SELECT COUNT(1) FROM Answers a WHERE a.SessionId=ss.SessionId AND a.StudentId=ss.StudentId) Answered,
                (SELECT COUNT(1) FROM Behaviors b WHERE b.SessionId=ss.SessionId AND b.StudentId=ss.StudentId
                    AND b.BType NOT IN ('切换窗口','窗口失去焦点')) Violations,
                COALESCE((SELECT COUNT(1) FROM Behaviors b WHERE b.SessionId=ss.SessionId AND b.StudentId=ss.StudentId
                    AND b.BType NOT IN ('切换窗口','窗口失去焦点','中途退出','中途登录别人账号')),0) CheatCount,
                COALESCE((SELECT COUNT(1) FROM Behaviors b WHERE b.SessionId=ss.SessionId AND b.StudentId=ss.StudentId
                    AND b.BType IN ('中途退出','中途登录别人账号')),0) AnomalyCount,
                COALESCE((SELECT MIN(b.Ts) FROM Behaviors b WHERE b.SessionId=ss.SessionId AND b.StudentId=ss.StudentId
                    AND b.BType NOT IN ('切换窗口','窗口失去焦点','中途退出','中途登录别人账号')),'') FirstCheatAt,
                COALESCE((SELECT MIN(b.Ts) FROM Behaviors b WHERE b.SessionId=ss.SessionId AND b.StudentId=ss.StudentId
                    AND b.BType IN ('中途退出','中途登录别人账号')),'') FirstAnomalyAt,
                COALESCE((SELECT Locked FROM StudentLocks lk WHERE lk.SessionId=ss.SessionId AND lk.StudentId=ss.StudentId),0) Locked,
                COALESCE((SELECT Reason FROM StudentLocks lk WHERE lk.SessionId=ss.SessionId AND lk.StudentId=ss.StudentId),'') LockReason,
                COALESCE(ss.Lost,0) Lost,CONVERT(NVARCHAR(20),ss.LostAt,120) LostAt,
                COALESCE(ss.OfflineFrom,'') OfflineFrom,
                CASE WHEN ss.LastSeen IS NULL THEN -1
                     ELSE CAST((julianday('now','localtime') - julianday(ss.LastSeen)) * 86400 AS INTEGER) END OfflineSec
                FROM SessionStudents ss JOIN Students st ON st.Id=ss.StudentId LEFT JOIN Classes cl ON cl.Id=st.ClassId
                WHERE ss.SessionId=@p0 ORDER BY st.Code", id);
            var session = Db.Query("SELECT Id,Name,Status,Mode,CONVERT(NVARCHAR(20),StartAt,120) StartAt,CONVERT(NVARCHAR(20),EndAt,120) EndAt,CONVERT(NVARCHAR(20),ExamArchiveAt,120) ExamArchiveAt,CONVERT(NVARCHAR(20),ReviewArchiveAt,120) ReviewArchiveAt,COALESCE(CheatMonitorEnabled,1) CheatMonitorEnabled,COALESCE(EndPending,0) EndPending,CONVERT(NVARCHAR(20),EndHoldSince,120) EndHoldSince,COALESCE(EndHoldReason,'') EndHoldReason FROM Sessions WHERE Id=@p0", id);
            var alerts = Db.Query(@"SELECT a.Id,st.Code,st.Name,a.BehaviorId,a.BType,a.Detail,CONVERT(NVARCHAR(20),a.Ts,120) Ts
                FROM BehaviorAlerts a JOIN Students st ON st.Id=a.StudentId
                WHERE a.SessionId=@p0 AND COALESCE(a.Notified,0)=0 ORDER BY a.Id DESC", id);
            var notices = Db.Query(@"SELECT Id,Kind,Message,CONVERT(NVARCHAR(20),Ts,120) Ts
                FROM SessionNotices WHERE SessionId=@p0 AND COALESCE(Acknowledged,0)=0 ORDER BY Id", id);
            Ok(ctx, new Dictionary<string, object> { { "session", session.Count > 0 ? session[0] : null }, { "list", rows }, { "alerts", alerts }, { "notices", notices }, { "interrupts", Db.Query("SELECT CONVERT(NVARCHAR(20),FromAt,120) FromAt,CONVERT(NVARCHAR(20),ToAt,120) ToAt,Seconds,Sessions FROM ServerInterrupts ORDER BY Id DESC LIMIT 5") }, { "cheatMonitor", session.Count > 0 ? Db.Val<int>(session[0], "CheatMonitorEnabled") != 0 : true } });
        }

        /// <summary>监考页按学生停考/继续：直接写入 StudentLocks，客户端下一次状态轮询即锁定或恢复。</summary>
        private static void SessionStudentLock(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int sessionId = Conv.Get<int>(b, "sessionId", 0);
            int studentId = Conv.Get<int>(b, "studentId", 0);
            bool locked = Conv.Get<int>(b, "locked", 1) != 0;
            if (sessionId <= 0 || studentId <= 0) { Fail(ctx, "缺少考试或考生"); return; }
            var session = Db.Query("SELECT Id,Name,Status FROM Sessions WHERE Id=@p0", sessionId);
            if (session.Count == 0) { Fail(ctx, "考试不存在"); return; }
            var status = Db.Val<string>(session[0], "Status");
            if (status != "running" && status != "paused") { Fail(ctx, "只有进行中或已暂停的考试可以停考/继续"); return; }
            var stu = Db.Query("SELECT st.Code,st.Name FROM SessionStudents ss JOIN Students st ON st.Id=ss.StudentId WHERE ss.SessionId=@p0 AND ss.StudentId=@p1", sessionId, studentId);
            if (stu.Count == 0) { Fail(ctx, "该考生不在本次考试名单"); return; }
            var code = Db.Val<string>(stu[0], "Code");
            var name = Db.Val<string>(stu[0], "Name");
            if (locked)
            {
                Db.ExecBoth(@"INSERT OR REPLACE INTO StudentLocks(SessionId,StudentId,Locked,Reason,BehaviorId,LockedAt,UnlockedAt)
                    VALUES(@p0,@p1,1,'监考教师停考',NULL,datetime('now','localtime'),NULL)", sessionId, studentId);
            }
            else
            {
                Db.ExecBoth("UPDATE StudentLocks SET Locked=0,UnlockedAt=datetime('now','localtime') WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            }
            Db.Log("监考教师" + (locked ? "停考" : "继续") + "：" + code + " " + name + "（考试" + sessionId + "）");
            Ok(ctx, new Dictionary<string, object>
            {
                { "ok", true },
                { "studentId", studentId },
                { "locked", locked },
                { "msg", locked ? "已停考并锁定 " + code + " " + name : "已恢复 " + code + " " + name + " 答题" }
            });
        }

        /// <summary>监考页作弊监控总开关：按考试保存，客户端下次状态轮询即生效。</summary>
        private static void SessionCheatMonitor(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            bool enabled = Conv.Get<bool>(b, "enabled", true);
            if (id <= 0) { Fail(ctx, "缺少考试"); return; }
            var rows = Db.Query("SELECT Id,Name,Status FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) { Fail(ctx, "考试不存在"); return; }
            Db.ExecBoth("UPDATE Sessions SET CheatMonitorEnabled=@p0 WHERE Id=@p1", enabled ? 1 : 0, id);
            Db.Log("监考作弊监控 " + (enabled ? "开启" : "关闭") + " 考试" + id);
            Ok(ctx, new Dictionary<string, object>
            {
                { "ok", true },
                { "cheatMonitor", enabled },
                { "msg", enabled ? "本次考试作弊监控已开启" : "本次考试作弊监控已关闭" }
            });
        }

        /// <summary>异常/作弊选项列表：按考试保存，监考老师可多选；客户端按选项启停对应监控。</summary>
        private static void SessionCheatOptionsApi(HttpListenerContext ctx)
        {
            int id = Qi(ctx, "sessionId", 0);
            bool isGet = string.Equals(ctx.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase);
            Dictionary<string, object> b = null;
            if (!isGet)
            {
                b = Body(ctx);
                if (id <= 0) id = Conv.Get<int>(b, "sessionId", 0);
            }
            if (id <= 0) { Fail(ctx, "缺少考试"); return; }

            var rows = Db.Query("SELECT Id,Name,Status,CheatMonitorOptions FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) { Fail(ctx, "考试不存在"); return; }

            if (!isGet)
            {
                var selected = new List<string>();
                object rawOptions = b != null && b.ContainsKey("options") ? b["options"] : null;
                foreach (var item in Conv.Items(rawOptions))
                {
                    var row = item as Dictionary<string, object>;
                    var key = row != null ? Conv.Get<string>(row, "key", "") : Convert.ToString(item);
                    if (!CheatCatalog.IsKnown(key)) { Fail(ctx, "未知的异常作弊选项：" + key); return; }
                    if (!selected.Contains(key)) selected.Add(key);
                }
                if (selected.Count == 0 && (b == null || !b.ContainsKey("options")))
                {
                    Fail(ctx, "缺少异常作弊选项");
                    return;
                }
                var csv = CheatCatalog.CsvFromKeys(selected);
                Db.ExecBoth("UPDATE Sessions SET CheatMonitorOptions=@p0 WHERE Id=@p1", csv, id);
                Db.Log("异常作弊选项 考试" + id + " 已选 " + selected.Count + " 项");
                Ok(ctx, new Dictionary<string, object>
                {
                    { "ok", true },
                    { "sessionId", id },
                    { "selected", selected.ToArray() },
                    { "msg", selected.Count == 0 ? "已保存：本次考试不监控任何异常/作弊项" : "已保存，共 " + selected.Count + " 项" }
                });
                return;
            }

            var current = Db.Val<string>(rows[0], "CheatMonitorOptions");
            var keys = CheatCatalog.KeysFromCsv(current);
            var items = new List<Dictionary<string, object>>();
            foreach (var it in CheatCatalog.AllItems)
            {
                items.Add(new Dictionary<string, object>
                {
                    { "key", it.Key },
                    { "label", it.Label },
                    { "group", it.Group }
                });
            }
            Ok(ctx, new Dictionary<string, object>
            {
                { "ok", true },
                { "sessionId", id },
                { "sessionName", Db.Val<string>(rows[0], "Name") },
                { "status", Db.Val<string>(rows[0], "Status") },
                { "items", items },
                { "selected", keys }
            });
        }

        private static void SessionAlertAck(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "id", 0);
            if (id <= 0) { Fail(ctx, "缺少提示 ID"); return; }
            Db.ExecBoth("UPDATE BehaviorAlerts SET Notified=1 WHERE Id=@p0", id);
            Ok(ctx, new Dictionary<string, object> { { "ok", true } });
        }

        private static void SessionAlertAckAll(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int sessionId = Conv.Get<int>(b, "sessionId", 0);
            if (sessionId <= 0) { Fail(ctx, "缺少考试"); return; }
            int cleared = Db.ExecBoth(@"UPDATE BehaviorAlerts SET Notified=1
                WHERE SessionId=@p0 AND COALESCE(Notified,0)=0", sessionId);
            Ok(ctx, new Dictionary<string, object> { { "ok", true }, { "cleared", cleared } });
        }

        private static void SessionNoticesApi(HttpListenerContext ctx)
        {
            int id = Qi(ctx, "sessionId");
            var rows = Db.Query(@"SELECT Id,Kind,Message,CONVERT(NVARCHAR(20),Ts,120) Ts
                FROM SessionNotices WHERE SessionId=@p0 AND COALESCE(Acknowledged,0)=0 ORDER BY Id", id);
            Ok(ctx, new Dictionary<string, object> { { "list", rows } });
        }

        private static void SessionNoticeAck(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "id", 0);
            if (id <= 0) { Fail(ctx, "缺少提示 ID"); return; }
            Db.ExecBoth("UPDATE SessionNotices SET Acknowledged=1 WHERE Id=@p0", id);
            Ok(ctx, new Dictionary<string, object> { { "ok", true } });
        }

        // ==================== 判分 ====================

        private static void ReadGradingSettings(SQLiteConnection c, int sessionId, out bool autoGrade, out bool multiPartial)
        {
            autoGrade = true;
            multiPartial = false;
            var rows = Db.Query(c, "SELECT COALESCE(AutoGradeObjective,1) AutoGradeObjective,COALESCE(MultiPartialScore,0) MultiPartialScore FROM Sessions WHERE Id=@p0", sessionId);
            if (rows.Count == 0) return;
            autoGrade = Db.Val<int>(rows[0], "AutoGradeObjective") != 0;
            multiPartial = Db.Val<int>(rows[0], "MultiPartialScore") != 0;
        }

        /// <summary>按本次考试设置判分；人工改判过的题目保持原分</summary>
        private static void GradeStudent(SQLiteConnection c, int sessionId, int studentId, bool autoGrade, bool multiPartial)
        {
            var snaps = Db.Query(c, "SELECT QuestionId,QType,AnswerJson,Score FROM Snapshots WHERE SessionId=@p0", sessionId);
            var answers = Db.Query(c, "SELECT QuestionId,AnswerJson FROM Answers WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            var ansMap = new Dictionary<int, string>();
            foreach (var a in answers) ansMap[Db.Val<int>(a, "QuestionId")] = Db.Val<string>(a, "AnswerJson");

            // 一次读出本考生的全部评分记录，避免逐题查询造成 N+1。
            var existingScores = Db.Query(c, "SELECT QuestionId,Score,ISNULL(Operator,'') Op,ISNULL(Comment,'') Comment FROM Scores WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            var scoreMap = new Dictionary<int, List<Dictionary<string, object>>>();
            foreach (var s in existingScores)
            {
                int qid = Db.Val<int>(s, "QuestionId");
                if (!scoreMap.ContainsKey(qid)) scoreMap[qid] = new List<Dictionary<string, object>>();
                scoreMap[qid].Add(s);
            }
            var noScore = new List<Dictionary<string, object>>();

            foreach (var s in snaps)
            {
                int qid = Db.Val<int>(s, "QuestionId");
                string qtype = Db.Val<string>(s, "QType");
                string answerJson;
                if (!ansMap.TryGetValue(qid, out answerJson)) answerJson = "{}";

                bool answered = AnswerHasContent(Conv.Obj(answerJson));
                var exist = scoreMap.ContainsKey(qid) ? scoreMap[qid] : noScore;
                bool manual = exist.Count > 0 && Db.Val<string>(exist[0], "Op") != "auto" && Db.Val<string>(exist[0], "Op") != "自动判分";

                if (IsManualType(qtype))
                {
                    if (exist.Count > 0 && !manual && IsPendingScore(exist[0]))
                    {
                        if (answered)
                            Db.Exec(c, "DELETE FROM Scores WHERE SessionId=@p0 AND StudentId=@p1 AND QuestionId=@p2", sessionId, studentId, qid);
                        else
                            Db.Exec(c, "UPDATE Scores SET Score=0,AutoScore=0,Comment=@p3,Operator='auto',UpdatedAt=GETDATE() WHERE SessionId=@p0 AND StudentId=@p1 AND QuestionId=@p2",
                                sessionId, studentId, qid, "未作答");
                        continue;
                    }
                    if (manual) continue;
                    if (answered) continue;
                    if (exist.Count == 0)
                        Db.Exec(c, "INSERT INTO Scores(SessionId,StudentId,QuestionId,Score,AutoScore,Comment,Operator,UpdatedAt) VALUES(@p0,@p1,@p2,0,0,@p3,'auto',GETDATE())",
                            sessionId, studentId, qid, "未作答");
                    else
                        Db.Exec(c, "UPDATE Scores SET Score=0,AutoScore=0,Comment=@p3,Operator='auto',UpdatedAt=GETDATE() WHERE SessionId=@p0 AND StudentId=@p1 AND QuestionId=@p2",
                            sessionId, studentId, qid, "未作答");
                    continue;
                }

                if (!autoGrade)
                {
                    if (exist.Count > 0 && !manual)
                        Db.Exec(c, "DELETE FROM Scores WHERE SessionId=@p0 AND StudentId=@p1 AND QuestionId=@p2", sessionId, studentId, qid);
                    continue;
                }

                if (!IsObjectiveType(qtype)) continue;

                string note;
                decimal got = Scorer.Auto(qtype, Db.Val<string>(s, "AnswerJson"), answerJson, Db.Val<decimal>(s, "Score"), multiPartial, out note);
                if (exist.Count == 0)
                    Db.Exec(c, "INSERT INTO Scores(SessionId,StudentId,QuestionId,Score,AutoScore,Comment,Operator,UpdatedAt) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,'auto',GETDATE())",
                        sessionId, studentId, qid, got, got, note);
                else if (!manual)
                    Db.Exec(c, "UPDATE Scores SET Score=@p0,AutoScore=@p1,Comment=@p2,UpdatedAt=GETDATE() WHERE SessionId=@p3 AND StudentId=@p4 AND QuestionId=@p5",
                        got, got, note, sessionId, studentId, qid);
            }

            var totalRow = Db.Query(c, "SELECT COALESCE(SUM(Score),0) s FROM Scores WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            decimal total = Scorer.Round1(Db.Val<decimal>(totalRow[0], "s"));
            Db.Exec(c, "UPDATE SessionStudents SET TotalScore=@p0 WHERE SessionId=@p1 AND StudentId=@p2", total, sessionId, studentId);
        }

        private static int RegradeSubmitted(SQLiteConnection c, int sessionId, bool autoGrade, bool multiPartial)
        {
            var students = Db.Query(c, "SELECT StudentId FROM SessionStudents WHERE SessionId=@p0 AND Submitted=1", sessionId);
            int n = 0;
            foreach (var st in students)
            {
                GradeStudent(c, sessionId, Db.Val<int>(st, "StudentId"), autoGrade, multiPartial);
                n++;
            }
            if (n > 0)
                Db.Exec(c, "UPDATE SessionStudents SET Reviewed=0,ReviewAt=NULL WHERE SessionId=@p0 AND Submitted=1", sessionId);
            return n;
        }

        /// <summary>阅卷页自动评卷与多选部分得分设置；保存后立即按新设置重算已交卷考生</summary>
        private static void ReviewSettings(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int sessionId = Conv.Get<int>(b, "sessionId", 0);
            if (sessionId <= 0) { Fail(ctx, "考试不正确"); return; }
            bool autoGrade = Conv.Get<bool>(b, "autoGradeObjective", true);
            bool multiPartial = Conv.Get<bool>(b, "multiPartialScore", false);

            using (var c = Db.OpenMain())
            {
                var sess = Db.Query(c, "SELECT COUNT(1) n FROM Sessions WHERE Id=@p0", sessionId);
                if (Convert.ToInt32(sess[0]["n"]) == 0) { Fail(ctx, "考试不存在"); return; }
                if (ReviewArchiveCompleted(sessionId)) { Fail(ctx, "评阅数据已保存，评卷设置不能再修改"); return; }
                Db.Exec(c, "UPDATE Sessions SET AutoGradeObjective=@p0,MultiPartialScore=@p1 WHERE Id=@p2",
                    autoGrade ? 1 : 0, multiPartial ? 1 : 0, sessionId);
                int rescored = RegradeSubmitted(c, sessionId, autoGrade, multiPartial);
                Db.Log("考试 " + sessionId + " 评卷设置：自动评卷=" + (autoGrade ? "开" : "关") + "，多选部分得分=" + (multiPartial ? "开" : "关") + "，重算 " + rescored + " 人");
                Ok(ctx, new Dictionary<string, object>
                {
                    { "autoGradeObjective", autoGrade },
                    { "multiPartialScore", multiPartial },
                    { "rescored", rescored }
                });
            }
        }

        /// <summary>收卷并判分：客观题按本次考试自动评卷设置，主观题待人工</summary>
        internal static void SubmitStudent(int sessionId, int studentId, int answeredCount, string digest, bool forced)
        {
            using (var c = Db.OpenMain())
            {
                bool autoGrade, multiPartial;
                ReadGradingSettings(c, sessionId, out autoGrade, out multiPartial);
                GradeStudent(c, sessionId, studentId, autoGrade, multiPartial);

                Db.Exec(c, "UPDATE SessionStudents SET Submitted=1, SubmitAt=ISNULL(SubmitAt,GETDATE()), SnapAnswered=@p0, SnapHash=@p1, Status='submitted',Reviewed=0,ReviewAt=NULL WHERE SessionId=@p2 AND StudentId=@p3",
                    answeredCount, digest, sessionId, studentId);
            }
            Db.Log("判分完成 考试" + sessionId + " 考生" + studentId + (forced ? "（强制收卷）" : ""));
        }

        // ==================== 阅卷 ====================

        private static void ReviewList(HttpListenerContext ctx)
        {
            int id = Qi(ctx, "sessionId");
            var rows = Db.Query(@"SELECT st.Code,st.Name,st.Major,COALESCE(cl.Name,st.ClassName) ClassName,ss.Submitted,ss.TotalScore,
                COALESCE(ss.Reviewed,0) Reviewed,COALESCE(ss.Absent,0) Absent,CONVERT(NVARCHAR(20),ss.AbsentAt,120) AbsentAt,
                COALESCE(ss.Lost,0) Lost,CONVERT(NVARCHAR(20),ss.LostAt,120) LostAt,
                CONVERT(NVARCHAR(20),ss.ReviewAt,120) ReviewAt,CONVERT(NVARCHAR(20),ss.SubmitAt,120) SubmitAt,
                COALESCE(adj.Adjusted,0) Adjusted,
                (SELECT COUNT(1) FROM Behaviors b WHERE b.SessionId=ss.SessionId AND b.StudentId=ss.StudentId
                    AND b.BType NOT IN ('切换窗口','窗口失去焦点')) Violations
                FROM SessionStudents ss
                JOIN Students st ON st.Id=ss.StudentId
                LEFT JOIN Classes cl ON cl.Id=st.ClassId
                LEFT JOIN (SELECT SessionId,StudentId,COUNT(1) Adjusted FROM Scores WHERE Operator<>@p1 GROUP BY SessionId,StudentId) adj
                    ON adj.SessionId=ss.SessionId AND adj.StudentId=ss.StudentId
                WHERE ss.SessionId=@p0 ORDER BY st.Code", id, "auto");
            var sess = Db.Query("SELECT PaperId,ReviewerText,ReviewerMediaId,COALESCE(AutoGradeObjective,1) AutoGradeObjective,COALESCE(MultiPartialScore,0) MultiPartialScore FROM Sessions WHERE Id=@p0", id);
            var reviewerText = sess.Count > 0 ? Db.Val<string>(sess[0], "ReviewerText") : null;
            if (ExamSystem.Common.TextCompat.IsBlank(reviewerText)) reviewerText = "xxx";
            Ok(ctx, new Dictionary<string, object>
            {
                { "list", rows },
                { "paperId", sess.Count > 0 ? sess[0]["PaperId"] : 0 },
                { "grading", new Dictionary<string, object>
                    {
                        { "autoGradeObjective", sess.Count > 0 ? Db.Val<int>(sess[0], "AutoGradeObjective") != 0 : true },
                        { "multiPartialScore", sess.Count > 0 ? Db.Val<int>(sess[0], "MultiPartialScore") != 0 : false }
                    }
                },
                { "reviewer", new Dictionary<string, object>
                    {
                        { "text", reviewerText },
                        { "mediaId", sess.Count > 0 ? Db.Val<int>(sess[0], "ReviewerMediaId") : 0 }
                    }
                }
            });
        }

        /// <summary>导出前的统一门槛：所有已交卷答卷都必须完成评阅，且至少有一份已交卷答卷。</summary>
        internal static bool ReviewExportReady(int sessionId, out int submitted, out int reviewed)
        {
            submitted = 0;
            reviewed = 0;
            var rows = Db.Query(@"SELECT COALESCE(Submitted,0) Submitted,COALESCE(Reviewed,0) Reviewed
                FROM SessionStudents WHERE SessionId=@p0", sessionId);
            foreach (var r in rows)
            {
                if (Db.Val<int>(r, "Submitted") == 0) continue;
                submitted++;
                if (Db.Val<int>(r, "Reviewed") != 0) reviewed++;
            }
            return submitted > 0 && submitted == reviewed;
        }

        internal static string ReviewExportBlockMessage(int sessionId)
        {
            int submitted, reviewed;
            if (ReviewExportReady(sessionId, out submitted, out reviewed)) return null;
            if (submitted == 0) return "本次考试暂无已交卷答卷，暂不能导出";
            return "还有 " + (submitted - reviewed) + " 份已交卷答卷未评阅完成，暂不能导出";
        }

        /// <summary>设置本次考试评卷人：文字或透明图片，本次考试内所有答卷导出统一使用</summary>
        private static void SessionReviewer(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int sessionId = Conv.Get<int>(b, "sessionId", 0);
            var text = Conv.Get<string>(b, "text", "").Trim();
            int mediaId = Conv.Get<int>(b, "mediaId", 0);
            if (sessionId <= 0) { Fail(ctx, "考试不正确"); return; }
            if (text.Length > 100) { Fail(ctx, "评卷人文字不能超过 100 个字符"); return; }
            if (text.Length == 0 && mediaId <= 0) text = "xxx";

            using (var c = Db.OpenMain())
            {
                var sess = Db.Query(c, "SELECT COUNT(1) n FROM Sessions WHERE Id=@p0", sessionId);
                if (Convert.ToInt32(sess[0]["n"]) == 0) { Fail(ctx, "考试不存在"); return; }
                if (mediaId > 0)
                {
                    var media = Db.Query(c, "SELECT COUNT(1) n FROM Media WHERE Id=@p0", mediaId);
                    if (Convert.ToInt32(media[0]["n"]) == 0) { Fail(ctx, "评卷人图片不存在"); return; }
                }
                Db.Exec(c, "UPDATE Sessions SET ReviewerText=@p0,ReviewerMediaId=@p1 WHERE Id=@p2",
                    text, mediaId > 0 ? (object)mediaId : null, sessionId);
                Db.Log("考试 " + sessionId + " 评卷人更新：" + (mediaId > 0 ? "图片#" + mediaId : text));
            }
            Ok(ctx, new Dictionary<string, object> { { "text", text }, { "mediaId", mediaId } });
        }

        private static void ReviewSheet(HttpListenerContext ctx)
        {
            int sessionId = Qi(ctx, "sessionId");
            string code = Qs(ctx, "code");
            var stu = Db.Query(@"SELECT st.Id,st.Code,st.Name,COALESCE(cl.Name,st.ClassName) ClassName
                FROM Students st LEFT JOIN Classes cl ON cl.Id=st.ClassId WHERE st.Code=@p0", code);
            if (stu.Count == 0) { Fail(ctx, "考生不存在"); return; }
            int studentId = Db.Val<int>(stu[0], "Id");

            var snaps = Db.Query(@"SELECT QuestionId,Seq,QType,DisplayName,Stem,OptionsJson,AnswerJson,Score FROM Snapshots WHERE SessionId=@p0 ORDER BY Seq", sessionId);
            var answers = Db.Query("SELECT QuestionId,AnswerJson FROM Answers WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            var ansMap = new Dictionary<int, Dictionary<string, object>>();
            foreach (var a in answers) ansMap[Db.Val<int>(a, "QuestionId")] = Conv.Obj(Db.Val<string>(a, "AnswerJson"));
            var scores = Db.Query("SELECT QuestionId,Score,AutoScore,Comment,AdjustReason,Operator FROM Scores WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            var scoreMap = new Dictionary<int, Dictionary<string, object>>();
            foreach (var s in scores) scoreMap[Db.Val<int>(s, "QuestionId")] = s;

            var items = new List<Dictionary<string, object>>();
            foreach (var sn in snaps)
            {
                int qid = Db.Val<int>(sn, "QuestionId");
                var item = new Dictionary<string, object>();
                item["questionId"] = qid;
                item["seq"] = Db.Val<int>(sn, "Seq");
                item["type"] = Db.Val<string>(sn, "QType");
                item["display"] = Db.Val<string>(sn, "DisplayName");
                item["stem"] = Db.Val<string>(sn, "Stem");
                var optObj = Conv.Obj(Db.Val<string>(sn, "OptionsJson"));
                item["options"] = optObj.ContainsKey("list") ? (optObj["list"] ?? (object)new List<object>()) : (object)new List<object>();
                item["standard"] = Conv.Obj(Db.Val<string>(sn, "AnswerJson"));
                item["fullScore"] = Scorer.Round1(Db.Val<decimal>(sn, "Score"));
                item["answer"] = ansMap.ContainsKey(qid) ? ansMap[qid] : new Dictionary<string, object>();
                bool answered = AnswerHasContent(item["answer"] as Dictionary<string, object>);
                item["answered"] = answered;
                if (scoreMap.ContainsKey(qid))
                {
                    var sc = scoreMap[qid];
                    bool pending = answered && IsPendingScore(sc);
                    item["pending"] = pending;
                    item["score"] = pending ? (object)null : Scorer.Round1(Db.Val<decimal>(sc, "Score"));
                    item["autoScore"] = (sc["AutoScore"] == null || sc["AutoScore"] == DBNull.Value) ? (object)null : Scorer.Round1(Db.Val<decimal>(sc, "AutoScore"));
                    item["comment"] = pending ? "" : Db.Val<string>(sc, "Comment");
                    item["operator"] = pending ? "" : Db.Val<string>(sc, "Operator");
                    item["adjustReason"] = pending ? "" : Db.Val<string>(sc, "AdjustReason");
                }
                else
                {
                    // 未作答直接记 0；已作答但未评分则返回 null，前端不预填分数
                    item["pending"] = answered;
                    item["score"] = answered ? (object)null : 0m;
                    item["autoScore"] = answered ? (object)null : 0m;
                    item["comment"] = "";
                    item["operator"] = "";
                    item["adjustReason"] = "";
                }
                var imgs = Db.Query("SELECT RelPath,Format,SizeBytes,Sha256 FROM Attachments WHERE SessionId=@p0 AND StudentId=@p1 AND QuestionId=@p2", sessionId, studentId, qid);
                item["images"] = imgs;
                items.Add(item);
            }
            var ss = Db.Query("SELECT TotalScore,Submitted,COALESCE(Reviewed,0) Reviewed,CONVERT(NVARCHAR(20),ReviewAt,120) ReviewAt FROM SessionStudents WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            object total = null;
            if (ss.Count > 0 && ss[0]["TotalScore"] != null && ss[0]["TotalScore"] != DBNull.Value)
                total = Scorer.Round1(Convert.ToDecimal(ss[0]["TotalScore"]));
            Ok(ctx, new Dictionary<string, object>
            {
                { "student", stu[0] },
                { "total", total },
                { "submitted", ss.Count > 0 && Db.Val<bool>(ss[0], "Submitted") },
                { "reviewed", ss.Count > 0 && Db.Val<bool>(ss[0], "Reviewed") },
                { "reviewAt", ss.Count > 0 ? ss[0]["ReviewAt"] : null },
                { "items", items }
            });
        }

        private static void ReviewScore(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int sessionId = Conv.Get<int>(b, "sessionId", 0);
            string code = Conv.Get<string>(b, "code", "");
            int qid = Conv.Get<int>(b, "questionId", 0);
            if (!b.ContainsKey("score") || b["score"] == null) { Fail(ctx, "请输入本题得分"); return; }
            decimal score = Scorer.Round1(Conv.Get<decimal>(b, "score", 0m));
            var comment = Conv.Get<string>(b, "comment", "");
            var reason = Conv.Get<string>(b, "reason", "");
            var token = Auth.Get(ctx);
            if (ReviewArchiveCompleted(sessionId))
            {
                Fail(ctx, "评阅数据已保存，成绩不可再修改");
                return;
            }

            var stu = Db.Query("SELECT Id FROM Students WHERE Code=@p0", code);
            if (stu.Count == 0) { Fail(ctx, "考生不存在"); return; }
            int studentId = Db.Val<int>(stu[0], "Id");
            var ansRows = Db.Query("SELECT AnswerJson FROM Answers WHERE SessionId=@p0 AND StudentId=@p1 AND QuestionId=@p2", sessionId, studentId, qid);
            bool answered = ansRows.Count > 0 && AnswerHasContent(Conv.Obj(Db.Val<string>(ansRows[0], "AnswerJson")));
            if (!answered) score = 0m;
            var full = Db.Query("SELECT Score FROM Snapshots WHERE SessionId=@p0 AND QuestionId=@p1", sessionId, qid);
            if (full.Count == 0) { Fail(ctx, "题目不在本次考试"); return; }
            decimal maxScore = Scorer.Round1(Db.Val<decimal>(full[0], "Score"));
            if (score < 0 || score > maxScore) { Fail(ctx, "分值超出范围"); return; }

            using (var c = Db.OpenMain())
            {
                var exist = Db.Query(c, "SELECT COUNT(1) n FROM Scores WHERE SessionId=@p0 AND StudentId=@p1 AND QuestionId=@p2", sessionId, studentId, qid);
                if (Convert.ToInt32(exist[0]["n"]) == 0)
                    Db.Exec(c, "INSERT INTO Scores(SessionId,StudentId,QuestionId,Score,AutoScore,Comment,AdjustReason,Operator,UpdatedAt) VALUES(@p0,@p1,@p2,@p3,NULL,@p4,@p5,@p6,GETDATE())",
                        sessionId, studentId, qid, score, comment, reason, token == null ? "teacher" : token.Name);
                else
                    Db.Exec(c, "UPDATE Scores SET Score=@p0,Comment=@p1,AdjustReason=@p2,Operator=@p3,UpdatedAt=GETDATE() WHERE SessionId=@p4 AND StudentId=@p5 AND QuestionId=@p6",
                        score, comment, reason, token == null ? "teacher" : token.Name, sessionId, studentId, qid);

                var total = Db.Query(c, "SELECT ISNULL(SUM(Score),0) s FROM Scores WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId)[0]["s"];
                Db.Exec(c, "UPDATE SessionStudents SET TotalScore=@p0,Reviewed=0,ReviewAt=NULL WHERE SessionId=@p1 AND StudentId=@p2", Scorer.Round1(Convert.ToDecimal(total)), sessionId, studentId);
                Db.Exec(c, "INSERT INTO OpLogs(Operator,Action,Detail) VALUES(@p0,@p1,@p2)",
                    token == null ? "teacher" : token.Name,
                    "改判",
                    "考试" + sessionId + " 考生" + code + " 题目" + qid + " 新分" + score);
            }
            Ok(ctx, null);
        }

        private static bool ReviewArchiveCompleted(int sessionId)
        {
            var rows = Db.Query("SELECT ReviewArchiveAt FROM Sessions WHERE Id=@p0", sessionId);
            return rows.Count > 0 && Db.Val<string>(rows[0], "ReviewArchiveAt") != null;
        }

        /// <summary>提交评阅：所有“有作答内容”的题目都必须已有有效分数；未作答题目按 0 分处理。</summary>
        /// 存在缺分题目时不记录为已评阅，并返回具体题号提示。
        /// </summary>
        private static void ReviewSubmit(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int sessionId = Conv.Get<int>(b, "sessionId", 0);
            string code = Conv.Get<string>(b, "code", "").Trim();
            if (sessionId <= 0) { Fail(ctx, "考试不正确"); return; }
            if (code.Length == 0) { Fail(ctx, "考生不正确"); return; }

            if (ReviewArchiveCompleted(sessionId)) { Fail(ctx, "评阅数据已保存，不能再提交评阅"); return; }
            var stu = Db.Query("SELECT Id FROM Students WHERE Code=@p0", code);
            if (stu.Count == 0) { Fail(ctx, "考生不存在"); return; }
            int studentId = Db.Val<int>(stu[0], "Id");
            decimal total = 0m;

            using (var c = Db.OpenMain())
            {
                var ss = Db.Query(c, "SELECT Submitted FROM SessionStudents WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
                if (ss.Count == 0 || !Db.Val<bool>(ss[0], "Submitted")) { Fail(ctx, "该考生尚未交卷，不能提交评阅"); return; }

                var snaps = Db.Query(c, "SELECT QuestionId,Seq,QType FROM Snapshots WHERE SessionId=@p0 ORDER BY Seq", sessionId);
                var answers = Db.Query(c, "SELECT QuestionId,AnswerJson FROM Answers WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
                var ansMap = new Dictionary<int, Dictionary<string, object>>();
                foreach (var a in answers) ansMap[Db.Val<int>(a, "QuestionId")] = Conv.Obj(Db.Val<string>(a, "AnswerJson"));
                var scores = Db.Query(c, "SELECT QuestionId,Score,AutoScore,Comment,Operator FROM Scores WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
                var scoreMap = new Dictionary<int, Dictionary<string, object>>();
                foreach (var s in scores) scoreMap[Db.Val<int>(s, "QuestionId")] = s;

                var missing = new List<Dictionary<string, object>>();
                foreach (var sn in snaps)
                {
                    int qid = Db.Val<int>(sn, "QuestionId");
                    bool answered = ansMap.ContainsKey(qid) && AnswerHasContent(ansMap[qid]);
                    if (!answered) continue;
                    if (!scoreMap.ContainsKey(qid) || IsPendingScore(scoreMap[qid]))
                    {
                        missing.Add(new Dictionary<string, object>
                        {
                            { "seq", Db.Val<int>(sn, "Seq") },
                            { "questionId", qid },
                            { "type", Db.Val<string>(sn, "QType") }
                        });
                    }
                }

                if (missing.Count > 0)
                {
                    var seqs = new List<string>();
                    foreach (var m in missing) seqs.Add("第" + m["seq"] + "题");
                    Fail(ctx, "还有 " + missing.Count + " 道作答题目未给分：" + string.Join("、", seqs.ToArray()));
                    return;
                }

                var totalRow = Db.Query(c, "SELECT COALESCE(SUM(Score),0) s FROM Scores WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
                total = Scorer.Round1(Db.Val<decimal>(totalRow[0], "s"));
                Db.Exec(c, "UPDATE SessionStudents SET Reviewed=1,ReviewAt=GETDATE(),TotalScore=@p0 WHERE SessionId=@p1 AND StudentId=@p2",
                    total, sessionId, studentId);
                Db.Log("评阅提交 考试" + sessionId + " 考生" + code + " 总分" + total);
            }

            Dictionary<string, object> reviewArchive = null;
            int submitted = 0, reviewed = 0;
            if (ReviewExportReady(sessionId, out submitted, out reviewed))
                reviewArchive = ArchiveReviewPhase(sessionId, "阅卷全部完成自动触发");
            Ok(ctx, new Dictionary<string, object>
            {
                { "reviewed", true },
                { "total", total },
                { "missing", new List<object>() },
                { "reviewArchived", reviewArchive != null && Convert.ToBoolean(reviewArchive["ok"]) },
                { "reviewArchiveMsg", reviewArchive == null ? "" : Convert.ToString(reviewArchive["msg"]) }
            });
        }

        private static void ExportExcel(HttpListenerContext ctx)
        {
            int id = Qi(ctx, "sessionId");
            var session = Db.Query("SELECT Name,PaperId FROM Sessions WHERE Id=@p0", id);
            if (session.Count == 0) { Fail(ctx, "考试不存在"); return; }
            string sessionName = Db.Val<string>(session[0], "Name");
            int paperId = Db.Val<int>(session[0], "PaperId");

            // 大题顺序以试卷结构为准；历史试卷缺少大题结构时退回快照中的分节信息。
            var secRows = Db.Query("SELECT QType,Name,Score FROM PaperSections WHERE PaperId=@p0 ORDER BY Seq,Id", paperId);
            if (secRows.Count == 0)
            {
                secRows = Db.Query(@"SELECT QType,MAX(COALESCE(SectionName,'')) Name,MIN(Seq) Seq,0 Score
                    FROM Snapshots WHERE SessionId=@p0 GROUP BY QType ORDER BY MIN(Seq)", id);
            }
            var sections = new List<GradeSectionInfo>();
            foreach (var r in secRows)
            {
                string qt = Db.Val<string>(r, "QType");
                string name = Db.Val<string>(r, "Name");
                if (string.IsNullOrEmpty(name)) name = Db.QTypeName(qt);
                decimal max = r["Score"] == null ? 0 : Convert.ToDecimal(r["Score"]);
                sections.Add(new GradeSectionInfo { QType = qt, Name = name, MaxScore = max });
            }

            var rows = Db.Query(@"SELECT ss.StudentId,st.Code,st.Name,st.Major,COALESCE(cl.Name,st.ClassName) ClassName,
                    ss.Submitted,ss.Absent,ss.TotalScore
                FROM SessionStudents ss JOIN Students st ON st.Id=ss.StudentId LEFT JOIN Classes cl ON cl.Id=st.ClassId
                WHERE ss.SessionId=@p0 ORDER BY st.Code", id);

            var sectionScoreRows = Db.Query(@"SELECT sc.StudentId,sn.QType,SUM(sc.Score) SecScore
                FROM Scores sc JOIN Snapshots sn ON sn.SessionId=sc.SessionId AND sn.QuestionId=sc.QuestionId
                WHERE sc.SessionId=@p0 GROUP BY sc.StudentId,sn.QType", id);
            var scoreMap = new Dictionary<int, Dictionary<string, decimal>>();
            foreach (var r in sectionScoreRows)
            {
                int sid = Db.Val<int>(r, "StudentId");
                string qt = Db.Val<string>(r, "QType");
                decimal score = r["SecScore"] == null ? 0 : Convert.ToDecimal(r["SecScore"]);
                Dictionary<string, decimal> byType;
                if (!scoreMap.TryGetValue(sid, out byType))
                {
                    byType = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                    scoreMap[sid] = byType;
                }
                byType[qt] = score;
            }

            var gradeRows = new List<GradeStudentRow>();
            foreach (var r in rows)
            {
                int sid = Db.Val<int>(r, "StudentId");
                bool absent = Db.Val<bool>(r, "Absent");
                bool submitted = Db.Val<bool>(r, "Submitted");
                var row = new GradeStudentRow
                {
                    Code = Db.Val<string>(r, "Code"),
                    Name = Db.Val<string>(r, "Name"),
                    Major = Db.Val<string>(r, "Major"),
                    ClassName = Db.Val<string>(r, "ClassName"),
                    ExamName = sessionName,
                    Status = absent ? "缺考" : (submitted ? "已交卷" : "未交卷"),
                    TotalScore = r["TotalScore"] == null ? (decimal?)null : Scorer.Round1(Convert.ToDecimal(r["TotalScore"]))
                };
                Dictionary<string, decimal> byType;
                if (scoreMap.TryGetValue(sid, out byType))
                {
                    foreach (var sec in sections)
                    {
                        decimal score;
                        if (byType.TryGetValue(sec.QType, out score))
                            row.SectionScores[sec.QType] = Scorer.Round1(score);
                    }
                }
                gradeRows.Add(row);
            }

            var bytes = GradeExportExcel.Build("成绩", sections, gradeRows);
            var fn = (string.IsNullOrEmpty(sessionName) ? "成绩" : sessionName) + "_成绩.xlsx";
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
            ctx.Response.AddHeader("Content-Disposition", "attachment; filename=\"grades.xlsx\"; filename*=UTF-8''" + Uri.EscapeDataString(fn));
            ctx.Response.AddHeader("Cache-Control", "no-store, no-cache, must-revalidate");
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }
    }
}
