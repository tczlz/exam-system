using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using ExamSystem.Common;

namespace ExamSystem.Server
{
    public static partial class Api
    {
        // ==================== 客户端接口 ====================

        private static void ClientHandle(HttpListenerContext ctx, string path)
        {
            switch (path)
            {
                case "/api/client/connect": ClientConnect(ctx); return;
                case "/api/client/resume": ClientResume(ctx); return;
                case "/api/client/state": ClientState(ctx); return;
                case "/api/client/paper": ClientPaper(ctx); return;
                case "/api/client/answer": ClientAnswer(ctx); return;
                case "/api/client/heartbeat": ClientHeartbeat(ctx); return;
                case "/api/client/violation": ClientViolation(ctx); return;
                case "/api/client/unlock": ClientUnlock(ctx); return;
                case "/api/client/login-shot": ClientLoginShot(ctx); return;
                case "/api/client/login-anomaly": ClientLoginAnomalyShots(ctx); return;
                case "/api/client/image": ClientImage(ctx); return;
                case "/api/client/media": ClientMediaUpload(ctx); return;
                case "/api/client/submit": ClientSubmit(ctx); return;
                case "/api/client/clearreceipt": ClientClearReceipt(ctx); return;
                default: Fail(ctx, "接口不存在: " + path); return;
            }
        }

        private static TokenInfo StudentToken(HttpListenerContext ctx)
        {
            var t = Auth.Get(ctx);
            if (t == null || t.Role != "student") { Fail(ctx, "登录状态已失效，请重新登录", 401); return null; }
            return t;
        }

