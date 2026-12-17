using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ExamSystem.Common;

namespace ExamSystem.Server
{
    public static partial class Api
    {
        // ==================== 考生答卷打印 / 导出 ====================
        // 固定读取开考快照中的题干、选项和标准答案，再叠加该考生的作答与评分，
        // 因而同一考试导出的版式、题序、选项顺序完全固定；不输出注意事项和解析。

        private static readonly Regex ExportImageTag = new Regex(@"\[\[img:(\d+)\]\]", RegexOptions.IgnoreCase);
        private static readonly string[] CnSectionNumbers = { "一", "二", "三", "四", "五", "六", "七", "八", "九", "十", "十一", "十二", "十三", "十四", "十五" };

        private class ExportSection
        {
            public string Name;
            public string QType;
            public List<Dictionary<string, object>> Items = new List<Dictionary<string, object>>();
            public decimal Score;
            public decimal MaxScore;
        }

        private static void PaperExport(HttpListenerContext ctx)
        {
            int paperId = Qi(ctx, "id");
            int sessionId = Qi(ctx, "sessionId");
            string code = Qs(ctx, "code").Trim();
            if (paperId <= 0 || sessionId <= 0 || code.Length == 0)
            {
                ExportError(ctx, "请先选择考试和考生，再导出答卷");
                return;
            }

            var papers = Db.Query("SELECT Id,Name,TotalScore,Status,Reviewer FROM Papers WHERE Id=@p0", paperId);
            if (papers.Count == 0) { ExportError(ctx, "试卷不存在"); return; }
            var sessions = Db.Query("SELECT Id,PaperId,Name,Status,ReviewerText,ReviewerMediaId,CONVERT(NVARCHAR(20),StartAt,120) StartAt,CONVERT(NVARCHAR(20),EndAt,120) EndAt FROM Sessions WHERE Id=@p0 AND PaperId=@p1", sessionId, paperId);
            if (sessions.Count == 0) { ExportError(ctx, "该考试不属于这份试卷"); return; }

            string exportBlock = ReviewExportBlockMessage(sessionId);
            if (exportBlock != null) { ExportError(ctx, exportBlock); return; }

            var students = Db.Query(@"SELECT st.Id,st.Code,st.Name,COALESCE(cl.Name,st.ClassName) ClassName
                FROM Students st LEFT JOIN Classes cl ON cl.Id=st.ClassId WHERE st.Code=@p0", code);
            if (students.Count == 0) { ExportError(ctx, "考生不存在"); return; }
            int studentId = Db.Val<int>(students[0], "Id");

            var members = Db.Query(@"SELECT ss.Submitted,ss.TotalScore,COALESCE(ss.Reviewed,0) Reviewed,CONVERT(NVARCHAR(20),ss.SubmitAt,120) SubmitAt
                FROM SessionStudents ss WHERE ss.SessionId=@p0 AND ss.StudentId=@p1", sessionId, studentId);
            if (members.Count == 0) { ExportError(ctx, "该考生不在本次考试名单内"); return; }
            if (Db.Val<int>(members[0], "Submitted") == 0) { ExportError(ctx, "该考生尚未交卷，暂不能导出答卷"); return; }
            if (Db.Val<int>(members[0], "Reviewed") == 0) { ExportError(ctx, "该考生答卷尚未评阅完成，暂不能导出"); return; }

            var snaps = Db.Query(@"SELECT QuestionId,Seq,QType,DisplayName,SectionName,Stem,OptionsJson,AnswerJson,Score
                FROM Snapshots WHERE SessionId=@p0 ORDER BY Seq", sessionId);
            if (snaps.Count == 0) { ExportError(ctx, "本次考试还没有试卷快照，暂时无法导出答卷"); return; }

            var answers = Db.Query("SELECT QuestionId,AnswerJson FROM Answers WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            var ansMap = new Dictionary<int, Dictionary<string, object>>();
            foreach (var a in answers) ansMap[Db.Val<int>(a, "QuestionId")] = Conv.Obj(Db.Val<string>(a, "AnswerJson"));

            var scores = Db.Query("SELECT QuestionId,Score,AutoScore FROM Scores WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            var scoreMap = new Dictionary<int, decimal>();
            foreach (var s in scores) scoreMap[Db.Val<int>(s, "QuestionId")] = Db.Val<decimal>(s, "Score");

            var attachments = Db.Query("SELECT QuestionId,RelPath,Format FROM Attachments WHERE SessionId=@p0 AND StudentId=@p1", sessionId, studentId);
            var attMap = new Dictionary<int, List<Dictionary<string, object>>>();
            foreach (var a in attachments)
            {
                int qid = Db.Val<int>(a, "QuestionId");
                if (!attMap.ContainsKey(qid)) attMap[qid] = new List<Dictionary<string, object>>();
                attMap[qid].Add(a);
            }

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
                int qid = Db.Val<int>(sn, "QuestionId");
                if (scoreMap.ContainsKey(qid)) last.Score += scoreMap[qid];
            }

            decimal paperMax = Db.Val<decimal>(papers[0], "TotalScore");
            decimal paperScore = 0m;
            if (members[0]["TotalScore"] != null && members[0]["TotalScore"] != DBNull.Value)
                paperScore = Convert.ToDecimal(members[0]["TotalScore"]);
            else
                foreach (var b in blocks) paperScore += b.Score;

            var stu = students[0];
            var sess = sessions[0];
            var name = Db.Val<string>(papers[0], "Name");
            var reviewerText = Db.Val<string>(sess, "ReviewerText");
            if (ExamSystem.Common.TextCompat.IsBlank(reviewerText)) reviewerText = "xxx";
            var reviewerHtml = ReviewerHtml(sess, reviewerText);
            var examDate = ExamDateText(sess);
            var sb = new StringBuilder(32 * 1024);

            sb.Append("<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
            sb.Append("<title>").Append(He(name)).Append(" - ").Append(He(Db.Val<string>(stu, "Name"))).Append(" 答卷</title>");
            sb.Append("<style>");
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
            sb.Append(".q .answer img{display:block;max-width:160mm;max-height:100mm;margin:1.5mm 0;}");
            sb.Append(".score{font-weight:400;color:#555;font-size:9.5pt;}");
            sb.Append(".opts{display:flex;flex-wrap:wrap;margin:.5mm 0 0;padding-left:2em;}");
            sb.Append(".opt{width:50%;padding-right:4mm;text-align:left;}.opt.full{width:100%;}");
            sb.Append(".answer{margin:1mm 0 0;padding:1.2mm 2mm;border-left:3px solid #93c5fd;background:#f8fbff;}");
            sb.Append(".std{margin:.8mm 0 0;padding:1.2mm 2mm;border-left:3px solid #86efac;background:#f7fff9;}");
            sb.Append(".answer b,.std b{font-weight:700;}.answer .no{color:#999;}");
            sb.Append(".qscore{margin:.8mm 0 0;text-align:right;font-size:10pt;color:#333;}");
            sb.Append(".qscore b{color:#0b5cad;font-size:11pt;}");
            sb.Append(".foot{margin-top:6mm;border-top:1px solid #333;padding-top:2mm;text-align:right;font-size:10pt;}");
            sb.Append(".foot b{font-size:16pt;color:#c00000;}");
            sb.Append("@media print{.toolbar{display:none!important;}body{background:#fff;}.paper{box-shadow:none;margin:0;width:auto;min-height:0;padding:0;}.meta{page-break-after:avoid;}}");
            sb.Append("</style></head><body>");

            sb.Append("<div class=\"toolbar\"><button onclick=\"window.print()\">打印 / 保存为 PDF</button></div>");
            sb.Append("<div class=\"paper\">");
            sb.Append("<h1>").Append(He(name)).Append("</h1>");
            sb.Append("<div class=\"meta\">");
            sb.Append("<div class=\"meta-inner\">");
            sb.Append("<div class=\"meta-item\">考生姓名：").Append(He(Db.Val<string>(stu, "Name"))).Append("</div>");
            sb.Append("<div class=\"meta-item\">学号：").Append(He(Db.Val<string>(stu, "Code"))).Append("</div>");
            sb.Append("<div class=\"meta-item\">班级：").Append(He(Db.Val<string>(stu, "ClassName"))).Append("</div>");
            sb.Append("<div class=\"meta-item\">考试时间：").Append(He(examDate)).Append("</div>");
            sb.Append("<div></div>");
            sb.Append("<div class=\"meta-item\">试卷满分：").Append(ScoreText(paperMax)).Append(" 分</div>");
            sb.Append("<div class=\"total\">试卷总得分：<b>").Append(ScoreText(paperScore)).Append("</b></div>");
            sb.Append("<div></div>");
            sb.Append("<div class=\"meta-item\">评卷人：").Append(reviewerHtml).Append("</div>");
            sb.Append("</div>");
            sb.Append("</div>");

            int sectionNo = 0;
            foreach (var block in blocks)
            {
                sectionNo++;
                sb.Append("<div class=\"section\"><h2>").Append(He(SectionHeading(block.Name, sectionNo, block.QType)));
                sb.Append("<span class=\"sec-score\">本大题得分：").Append(ScoreText(block.Score)).Append(" / ").Append(ScoreText(block.MaxScore)).Append("</span></h2>");

                int no = 0;
                foreach (var sn in block.Items)
                {
                    no++;
                    int qid = Db.Val<int>(sn, "QuestionId");
                    string qtype = (Db.Val<string>(sn, "QType") ?? "single").Trim().ToLowerInvariant();
                    decimal full = Db.Val<decimal>(sn, "Score");
                    decimal got = scoreMap.ContainsKey(qid) ? scoreMap[qid] : 0m;
                    var opts = OptionsOf(sn);
                    var ans = ansMap.ContainsKey(qid) ? ansMap[qid] : null;
                    var atts = attMap.ContainsKey(qid) ? attMap[qid] : new List<Dictionary<string, object>>();

                    sb.Append("<div class=\"q\"><div class=\"stem\">").Append(no).Append(". ").Append(RichText(Db.Val<string>(sn, "Stem")));
                    sb.Append(" <span class=\"score\">（").Append(ScoreText(full)).Append(" 分）</span></div>");

                    if (qtype == "judge")
                        sb.Append("<div class=\"opts\"><span class=\"opt\">A. 正确</span><span class=\"opt\">B. 错误</span></div>");
                    else if ((qtype == "single" || qtype == "multi") && opts.Count > 0)
                    {
                        sb.Append("<div class=\"opts\">");
                        foreach (var o in opts)
                        {
                            string key = Convert.ToString(o["key"]);
                            string txt = Convert.ToString(o["text"]);
                            string cls = (txt != null && txt.Length > 28) ? "opt full" : "opt";
                            sb.Append("<span class=\"").Append(cls).Append("\">").Append(He(key)).Append(". ").Append(RichText(txt)).Append("</span>");
                        }
                        sb.Append("</div>");
                    }

                    sb.Append("<div class=\"answer\"><b>考生答案：</b>").Append(CandidateAnswerText(qtype, ans, opts, atts)).Append("</div>");
                    sb.Append("<div class=\"std\"><b>标准答案：</b>").Append(StandardAnswerText(qtype, Conv.Obj(Db.Val<string>(sn, "AnswerJson")), opts)).Append("</div>");
                    sb.Append("<div class=\"qscore\">小题得分：<b>").Append(ScoreText(got)).Append("</b> / ").Append(ScoreText(full)).Append(" 分</div>");
                    sb.Append("</div>");
                }
                sb.Append("</div>");
            }

            sb.Append("<div class=\"foot\">试卷总得分：<b>").Append(ScoreText(paperScore)).Append("</b></div>");
            sb.Append("</div></body></html>");

            var bytes = Encoding.UTF8.GetBytes(sb.ToString());
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        private static string ReviewerHtml(Dictionary<string, object> session, string fallbackText)
        {
            int mediaId = Db.Val<int>(session, "ReviewerMediaId");
            if (mediaId > 0)
            {
                var rows = Db.Query("SELECT Mime,Bytes FROM Media WHERE Id=@p0", mediaId);
                if (rows.Count > 0)
                {
                    var bytes = rows[0]["Bytes"] as byte[];
                    if (bytes != null && bytes.Length > 0)
                    {
                        var mime = Db.Val<string>(rows[0], "Mime");
                        if (ExamSystem.Common.TextCompat.IsBlank(mime)) mime = "image/png";
                        return "<img class=\"reviewer-img\" src=\"data:" + mime + ";base64," + Convert.ToBase64String(bytes) + "\" alt=\"评卷人\">";
                    }
                }
            }
            return He(fallbackText);
        }

        private static string ExamDateText(Dictionary<string, object> session)
        {
            var raw = Db.Val<string>(session, "StartAt");
            if (ExamSystem.Common.TextCompat.IsBlank(raw)) return "年 月 日";
            DateTime t;
            if (DateTime.TryParse(raw, out t)) return t.ToString("yyyy年MM月dd日");
            return raw;
        }

        private static void ExportError(HttpListenerContext ctx, string message)
        {
            var html = "<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><title>导出失败</title></head>" +
                "<body style=\"font-family:Microsoft YaHei,sans-serif;padding:40px;color:#333\"><h2>导出失败</h2><p>" +
                He(message) + "</p><p style=\"color:#888\">请返回教师端重新选择考试和考生。</p></body></html>";
            var bytes = Encoding.UTF8.GetBytes(html);
            ctx.Response.StatusCode = 400;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        private static List<Dictionary<string, object>> OptionsOf(Dictionary<string, object> row)
        {
            var opts = new List<Dictionary<string, object>>();
            try
            {
                var obj = Conv.Obj(Db.Val<string>(row, "OptionsJson"));
                if (obj != null && obj.ContainsKey("list"))
                {
                    foreach (var o in Conv.Items(obj["list"]))
                        if (o is Dictionary<string, object>) opts.Add((Dictionary<string, object>)o);
                }
            }
            catch { }
            opts.Sort((a, b) => string.CompareOrdinal(Convert.ToString(a["key"]), Convert.ToString(b["key"])));
            return opts;
        }

        private static string CandidateAnswerText(string qtype, Dictionary<string, object> ans, List<Dictionary<string, object>> opts, List<Dictionary<string, object>> atts)
        {
            if (ans == null || ans.Count == 0) return "<span class=\"no\">（未作答）</span>";
            if (qtype == "single" || qtype == "multi")
            {
                var keys = KeysOf(ans);
                return keys.Count == 0 ? "<span class=\"no\">（未作答）</span>" : KeyText(keys, opts);
            }
            if (qtype == "judge")
            {
                var keys = KeysOf(ans);
                return keys.Count == 0 ? "<span class=\"no\">（未作答）</span>" : JudgeText(keys);
            }
            if (qtype == "fill")
            {
                var text = BlanksText(ans);
                return string.IsNullOrEmpty(text) ? "<span class=\"no\">（未作答）</span>" : text;
            }

            var body = RichText(Db.Val<string>(ans, "text"));
            body += AnswerImagesHtml(ans, atts);
            return ExamSystem.Common.TextCompat.IsBlank(body) ? "<span class=\"no\">（未作答）</span>" : body;
        }

        private static string StandardAnswerText(string qtype, Dictionary<string, object> ans, List<Dictionary<string, object>> opts)
        {
            if (ans == null) return "（未设置标准答案）";
            if (qtype == "single" || qtype == "multi")
            {
                var keys = KeysOf(ans);
                return keys.Count == 0 ? "（未设置标准答案）" : KeyText(keys, opts);
            }
            if (qtype == "judge")
            {
                var keys = KeysOf(ans);
                return keys.Count == 0 ? "（未设置标准答案）" : JudgeText(keys);
            }
            if (qtype == "fill")
            {
                var text = BlanksText(ans);
                return string.IsNullOrEmpty(text) ? "（未设置标准答案）" : text;
            }
            var reference = Db.Val<string>(ans, "reference");
            return ExamSystem.Common.TextCompat.IsBlank(reference) ? "（未设置参考答案）" : RichText(reference);
        }

        private static string KeyText(List<string> keys, List<Dictionary<string, object>> opts)
        {
            var parts = new List<string>();
            foreach (var k in keys)
            {
                string txt = "";
                foreach (var o in opts)
                    if (string.Equals(Convert.ToString(o["key"]), k, StringComparison.OrdinalIgnoreCase)) { txt = Convert.ToString(o["text"]); break; }
                parts.Add(string.IsNullOrEmpty(txt) ? He(k) : He(k) + ". " + RichText(txt));
            }
            return string.Join("　", parts.ToArray());
        }

        private static string JudgeText(List<string> keys)
        {
            if (keys.Count == 0) return "";
            return keys[0].ToUpperInvariant() == "T" ? "正确（T）" : "错误（F）";
        }

        private static string BlanksText(Dictionary<string, object> ans)
        {
            if (ans == null || !ans.ContainsKey("blanks") || ans["blanks"] == null) return "";
            var parts = new List<string>();
            int no = 0;
            foreach (var b in Conv.Items(ans["blanks"]))
            {
                no++;
                var alts = new List<string>();
                foreach (var a in Conv.Items(b))
                {
                    var val = Convert.ToString(a);
                    if (!ExamSystem.Common.TextCompat.IsBlank(val)) alts.Add(RichText(val));
                }
                if (alts.Count > 0) parts.Add("第" + no + "空：" + string.Join(" / ", alts.ToArray()));
            }
            return string.Join("；", parts.ToArray());
        }

        private static List<string> KeysOf(Dictionary<string, object> ans)
        {
            var keys = new List<string>();
            if (ans == null || !ans.ContainsKey("keys")) return keys;
            foreach (var k in Conv.Items(ans["keys"])) keys.Add(Convert.ToString(k));
            return keys;
        }

        /// <summary>
        /// 作答图片：新版客户端把图片存进 Media 表，AnswerJson.images=[{id,name}]，此处按 id 取原图内嵌，
        /// 保证导出的答卷里图片就落在对应题目的作答位置；Attachments 只用于兼容旧数据。
        /// </summary>
        private static string AnswerImagesHtml(Dictionary<string, object> ans, List<Dictionary<string, object>> atts)
        {
            var sb = new StringBuilder();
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
                        sb.Append("<div class=\"no\">[作答图片缺失]</div>");
                        continue;
                    }
                    var bytes = (byte[])rows[0]["Bytes"];
                    if (bytes.Length == 0) { sb.Append("<div class=\"no\">[作答图片缺失]</div>"); continue; }
                    if (bytes.Length > 10 * 1024 * 1024) { sb.Append("<div class=\"no\">[作答图片过大]</div>"); continue; }
                    var mime = Db.Val<string>(rows[0], "Mime");
                    if (ExamSystem.Common.TextCompat.IsBlank(mime)) mime = "image/png";
                    sb.Append("<img src=\"data:").Append(He(mime)).Append(";base64,")
                      .Append(Convert.ToBase64String(bytes)).Append("\" alt=\"作答图片\">");
                    inlineCount++;
                }
            }
            if (inlineCount == 0) sb.Append(AttachmentsHtml(atts));
            return sb.ToString();
        }

        private static string AttachmentsHtml(List<Dictionary<string, object>> atts)
        {
            var sb = new StringBuilder();
            foreach (var a in atts)
            {
                var rel = Db.Val<string>(a, "RelPath");
                if (string.IsNullOrEmpty(rel)) continue;
                try
                {
                    var full = ExamSystem.Common.PathCompat.Combine(Cfg.DataRoot, rel.Replace('/', '\\'));
                    if (!File.Exists(full)) { sb.Append("<div class=\"no\">[作答图片缺失]</div>"); continue; }
                    var bytes = File.ReadAllBytes(full);
                    if (bytes.Length > 10 * 1024 * 1024) { sb.Append("<div class=\"no\">[作答图片过大]</div>"); continue; }
                    var ext = Path.GetExtension(full).ToLowerInvariant();
                    var mime = ext == ".png" ? "image/png" : ((ext == ".jpg" || ext == ".jpeg") ? "image/jpeg" : "application/octet-stream");
                    sb.Append("<img src=\"data:").Append(mime).Append(";base64,").Append(Convert.ToBase64String(bytes)).Append("\" alt=\"作答图片\" style=\"max-width:150mm;max-height:90mm;display:block;margin:1mm 0\">");
                }
                catch { sb.Append("<div class=\"no\">[作答图片读取失败]</div>"); }
            }
            return sb.ToString();
        }

        private static string QTypeName(string qt)
        {
            switch ((qt ?? "").ToLowerInvariant())
            {
                case "single": return "单项选择题";
                case "multi": return "多项选择题";
                case "fill": return "填空题";
                case "judge": return "判断题";
                case "term": return "名词解释题";
                case "short": return "简答题";
                case "essay": return "论述题";
                case "solution": return "解答题";
                case "calc": return "计算题";
                default: return "试题";
            }
        }

        private static string CnSection(int no)
        {
            if (no < 1) no = 1;
            return no <= CnSectionNumbers.Length ? CnSectionNumbers[no - 1] : no.ToString();
        }

        private static string SectionHeading(string name, int no, string qtype)
        {
            name = ExamSystem.Common.TextCompat.IsBlank(name) ? QTypeName(qtype) : name.Trim();
            return Regex.IsMatch(name, @"^[一二三四五六七八九十百]+、") ? name : CnSection(no) + "、" + name;
        }

        private static string ScoreText(decimal score)
        {
            return Scorer.Round1(score).ToString("0.#");
        }

        private static string He(string s)
        {
            return ExamSystem.Common.WebCompat.HtmlEncode(s ?? "");
        }

        private static string RichText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder();
            var last = 0;
            foreach (Match m in ExportImageTag.Matches(text))
            {
                if (m.Index > last) sb.Append(He(text.Substring(last, m.Index - last)).Replace("\r\n", "<br>").Replace("\n", "<br>"));
                var id = Convert.ToInt32(m.Groups[1].Value);
                var rows = Db.Query("SELECT Mime,Bytes FROM Media WHERE Id=@p0", id);
                if (rows.Count > 0 && rows[0]["Bytes"] is byte[])
                {
                    var mime = Db.Val<string>(rows[0], "Mime");
                    var b64 = Convert.ToBase64String((byte[])rows[0]["Bytes"]);
                    sb.Append("<img src=\"data:").Append(He(mime)).Append(";base64,").Append(b64).Append("\" alt=\"题目图片\">");
                }
                else sb.Append("<span class=\"score\">[图片#").Append(id).Append("]</span>");
                last = m.Index + m.Length;
            }
            if (last < text.Length) sb.Append(He(text.Substring(last)).Replace("\r\n", "<br>").Replace("\n", "<br>"));
            return sb.ToString();
        }
    }
}
