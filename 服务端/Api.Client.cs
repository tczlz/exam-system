using System;
using System.Collections.Generic;
using System.IO;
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
                case "/api/client/state": ClientState(ctx); return;
                case "/api/client/paper": ClientPaper(ctx); return;
                case "/api/client/answer": ClientAnswer(ctx); return;
                case "/api/client/heartbeat": ClientHeartbeat(ctx); return;
                case "/api/client/violation": ClientViolation(ctx); return;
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

            var info = ExamCode.Decode(code);
            if (info == null) { Fail(ctx, "考试码无效，请检查输入（每位字符都要正确）"); return; }

            var sess = Db.Query("SELECT Id,Name,Status,Code FROM Sessions WHERE Id=@p0", info.Session);
            if (sess.Count == 0) { Fail(ctx, "该考试码不属于任何场次"); return; }
            var st = Db.Val<string>(sess[0], "Status");
            if (st == "finished" || st == "archived" || st == "cleared") { Fail(ctx, "本场考试已结束"); return; }

            var storedCode = Db.Val<string>(sess[0], "Code");
            if (!string.IsNullOrEmpty(storedCode) && !SameCode(storedCode, code))
            {
                Fail(ctx, "该考试码已失效，请向监考教师索取本场最新考试码");
                return;
            }

            var stu = Db.Query("SELECT Id,Code,Name,ClassName,Pwd FROM Students WHERE Code=@p0", studentCode);
            if (stu.Count == 0) { Fail(ctx, "考生账号不存在"); return; }
            if (Db.Val<string>(stu[0], "Pwd") != pwd) { Fail(ctx, "密码不正确"); return; }
            int studentId = Db.Val<int>(stu[0], "Id");

            var joined = Db.Query("SELECT COUNT(1) n FROM SessionStudents WHERE SessionId=@p0 AND StudentId=@p1", info.Session, studentId);
            if (Convert.ToInt32(joined[0]["n"]) == 0) { Fail(ctx, "你不在本场考试的名单内，无法进入"); return; }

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

            Db.Log("考生接入 场次" + info.Session + " " + studentCode + " 机器" + machine);
            Ok(ctx, new Dictionary<string, object>
            {
                { "token", token },
                { "sessionId", info.Session },
                { "sessionName", Db.Val<string>(sess[0], "Name") },
                { "studentName", Db.Val<string>(stu[0], "Name") },
                { "studentCode", studentCode },
                { "className", Db.Val<string>(stu[0], "ClassName") },
                { "status", st }
            });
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

            var sess = Db.Query("SELECT Id,Name,Status,Mode,CONVERT(NVARCHAR(20),StartAt,120) StartAt,CONVERT(NVARCHAR(20),EndAt,120) EndAt,COALESCE(PausedRemainingSec,-1) PausedRemainingSec FROM Sessions WHERE Id=@p0", t.SessionId);
            if (sess.Count == 0) { Fail(ctx, "场次已不存在"); return; }
            var st = Db.Val<string>(sess[0], "Status");
            int remaining = -1;
            var endAtS = Db.Val<string>(sess[0], "EndAt");
            if (st == "running" && !string.IsNullOrEmpty(endAtS))
            {
                var end = DateTime.Parse(endAtS);
                remaining = Math.Max(0, (int)(end - DateTime.Now).TotalSeconds);
            }
            else if (st == "paused")
            {
                remaining = Db.Val<int>(sess[0], "PausedRemainingSec");
            }

            var ss = Db.Query("SELECT Submitted,TotalScore,SnapAnswered FROM SessionStudents WHERE SessionId=@p0 AND StudentId=@p1", t.SessionId, t.StudentId);
            var clear = Db.Query("SELECT Status,Reason FROM ClearTasks WHERE SessionId=@p0 AND StudentId=@p1", t.SessionId, t.StudentId);

            var dict = new Dictionary<string, object>
            {
                { "status", st },
                { "sessionName", Db.Val<string>(sess[0], "Name") },
                { "remaining", remaining },
                { "mode", Db.Val<string>(sess[0], "Mode") },
                { "startAt", Db.Val<string>(sess[0], "StartAt") },
                { "submitted", ss.Count > 0 ? ss[0]["Submitted"] : false },
                { "total", ss.Count > 0 ? ss[0]["TotalScore"] : null },
                { "needsClear", clear.Count > 0 && Db.Val<string>(clear[0], "Status") == "pending" },
                { "clearDone", clear.Count > 0 && Db.Val<string>(clear[0], "Status") == "done" },
                { "studentName", t.Name },
                { "studentCode", t.StudentCode }
            };
            Ok(ctx, dict);
        }

        private static void ClientPaper(HttpListenerContext ctx)
        {
            var t = StudentToken(ctx);
            if (t == null) return;

            var sess = Db.Query("SELECT Status,EndAt,Name,ShuffleSmall,ShuffleOptions FROM Sessions WHERE Id=@p0", t.SessionId);
            if (sess.Count == 0) { Fail(ctx, "场次已不存在"); return; }
            if (Db.Val<string>(sess[0], "Status") != "running") { Fail(ctx, "本场考试尚未开始或已结束"); return; }

            int seed = 0;
            var ss = Db.Query("SELECT Seed FROM SessionStudents WHERE SessionId=@p0 AND StudentId=@p1", t.SessionId, t.StudentId);
            if (ss.Count > 0) seed = Db.Val<int>(ss[0], "Seed");

            var snaps = Db.Query("SELECT QuestionId,Seq,QType,DisplayName,SectionName,Stem,OptionsJson,Score FROM Snapshots WHERE SessionId=@p0 ORDER BY Seq", t.SessionId);
            // 大题顺序永远按试卷结构一致；小题可按场次设置在大题内随机，跨大题绝不重排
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
                foreach (var o in Conv.Items(Conv.Obj(Db.Val<string>(sn, "OptionsJson"))["list"]))
                    if (o is Dictionary<string, object>) opts.Add((Dictionary<string, object>)o);

                // 选项先按 A、B、C… 还原成统一顺序；场次允许随机时，再按考生独立打乱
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
            if (Convert.ToInt32(exists[0]["n"]) == 0) { Fail(ctx, "该题不在本场试卷内"); return; }

            var answerJson = Conv.ToJson(b.ContainsKey("answer") ? b["answer"] : new Dictionary<string, object>());
            long clientTs = Conv.Get<long>(b, "clientTs", DateTime.Now.Ticks);
            var text = Conv.Get<string>(b, "text", "");
            if (string.IsNullOrEmpty(text)) text = BuildAnswerText(b.ContainsKey("answer") ? b["answer"] : null);

            var old = Db.Query("SELECT ClientTs,AnswerText FROM Answers WHERE SessionId=@p0 AND StudentId=@p1 AND QuestionId=@p2", t.SessionId, t.StudentId, qid);
            if (old.Count > 0 && Db.Val<long>(old[0], "ClientTs") > clientTs)
            {
                Db.Log("作答冲突：已有更晚记录 场次" + t.SessionId + " 考生" + t.StudentCode + " 题" + qid);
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
            using (var c = Db.OpenMain())
            {
                Db.Exec(c, "UPDATE SessionStudents SET LastSeen=GETDATE() WHERE SessionId=@p0 AND StudentId=@p1", t.SessionId, t.StudentId);
                foreach (var v in violations)
                {
                    Db.ExecBoth("INSERT INTO Behaviors(SessionId,StudentId,BType,Detail) VALUES(@p0,@p1,@p2,@p3)",
                        t.SessionId, t.StudentId, Conv.Get<string>(v, "type", "未知"), Conv.Get<string>(v, "detail", ""));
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
            string path = null;
            var shot = Conv.Get<string>(b, "screenshot", "");
            if (!string.IsNullOrEmpty(shot))
            {
                try
                {
                    var bytes = Convert.FromBase64String(shot);
                    var name = DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png";
                    path = FileStore.SaveFile(Path.Combine("违规截屏", FileStore.SessionTag(t.SessionId), t.StudentCode), name, bytes, out string sha);
                    Db.Log("截屏留存 " + path);
                }
                catch (Exception ex) { Db.Log("截屏保存失败: " + ex.Message); }
            }
            Db.ExecBoth("INSERT INTO Behaviors(SessionId,StudentId,BType,Detail,FilePath) VALUES(@p0,@p1,@p2,@p3,@p4)",
                t.SessionId, t.StudentId, type, detail, path);
            Ok(ctx, null);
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

            var rel = FileStore.SaveFile(Path.Combine("原始文件", FileStore.SessionTag(t.SessionId), t.StudentCode, "Q" + qid),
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
            if (sess.Count == 0) { Fail(ctx, "场次已不存在"); return; }
            var st = Db.Val<string>(sess[0], "Status");
            if (st != "running") { Fail(ctx, "考试已结束，无需再次交卷"); return; }

            SubmitStudent(t.SessionId, t.StudentId, answered, digest, false);
            Ok(ctx, new Dictionary<string, object> { { "msg", "已交卷，试卷已锁定" } });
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