        private static void ClientConnect(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var code = Conv.Get<string>(b, "code", "");
            var studentCode = Conv.Get<string>(b, "studentCode", "");
            var pwd = Conv.Get<string>(b, "pwd", "");
            var machine = Conv.Get<string>(b, "machine", "");
            var machineId = Conv.Get<string>(b, "machineId", "");
            if (ExamSystem.Common.TextCompat.IsBlank(machineId)) machineId = machine;

            var info = ExamCode.Decode(code);
            if (info == null) { Fail(ctx, "考试码无效，请检查输入（每位字符都要正确）"); return; }

            var sess = Db.Query("SELECT Id,Name,Status,Code,COALESCE(CodeGen,0) CodeGen FROM Sessions WHERE Id=@p0", info.Session);
            if (sess.Count == 0) { Fail(ctx, "该考试码不属于任何考试"); return; }
            var st = Db.Val<string>(sess[0], "Status");
            if (st == "finished" || st == "archived" || st == "cleared") { Fail(ctx, "本次考试已结束"); return; }

            var storedCode = Db.Val<string>(sess[0], "Code");
            if (!string.IsNullOrEmpty(storedCode) && !SameCode(storedCode, code))
            {
                Fail(ctx, "该考试码已失效，请向监考教师索取本次考试最新考试码");
                return;
            }

            // 只有学号和密码都验证通过后，才允许签发令牌、写入登录状态或记录登录异常。
            // 学号不存在、密码错误等失败尝试不得留下任何“已登录”痕迹。
            List<Dictionary<string, object>> stu;
            int studentId;
            if (!AuthenticateStudent(ctx, studentCode, pwd, out stu, out studentId)) return;
            int loginBehaviorId = 0;

            var joined = Db.Query("SELECT COALESCE(Absent,0) Absent,COALESCE(Submitted,0) Submitted FROM SessionStudents WHERE SessionId=@p0 AND StudentId=@p1", info.Session, studentId);
            if (joined.Count == 0) { Fail(ctx, "你不在本次考试的名单内，无法进入"); return; }
            if (Db.Val<int>(joined[0], "Absent") != 0) { Fail(ctx, "你已缺考，本次考试不能再登录"); return; }

            if (st == "running" && !ExamSystem.Common.TextCompat.IsBlank(machine))
            {
                var prev = Db.Query(@"SELECT st.Code,st.Name FROM SessionStudents ss JOIN Students st ON st.Id=ss.StudentId
                    WHERE ss.SessionId=@p0 AND ss.MachineName=@p1 AND ss.StudentId<>@p2
                      AND COALESCE(ss.Submitted,0)=0 AND ss.LastSeen IS NOT NULL
                      AND ss.LastSeen > datetime('now','localtime','-15 minutes')", info.Session, machine, studentId);
                if (prev.Count > 0)
                {
                    var pc = Db.Val<string>(prev[0], "Code");
                    var pn = Db.Val<string>(prev[0], "Name");
                    loginBehaviorId = RecordServerAnomaly(info.Session, studentId, "中途登录别人账号",
                        "同一台机器上已有考生 " + pc + " " + pn + " 在线，当前登录 " + studentCode);
                }
            }

            var token = Auth.Issue(new TokenInfo
            {
                Role = "student",
                SessionId = info.Session,
                StudentId = studentId,
                StudentCode = studentCode,
                Name = Db.Val<string>(stu[0], "Name")
            });

            using (var c = Db.OpenMain())
                Db.Exec(c, "UPDATE SessionStudents SET LastSeen=GETDATE(), MachineName=@p0, Status=CASE WHEN Status='joined' THEN 'online' ELSE Status END WHERE SessionId=@p1 AND StudentId=@p2",
                    machine, info.Session, studentId);

            // 本场次续期凭证：只对本场次、本机有效；服务端重启丢掉内存令牌后，客户端凭它静默换新令牌。
            var resumeKey = Guid.NewGuid().ToString("N");
            int codeGen = Db.Val<int>(sess[0], "CodeGen");
            using (var c = Db.OpenMain())
                Db.Exec(c, @"INSERT INTO ClientResume(SessionId,StudentId,Key,MachineId,CodeGen,IssuedAt,LastUsedAt,Revoked)
                    VALUES(@p0,@p1,@p2,@p3,@p4,GETDATE(),NULL,0)
                    ON CONFLICT(SessionId,StudentId) DO UPDATE SET Key=excluded.Key,MachineId=excluded.MachineId,
                        CodeGen=excluded.CodeGen,IssuedAt=excluded.IssuedAt,LastUsedAt=NULL,Revoked=0",
                    info.Session, studentId, resumeKey, machineId, codeGen);

            Db.Log("考生接入 考试" + info.Session + " " + studentCode + " 机器" + machine);
            Ok(ctx, new Dictionary<string, object>
            {
                { "token", token },
                { "resumeKey", resumeKey },
                { "sessionId", info.Session },
                { "sessionName", Db.Val<string>(sess[0], "Name") },
                { "studentName", Db.Val<string>(stu[0], "Name") },
                { "studentCode", studentCode },
                { "className", Db.Val<string>(stu[0], "ClassName") },
                { "status", st },
                { "loginAnomaly", loginBehaviorId > 0 },
                { "loginBehaviorId", loginBehaviorId }
            });
        }

        /// <summary>
        /// 令牌续期：只认「本场次 + 本考生 + 本机 + 未重新开始（CodeGen）」的凭证。
        /// 服务端重启导致令牌失效时，客户端凭它静默换新令牌，不弹窗、不回登录页。
        /// </summary>
        private static void ClientResume(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int sessionId = Conv.Get<int>(b, "sessionId", 0);
            var studentCode = Conv.Get<string>(b, "studentCode", "");
            var key = Conv.Get<string>(b, "resumeKey", "");
            var machineId = Conv.Get<string>(b, "machineId", "");

            if (sessionId <= 0 || ExamSystem.Common.TextCompat.IsBlank(studentCode) || ExamSystem.Common.TextCompat.IsBlank(key))
            { Fail(ctx, "续期凭证不完整", 401); return; }

            var sess = Db.Query("SELECT Id,Name,Status,COALESCE(CodeGen,0) CodeGen FROM Sessions WHERE Id=@p0", sessionId);
            if (sess.Count == 0) { Fail(ctx, "考试已不存在", 401); return; }
            var st = Db.Val<string>(sess[0], "Status");
            if (st == "archived" || st == "cleared") { Fail(ctx, "本次考试已结束", 401); return; }
            int codeGen = Db.Val<int>(sess[0], "CodeGen");

            var stu = Db.Query("SELECT st.Id,st.Name,COALESCE(cl.Name,st.ClassName) ClassName FROM Students st LEFT JOIN Classes cl ON cl.Id=st.ClassId WHERE st.Code=@p0", studentCode);
            if (stu.Count == 0) { Fail(ctx, "考生账号不存在", 401); return; }
            int studentId = Db.Val<int>(stu[0], "Id");

            var ss = Db.Query("SELECT COALESCE(Absent,0) Absent,COALESCE(Submitted,0) Submitted,COALESCE(Lost,0) Lost FROM SessionStudents WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            if (ss.Count == 0) { Fail(ctx, "你不在本次考试的名单内", 401); return; }
            if (Db.Val<int>(ss[0], "Absent") != 0) { Fail(ctx, "你已缺考，本次考试不能再登录", 401); return; }
            if (Db.Val<int>(ss[0], "Lost") != 0) { Fail(ctx, "本次考试已按失联处理，请与监考教师确认", 401); return; }

            var rows = Db.Query("SELECT Key,MachineId,COALESCE(CodeGen,0) CodeGen,COALESCE(Revoked,0) Revoked FROM ClientResume WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            if (rows.Count == 0) { Fail(ctx, "续期凭证已失效，请重新登录", 401); return; }
            if (Db.Val<int>(rows[0], "Revoked") != 0) { Fail(ctx, "本次考试的登录已作废，请重新登录", 401); return; }
            if (!string.Equals(Db.Val<string>(rows[0], "Key"), key, StringComparison.Ordinal)) { Fail(ctx, "续期凭证不正确，请重新登录", 401); return; }
            if (Db.Val<int>(rows[0], "CodeGen") != codeGen) { Fail(ctx, "本次考试已重新开始，请使用新考试码登录", 401); return; }
            var storedMachine = Db.Val<string>(rows[0], "MachineId");
            if (!ExamSystem.Common.TextCompat.IsBlank(storedMachine) && !ExamSystem.Common.TextCompat.IsBlank(machineId)
                && !string.Equals(storedMachine, machineId, StringComparison.OrdinalIgnoreCase))
            { Fail(ctx, "必须在开考时使用的那台考试机上继续作答", 401); return; }

            var token = Auth.Issue(new TokenInfo
            {
                Role = "student",
                SessionId = sessionId,
                StudentId = studentId,
                StudentCode = studentCode,
                Name = Db.Val<string>(stu[0], "Name")
            });

            using (var c = Db.OpenMain())
            {
                Db.Exec(c, "UPDATE ClientResume SET LastUsedAt=GETDATE() WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
                Db.Exec(c, "UPDATE SessionStudents SET LastSeen=GETDATE(), LastResumeAt=GETDATE(), OfflineFrom=NULL, Status=CASE WHEN Status='joined' THEN 'online' ELSE Status END WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            }

            Db.Log("考生续期 考试" + sessionId + " " + studentCode + " 机器" + machineId);
            Ok(ctx, new Dictionary<string, object>
            {
                { "token", token },
                { "resumed", true },
                { "sessionId", sessionId },
                { "sessionName", Db.Val<string>(sess[0], "Name") },
                { "studentName", Db.Val<string>(stu[0], "Name") },
                { "studentCode", studentCode },
                { "className", Db.Val<string>(stu[0], "ClassName") },
                { "status", st }
            });
        }

        /// <summary>
        /// 校验考生学号与登录密码。只做身份认证，不签发令牌、不更新 LastSeen/MachineName、
        /// 不写入登录截图或异常记录；认证失败时直接返回错误。
        /// </summary>
        private static bool AuthenticateStudent(HttpListenerContext ctx, string studentCode, string pwd,
            out List<Dictionary<string, object>> stu, out int studentId)
        {
            stu = Db.Query(@"SELECT st.Id,st.Code,st.Name,COALESCE(cl.Name,st.ClassName) ClassName,st.Pwd
                FROM Students st LEFT JOIN Classes cl ON cl.Id=st.ClassId
                WHERE st.Code=@p0", studentCode);
            studentId = 0;
            if (stu.Count == 0) { Fail(ctx, "考生账号不存在"); return false; }
            if (Db.Val<string>(stu[0], "Pwd") != pwd) { Fail(ctx, "密码不正确"); return false; }
            studentId = Db.Val<int>(stu[0], "Id");
            return true;
        }

        private static bool SameCode(string a, string b)
        {
            return Norm(a) == Norm(b);
        }

        private static string Norm(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder();
            foreach (char ch in s.ToUpperInvariant())
                if (ch != '-' && ch != ' ') sb.Append(ch);
            return sb.ToString();
        }

        private static void ClientState(HttpListenerContext ctx)
        {
            var t = StudentToken(ctx);
            if (t == null) return;

            var sess = Db.Query("SELECT Id,Name,Status,Mode,CONVERT(NVARCHAR(20),StartAt,120) StartAt,CONVERT(NVARCHAR(20),EndAt,120) EndAt,COALESCE(PausedRemainingSec,-1) PausedRemainingSec,COALESCE(CheatMonitorEnabled,1) CheatMonitorEnabled,CheatMonitorOptions,COALESCE(EndPending,0) EndPending FROM Sessions WHERE Id=@p0", t.SessionId);
            if (sess.Count == 0) { Fail(ctx, "考试已不存在"); return; }
            var st = Db.Val<string>(sess[0], "Status");
            bool endPending = Db.Val<int>(sess[0], "EndPending") != 0;
            int remaining = -1;
            var endAtS = Db.Val<string>(sess[0], "EndAt");
            if (endPending)
            {
                // 服务端中断过、结束时间等待教师确定：一律按“计时归零但仍可作答”下发
                remaining = 0;
            }
            else if (st == "running" && !string.IsNullOrEmpty(endAtS))
            {
                var end = DateTime.Parse(endAtS);
                remaining = Math.Max(0, (int)(end - DateTime.Now).TotalSeconds);
            }
            else if (st == "paused")
            {
                remaining = Db.Val<int>(sess[0], "PausedRemainingSec");
            }

            var ss = Db.Query("SELECT Submitted,TotalScore,SnapAnswered,COALESCE(Absent,0) Absent FROM SessionStudents WHERE SessionId=@p0 AND StudentId=@p1", t.SessionId, t.StudentId);
            var clear = Db.Query("SELECT Status,Reason FROM ClearTasks WHERE SessionId=@p0 AND StudentId=@p1", t.SessionId, t.StudentId);
            var lockRows = Db.Query("SELECT Locked,Reason,LockedAt FROM StudentLocks WHERE SessionId=@p0 AND StudentId=@p1", t.SessionId, t.StudentId);
            bool locked = lockRows.Count > 0 && Db.Val<int>(lockRows[0], "Locked") == 1;

            var dict = new Dictionary<string, object>
            {
                { "status", st },
                { "cheatMonitor", sess.Count > 0 && Db.Val<int>(sess[0], "CheatMonitorEnabled") != 0 },
                { "cheatOptions", CheatCatalog.KeysFromCsv(sess.Count > 0 ? Db.Val<string>(sess[0], "CheatMonitorOptions") : null) },
                { "sessionName", Db.Val<string>(sess[0], "Name") },
                { "remaining", remaining },
                { "endPending", endPending },
                { "mode", Db.Val<string>(sess[0], "Mode") },
                { "startAt", Db.Val<string>(sess[0], "StartAt") },
                { "submitted", ss.Count > 0 ? ss[0]["Submitted"] : false },
                { "absent", ss.Count > 0 && Db.Val<int>(ss[0], "Absent") != 0 },
                { "total", ss.Count > 0 ? ss[0]["TotalScore"] : null },
                { "needsClear", clear.Count > 0 && Db.Val<string>(clear[0], "Status") == "pending" },
                { "clearDone", clear.Count > 0 && Db.Val<string>(clear[0], "Status") == "done" },
                { "locked", locked },
                { "lockReason", locked ? Db.Val<string>(lockRows[0], "Reason") : "" },
                { "lockAt", locked ? Db.Val<string>(lockRows[0], "LockedAt") : "" },
                { "studentName", t.Name },
                { "studentCode", t.StudentCode }
            };
            Ok(ctx, dict);
        }

        private static void ClientPaper(HttpListenerContext ctx)
        {
            var t = StudentToken(ctx);
            if (t == null) return;

            var sess = Db.Query("SELECT Status,CONVERT(NVARCHAR(20),StartAt,120) StartAt,CONVERT(NVARCHAR(20),EndAt,120) EndAt,Name,ShuffleSmall,ShuffleOptions FROM Sessions WHERE Id=@p0", t.SessionId);
            if (sess.Count == 0) { Fail(ctx, "考试已不存在"); return; }
            if (Db.Val<string>(sess[0], "Status") != "running") { Fail(ctx, "本次考试尚未开始或已结束"); return; }

            int seed = 0;
            var ss = Db.Query("SELECT Seed FROM SessionStudents WHERE SessionId=@p0 AND StudentId=@p1", t.SessionId, t.StudentId);
            if (ss.Count > 0) seed = Db.Val<int>(ss[0], "Seed");

            // AnswerJson 只用于在服务端统计填空题的空数，不会写入下发给客户端的问题对象
            var snaps = Db.Query("SELECT QuestionId,Seq,QType,DisplayName,SectionName,Stem,OptionsJson,AnswerJson,Score FROM Snapshots WHERE SessionId=@p0 ORDER BY Seq", t.SessionId);
            // 大题顺序永远按试卷结构一致；小题可按考试设置在大题内随机，跨大题绝不重排
            bool shuffleSmall = Db.Val<bool>(sess[0], "ShuffleSmall");
            bool shuffleOptions = Db.Val<bool>(sess[0], "ShuffleOptions");
            var ordered = OrderSnapshots(snaps, shuffleSmall, seed);

            var answers = Db.Query("SELECT QuestionId,AnswerJson FROM Answers WHERE SessionId=@p0 AND StudentId=@p1", t.SessionId, t.StudentId);
            var ansMap = new Dictionary<int, string>();
            foreach (var a in answers) ansMap[Db.Val<int>(a, "QuestionId")] = Db.Val<string>(a, "AnswerJson");

            var list = new List<Dictionary<string, object>>();
            int idx = 0;
            foreach (var sn in ordered)
            {
                idx++;
                int qid = Db.Val<int>(sn, "QuestionId");
                var opts = new List<Dictionary<string, object>>();
                var optObj = Conv.Obj(Db.Val<string>(sn, "OptionsJson"));
                foreach (var o in Conv.Items(optObj.ContainsKey("list") ? optObj["list"] : null))
                    if (o is Dictionary<string, object>) opts.Add((Dictionary<string, object>)o);

                // 选项先按 A、B、C… 还原成统一顺序；考试允许随机时，再按考生独立打乱
                opts.Sort((a, b) => string.CompareOrdinal(Convert.ToString(a["key"]), Convert.ToString(b["key"])));
                if (shuffleOptions && opts.Count > 1)
                    opts = Shuffle.Order(opts, seed + qid * 31);

                var q = new Dictionary<string, object>
                {
                    { "questionId", qid },
                    { "index", idx },
                    { "type", Db.Val<string>(sn, "QType") },
                    { "display", Db.Val<string>(sn, "DisplayName") },
                    { "section", Db.Val<string>(sn, "SectionName") },
                    { "stem", Db.Val<string>(sn, "Stem") },
                    { "score", Db.Val<decimal>(sn, "Score") },
                    { "options", opts },
                    { "answer", ansMap.ContainsKey(qid) ? Conv.Obj(ansMap[qid]) : new Dictionary<string, object>() }
                };
                // 填空题告知客户端空数，便于生成对应数量的输入框
                if (Db.Val<string>(sn, "QType") == "fill")
                {
                    var std = Conv.Obj(Db.Val<string>(sn, "AnswerJson"));
                    var blanks = std.ContainsKey("blanks") ? Conv.Items(std["blanks"]) : new List<object>();
                    q["blankCount"] = blanks.Count > 0 ? blanks.Count : 1;
                }
                list.Add(q);
            }

            var st = Db.Query("SELECT EndAt FROM Sessions WHERE Id=@p0", t.SessionId);
            int remaining = -1;
            var endS = Db.Val<string>(st[0], "EndAt");
            if (!string.IsNullOrEmpty(endS)) remaining = Math.Max(0, (int)(DateTime.Parse(endS) - DateTime.Now).TotalSeconds);

            Ok(ctx, new Dictionary<string, object>
            {
                { "sessionName", Db.Val<string>(sess[0], "Name") },
                { "questions", list },
                { "remaining", remaining },
                { "startAt", Db.Val<string>(sess[0], "StartAt") },
                { "endAt", Db.Val<string>(sess[0], "EndAt") },
                { "answered", answers.Count }
            });
        }

        /// <summary>小题只在本大题内重排；大题顺序与试卷结构完全一致</summary>
        private static List<Dictionary<string, object>> OrderSnapshots(List<Dictionary<string, object>> snaps, bool shuffle, int seed)
        {
            if (!shuffle) return snaps;
            var result = new List<Dictionary<string, object>>();
            int i = 0, sectionNo = 0;
            while (i < snaps.Count)
            {
                int j = i + 1;
                var section = Db.Val<string>(snaps[i], "SectionName");
                while (j < snaps.Count && string.Equals(Db.Val<string>(snaps[j], "SectionName"), section, StringComparison.Ordinal)) j++;
                var group = snaps.GetRange(i, j - i);
                if (group.Count > 1) group = Shuffle.Order(group, seed + sectionNo * 1009);
                result.AddRange(group);
                i = j; sectionNo++;
            }
            return result;
        }

        private static void ClientAnswer(HttpListenerContext ctx)
        {
            var t = StudentToken(ctx);
            if (t == null) return;
            var b = Body(ctx);

            var sess = Db.Query("SELECT Status FROM Sessions WHERE Id=@p0", t.SessionId);
            if (sess.Count == 0 || Db.Val<string>(sess[0], "Status") != "running") { Fail(ctx, "考试已结束，不能再保存作答"); return; }

            int qid = Conv.Get<int>(b, "questionId", 0);
            if (qid <= 0) { Fail(ctx, "题目编号不正确"); return; }
            var exists = Db.Query("SELECT COUNT(1) n FROM Snapshots WHERE SessionId=@p0 AND QuestionId=@p1", t.SessionId, qid);
            if (Convert.ToInt32(exists[0]["n"]) == 0) { Fail(ctx, "该题不在本次考试试卷内"); return; }

            var answerJson = Conv.ToJson(b.ContainsKey("answer") ? b["answer"] : new Dictionary<string, object>());
            long clientTs = Conv.Get<long>(b, "clientTs", DateTime.Now.Ticks);
            var text = Conv.Get<string>(b, "text", "");
            if (string.IsNullOrEmpty(text)) text = BuildAnswerText(b.ContainsKey("answer") ? b["answer"] : null);

            var old = Db.Query("SELECT ClientTs,AnswerText FROM Answers WHERE SessionId=@p0 AND StudentId=@p1 AND QuestionId=@p2", t.SessionId, t.StudentId, qid);
            if (old.Count > 0 && Db.Val<long>(old[0], "ClientTs") > clientTs)
            {
                Db.Log("作答冲突：已有更晚记录 考试" + t.SessionId + " 考生" + t.StudentCode + " 题" + qid);
                Ok(ctx, new Dictionary<string, object> { { "saved", false }, { "msg", "服务端已有更新的记录，以服务端为准" } });
                return;
            }

            // 空答案不落库：清空作答时删除记录，避免“已答题量”虚高
            if (!AnswerHasContent(Conv.Obj(answerJson)))
            {
                if (old.Count > 0)
                    Db.ExecBoth("DELETE FROM Answers WHERE SessionId=@p0 AND StudentId=@p1 AND QuestionId=@p2", t.SessionId, t.StudentId, qid);
                Ok(ctx, new Dictionary<string, object> { { "saved", true }, { "cleared", true } });
                return;
            }

            Db.ExecBoth(@"INSERT INTO Answers(SessionId,StudentId,QuestionId,AnswerJson,AnswerText,ClientTs) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)
                ON CONFLICT(SessionId,StudentId,QuestionId) DO UPDATE SET
                    AnswerJson=excluded.AnswerJson, AnswerText=excluded.AnswerText,
                    ClientTs=excluded.ClientTs, UpdatedAt=datetime('now','localtime')",
                t.SessionId, t.StudentId, qid, answerJson, text, clientTs);

            using (var c = Db.OpenMain())
                Db.Exec(c, "UPDATE SessionStudents SET LastSeen=GETDATE() WHERE SessionId=@p0 AND StudentId=@p1", t.SessionId, t.StudentId);

            Ok(ctx, new Dictionary<string, object> { { "saved", true }, { "serverTs", DateTime.Now.ToString("HH:mm:ss") } });
        }

        private static string BuildAnswerText(object answerObj)
        {
            var d = answerObj as Dictionary<string, object>;
            if (d == null) return "";
            var keys = Conv.StrArray(d, "keys");
            if (keys.Length > 0) return string.Join("|", keys);
            var blanks = Conv.StrArray(d, "blanks");
            if (blanks.Length > 0) return string.Join("|", blanks);
            return Conv.Get<string>(d, "text", "");
        }

        private static void ClientHeartbeat(HttpListenerContext ctx)
        {
            var t = StudentToken(ctx);
            if (t == null) return;
            var b = Body(ctx);
            var violations = Conv.List(b, "violations");
            bool monitorOn = IsCheatMonitorEnabled(t.SessionId);
            string options = SessionCheatOptions(t.SessionId);
            using (var c = Db.OpenMain())
            {
                Db.Exec(c, "UPDATE SessionStudents SET LastSeen=GETDATE() WHERE SessionId=@p0 AND StudentId=@p1", t.SessionId, t.StudentId);
                foreach (var v in violations)
                {
                    var type = Conv.Get<string>(v, "type", "未知");
                    if (!CheatCatalog.IsEnabled(options, type)) continue;
                    if (!monitorOn && !IsIntegrityType(type)) continue;
                    Db.ExecBoth("INSERT INTO Behaviors(SessionId,StudentId,BType,Detail) VALUES(@p0,@p1,@p2,@p3)",
                        t.SessionId, t.StudentId, type, Conv.Get<string>(v, "detail", ""));
                }
            }
            Ok(ctx, null);
        }

        private static void ClientViolation(HttpListenerContext ctx)
        {
            var t = StudentToken(ctx);
            if (t == null) return;
            var b = Body(ctx);
            var type = Conv.Get<string>(b, "type", "违规");
            var detail = Conv.Get<string>(b, "detail", "");
            if (!CheatCatalog.IsEnabled(SessionCheatOptions(t.SessionId), type))
            {
                Ok(ctx, new Dictionary<string, object>
                {
                    { "saved", false },
                    { "ignored", true },
                    { "locked", false },
                    { "msg", "该情况未列入本次考试异常作弊选项" }
                });
                return;
            }
            if (!IsCheatMonitorEnabled(t.SessionId) && !IsIntegrityType(type))
            {
                Ok(ctx, new Dictionary<string, object>
                {
                    { "saved", false },
                    { "ignored", true },
                    { "locked", false },
                    { "msg", "本次考试已关闭作弊监控" }
                });
                return;
            }
            var shots = Conv.List(b, "screenshots");
            var savedShots = new List<Dictionary<string, object>>();
            int seq = 1;

            var shotDir = ExamSystem.Common.PathCompat.Combine("违规截屏", FileStore.SessionTag(t.SessionId), t.StudentCode);
            foreach (var item in shots)
            {
                string base64 = null, clientPath = null;
                var itemObj = item as Dictionary<string, object>;
                if (itemObj != null)
                {
                    base64 = Conv.Get<string>(itemObj, "base64", "");
                    clientPath = Conv.Get<string>(itemObj, "clientPath", "");
                }
                else
                {
                    base64 = Convert.ToString(item);
                }
                if (ExamSystem.Common.TextCompat.IsBlank(base64)) continue;
                try
                {
                    var bytes = Convert.FromBase64String(base64);
                    var name = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + seq + ".png";
                    var path = FileStore.SaveFile(shotDir, name, bytes, out string sha);
                    savedShots.Add(new Dictionary<string, object>
                    {
                        { "seq", seq },
                        { "path", path },
                        { "clientPath", clientPath }
                    });
                    seq++;
                }
                catch (Exception ex) { Db.Log("截屏保存失败: " + ex.Message); }
            }

            // 兼容旧客户端：单张 screenshot。
            var legacyShot = Conv.Get<string>(b, "screenshot", "");
            if (savedShots.Count == 0 && !ExamSystem.Common.TextCompat.IsBlank(legacyShot))
            {
                try
                {
                    var bytes = Convert.FromBase64String(legacyShot);
                    var name = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_1.png";
                    var path = FileStore.SaveFile(shotDir, name, bytes, out string sha);
                    savedShots.Add(new Dictionary<string, object> { { "seq", 1 }, { "path", path }, { "clientPath", "" } });
                }
                catch (Exception ex) { Db.Log("截屏保存失败: " + ex.Message); }
            }

            string firstPath = savedShots.Count > 0 ? Convert.ToString(savedShots[0]["path"]) : null;
            Db.ExecBoth("INSERT INTO Behaviors(SessionId,StudentId,BType,Detail,FilePath) VALUES(@p0,@p1,@p2,@p3,@p4)",
                t.SessionId, t.StudentId, type, detail, firstPath);

            int behaviorId = 0;
            var idRows = Db.Query("SELECT MAX(Id) Id FROM Behaviors WHERE SessionId=@p0 AND StudentId=@p1", t.SessionId, t.StudentId);
            if (idRows.Count > 0) behaviorId = Db.Val<int>(idRows[0], "Id");
            foreach (var shot in savedShots)
            {
                Db.ExecBoth("INSERT OR REPLACE INTO BehaviorShots(BehaviorId,Seq,FilePath,ClientPath) VALUES(@p0,@p1,@p2,@p3)",
                    behaviorId, shot["seq"], shot["path"], shot["clientPath"]);
            }

            bool anomaly = IsAnomalyType(type);
            if (anomaly)
            {
                Db.ExecBoth("INSERT INTO BehaviorAlerts(SessionId,StudentId,BehaviorId,BType,Detail) VALUES(@p0,@p1,@p2,@p3,@p4)",
                    t.SessionId, t.StudentId, behaviorId, type, detail);
                Db.ExecBoth(@"INSERT OR REPLACE INTO StudentLocks(SessionId,StudentId,Locked,Reason,BehaviorId,LockedAt,UnlockedAt)
                    VALUES(@p0,@p1,1,@p2,@p3,datetime('now','localtime'),NULL)",
                    t.SessionId, t.StudentId, type, behaviorId);
            }

            Ok(ctx, new Dictionary<string, object>
            {
                { "saved", true },
                { "behaviorId", behaviorId },
                { "shotCount", savedShots.Count },
                { "locked", anomaly }
            });
        }

        private static bool IsIntegrityType(string type)
        {
            if (ExamSystem.Common.TextCompat.IsBlank(type)) return false;
            var t = type.Trim();
            return t == "中途退出" || t == "中途登录别人账号";
        }

        private static bool IsCheatMonitorEnabled(int sessionId)
        {
            var rows = Db.Query("SELECT COALESCE(CheatMonitorEnabled,1) CheatMonitorEnabled FROM Sessions WHERE Id=@p0", sessionId);
            return rows.Count == 0 || Db.Val<int>(rows[0], "CheatMonitorEnabled") != 0;
        }

        private static string SessionCheatOptions(int sessionId)
        {
            var rows = Db.Query("SELECT CheatMonitorOptions FROM Sessions WHERE Id=@p0", sessionId);
            return rows.Count == 0 ? null : Db.Val<string>(rows[0], "CheatMonitorOptions");
        }

        private static bool IsAnomalyType(string type)
        {
            if (ExamSystem.Common.TextCompat.IsBlank(type)) return false;
            var t = type.Trim();
            return t == "中途退出" || t == "中途登录别人账号" || t == "打开浏览器"
                || t == "使用USB存储器" || t == "打开Word文档" || t == "打开PDF文档" || t == "打开文本文档"
                || t == "打开电子表格" || t == "打开演示文档"
                || t == "运行远程控制软件" || t == "运行通讯软件" || t == "运行虚拟机"
                || t == "运行人工智能客户端";
        }

        private static string StudentMachine(int sessionId, int studentId)
        {
            var rows = Db.Query("SELECT MachineName FROM SessionStudents WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            return rows.Count > 0 ? Db.Val<string>(rows[0], "MachineName") : "";
        }

        /// <summary>第一次成功登录：保存登录界面（含服务器 IP）。同一考试同一台机器只留第一张。</summary>
        private static void ClientLoginShot(HttpListenerContext ctx)
        {
            var t = StudentToken(ctx);
            if (t == null) return;
            var machine = StudentMachine(t.SessionId, t.StudentId);
            if (ExamSystem.Common.TextCompat.IsBlank(machine)) machine = t.StudentCode;
            var existing = Db.Query("SELECT Id,FilePath FROM LoginShots WHERE SessionId=@p0 AND MachineName=@p1 AND Kind='initial' ORDER BY Id LIMIT 1", t.SessionId, machine);
            if (existing.Count > 0)
            {
                Ok(ctx, new Dictionary<string, object> { { "uploaded", false }, { "path", Db.Val<string>(existing[0], "FilePath") } });
                return;
            }

            var b = Body(ctx);
            var base64 = Conv.Get<string>(b, "screenshot", "");
            if (ExamSystem.Common.TextCompat.IsBlank(base64)) { Fail(ctx, "缺少登录界面截图"); return; }
            try
            {
                var bytes = Convert.FromBase64String(base64);
                var path = FileStore.SaveFile(ExamSystem.Common.PathCompat.Combine("登录截图", FileStore.SessionTag(t.SessionId), "初始"),
                    DateTime.Now.ToString("yyyyMMdd_HHmmssfff") + "_1.png", bytes, out string sha);
                var clientPath = Conv.Get<string>(b, "clientPath", "");
                Db.ExecBoth("INSERT INTO LoginShots(SessionId,StudentId,MachineName,Kind,FilePath,ClientPath,Keep) VALUES(@p0,@p1,@p2,'initial',@p3,@p4,0)",
                    t.SessionId, t.StudentId, machine, path, clientPath);
                Ok(ctx, new Dictionary<string, object> { { "uploaded", true }, { "path", path } });
            }
            catch (Exception ex) { Fail(ctx, "保存登录截图失败：" + ex.Message); }
        }

        /// <summary>中途登录别人账号：补传登录界面 2 张，与初始截图组成 3 张证据。</summary>
        private static void ClientLoginAnomalyShots(HttpListenerContext ctx)
        {
            var t = StudentToken(ctx);
            if (t == null) return;
            var b = Body(ctx);
            int behaviorId = Conv.Get<int>(b, "behaviorId", 0);
            if (behaviorId <= 0) { Fail(ctx, "缺少异常记录"); return; }
            var behavior = Db.Query("SELECT Id,BType,FilePath FROM Behaviors WHERE Id=@p0 AND SessionId=@p1 AND StudentId=@p2",
                behaviorId, t.SessionId, t.StudentId);
            if (behavior.Count == 0 || Db.Val<string>(behavior[0], "BType") != "中途登录别人账号")
            {
                Fail(ctx, "异常记录不匹配");
                return;
            }

            var machine = StudentMachine(t.SessionId, t.StudentId);
            if (ExamSystem.Common.TextCompat.IsBlank(machine)) machine = t.StudentCode;
            var initial = Db.Query("SELECT Id,FilePath FROM LoginShots WHERE SessionId=@p0 AND MachineName=@p1 AND Kind='initial' ORDER BY Id LIMIT 1", t.SessionId, machine);
            var initialPath = initial.Count > 0 ? Db.Val<string>(initial[0], "FilePath") : null;
            if (initial.Count > 0)
                Db.ExecBoth("UPDATE LoginShots SET Keep=1 WHERE Id=@p0", Db.Val<int>(initial[0], "Id"));

            var existingShots = Db.Query("SELECT Seq FROM BehaviorShots WHERE BehaviorId=@p0 ORDER BY Seq", behaviorId);
            int expected = initialPath != null ? 3 : 2;
            if (existingShots.Count >= expected)
            {
                Ok(ctx, new Dictionary<string, object> { { "attached", false }, { "count", existingShots.Count } });
                return;
            }

            var screenshots = Conv.List(b, "screenshots");
            var saved = new List<string>();
            var dir = ExamSystem.Common.PathCompat.Combine("登录截图", FileStore.SessionTag(t.SessionId), "异常");
            int seq = 1;
            if (!ExamSystem.Common.TextCompat.IsBlank(initialPath))
            {
                Db.ExecBoth("INSERT OR REPLACE INTO BehaviorShots(BehaviorId,Seq,FilePath,ClientPath) VALUES(@p0,@p1,@p2,@p3)",
                    behaviorId, seq, initialPath, "");
                seq++;
            }
            foreach (var item in screenshots)
            {
                string base64 = null, clientPath = null;
                var itemObj = item as Dictionary<string, object>;
                if (itemObj != null)
                {
                    base64 = Conv.Get<string>(itemObj, "base64", "");
                    clientPath = Conv.Get<string>(itemObj, "clientPath", "");
                }
                else base64 = Convert.ToString(item);
                if (ExamSystem.Common.TextCompat.IsBlank(base64)) continue;
                try
                {
                    var bytes = Convert.FromBase64String(base64);
                    var path = FileStore.SaveFile(dir, DateTime.Now.ToString("yyyyMMdd_HHmmssfff") + "_" + seq + ".png", bytes, out string sha);
                    Db.ExecBoth("INSERT OR REPLACE INTO BehaviorShots(BehaviorId,Seq,FilePath,ClientPath) VALUES(@p0,@p1,@p2,@p3)",
                        behaviorId, seq, path, clientPath);
                    Db.ExecBoth("INSERT INTO LoginShots(SessionId,StudentId,MachineName,Kind,FilePath,ClientPath,Keep) VALUES(@p0,@p1,@p2,'anomaly',@p3,@p4,1)",
                        t.SessionId, t.StudentId, machine, path, clientPath);
                    saved.Add(path);
                    seq++;
                }
                catch (Exception ex) { Db.Log("登录异常截图保存失败: " + ex.Message); }
            }
            if (seq > 1)
            {
                var firstPath = !ExamSystem.Common.TextCompat.IsBlank(initialPath) ? initialPath : saved.FirstOrDefault();
                if (!ExamSystem.Common.TextCompat.IsBlank(firstPath))
                    Db.ExecBoth("UPDATE Behaviors SET FilePath=@p0 WHERE Id=@p1 AND (FilePath IS NULL OR FilePath='')", firstPath, behaviorId);
            }
            Ok(ctx, new Dictionary<string, object> { { "attached", true }, { "count", seq - 1 } });
        }

        /// <summary>收卷时清理未关联异常账号的初始登录截图。</summary>
        private static void CleanupLoginShots(int sessionId)
        {
            DeleteLoginShotRows(sessionId, "initial", 0);
        }

        /// <summary>重新准备考试时清空本次考试全部登录截图。</summary>
        private static void ClearAllLoginShots(int sessionId)
        {
            DeleteLoginShotRows(sessionId, null, null);
        }

        private static void DeleteLoginShotRows(int sessionId, string kind, int? keep)
        {
            var sql = "SELECT Id,FilePath FROM LoginShots WHERE SessionId=@p0";
            if (kind != null) sql += " AND Kind='" + kind + "'";
            if (keep != null) sql += " AND COALESCE(Keep,0)=" + keep.Value;
            var rows = Db.Query(sql, sessionId);
            foreach (var row in rows)
            {
                var rel = Db.Val<string>(row, "FilePath");
                try
                {
                    if (!ExamSystem.Common.TextCompat.IsBlank(rel))
                    {
                        var full = Path.GetFullPath(ExamSystem.Common.PathCompat.Combine(Cfg.DataRoot, rel.Replace('/', '\\')));
                        var root = Path.GetFullPath(Cfg.DataRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                        if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full)) File.Delete(full);
                    }
                }
                catch (Exception ex) { Db.Log("清理登录截图失败: " + ex.Message); }
            }
            var del = "DELETE FROM LoginShots WHERE SessionId=@p0";
            if (kind != null) del += " AND Kind='" + kind + "'";
            if (keep != null) del += " AND COALESCE(Keep,0)=" + keep.Value;
            Db.ExecBoth(del, sessionId);
        }

        private static void ClientUnlock(HttpListenerContext ctx)
        {
            var t = StudentToken(ctx);
            if (t == null) return;
            var lockRows = Db.Query("SELECT Reason FROM StudentLocks WHERE SessionId=@p0 AND StudentId=@p1 AND COALESCE(Locked,0)=1", t.SessionId, t.StudentId);
            if (lockRows.Count > 0 && Db.Val<string>(lockRows[0], "Reason") == "监考教师停考")
            {
                Fail(ctx, "监考教师已停考，请等待教师点击“继续”后恢复答题");
                return;
            }
            var pwd = Conv.Get<string>(Body(ctx), "pwd", "");
            var teachers = Db.Query("SELECT Pwd FROM Teachers LIMIT 1");
            if (teachers.Count == 0 || Db.Val<string>(teachers[0], "Pwd") != pwd)
            {
                Fail(ctx, "解锁密码不正确");
                return;
            }
            Db.ExecBoth("UPDATE StudentLocks SET Locked=0,UnlockedAt=datetime('now','localtime') WHERE SessionId=@p0 AND StudentId=@p1",
                t.SessionId, t.StudentId);
            Ok(ctx, new Dictionary<string, object> { { "unlocked", true } });
        }

        /// <summary>服务端自身判定的异常（例如同一终端中途登录别人账号），没有客户端截图。</summary>
        private static int RecordServerAnomaly(int sessionId, int studentId, string type, string detail)
        {
            if (!CheatCatalog.IsEnabled(SessionCheatOptions(sessionId), type))
            {
                Db.Log("服务端异常已按选项忽略 " + type + " 考试" + sessionId + " 考生" + studentId);
                return 0;
            }
            Db.ExecBoth("INSERT INTO Behaviors(SessionId,StudentId,BType,Detail) VALUES(@p0,@p1,@p2,@p3)",
                sessionId, studentId, type, detail);
            var rows = Db.Query("SELECT MAX(Id) Id FROM Behaviors WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            int behaviorId = rows.Count > 0 ? Db.Val<int>(rows[0], "Id") : 0;
            Db.ExecBoth("INSERT INTO BehaviorAlerts(SessionId,StudentId,BehaviorId,BType,Detail) VALUES(@p0,@p1,@p2,@p3,@p4)",
                sessionId, studentId, behaviorId, type, detail);
            Db.ExecBoth("INSERT OR REPLACE INTO StudentLocks(SessionId,StudentId,Locked,Reason,BehaviorId,LockedAt,UnlockedAt) VALUES(@p0,@p1,1,@p2,@p3,datetime('now','localtime'),NULL)",
                sessionId, studentId, type + "：" + detail, behaviorId);
            Db.Log("服务端异常 " + type + " 考试" + sessionId + " 考生" + studentId);
            return behaviorId;
        }

        private static void ClientImage(HttpListenerContext ctx)
        {
            var t = StudentToken(ctx);
            if (t == null) return;
            var b = Body(ctx);
            int qid = Conv.Get<int>(b, "questionId", 0);
            var ext = Conv.Get<string>(b, "ext", ".jpg");
            if (!ext.StartsWith(".")) ext = "." + ext;
            var base64 = Conv.Get<string>(b, "base64", "");
            if (string.IsNullOrEmpty(base64)) { Fail(ctx, "图片内容为空"); return; }
            if (!(ext == ".jpg" || ext == ".jpeg" || ext == ".png" || ext == ".bmp")) { Fail(ctx, "图片格式不支持: " + ext); return; }

            byte[] bytes;
            try { bytes = Convert.FromBase64String(base64); }
            catch { Fail(ctx, "图片数据损坏"); return; }
            if (bytes.Length > 5 * 1024 * 1024) { Fail(ctx, "单张图片不能超过 5MB"); return; }

            var rel = FileStore.SaveFile(ExamSystem.Common.PathCompat.Combine("原始文件", FileStore.SessionTag(t.SessionId), t.StudentCode, "Q" + qid),
                "Q" + qid + "_" + DateTime.Now.ToString("HHmmssfff") + ext, bytes, out string sha);

            Db.ExecBoth("INSERT INTO Attachments(SessionId,StudentId,QuestionId,RelPath,Format,SizeBytes,Sha256) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6)",
                t.SessionId, t.StudentId, qid, rel, ext.TrimStart('.'), bytes.Length, sha);

            Ok(ctx, new Dictionary<string, object> { { "path", rel }, { "sha256", sha }, { "size", bytes.Length } });
        }

        private static void ClientSubmit(HttpListenerContext ctx)
        {
            var t = StudentToken(ctx);
            if (t == null) return;
            var b = Body(ctx);
            int answered = Conv.Get<int>(b, "answered", 0);
            var digest = Conv.Get<string>(b, "digest", "");

            var sess = Db.Query("SELECT Status FROM Sessions WHERE Id=@p0", t.SessionId);
            if (sess.Count == 0) { Fail(ctx, "考试已不存在"); return; }
            var st = Db.Val<string>(sess[0], "Status");
            if (st != "running") { Fail(ctx, "考试已结束，无需再次交卷"); return; }

            SubmitStudent(t.SessionId, t.StudentId, answered, digest, false);
            var archive = ArchiveStudentPhase(t.SessionId, t.StudentId, ArchivePhaseSubmit);
            bool archived = archive != null && Convert.ToBoolean(archive["ok"]);
            if (archived)
            {
                using (var c = Db.OpenMain())
                    Db.Exec(c, @"INSERT INTO ClearTasks(SessionId,StudentId,Status) VALUES(@p0,@p1,'pending')
                        ON CONFLICT(SessionId,StudentId) DO UPDATE SET Status='pending',ReceiptAt=NULL,Reason=NULL",
                        t.SessionId, t.StudentId);
            }
            else
            {
                Db.Log("考生交卷后归档失败 考试" + t.SessionId + " 考生" + t.StudentId + "：" + (archive == null ? "无返回" : Convert.ToString(archive["msg"])));
            }

            TryAutoCompleteExam(t.SessionId);
            Ok(ctx, new Dictionary<string, object>
            {
                { "msg", archived ? "已交卷，考试数据已保存" : "已交卷，考试数据尚未保存完成" },
                { "archived", archived },
                { "path", archived ? archive["path"] : "" },
                { "needsClear", archived },
                { "examEnded", Db.Val<string>(Db.Query("SELECT Status FROM Sessions WHERE Id=@p0", t.SessionId)[0], "Status") == "archived" }
            });
        }

        private static void ClientClearReceipt(HttpListenerContext ctx)
        {
            var t = StudentToken(ctx);
            if (t == null) return;
            var b = Body(ctx);
            bool okFlag = Conv.Get<bool>(b, "ok", false);
            var reason = Conv.Get<string>(b, "reason", "");
            using (var c = Db.OpenMain())
            {
                Db.Exec(c, "UPDATE ClearTasks SET Status=@p0, ReceiptAt=GETDATE(), Reason=@p1 WHERE SessionId=@p2 AND StudentId=@p3",
                    okFlag ? "done" : "failed", reason, t.SessionId, t.StudentId);
                var pending = Db.Query(c, "SELECT COUNT(1) n FROM ClearTasks WHERE SessionId=@p0 AND Status<>'done'", t.SessionId)[0]["n"];
                if (Convert.ToInt32(pending) == 0)
                    Db.Exec(c, "UPDATE Sessions SET ClearStatus='done' WHERE Id=@p0", t.SessionId);
            }
            Ok(ctx, null);
        }
    }
}
