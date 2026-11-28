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
        // ==================== 归档 ====================

        private static void SessionArchiveApi(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            var rows = Db.Query("SELECT Id,Status,Name FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) { Fail(ctx, "场次不存在"); return; }
            var st = Db.Val<string>(rows[0], "Status");
            if (st == "running") { Fail(ctx, "考试尚未收卷，不能归档"); return; }
            if (st != "finished" && st != "archived") { Fail(ctx, "场次状态不允许归档（" + st + "）"); return; }

            int count = 0;
            foreach (var ss in Db.Query("SELECT StudentId FROM SessionStudents WHERE SessionId=@p0", id))
            {
                BuildArchive(id, Db.Val<int>(ss, "StudentId"));
                count++;
            }

            var tag = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            using (var c = Db.OpenMain())
                Db.Exec(c, "UPDATE Sessions SET Status='archived' WHERE Id=@p0", id);

            // 场次全量备份：数据库快照 + 原始文件清单
            var dbBak = BackupSvc.DbSnapshot(Path.Combine("S" + id.ToString("D3")), tag);
            var manifest = BackupSvc.MirrorOriginalFiles("S" + id.ToString("D3"));

            Ok(ctx, new Dictionary<string, object>
            {
                { "archived", count }, { "dbBackup", dbBak }, { "manifest", manifest }
            });
        }

        private static void BuildArchive(int sessionId, int studentId)
        {
            var stu = Db.Query("SELECT Code,Name,ClassName FROM Students WHERE Id=@p0", studentId);
            if (stu.Count == 0) return;
            var code = Db.Val<string>(stu[0], "Code");
            var name = Db.Val<string>(stu[0], "Name");
            var cls = Db.Val<string>(stu[0], "ClassName");
            var sess = Db.Query("SELECT Name FROM Sessions WHERE Id=@p0", sessionId);
            var sessionName = sess.Count > 0 ? Db.Val<string>(sess[0], "Name") : "场次" + sessionId;

            var snaps = Db.Query("SELECT QuestionId,Seq,QType,DisplayName,Stem,OptionsJson,AnswerJson,Score FROM Snapshots WHERE SessionId=@p0 ORDER BY Seq", sessionId);
            var answers = Db.Query("SELECT QuestionId,AnswerJson,AnswerText,ClientTs FROM Answers WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            var ansMap = new Dictionary<int, Dictionary<string, object>>();
            foreach (var a in answers) ansMap[Db.Val<int>(a, "QuestionId")] = a;
            var scores = Db.Query("SELECT QuestionId,Score FROM Scores WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            var scoreMap = new Dictionary<int, decimal>();
            foreach (var s in scores) scoreMap[Db.Val<int>(s, "QuestionId")] = Db.Val<decimal>(s, "Score");

            var dir = Path.Combine(Cfg.DataRoot, "答案归档", FileStore.SessionTag(sessionId), code);
            Directory.CreateDirectory(dir);

            var sbAnswer = new StringBuilder();
            sbAnswer.AppendLine("考生编号: " + code);
            sbAnswer.AppendLine("姓名: " + name);
            sbAnswer.AppendLine("班级: " + cls);
            sbAnswer.AppendLine("场次: " + FileStore.SessionTag(sessionId) + " " + sessionName);
            sbAnswer.AppendLine("归档时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sbAnswer.AppendLine("=" + new string('=', 70));

            var sbSnap = new StringBuilder();
            sbSnap.AppendLine("题目快照（下发瞬间固化，不随题库修改变化）");
            sbSnap.AppendLine("场次: " + sessionName);
            sbSnap.AppendLine("=" + new string('=', 70));

            var sbTimeline = new StringBuilder();
            sbTimeline.AppendLine("逐题作答时间线");
            sbTimeline.AppendLine("序号\t题目编号\t作答时间");

            int answered = 0;
            foreach (var sn in snaps)
            {
                int qid = Db.Val<int>(sn, "QuestionId");
                int seq = Db.Val<int>(sn, "Seq");
                var type = Db.Val<string>(sn, "QType");
                var display = Db.Val<string>(sn, "DisplayName");
                decimal full = Db.Val<decimal>(sn, "Score");
                var opts = Conv.Items(Conv.Obj(Db.Val<string>(sn, "OptionsJson"))["list"]);
                var std = Conv.Obj(Db.Val<string>(sn, "AnswerJson"));

                // 标准卷
                sbSnap.AppendLine();
                sbSnap.AppendLine("第 " + seq + " 题 【" + display + "】 " + full + " 分");
                sbSnap.AppendLine("题干: " + Db.Val<string>(sn, "Stem"));
                if (opts.Count > 0)
                {
                    sbSnap.AppendLine("选项:");
                    foreach (var o in opts)
                    {
                        var od = o as Dictionary<string, object>;
                        if (od == null) continue;
                        sbSnap.AppendLine("  " + Conv.Get<string>(od, "key", "") + ". " + Conv.Get<string>(od, "text", ""));
                    }
                }
                sbSnap.AppendLine("标准答案: " + DescribeStandard(type, std, opts));

                // 答卷
                sbAnswer.AppendLine();
                sbAnswer.AppendLine("第 " + seq + " 题 【" + display + "】 " + full + " 分");
                sbAnswer.AppendLine("题干: " + Db.Val<string>(sn, "Stem"));
                if (opts.Count > 0)
                {
                    foreach (var o in opts)
                    {
                        var od = o as Dictionary<string, object>;
                        if (od == null) continue;
                        sbAnswer.AppendLine("  选项 " + Conv.Get<string>(od, "key", "") + ". " + Conv.Get<string>(od, "text", ""));
                    }
                }

                decimal got = scoreMap.ContainsKey(qid) ? scoreMap[qid] : 0m;
                if (ansMap.ContainsKey(qid))
                {
                    var a = ansMap[qid];
                    var aj = Conv.Obj(Db.Val<string>(a, "AnswerJson"));
                    if (AnswerHasContent(aj)) answered++;
                    sbAnswer.AppendLine("作答: " + (AnswerHasContent(aj) ? DescribeAnswer(type, aj, opts) : "（未作答）"));
                    var ts = Db.Val<long>(a, "ClientTs");
                    sbTimeline.AppendLine(seq + "\t" + qid + "\t" + TsToTime(ts).ToString("yyyy-MM-dd HH:mm:ss"));
                }
                else
                {
                    sbAnswer.AppendLine("作答: （未作答）");
                }
                sbAnswer.AppendLine("得分: " + Scorer.Round1(got).ToString("0.#") + " / " + Scorer.Round1(full).ToString("0.#"));
            }

            var p1 = Path.Combine(dir, "答卷.txt");
            var p2 = Path.Combine(dir, "题目快照.txt");
            var p3 = Path.Combine(dir, "作答时间线.txt");
            File.WriteAllText(p1, sbAnswer.ToString(), Encoding.UTF8);
            File.WriteAllText(p2, sbSnap.ToString(), Encoding.UTF8);
            File.WriteAllText(p3, sbTimeline.ToString(), Encoding.UTF8);

            var digest = FileStore.Sha256File(p1) + FileStore.Sha256File(p2) + FileStore.Sha256File(p3);
            var summary = Path.Combine(dir, "归档摘要.txt");
            File.WriteAllText(summary,
                "已答题量: " + answered + Environment.NewLine +
                "答卷.txt  SHA256: " + FileStore.Sha256File(p1) + Environment.NewLine +
                "题目快照.txt  SHA256: " + FileStore.Sha256File(p2) + Environment.NewLine +
                "作答时间线.txt  SHA256: " + FileStore.Sha256File(p3) + Environment.NewLine +
                "生成时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine, Encoding.UTF8);

            // 只读，防篡改
            foreach (var f in new[] { p1, p2, p3, summary })
            {
                try { File.SetAttributes(f, FileAttributes.ReadOnly); } catch { }
            }

            Db.ExecBoth(@"INSERT INTO Archives(SessionId,StudentId,Path,Sha256,AnsweredCount) VALUES(@p0,@p1,@p2,@p3,@p4)
                ON CONFLICT(SessionId,StudentId) DO UPDATE SET
                    Path=excluded.Path, Sha256=excluded.Sha256, AnsweredCount=excluded.AnsweredCount,
                    CreatedAt=datetime('now','localtime')",
                sessionId, studentId, dir, AnswerDigest.Sha256(digest), answered);
        }

        /// <summary>兼容两种时间戳：毫秒（&lt;1e12）与 .NET Ticks</summary>
        private static DateTime TsToTime(long ts)
        {
            if (ts <= 0) return DateTime.Now;
            if (ts > 1000000000000L) return new DateTime(ts, DateTimeKind.Local);
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Local).AddMilliseconds(ts);
        }

        private static string DescribeStandard(string type, Dictionary<string, object> std, List<object> opts)
        {
            if (type == "fill")
            {
                var parts = new List<string>();
                if (std.ContainsKey("blanks"))
                    foreach (var b in Conv.Items(std["blanks"]))
                        parts.Add(b is string ? (string)b : string.Join("###", ToArray(Conv.Items(b))).TrimEnd());
                var tail = "";
                if (std.ContainsKey("ignoreOrder") && Convert.ToBoolean(std["ignoreOrder"])) tail += "（忽略空顺序）";
                return string.Join("；", parts.ToArray()) + tail;
            }
            if (type == "subjective" || type == "term" || type == "short" || type == "essay" || type == "solution" || type == "calc")
                return Conv.Get<string>(std, "reference", "（主观题，人工评分）");
            var keys = Conv.StrArray(std, "keys");
            return string.Join("、", keys) + "  " + TextOf(keys, opts);
        }

        /// <summary>旧的“主观题待人工评分”占位记录不是有效得分，应视为未评分</summary>
        internal static bool IsPendingScore(Dictionary<string, object> sc)
        {
            if (sc == null) return false;
            var op = Conv.Get<string>(sc, "Operator", "");
            var comment = Conv.Get<string>(sc, "Comment", "");
            return (op == "auto" || op == "自动判分") && comment.Contains("待人工评分");
        }

        /// <summary>作答内容是否真的非空（keys/blanks/text/images 任一有值）</summary>
        internal static bool AnswerHasContent(Dictionary<string, object> ans)
        {
            if (ans == null) return false;
            var keys = ans.ContainsKey("keys") ? ans["keys"] as System.Collections.IList : null;
            if (keys != null)
                foreach (var k in keys) if (!string.IsNullOrWhiteSpace(Convert.ToString(k))) return true;
            var blanks = ans.ContainsKey("blanks") ? ans["blanks"] as System.Collections.IList : null;
            if (blanks != null)
                foreach (var b in blanks) if (!string.IsNullOrWhiteSpace(Convert.ToString(b))) return true;
            var text = Conv.Get<string>(ans, "text", "");
            if (!string.IsNullOrWhiteSpace(text)) return true;
            var imgs = ans.ContainsKey("images") ? ans["images"] as System.Collections.IList : null;
            return imgs != null && imgs.Count > 0;
        }

        private static string DescribeAnswer(string type, Dictionary<string, object> ans, List<object> opts)
        {
            if (type == "fill")
            {
                var parts = new List<string>();
                if (ans.ContainsKey("blanks"))
                    foreach (var b in Conv.Items(ans["blanks"])) parts.Add(Convert.ToString(b));
                return string.Join(" | ", parts.ToArray());
            }
            if (type == "subjective" || type == "term" || type == "short" || type == "essay" || type == "solution" || type == "calc")
            {
                var text = Conv.Get<string>(ans, "text", "（未填写）");
                var imgs = ans.ContainsKey("images") ? Conv.Items(ans["images"]) : new List<object>();
                return text + (imgs.Count > 0 ? Environment.NewLine + "（附图片 " + imgs.Count + " 张）" : "");
            }
            var keys = Conv.StrArray(ans, "keys");
            if (keys.Length == 0) return "（未作答）";
            return string.Join("、", keys) + "  " + TextOf(keys, opts);
        }

        private static string[] ToArray(List<object> items)
        {
            var l = new List<string>();
            foreach (var o in items) l.Add(Convert.ToString(o));
            return l.ToArray();
        }

        private static string TextOf(string[] keys, List<object> opts)
        {
            if (opts == null) return "";
            var map = new Dictionary<string, string>();
            foreach (var o in opts)
            {
                var od = o as Dictionary<string, object>;
                if (od != null) map[Conv.Get<string>(od, "key", "")] = Conv.Get<string>(od, "text", "");
            }
            var parts = new List<string>();
            foreach (var k in keys) parts.Add(map.ContainsKey(k) ? map[k] : "");
            return string.Join(" | ", parts.ToArray());
        }

        // ==================== 三方校验 ====================

        private static void SessionVerifyApi(HttpListenerContext ctx)
        {
            int id = Qi(ctx, "sessionId");
            var result = VerifySession(id);
            Ok(ctx, result);
        }

        private static Dictionary<string, object> VerifySession(int id)
        {
            var students = Db.Query(@"SELECT st.Code,st.Name,ss.SnapAnswered,ss.SnapHash,
                (SELECT COUNT(1) FROM Answers a WHERE a.SessionId=ss.SessionId AND a.StudentId=ss.StudentId) DbAnswered
                FROM SessionStudents ss JOIN Students st ON st.Id=ss.StudentId WHERE ss.SessionId=@p0 ORDER BY st.Code", id);
            var archives = Db.Query("SELECT StudentId,AnsweredCount,Path FROM Archives WHERE SessionId=@p0", id);
            var arcMap = new Dictionary<int, Dictionary<string, object>>();
            foreach (var a in archives) arcMap[Db.Val<int>(a, "StudentId")] = a;

            var exceptions = new List<Dictionary<string, object>>();
            var details = new List<Dictionary<string, object>>();
            int okCount = 0;

            foreach (var s in students)
            {
                var code = Db.Val<string>(s, "Code");
                int dbCount = Db.Val<int>(s, "DbAnswered");
                var issues = new List<string>();

                var stu = Db.Query("SELECT Id FROM Students WHERE Code=@p0", code);
                int studentId = Db.Val<int>(stu[0], "Id");

                // 主库与归档
                var arc = arcMap.ContainsKey(studentId) ? arcMap[studentId] : null;
                var arcCount = arc == null ? -1 : Db.Val<int>(arc, "AnsweredCount");
                if (arcCount < 0) issues.Add("归档包缺失");
                else if (arcCount != dbCount) issues.Add("归档已答 " + arcCount + " 题，与主库 " + dbCount + " 题不一致");

                // 客户端快照
                object snapObj = s["SnapAnswered"];
                if (snapObj == null)
                {
                    if (Db.Val<bool>(s, "Submitted")) issues.Add("客户端未回传快照，无法比对");
                }
                else
                {
                    int clientCount = Convert.ToInt32(snapObj);
                    if (clientCount != dbCount) issues.Add("客户端已答 " + clientCount + " 题，与主库 " + dbCount + " 题不一致");
                    var clientHash = Db.Val<string>(s, "SnapHash");
                    var dbHash = ComputeDigest(id, studentId);
                    if (!string.IsNullOrEmpty(clientHash) && clientHash != dbHash) issues.Add("答案摘要不一致");
                }

                // 图片路径抽查
                var imgs = Db.Query("SELECT RelPath FROM Attachments WHERE SessionId=@p0 AND StudentId=@p1", id, studentId);
                foreach (var im in imgs)
                {
                    var rel = Db.Val<string>(im, "RelPath");
                    var full = Path.Combine(Cfg.DataRoot, rel.Replace('/', '\\'));
                    if (!File.Exists(full)) issues.Add("图片文件缺失: " + rel);
                }

                var d = new Dictionary<string, object>
                {
                    { "code", code }, { "name", Db.Val<string>(s, "Name") },
                    { "dbAnswered", dbCount }, { "archiveAnswered", arcCount },
                    { "clientAnswered", snapObj == null ? null : snapObj },
                    { "issues", issues }, { "pass", issues.Count == 0 }
                };
                details.Add(d);
                if (issues.Count == 0) okCount++;
                else exceptions.Add(d);
            }

            return new Dictionary<string, object>
            {
                { "total", details.Count }, { "pass", okCount }, { "exceptions", exceptions }, { "details", details }
            };
        }

        private static string ComputeDigest(int sessionId, int studentId)
        {
            var rows = Db.Query("SELECT QuestionId,ISNULL(AnswerText,'') AnswerText FROM Answers WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            var items = new List<KeyValuePair<int, string>>();
            foreach (var r in rows)
                items.Add(new KeyValuePair<int, string>(Db.Val<int>(r, "QuestionId"), Db.Val<string>(r, "AnswerText")));
            return AnswerDigest.Digest(items);
        }

        // ==================== 清除指令 ====================

        private static void SessionClear(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            var rows = Db.Query("SELECT Status FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) { Fail(ctx, "场次不存在"); return; }
            var st = Db.Val<string>(rows[0], "Status");
            if (st != "archived") { Fail(ctx, "归档未完成，禁止下发清除指令"); return; }

            var verify = VerifySession(id);
            var exceptions = verify["exceptions"] as List<Dictionary<string, object>>;
            if (exceptions != null && exceptions.Count > 0)
            {
                Fail(ctx, "三方校验存在 " + exceptions.Count + " 条异常，须先核查处理，禁止清除");
                return;
            }

            using (var c = Db.OpenMain())
            {
                Db.Exec(c, "DELETE FROM ClearTasks WHERE SessionId=@p0", id);
                Db.Exec(c, @"INSERT INTO ClearTasks(SessionId,StudentId,Status)
                    SELECT @p0, StudentId, 'pending' FROM SessionStudents WHERE SessionId=@p0", id);
                Db.Exec(c, "UPDATE Sessions SET ClearStatus='pending' WHERE Id=@p0", id);
                var token = Auth.Get(ctx);
                Db.Exec(c, "INSERT INTO OpLogs(Operator,Action,Detail) VALUES(@p0,@p1,@p2)",
                    token == null ? "teacher" : token.Name, "下发清除", "场次" + id + " 全部考生");
            }
            var count = Convert.ToInt32(Db.Query("SELECT COUNT(1) n FROM ClearTasks WHERE SessionId=@p0", id)[0]["n"]);
            Ok(ctx, new Dictionary<string, object> { { "tasks", count } });
        }

        private static void SessionClearStatus(HttpListenerContext ctx)
        {
            int id = Qi(ctx, "sessionId");
            var rows = Db.Query(@"SELECT ct.Status,COUNT(1) n FROM ClearTasks ct WHERE ct.SessionId=@p0 GROUP BY ct.Status", id);
            var failed = Db.Query(@"SELECT st.Code,st.Name,ct.Reason,CONVERT(NVARCHAR(20),ct.ReceiptAt,120) ReceiptAt
                FROM ClearTasks ct JOIN Students st ON st.Id=ct.StudentId WHERE ct.SessionId=@p0 AND ct.Status<>'done'", id);
            Ok(ctx, new Dictionary<string, object> { { "summary", rows }, { "failed", failed } });
        }

        // ==================== 文件访问（教师端） ====================

        private static void FileApi(HttpListenerContext ctx)
        {
            var rel = Qs(ctx, "path");
            if (string.IsNullOrEmpty(rel)) { Fail(ctx, "缺少 path"); return; }
            var full = Path.Combine(Cfg.DataRoot, rel.Replace('/', '\\'));
            if (!File.Exists(full)) { ctx.Response.StatusCode = 404; ctx.Response.Close(); return; }
            var ext = Path.GetExtension(full).ToLowerInvariant();
            ctx.Response.ContentType = ext == ".png" ? "image/png" : (ext == ".jpg" || ext == ".jpeg" ? "image/jpeg" : "application/octet-stream");
            var bytes = File.ReadAllBytes(full);
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }
    }
}
