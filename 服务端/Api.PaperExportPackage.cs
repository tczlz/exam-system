using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ExamSystem.Common;

namespace ExamSystem.Server
{
    public static partial class Api
    {
        // ==================== 资料包：全部学生答卷 + 空白卷 + 答案卷 ====================
        // 三套文档使用同一套抬头、题号、版式和打印样式；空白卷/答案卷不填学生和评卷人信息。

        private class PackagePaper
        {
            public Dictionary<string, object> Paper;
            public Dictionary<string, object> Session;
            public List<Dictionary<string, object>> Snaps;
            public List<ExportSection> Blocks;
            public decimal PaperMax;
            public string ExamDate;
            public string ReviewerText;
        }

        private class PackageItemMeta
        {
            public string QType;
            public List<Dictionary<string, object>> Options;
        }

        private static void PackageExport(HttpListenerContext ctx)
        {
            try
            {
                int paperId = Qi(ctx, "id");
                int sessionId = Qi(ctx, "sessionId");
                if (paperId <= 0 || sessionId <= 0)
                {
                    var cur = Db.Query(@"SELECT TOP 1 s.Id SessionId,s.PaperId FROM Sessions s
                        JOIN Papers p ON p.Id=s.PaperId ORDER BY s.Id");
                    if (cur.Count > 0)
                    {
                        sessionId = Db.Val<int>(cur[0], "SessionId");
                        paperId = Db.Val<int>(cur[0], "PaperId");
                    }
                }
                if (paperId <= 0 || sessionId <= 0) { ExportError(ctx, "尚未初始化试卷和考试"); return; }

                string exportBlock = ReviewExportBlockMessage(sessionId);
                if (exportBlock != null) { ExportError(ctx, exportBlock); return; }

                string format = (Qs(ctx, "format", "docx") ?? "docx").Trim().ToLowerInvariant();
                if (format == "word") format = "docx";
                if (format != "docx" && format != "pdf") format = "docx";

                string error;
                var pd = LoadPackagePaper(paperId, sessionId, out error);
                if (pd == null) { ExportError(ctx, error); return; }

                var students = Db.Query(@"SELECT st.Id,st.Code,st.Name,
                        COALESCE(cl.Name,st.ClassName) ClassName,ss.Submitted,ss.TotalScore
                    FROM SessionStudents ss
                    JOIN Students st ON st.Id=ss.StudentId
                    LEFT JOIN Classes cl ON cl.Id=st.ClassId
                    WHERE ss.SessionId=@p0 ORDER BY st.Code", sessionId);
                if (students.Count == 0) { ExportError(ctx, "本次考试暂无考生"); return; }

                var zipBytes = BuildPackageZip(pd, students, format, out error);
                if (zipBytes == null) { ExportError(ctx, error); return; }

                var zipName = SafeName(Db.Val<string>(pd.Paper, "Name")) + "_" +
                    (format == "pdf" ? "PDF" : "Word") + "_资料包_" +
                    DateTime.Now.ToString("yyyyMMdd") + ".zip";
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/zip";
                ctx.Response.Headers["Content-Disposition"] =
                    "attachment; filename=\"exam-package.zip\"; filename*=UTF-8''" + Uri.EscapeDataString(zipName);
                ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
                ctx.Response.ContentLength64 = zipBytes.Length;
                ctx.Response.OutputStream.Write(zipBytes, 0, zipBytes.Length);
                ctx.Response.Close();
            }
            catch (Exception ex)
            {
                ExportError(ctx, "资料包生成失败：" + ex.Message);
            }
        }

        private static PackagePaper LoadPackagePaper(int paperId, int sessionId, out string error)
        {
            error = null;
            var papers = Db.Query("SELECT Id,Name,TotalScore,Status,Reviewer FROM Papers WHERE Id=@p0", paperId);
            if (papers.Count == 0) { error = "试卷不存在"; return null; }
            var sessions = Db.Query(@"SELECT Id,PaperId,Name,Status,ReviewerText,ReviewerMediaId,
                    CONVERT(NVARCHAR(20),StartAt,120) StartAt,CONVERT(NVARCHAR(20),EndAt,120) EndAt
                FROM Sessions WHERE Id=@p0 AND PaperId=@p1", sessionId, paperId);
            if (sessions.Count == 0) { error = "该考试不属于这份试卷"; return null; }

            var snaps = Db.Query(@"SELECT QuestionId,Seq,QType,DisplayName,SectionName,Stem,OptionsJson,AnswerJson,Score
                FROM Snapshots WHERE SessionId=@p0 ORDER BY Seq", sessionId);
            if (snaps.Count == 0) { error = "本次考试还没有试卷快照，暂时无法导出"; return null; }

            var blocks = new List<ExportSection>();
            foreach (var sn in snaps)
            {
                string secName = Db.Val<string>(sn, "SectionName");
                if (ExamSystem.Common.TextCompat.IsBlank(secName)) secName = QTypeName(Db.Val<string>(sn, "QType")) + "（未命名）";
                var last = blocks.Count > 0 ? blocks[blocks.Count - 1] : null;
                if (last == null || !string.Equals(last.Name, secName, StringComparison.Ordinal))
                {
                    last = new ExportSection { Name = secName, QType = Db.Val<string>(sn, "QType") };
                    blocks.Add(last);
                }
                last.Items.Add(sn);
                last.MaxScore += Db.Val<decimal>(sn, "Score");
            }

            string reviewerText = Db.Val<string>(sessions[0], "ReviewerText");
            if (ExamSystem.Common.TextCompat.IsBlank(reviewerText)) reviewerText = "xxx";
            return new PackagePaper
            {
                Paper = papers[0],
                Session = sessions[0],
                Snaps = snaps,
                Blocks = blocks,
                PaperMax = Db.Val<decimal>(papers[0], "TotalScore"),
                ExamDate = ExamDateText(sessions[0]),
                ReviewerText = reviewerText
            };
        }

        private static byte[] BuildPackageZip(PackagePaper pd, List<Dictionary<string, object>> students, string format, out string error)
        {
            error = null;
            try
            {
                var data = BuildPackageData(pd, students, out error);
                if (data == null) return null;
                string json = Conv.ToJson(data);
                return ExportDotNet.BuildPackage(json, format, out error);
            }
            catch (Exception ex)
            {
                error = "生成资料包失败：" + ex.Message;
                return null;
            }
        }

        private static Dictionary<string, object> BuildPackageData(PackagePaper pd, List<Dictionary<string, object>> students, out string error)
        {
            error = null;
            var data = new Dictionary<string, object>();
            data["paperTitle"] = Db.Val<string>(pd.Paper, "Name") ?? "试卷";
            data["paperMax"] = pd.PaperMax;
            data["examDate"] = pd.ExamDate;
            data["reviewerText"] = pd.ReviewerText;
            data["reviewerImage"] = ReviewerImageBase64(pd.Session);

            var blocks = new List<Dictionary<string, object>>();
            var itemMeta = new Dictionary<int, PackageItemMeta>();
            int sectionNo = 0;
            foreach (var block in pd.Blocks)
            {
                sectionNo++;
                var bd = new Dictionary<string, object>();
                bd["name"] = SectionHeading(block.Name, sectionNo, block.QType);
                bd["qtype"] = block.QType;
                bd["max"] = block.MaxScore;
                var itemList = new List<Dictionary<string, object>>();
                int no = 0;
                foreach (var sn in block.Items)
                {
                    no++;
                    string qtype = (Db.Val<string>(sn, "QType") ?? "single").Trim().ToLowerInvariant();
                    var opts = OptionsOf(sn);
                    var item = new Dictionary<string, object>();
                    item["qid"] = Db.Val<int>(sn, "QuestionId");
                    item["no"] = no;
                    item["type"] = qtype;
                    item["score"] = Db.Val<decimal>(sn, "Score");
                    item["stem"] = RichParts(Db.Val<string>(sn, "Stem"));
                    item["options"] = OptionParts(opts);
                    item["std"] = StandardAnswerParts(qtype, Conv.Obj(Db.Val<string>(sn, "AnswerJson")), opts);
                    itemList.Add(item);
                    itemMeta[Db.Val<int>(sn, "QuestionId")] = new PackageItemMeta { QType = qtype, Options = opts };
                }
                bd["items"] = itemList;
                blocks.Add(bd);
            }
            data["blocks"] = blocks;

            // 批量读取本次考试全部作答、评分和附件，按考生分组，避免每个考生 3 次查询。
            int sessionId = Db.Val<int>(pd.Session, "Id");
            var answerRows = Db.Query("SELECT StudentId,QuestionId,AnswerJson FROM Answers WHERE SessionId=@p0", sessionId);
            var answersByStudent = new Dictionary<int, Dictionary<int, Dictionary<string, object>>>();
            foreach (var a in answerRows)
            {
                int sid = Db.Val<int>(a, "StudentId");
                if (!answersByStudent.ContainsKey(sid)) answersByStudent[sid] = new Dictionary<int, Dictionary<string, object>>();
                answersByStudent[sid][Db.Val<int>(a, "QuestionId")] = Conv.Obj(Db.Val<string>(a, "AnswerJson"));
            }

            var scoreRows = Db.Query("SELECT StudentId,QuestionId,Score FROM Scores WHERE SessionId=@p0", sessionId);
            var scoresByStudent = new Dictionary<int, Dictionary<int, decimal>>();
            foreach (var s in scoreRows)
            {
                int sid = Db.Val<int>(s, "StudentId");
                if (!scoresByStudent.ContainsKey(sid)) scoresByStudent[sid] = new Dictionary<int, decimal>();
                scoresByStudent[sid][Db.Val<int>(s, "QuestionId")] = Db.Val<decimal>(s, "Score");
            }

            var attachmentRows = Db.Query("SELECT StudentId,QuestionId,RelPath,Format FROM Attachments WHERE SessionId=@p0", sessionId);
            var attachmentsByStudent = new Dictionary<int, Dictionary<int, List<Dictionary<string, object>>>>();
            foreach (var a in attachmentRows)
            {
                int sid = Db.Val<int>(a, "StudentId");
                if (!attachmentsByStudent.ContainsKey(sid)) attachmentsByStudent[sid] = new Dictionary<int, List<Dictionary<string, object>>>();
                int qid = Db.Val<int>(a, "QuestionId");
                if (!attachmentsByStudent[sid].ContainsKey(qid)) attachmentsByStudent[sid][qid] = new List<Dictionary<string, object>>();
                attachmentsByStudent[sid][qid].Add(a);
            }

            var studentsOut = new List<Dictionary<string, object>>();
            foreach (var st in students)
            {
                int studentId = Db.Val<int>(st, "Id");
                decimal? totalScore = null;
                if (st["TotalScore"] != null && st["TotalScore"] != DBNull.Value)
                    totalScore = Convert.ToDecimal(st["TotalScore"]);
                bool submitted = st["Submitted"] != null && st["Submitted"] != DBNull.Value &&
                    Convert.ToInt32(st["Submitted"]) != 0;
                var studentAnswers = answersByStudent.ContainsKey(studentId) ? answersByStudent[studentId] : new Dictionary<int, Dictionary<string, object>>();
                var studentScores = scoresByStudent.ContainsKey(studentId) ? scoresByStudent[studentId] : new Dictionary<int, decimal>();
                var studentAttachments = attachmentsByStudent.ContainsKey(studentId) ? attachmentsByStudent[studentId] : new Dictionary<int, List<Dictionary<string, object>>>();
                var sm = new Dictionary<string, object>();
                sm["code"] = Db.Val<string>(st, "Code") ?? "";
                sm["name"] = Db.Val<string>(st, "Name") ?? "";
                sm["className"] = Db.Val<string>(st, "ClassName") ?? "";
                sm["submitted"] = submitted;

                decimal total = 0m;
                if (totalScore != null) total = totalScore.Value;
                else
                {
                    foreach (var block in pd.Blocks)
                        foreach (var sn in block.Items)
                        {
                            int qid = Db.Val<int>(sn, "QuestionId");
                            if (studentScores.ContainsKey(qid)) total += studentScores[qid];
                        }
                }
                sm["total"] = total;

                var answerMap = new Dictionary<string, object>();
                foreach (var block in pd.Blocks)
                    foreach (var sn in block.Items)
                    {
                        int qid = Db.Val<int>(sn, "QuestionId");
                        var meta = itemMeta[qid];
                        var ans = studentAnswers.ContainsKey(qid) ? studentAnswers[qid] : null;
                        var atts = studentAttachments.ContainsKey(qid) ? studentAttachments[qid] : new List<Dictionary<string, object>>();
                        var entry = new Dictionary<string, object>();
                        entry["parts"] = CandidateAnswerParts(meta.QType, ans, meta.Options, atts);
                        entry["got"] = studentScores.ContainsKey(qid) ? studentScores[qid] : 0m;
                        answerMap[qid.ToString()] = entry;
                    }
                sm["answers"] = answerMap;
                studentsOut.Add(sm);
            }
            data["students"] = studentsOut;
            return data;
        }

        private static string ReviewerImageBase64(Dictionary<string, object> session)
        {
            int mediaId = Db.Val<int>(session, "ReviewerMediaId");
            if (mediaId <= 0) return "";
            var rows = Db.Query("SELECT Bytes FROM Media WHERE Id=@p0", mediaId);
            if (rows.Count == 0) return "";
            var bytes = rows[0]["Bytes"] as byte[];
            return bytes == null || bytes.Length == 0 ? "" : Convert.ToBase64String(bytes);
        }

        private static List<Dictionary<string, object>> RichParts(string text)
        {
            var parts = new List<Dictionary<string, object>>();
            if (string.IsNullOrEmpty(text)) return parts;
            int last = 0;
            foreach (Match m in ExportImageTag.Matches(text))
            {
                if (m.Index > last) AddTextPart(parts, text.Substring(last, m.Index - last));
                int id = Convert.ToInt32(m.Groups[1].Value);
                var rows = Db.Query("SELECT Mime,Bytes FROM Media WHERE Id=@p0", id);
                if (rows.Count > 0 && rows[0]["Bytes"] is byte[])
                {
                    string mime = Db.Val<string>(rows[0], "Mime") ?? "image/png";
                    var ip = new Dictionary<string, object>();
                    ip["type"] = "image";
                    ip["mime"] = mime;
                    ip["data"] = Convert.ToBase64String((byte[])rows[0]["Bytes"]);
                    parts.Add(ip);
                }
                else parts.Add(MutedPart("[图片#" + id + "]"));
                last = m.Index + m.Length;
            }
            if (last < text.Length) AddTextPart(parts, text.Substring(last));
            return parts;
        }

        private static void AddTextPart(List<Dictionary<string, object>> parts, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            parts.Add(TextPart(text, false));
        }

        private static Dictionary<string, object> TextPart(string text, bool muted)
        {
            var p = new Dictionary<string, object>();
            p["type"] = "text";
            p["text"] = text ?? "";
            if (muted) p["muted"] = true;
            return p;
        }

        private static Dictionary<string, object> MutedPart(string text)
        {
            return TextPart(text, true);
        }

        private static List<Dictionary<string, object>> OptionParts(List<Dictionary<string, object>> opts)
        {
            var list = new List<Dictionary<string, object>>();
            foreach (var o in opts)
            {
                var item = new Dictionary<string, object>();
                item["key"] = Convert.ToString(o["key"]);
                item["text"] = RichParts(Convert.ToString(o["text"]));
                list.Add(item);
            }
            return list;
        }

        private static List<Dictionary<string, object>> CandidateAnswerParts(string qtype, Dictionary<string, object> ans,
            List<Dictionary<string, object>> opts, List<Dictionary<string, object>> atts)
        {
            if (ans == null || ans.Count == 0) return new List<Dictionary<string, object>> { MutedPart("（未作答）") };
            if (qtype == "single" || qtype == "multi")
            {
                var keys = KeysOf(ans);
                return keys.Count == 0
                    ? new List<Dictionary<string, object>> { MutedPart("（未作答）") }
                    : KeyParts(keys, opts);
            }
            if (qtype == "judge")
            {
                var keys = KeysOf(ans);
                return keys.Count == 0
                    ? new List<Dictionary<string, object>> { MutedPart("（未作答）") }
                    : new List<Dictionary<string, object>> { TextPart(JudgeText(keys), false) };
            }
            if (qtype == "fill")
            {
                var parts = BlanksParts(ans);
                return parts.Count == 0
                    ? new List<Dictionary<string, object>> { MutedPart("（未作答）") }
                    : parts;
            }
            var body = RichParts(Db.Val<string>(ans, "text"));
            AppendAnswerImageParts(body, ans, atts);
            if (body.Count == 0) body.Add(MutedPart("（未作答）"));
            return body;
        }

        private static List<Dictionary<string, object>> StandardAnswerParts(string qtype, Dictionary<string, object> ans,
            List<Dictionary<string, object>> opts)
        {
            if (ans == null) return new List<Dictionary<string, object>> { MutedPart("（未设置标准答案）") };
            if (qtype == "single" || qtype == "multi")
            {
                var keys = KeysOf(ans);
                return keys.Count == 0
                    ? new List<Dictionary<string, object>> { MutedPart("（未设置标准答案）") }
                    : KeyParts(keys, opts);
            }
            if (qtype == "judge")
            {
                var keys = KeysOf(ans);
                return keys.Count == 0
                    ? new List<Dictionary<string, object>> { MutedPart("（未设置标准答案）") }
                    : new List<Dictionary<string, object>> { TextPart(JudgeText(keys), false) };
            }
            if (qtype == "fill")
            {
                var parts = BlanksParts(ans);
                return parts.Count == 0
                    ? new List<Dictionary<string, object>> { MutedPart("（未设置标准答案）") }
                    : parts;
            }
            var reference = Db.Val<string>(ans, "reference");
            var rich = RichParts(reference);
            return rich.Count == 0
                ? new List<Dictionary<string, object>> { MutedPart("（未设置参考答案）") }
                : rich;
        }

        private static List<Dictionary<string, object>> KeyParts(List<string> keys, List<Dictionary<string, object>> opts)
        {
            var parts = new List<Dictionary<string, object>>();
            foreach (var k in keys)
            {
                if (parts.Count > 0) AddTextPart(parts, "　");
                AddTextPart(parts, k);
                string txt = "";
                foreach (var o in opts)
                    if (string.Equals(Convert.ToString(o["key"]), k, StringComparison.OrdinalIgnoreCase))
                    { txt = Convert.ToString(o["text"]); break; }
                if (!string.IsNullOrEmpty(txt))
                {
                    AddTextPart(parts, ". ");
                    var rich = RichParts(txt);
                    foreach (var r in rich) parts.Add(r);
                }
            }
            return parts;
        }

        private static List<Dictionary<string, object>> BlanksParts(Dictionary<string, object> ans)
        {
            var parts = new List<Dictionary<string, object>>();
            if (ans == null || !ans.ContainsKey("blanks") || ans["blanks"] == null) return parts;
            int no = 0;
            foreach (var b in Conv.Items(ans["blanks"]))
            {
                no++;
                var alts = new List<string>();
                foreach (var a in Conv.Items(b))
                {
                    var val = Convert.ToString(a);
                    if (!ExamSystem.Common.TextCompat.IsBlank(val)) alts.Add(val);
                }
                if (alts.Count > 0)
                    AddTextPart(parts, "第" + no + "空：" + string.Join(" / ", alts.ToArray()));
            }
            return parts;
        }

        /// <summary>
        /// 作答图片：新版客户端只把图片写进 Media 表（AnswerJson.images=[{id,name}]），
        /// 这里按 id 取原图放进该题的作答段落；Attachments 仅用于兼容旧数据。
        /// </summary>
        private static void AppendAnswerImageParts(List<Dictionary<string, object>> parts,
            Dictionary<string, object> ans, List<Dictionary<string, object>> atts)
        {
            int inlineCount = 0;
            if (ans != null && ans.ContainsKey("images"))
            {
                foreach (var o in Conv.Items(ans["images"]))
                {
                    var od = o as Dictionary<string, object>;
                    int id = od == null ? 0 : Conv.Get<int>(od, "id", 0);
                    if (id <= 0) continue;
                    var rows = Db.Query("SELECT Mime,Bytes FROM Media WHERE Id=@p0", id);
                    if (rows.Count == 0 || !(rows[0]["Bytes"] is byte[]))
                    {
                        parts.Add(MutedPart("[作答图片缺失]"));
                        continue;
                    }
                    var bytes = (byte[])rows[0]["Bytes"];
                    if (bytes.Length == 0) { parts.Add(MutedPart("[作答图片缺失]")); continue; }
                    if (bytes.Length > 10 * 1024 * 1024) { parts.Add(MutedPart("[作答图片过大]")); continue; }
                    var mime = Db.Val<string>(rows[0], "Mime");
                    if (ExamSystem.Common.TextCompat.IsBlank(mime)) mime = "image/png";
                    var ip = new Dictionary<string, object>();
                    ip["type"] = "image";
                    ip["mime"] = mime;
                    ip["data"] = Convert.ToBase64String(bytes);
                    parts.Add(ip);
                    inlineCount++;
                }
            }
            if (inlineCount == 0) AppendAttachmentParts(parts, atts);
        }

        private static void AppendAttachmentParts(List<Dictionary<string, object>> parts, List<Dictionary<string, object>> atts)
        {
            foreach (var a in atts)
            {
                var rel = Db.Val<string>(a, "RelPath");
                if (string.IsNullOrEmpty(rel)) continue;
                try
                {
                    var full = ExamSystem.Common.PathCompat.Combine(Cfg.DataRoot, rel.Replace('/', '\\'));
                    if (!File.Exists(full)) { parts.Add(MutedPart("[作答图片缺失]")); continue; }
                    var bytes = File.ReadAllBytes(full);
                    if (bytes.Length > 10 * 1024 * 1024) { parts.Add(MutedPart("[作答图片过大]")); continue; }
                    var ext = Path.GetExtension(full).ToLowerInvariant();
                    var mime = ext == ".png" ? "image/png" : ((ext == ".jpg" || ext == ".jpeg") ? "image/jpeg" : "image/png");
                    var ip = new Dictionary<string, object>();
                    ip["type"] = "image";
                    ip["mime"] = mime;
                    ip["data"] = Convert.ToBase64String(bytes);
                    parts.Add(ip);
                }
                catch { parts.Add(MutedPart("[作答图片读取失败]")); }
            }
        }

        private static void AddZipText(ZipArchive zip, string name, string html)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
            {
                writer.Write(html);
            }
        }

        private static string BuildStaticHtml(PackagePaper pd, bool answer)
        {
            var sb = new StringBuilder(32 * 1024);
            string title = Db.Val<string>(pd.Paper, "Name");
            AppendHtmlHead(sb, title + (answer ? " - 答案卷" : " - 空白卷"));
            sb.Append("<div class=\"paper\">");
            sb.Append("<h1>").Append(He(title)).Append("</h1>");
            sb.Append("<div class=\"meta\"><div class=\"meta-inner\">");
            sb.Append("<div class=\"meta-item\">考生姓名：<span class=\"fill name\"></span></div>");
            sb.Append("<div class=\"meta-item\">学号：<span class=\"fill code\"></span></div>");
            sb.Append("<div class=\"meta-item\">班级：<span class=\"fill class\"></span></div>");
            sb.Append("<div class=\"meta-item\">考试时间：").Append(He(pd.ExamDate)).Append("</div>");
            sb.Append("<div></div>");
            sb.Append("<div class=\"meta-item\">试卷满分：").Append(ScoreText(pd.PaperMax)).Append(" 分</div>");
            sb.Append("<div class=\"total\">试卷总得分：<b class=\"blank-score\">&nbsp;</b></div>");
            sb.Append("<div></div>");
            sb.Append("<div class=\"meta-item\">评卷人：<span class=\"fill reviewer\"></span></div>");
            sb.Append("</div></div>");

            int sectionNo = 0;
            foreach (var block in pd.Blocks)
            {
                sectionNo++;
                sb.Append("<div class=\"section\"><h2>").Append(He(SectionHeading(block.Name, sectionNo, block.QType)));
                sb.Append("<span class=\"sec-score\">本大题得分：<span class=\"blank-score small\">&nbsp;</span> / ")
                    .Append(ScoreText(block.MaxScore)).Append("</span></h2>");

                int no = 0;
                foreach (var sn in block.Items)
                {
                    no++;
                    string qtype = (Db.Val<string>(sn, "QType") ?? "single").Trim().ToLowerInvariant();
                    decimal full = Db.Val<decimal>(sn, "Score");
                    var opts = OptionsOf(sn);
                    sb.Append("<div class=\"q\"><div class=\"stem\">").Append(no).Append(". ").Append(RichText(Db.Val<string>(sn, "Stem")));
                    sb.Append(" <span class=\"score\">（").Append(ScoreText(full)).Append(" 分）</span></div>");
                    AppendOptions(sb, qtype, opts);

                    if (answer)
                    {
                        sb.Append("<div class=\"std\"><b>答案：</b>")
                            .Append(StandardAnswerText(qtype, Conv.Obj(Db.Val<string>(sn, "AnswerJson")), opts))
                            .Append("</div>");
                    }
                    else
                    {
                        sb.Append("<div class=\"write\"><b>作答：</b>");
                        int lines = (qtype == "term" || qtype == "short" || qtype == "essay" || qtype == "solution" || qtype == "calc")
                            ? 4 : (qtype == "fill" ? 2 : 1);
                        for (int i = 0; i < lines; i++) sb.Append("<span class=\"write-line\"></span>");
                        sb.Append("</div>");
                    }
                    sb.Append("<div class=\"qscore\">小题得分：<span class=\"blank-score small\">&nbsp;</span> / ")
                        .Append(ScoreText(full)).Append(" 分</div>");
                    sb.Append("</div>");
                }
                sb.Append("</div>");
            }
            sb.Append("<div class=\"foot\">试卷总得分：<span class=\"blank-score\">&nbsp;</span></div>");
            sb.Append("</div></body></html>");
            return sb.ToString();
        }

        private static void AppendOptions(StringBuilder sb, string qtype, List<Dictionary<string, object>> opts)
        {
            if (qtype == "judge")
            {
                sb.Append("<div class=\"opts\"><span class=\"opt\">A. 正确</span><span class=\"opt\">B. 错误</span></div>");
                return;
            }
            if ((qtype == "single" || qtype == "multi") && opts.Count > 0)
            {
                sb.Append("<div class=\"opts\">");
                foreach (var o in opts)
                {
                    string key = Convert.ToString(o["key"]);
                    string txt = Convert.ToString(o["text"]);
                    string cls = (txt != null && txt.Length > 28) ? "opt full" : "opt";
                    sb.Append("<span class=\"").Append(cls).Append("\">").Append(He(key)).Append(". ")
                        .Append(RichText(txt)).Append("</span>");
                }
                sb.Append("</div>");
            }
        }

        private static void AppendHtmlHead(StringBuilder sb, string docTitle)
        {
            sb.Append("<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
            sb.Append("<title>").Append(He(docTitle)).Append("</title>");
            sb.Append("<style>");
            AppendPackageCss(sb);
            sb.Append("</style></head><body>");
            sb.Append("<div class=\"toolbar\"><button onclick=\"window.print()\">打印 / 保存为 PDF</button></div>");
        }

        private static void AppendPackageCss(StringBuilder sb)
        {
            sb.Append("@page{size:A4;margin:16mm 17mm 15mm 17mm;}");
            sb.Append("*{box-sizing:border-box;}body{margin:0;background:#f2f4f7;color:#111;font-family:\"宋体\",\"SimSun\",serif;font-size:10.5pt;line-height:1.65;}");
            sb.Append(".toolbar{position:sticky;top:0;z-index:9;background:#fff;border-bottom:1px solid #ddd;padding:10px 16px;text-align:right;font-family:\"Microsoft YaHei\",sans-serif;}");
            sb.Append(".toolbar button{background:#2563eb;color:#fff;border:0;border-radius:6px;padding:8px 16px;font-size:13px;cursor:pointer;}");
            sb.Append(".paper{background:#fff;width:auto;max-width:210mm;min-height:297mm;margin:18px auto;padding:16mm 17mm 15mm;box-shadow:0 4px 24px rgba(0,0,0,.08);}");
            sb.Append(".paper h1{font-size:17pt;text-align:center;font-weight:700;margin:0 0 6mm;letter-spacing:.5px;}");
            sb.Append(".meta{border:1px solid #333;padding:4.5mm 5mm 3mm;margin-bottom:3mm;font-size:10pt;line-height:1.4;text-align:center;}");
            sb.Append(".meta-inner{display:inline-grid;grid-template-columns:max-content max-content max-content;column-gap:7mm;grid-template-rows:repeat(3,8mm);align-items:center;justify-items:start;text-align:left;}");
            sb.Append(".meta-item{white-space:nowrap;text-align:left;}");
            sb.Append(".total{font-size:10pt;line-height:1.4;text-align:left;color:#111;}");
            sb.Append(".total b{font-size:16pt;color:#c00000;font-weight:700;margin-left:1mm;}");
            sb.Append(".reviewer-img{max-height:7mm;max-width:42mm;vertical-align:middle;object-fit:contain;}");
            sb.Append(".section{margin-top:4mm;}");
            sb.Append(".section h2{font-size:12pt;margin:0 0 2mm;font-weight:700;border-bottom:1px solid #ddd;padding-bottom:1mm;}");
            sb.Append(".sec-score{float:right;font-size:10pt;font-weight:400;color:#0b5cad;}");
            sb.Append(".q{margin:0 0 3.2mm;page-break-inside:avoid;}");
            sb.Append(".q .stem{text-align:justify;}");
            sb.Append(".q .stem img{display:block;max-width:165mm;max-height:100mm;margin:2mm 0;}");
            sb.Append(".score{font-weight:400;color:#555;font-size:9.5pt;}");
            sb.Append(".opts{display:flex;flex-wrap:wrap;margin:.5mm 0 0;padding-left:2em;}");
            sb.Append(".opt{width:50%;padding-right:4mm;text-align:left;}.opt.full{width:100%;}");
            sb.Append(".answer{margin:1mm 0 0;padding:1.2mm 2mm;border-left:3px solid #93c5fd;background:#f8fbff;}");
            sb.Append(".std{margin:.8mm 0 0;padding:1.2mm 2mm;border-left:3px solid #86efac;background:#f7fff9;}");
            sb.Append(".answer b,.std b,.write b{font-weight:700;}.answer .no{color:#999;}");
            sb.Append(".qscore{margin:.8mm 0 0;text-align:right;font-size:10pt;color:#333;}");
            sb.Append(".qscore b{color:#0b5cad;font-size:11pt;}");
            sb.Append(".foot{margin-top:6mm;border-top:1px solid #333;padding-top:2mm;text-align:right;font-size:10pt;}");
            sb.Append(".foot b{font-size:16pt;color:#c00000;}");
            sb.Append(".meta .fill{display:inline-block;min-width:22mm;border-bottom:1px solid #555;height:4mm;vertical-align:baseline;}");
            sb.Append(".meta .fill.name{min-width:28mm;}.meta .fill.code{min-width:24mm;}.meta .fill.class{min-width:32mm;}.meta .fill.reviewer{min-width:32mm;}");
            sb.Append(".blank-score{color:#c00000;font-size:16pt;font-weight:700;}.blank-score.small{color:#555;font-size:11pt;font-weight:400;}");
            sb.Append(".write{margin:1mm 0 0;padding:1.2mm 2mm;border-left:3px solid #cbd5e1;background:#fafafa;}");
            sb.Append(".write-line{display:block;border-bottom:1px dashed #aab4c3;height:8mm;}");
            sb.Append("@media print{.toolbar{display:none!important;}body{background:#fff;}.paper{box-shadow:none;margin:0;width:auto;min-height:0;padding:0;}.meta{page-break-after:avoid;}}");
        }

        private static string SafeName(string s)
        {
            var name = (s ?? "").Trim();
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Replace('/', '_').Replace('\\', '_').Trim(' ', '.');
            return string.IsNullOrEmpty(name) ? "未命名" : name;
        }
    }
}
