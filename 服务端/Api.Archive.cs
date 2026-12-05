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

        internal const string ArchivePhaseSubmit = "交卷归档";
        internal const string ArchivePhaseExam = "考试归档";
        internal const string ArchivePhaseReview = "阅卷归档";
        private static readonly object ArchiveGate = new object();

        /// <summary>兼容旧手动接口：现在只允许对已收卷且尚未完成考试归档的考试补做一次自动归档。</summary>
        private static void SessionArchiveApi(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "sessionId", 0);
            var rows = Db.Query("SELECT Id,Status,ExamArchiveAt FROM Sessions WHERE Id=@p0", id);
            if (rows.Count == 0) { Fail(ctx, "考试不存在"); return; }
            var st = Db.Val<string>(rows[0], "Status");
            if (st == "running" || st == "paused") { Fail(ctx, "考试尚未结束，不能保存考试数据"); return; }
            if (st == "prep" || st == "scheduled") { Fail(ctx, "考试状态不允许保存考试数据（" + st + "）"); return; }
            var result = ArchiveExamPhase(id, "手动补归档");
            if (Convert.ToBoolean(result["ok"]) != true)
            {
                Fail(ctx, Convert.ToString(result["msg"]));
                return;
            }
            Ok(ctx, result);
        }

        /// <summary>单个考生交卷后立即归档当前阶段。归档成功后才允许清除该生本地缓存。</summary>
        internal static Dictionary<string, object> ArchiveStudentPhase(int sessionId, int studentId, string phase)
        {
            try { return BuildArchive(sessionId, studentId, phase); }
            catch (Exception ex)
            {
                Db.Log("逐生归档失败 考试" + sessionId + " 考生" + studentId + " 阶段" + phase + "：" + ex.Message);
                return new Dictionary<string, object> { { "ok", false }, { "msg", ex.Message } };
            }
        }

        /// <summary>全部考生完成后自动归档考试阶段，并生成独立备份。</summary>
        internal static Dictionary<string, object> ArchiveExamPhase(int sessionId, string trigger)
        {
            lock (ArchiveGate)
            {
                var sess = Db.Query("SELECT Id,Status,ExamArchiveAt,Name FROM Sessions WHERE Id=@p0", sessionId);
                if (sess.Count == 0) return new Dictionary<string, object> { { "ok", false }, { "msg", "考试不存在" } };
                if (Db.Val<string>(sess[0], "ExamArchiveAt") != null)
                    return new Dictionary<string, object> { { "ok", true }, { "skipped", true }, { "msg", "考试数据已保存" } };

                int okCount = 0, failed = 0;
                foreach (var ss in Db.Query("SELECT StudentId FROM SessionStudents WHERE SessionId=@p0", sessionId))
                {
                    var r = ArchiveStudentPhase(sessionId, Db.Val<int>(ss, "StudentId"), ArchivePhaseExam);
                    if (Convert.ToBoolean(r["ok"])) okCount++; else failed++;
                }

                if (failed > 0)
                {
                    Db.Log("考试 " + sessionId + " 考试归档失败 " + failed + " 人，暂不标记考试归档完成");
                    return new Dictionary<string, object>
                    {
                        { "ok", false },
                        { "archived", okCount },
                        { "failed", failed },
                        { "msg", "有 " + failed + " 人数据保存失败，请检查日志" }
                    };
                }

                var tag = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var subDir = "S" + sessionId.ToString("D3") + "_考试归档_" + tag;
                var dir = ExamSystem.Common.PathCompat.Combine(Cfg.BackupRoot, subDir);
                using (var c = Db.OpenMain())
                    Db.Exec(c, "UPDATE Sessions SET Status='archived',ExamArchiveAt=GETDATE(),ExamArchiveDir=@p0 WHERE Id=@p1", dir, sessionId);

                var dbBak = BackupSvc.CreateSessionBundle(sessionId, ArchivePhaseExam, subDir, tag);
                var message = "考试完成，数据保存成功。";
                InsertSessionNotice(sessionId, "考试完成", message);
                Db.Log("考试 " + sessionId + " 自动考试归档完成（" + trigger + "），考生 " + okCount + " 人，失败 " + failed + " 人，备份 " + (string.IsNullOrEmpty(dbBak) ? "失败" : dbBak));

                return new Dictionary<string, object>
                {
                    { "ok", failed == 0 },
                    { "archived", okCount },
                    { "failed", failed },
                    { "archiveDir", dir },
                    { "dbBackup", dbBak },
                    { "msg", failed == 0 ? message : "有 " + failed + " 人数据保存失败，请检查日志" }
                };
            }
        }

        /// <summary>
        /// 已归档考试的补检：所有交卷或缺考考生的评阅都完成后，自动做阅卷归档。
        /// 用于兼容旧版本已收卷、已评阅但尚未走过新版自动归档的考试。
        /// </summary>
        internal static void TryAutoReviewArchive(int sessionId)
        {
            var sess = Db.Query("SELECT Status,ExamArchiveAt,ReviewArchiveAt FROM Sessions WHERE Id=@p0", sessionId);
            if (sess.Count == 0) return;
            if (Db.Val<string>(sess[0], "ExamArchiveAt") == null || Db.Val<string>(sess[0], "ReviewArchiveAt") != null) return;
            int submitted, reviewed;
            if (!ReviewExportReady(sessionId, out submitted, out reviewed)) return;
            ArchiveReviewPhase(sessionId, "全员评阅完成自动补归档");
        }

        /// <summary>全部已交卷考生评阅完成后自动归档阅卷阶段，独立存放且不再允许改分。</summary>
        internal static Dictionary<string, object> ArchiveReviewPhase(int sessionId, string trigger)
        {
            lock (ArchiveGate)
            {
                var sess = Db.Query("SELECT Id,ExamArchiveAt,ReviewArchiveAt FROM Sessions WHERE Id=@p0", sessionId);
                if (sess.Count == 0) return new Dictionary<string, object> { { "ok", false }, { "msg", "考试不存在" } };
                if (Db.Val<string>(sess[0], "ExamArchiveAt") == null)
                    return new Dictionary<string, object> { { "ok", false }, { "msg", "考试数据尚未保存完成" } };
                if (Db.Val<string>(sess[0], "ReviewArchiveAt") != null)
                    return new Dictionary<string, object> { { "ok", true }, { "skipped", true }, { "msg", "评阅数据已保存" } };

                int submitted, reviewed;
                if (!ReviewExportReady(sessionId, out submitted, out reviewed))
                    return new Dictionary<string, object> { { "ok", false }, { "msg", "还有答卷未完成评阅" } };

                int okCount = 0, failed = 0;
                foreach (var ss in Db.Query("SELECT StudentId FROM SessionStudents WHERE SessionId=@p0", sessionId))
                {
                    var r = ArchiveStudentPhase(sessionId, Db.Val<int>(ss, "StudentId"), ArchivePhaseReview);
                    if (Convert.ToBoolean(r["ok"])) okCount++; else failed++;
                }

                if (failed > 0)
                {
                    Db.Log("考试 " + sessionId + " 阅卷归档失败 " + failed + " 人，暂不标记阅卷归档完成");
                    return new Dictionary<string, object>
                    {
                        { "ok", false },
                        { "archived", okCount },
                        { "failed", failed },
                        { "msg", "有 " + failed + " 人数据保存失败，请检查日志" }
                    };
                }

                var tag = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var subDir = "S" + sessionId.ToString("D3") + "_阅卷归档_" + tag;
                var dir = ExamSystem.Common.PathCompat.Combine(Cfg.BackupRoot, subDir);
                using (var c = Db.OpenMain())
                    Db.Exec(c, "UPDATE Sessions SET ReviewArchiveAt=GETDATE(),ReviewArchiveDir=@p0 WHERE Id=@p1", dir, sessionId);

                var dbBak = BackupSvc.CreateSessionBundle(sessionId, ArchivePhaseReview, subDir, tag);
                var message = "阅卷全部完成，数据保存成功。";
                InsertSessionNotice(sessionId, "阅卷完成", message);
                Db.Log("考试 " + sessionId + " 自动阅卷归档完成（" + trigger + "），考生 " + okCount + " 人，失败 " + failed + " 人，备份 " + (string.IsNullOrEmpty(dbBak) ? "失败" : dbBak));

                return new Dictionary<string, object>
                {
                    { "ok", failed == 0 },
                    { "archived", okCount },
                    { "failed", failed },
                    { "archiveDir", dir },
                    { "dbBackup", dbBak },
                    { "msg", failed == 0 ? message : "有 " + failed + " 人数据保存失败，请检查日志" }
                };
            }
        }

        internal static void InsertSessionNotice(int sessionId, string kind, string message)
        {
            Db.ExecBoth("INSERT INTO SessionNotices(SessionId,Kind,Message) VALUES(@p0,@p1,@p2)", sessionId, kind, message);
        }

        /// <summary>
        /// 考试收尾自动判定：考试开始 30 分钟后仍未登录的考生记缺考；
        /// 所有考生都已交卷或缺考时，自动结束并归档考试数据。
        /// </summary>
        internal static void TryAutoCompleteExam(int sessionId)
        {
            var sess = Db.Query("SELECT Id,Status,StartAt,ExamArchiveAt FROM Sessions WHERE Id=@p0", sessionId);
            if (sess.Count == 0) return;
            var st = Db.Val<string>(sess[0], "Status");
            if (st != "running" && st != "paused" && st != "finished") return;
            if (Db.Val<string>(sess[0], "ExamArchiveAt") != null) return;

            MarkAbsentees(sessionId);
            var unresolved = Db.Query("SELECT COUNT(1) n FROM SessionStudents WHERE SessionId=@p0 AND COALESCE(Submitted,0)=0 AND COALESCE(Absent,0)=0", sessionId);
            if (Convert.ToInt32(unresolved[0]["n"]) > 0) return;

            if (st != "finished")
                using (var c = Db.OpenMain())
                    Db.Exec(c, "UPDATE Sessions SET Status='finished',EndAt=GETDATE(),PausedAt=NULL,PausedRemainingSec=NULL WHERE Id=@p0", sessionId);

            CleanupLoginShots(sessionId);
            ArchiveExamPhase(sessionId, "全员完成自动触发");
        }

        /// <summary>开始 30 分钟后仍从未登录的考生，标记缺考并禁止再登录。</summary>
        internal static void MarkAbsentees(int sessionId)
        {
            var sess = Db.Query("SELECT StartAt FROM Sessions WHERE Id=@p0", sessionId);
            if (sess.Count == 0) return;
            var startText = Db.Val<string>(sess[0], "StartAt");
            if (string.IsNullOrEmpty(startText)) return;
            DateTime start;
            if (!DateTime.TryParse(startText, out start)) return;
            if (DateTime.Now < start.AddMinutes(30)) return;

            var absent = Db.Query(@"SELECT StudentId FROM SessionStudents
                WHERE SessionId=@p0 AND COALESCE(Submitted,0)=0 AND COALESCE(Absent,0)=0
                  AND LastSeen IS NULL", sessionId);
            foreach (var a in absent)
            {
                int studentId = Db.Val<int>(a, "StudentId");
                using (var c = Db.OpenMain())
                    Db.Exec(c, @"UPDATE SessionStudents SET Absent=1,AbsentAt=GETDATE(),Submitted=1,SubmitAt=GETDATE(),
                        TotalScore=0,Reviewed=1,ReviewAt=GETDATE(),SnapAnswered=0,SnapHash=NULL,Status='absent'
                        WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
                Db.Log("考试 " + sessionId + " 考生 " + studentId + " 开始30分钟未登录，标记缺考");
            }
        }

        private static Dictionary<string, object> BuildArchive(int sessionId, int studentId, string phase)
        {
            var stu = Db.Query(@"SELECT st.Code,st.Name,COALESCE(cl.Name,st.ClassName) ClassName
                FROM Students st LEFT JOIN Classes cl ON cl.Id=st.ClassId WHERE st.Id=@p0", studentId);
            if (stu.Count == 0) return new Dictionary<string, object> { { "ok", false }, { "msg", "考生不存在" } };
            var code = Db.Val<string>(stu[0], "Code");
            var name = Db.Val<string>(stu[0], "Name");
            var cls = Db.Val<string>(stu[0], "ClassName");
            var sess = Db.Query("SELECT Name,ArchiveRun FROM Sessions WHERE Id=@p0", sessionId);
            var sessionName = sess.Count > 0 ? Db.Val<string>(sess[0], "Name") : "考试" + sessionId;
            var run = sess.Count > 0 ? Db.Val<string>(sess[0], "ArchiveRun") : null;
            if (string.IsNullOrEmpty(run))
            {
                run = "legacy_" + DateTime.Now.ToString("yyyyMMdd_HHmmssfff");
                Db.ExecBoth("UPDATE Sessions SET ArchiveRun=@p0 WHERE Id=@p1", run, sessionId);
            }
            var state = Db.Query("SELECT COALESCE(Absent,0) Absent,COALESCE(TotalScore,0) TotalScore FROM SessionStudents WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            bool isAbsent = state.Count > 0 && Db.Val<int>(state[0], "Absent") != 0;

            var snaps = Db.Query("SELECT QuestionId,Seq,QType,DisplayName,Stem,OptionsJson,AnswerJson,Score FROM Snapshots WHERE SessionId=@p0 ORDER BY Seq", sessionId);
            var answers = Db.Query("SELECT QuestionId,AnswerJson,AnswerText,ClientTs FROM Answers WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            var ansMap = new Dictionary<int, Dictionary<string, object>>();
            foreach (var a in answers) ansMap[Db.Val<int>(a, "QuestionId")] = a;
            var scores = Db.Query("SELECT QuestionId,Score FROM Scores WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            var scoreMap = new Dictionary<int, decimal>();
            foreach (var s in scores) scoreMap[Db.Val<int>(s, "QuestionId")] = Db.Val<decimal>(s, "Score");

            var dir = ExamSystem.Common.PathCompat.Combine(Cfg.DataRoot, "答案归档", FileStore.SessionTag(sessionId), phase, run, code);
            Directory.CreateDirectory(dir);

            var sbAnswer = new StringBuilder();
            sbAnswer.AppendLine("考生编号: " + code);
            sbAnswer.AppendLine("姓名: " + name);
            sbAnswer.AppendLine("班级: " + cls);
            sbAnswer.AppendLine("考试: " + FileStore.SessionTag(sessionId) + " " + sessionName);
            sbAnswer.AppendLine("归档阶段: " + phase);
            sbAnswer.AppendLine("缺考: " + (isAbsent ? "是" : "否"));
            sbAnswer.AppendLine("归档时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sbAnswer.AppendLine("=" + new string('=', 70));

            var sbSnap = new StringBuilder();
            sbSnap.AppendLine("题目快照（下发瞬间固化，不随题库修改变化）");
            sbSnap.AppendLine("考试: " + sessionName);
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
                var optObj = Conv.Obj(Db.Val<string>(sn, "OptionsJson"));
                var opts = Conv.Items(optObj.ContainsKey("list") ? optObj["list"] : null);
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

            var answerBytes = Encoding.UTF8.GetBytes(sbAnswer.ToString());
            var snapBytes = Encoding.UTF8.GetBytes(sbSnap.ToString());
            var timelineBytes = Encoding.UTF8.GetBytes(sbTimeline.ToString());

            var sha1 = ArchiveStorage.Sha256Hex(answerBytes);
            var sha2 = ArchiveStorage.Sha256Hex(snapBytes);
            var sha3 = ArchiveStorage.Sha256Hex(timelineBytes);
            var digest = sha1 + sha2 + sha3;
            var summaryText =
                "归档阶段: " + phase + Environment.NewLine +
                "缺考: " + (isAbsent ? "是" : "否") + Environment.NewLine +
                "已答题量: " + answered + Environment.NewLine +
                "答卷.txt  SHA256: " + sha1 + Environment.NewLine +
                "题目快照.txt  SHA256: " + sha2 + Environment.NewLine +
                "作答时间线.txt  SHA256: " + sha3 + Environment.NewLine +
                "生成时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine;
            var summaryBytes = Encoding.UTF8.GetBytes(summaryText);

            // 压缩包本身和包内条目都只用数字命名，使用统一口令加密存储。
            ArchiveStorage.WritePackage(dir, new List<ArchiveBlob>
            {
                new ArchiveBlob("1", answerBytes),
                new ArchiveBlob("2", snapBytes),
                new ArchiveBlob("3", timelineBytes),
                new ArchiveBlob("4", summaryBytes)
            });

            // 清理旧版遗留的中英文散落文件，避免归档目录继续保留明文数据。
            foreach (var oldName in new[] { "答卷.txt", "题目快照.txt", "作答时间线.txt", "归档摘要.txt" })
            {
                var oldFile = ExamSystem.Common.PathCompat.Combine(dir, oldName);
                try
                {
                    if (File.Exists(oldFile))
                    {
                        File.SetAttributes(oldFile, FileAttributes.Normal);
                        File.Delete(oldFile);
                    }
                }
                catch { }
            }

            var sha = AnswerDigest.Sha256(digest);
            Db.ExecBoth(@"INSERT INTO Archives(SessionId,StudentId,Path,Sha256,AnsweredCount) VALUES(@p0,@p1,@p2,@p3,@p4)
                ON CONFLICT(SessionId,StudentId) DO UPDATE SET
                    Path=excluded.Path, Sha256=excluded.Sha256, AnsweredCount=excluded.AnsweredCount,
                    CreatedAt=datetime('now','localtime')",
                sessionId, studentId, dir, sha, answered);
            Db.ExecBoth(@"INSERT INTO SessionArchives(SessionId,StudentId,Phase,Path,Sha256,AnsweredCount)
                VALUES(@p0,@p1,@p2,@p3,@p4,@p5)", sessionId, studentId, phase, dir, sha, answered);
            Db.ExecBoth("UPDATE SessionStudents SET ArchiveAt=GETDATE(),ArchivePhase=@p0 WHERE SessionId=@p1 AND StudentId=@p2",
                phase, sessionId, studentId);

            return new Dictionary<string, object>
            {
                { "ok", true }, { "path", dir }, { "sha256", sha }, { "answered", answered }, { "phase", phase }
            };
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
                foreach (var k in keys) if (!ExamSystem.Common.TextCompat.IsBlank(Convert.ToString(k))) return true;
            var blanks = ans.ContainsKey("blanks") ? ans["blanks"] as System.Collections.IList : null;
            if (blanks != null)
                foreach (var b in blanks) if (!ExamSystem.Common.TextCompat.IsBlank(Convert.ToString(b))) return true;
            var text = Conv.Get<string>(ans, "text", "");
            if (!ExamSystem.Common.TextCompat.IsBlank(text)) return true;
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
            var students = Db.Query(@"SELECT st.Code,st.Name,ss.SnapAnswered,ss.SnapHash,COALESCE(ss.Absent,0) Absent,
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
                if (arcCount < 0) issues.Add("数据包缺失");
                else if (arcCount != dbCount) issues.Add("保存数据已答 " + arcCount + " 题，与主库 " + dbCount + " 题不一致");

                // 客户端快照（缺考考生没有客户端连接，不要求快照）
                object snapObj = s["SnapAnswered"];
                bool isAbsent = Db.Val<int>(s, "Absent") != 0;
                if (isAbsent)
                {
                    // 缺考按 0 题归档，主库与归档的一致性在上方已校验。
                }
                else if (snapObj == null)
                {
                    if (Db.Val<bool>(s, "Submitted")) issues.Add("考试端未回传快照，无法比对");
                }
                else
                {
                    int clientCount = Convert.ToInt32(snapObj);
                    if (clientCount != dbCount) issues.Add("考试端已答 " + clientCount + " 题，与主库 " + dbCount + " 题不一致");
                    var clientHash = Db.Val<string>(s, "SnapHash");
                    var dbHash = ComputeDigest(id, studentId);
                    if (!string.IsNullOrEmpty(clientHash) && clientHash != dbHash) issues.Add("答案摘要不一致");
                }

                // 图片路径抽查
                var imgs = Db.Query("SELECT RelPath FROM Attachments WHERE SessionId=@p0 AND StudentId=@p1", id, studentId);
                foreach (var im in imgs)
                {
                    var rel = Db.Val<string>(im, "RelPath");
                    var full = ExamSystem.Common.PathCompat.Combine(Cfg.DataRoot, rel.Replace('/', '\\'));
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
            if (rows.Count == 0) { Fail(ctx, "考试不存在"); return; }
            var st = Db.Val<string>(rows[0], "Status");
            if (st != "archived") { Fail(ctx, "考试数据尚未保存完成，禁止下发清除指令"); return; }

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
                    SELECT @p0, StudentId, 'pending' FROM SessionStudents WHERE SessionId=@p0 AND COALESCE(Absent,0)=0", id);
                Db.Exec(c, "UPDATE Sessions SET ClearStatus='pending' WHERE Id=@p0", id);
                var token = Auth.Get(ctx);
                Db.Exec(c, "INSERT INTO OpLogs(Operator,Action,Detail) VALUES(@p0,@p1,@p2)",
                    token == null ? "teacher" : token.Name, "下发清除", "考试" + id + " 全部考生");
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
            var full = ExamSystem.Common.PathCompat.Combine(Cfg.DataRoot, rel.Replace('/', '\\'));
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


