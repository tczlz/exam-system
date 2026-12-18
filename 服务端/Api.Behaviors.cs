using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;

namespace ExamSystem.Server
{
    public static partial class Api
    {
        /// <summary>监考页点击学号/姓名：返回该生当前考试的异常明细和可用截图。</summary>
        private static void SessionStudentBehaviors(HttpListenerContext ctx)
        {
            int sessionId = Qi(ctx, "sessionId");
            int studentId = Qi(ctx, "studentId");
            if (sessionId <= 0 || studentId <= 0) { Fail(ctx, "缺少考试或考生"); return; }

            var stu = Db.Query(@"SELECT st.Code,st.Name
                FROM SessionStudents ss JOIN Students st ON st.Id=ss.StudentId
                WHERE ss.SessionId=@p0 AND ss.StudentId=@p1", sessionId, studentId);
            if (stu.Count == 0) { Fail(ctx, "该考生不在本次考试名单"); return; }

            var rows = Db.Query(@"SELECT b.Id,b.BType,b.Detail,b.FilePath,
                CONVERT(NVARCHAR(20),b.Ts,120) Ts
                FROM Behaviors b
                WHERE b.SessionId=@p0 AND b.StudentId=@p1
                    AND b.BType NOT IN ('切换窗口','窗口失去焦点')
                ORDER BY b.Id DESC", sessionId, studentId);

            var list = new List<Dictionary<string, object>>();
            foreach (var row in rows)
            {
                int id = Db.Val<int>(row, "Id");
                string filePath = Db.Val<string>(row, "FilePath");
                var shots = new List<Dictionary<string, object>>();
                foreach (var shot in Db.Query("SELECT Seq,FilePath FROM BehaviorShots WHERE BehaviorId=@p0 ORDER BY Seq", id))
                {
                    int seq = Db.Val<int>(shot, "Seq");
                    if (!ScreenshotExists(Db.Val<string>(shot, "FilePath"))) continue;
                    shots.Add(new Dictionary<string, object> { { "Seq", seq } });
                }
                if (shots.Count == 0 && ScreenshotExists(filePath))
                {
                    shots.Add(new Dictionary<string, object> { { "Seq", 0 } });
                }
                list.Add(new Dictionary<string, object>
                {
                    { "Id", id },
                    { "BType", Db.Val<string>(row, "BType") },
                    { "Detail", Db.Val<string>(row, "Detail") },
                    { "Ts", Db.Val<string>(row, "Ts") },
                    { "Shots", shots }
                });
            }

            Ok(ctx, new Dictionary<string, object>
            {
                { "student", new Dictionary<string, object> {
                    { "Code", Db.Val<string>(stu[0], "Code") },
                    { "Name", Db.Val<string>(stu[0], "Name") }
                } },
                { "list", list }
            });
        }

        /// <summary>成绩页“异常情况”详情页：按考生列出全部行为记录和对应截图。</summary>
        private static void BehaviorPage(HttpListenerContext ctx)
        {
            int sessionId = Qi(ctx, "sessionId");
            string code = Qs(ctx, "code", "").Trim();
            if (sessionId <= 0 || code.Length == 0)
            {
                WriteBehaviorHtml(ctx, "参数错误", "<div class=\"empty\">缺少考试或学号。</div>", 400);
                return;
            }

            var stu = Db.Query(@"SELECT st.Id StudentId,st.Code,st.Name
                FROM SessionStudents ss JOIN Students st ON st.Id=ss.StudentId
                WHERE ss.SessionId=@p0 AND st.Code=@p1", sessionId, code);
            if (stu.Count == 0)
            {
                WriteBehaviorHtml(ctx, "未找到考生", "<div class=\"empty\">该考生不在本次考试中。</div>", 404);
                return;
            }

            int studentId = Db.Val<int>(stu[0], "StudentId");
            string name = Db.Val<string>(stu[0], "Name");
            string studentCode = Db.Val<string>(stu[0], "Code");
            var session = Db.Query("SELECT Name FROM Sessions WHERE Id=@p0", sessionId);
            string sessionName = session.Count > 0 ? Db.Val<string>(session[0], "Name") : "";

            var rows = Db.Query(@"SELECT b.Id,b.BType,b.Detail,b.FilePath,
                CONVERT(NVARCHAR(20),b.Ts,120) Ts
                FROM Behaviors b
                WHERE b.SessionId=@p0 AND b.StudentId=@p1
                    AND b.BType NOT IN ('切换窗口','窗口失去焦点')
                ORDER BY b.Id", sessionId, studentId);

            var token = Qs(ctx, "token", "");
            var sb = new StringBuilder();
            sb.Append("<div class=\"page-head\"><div><h1>异常情况记录</h1>");
            sb.Append("<p class=\"sub\">").Append(Bh(sessionName)).Append("　|　")
              .Append(Bh(studentCode)).Append(" ").Append(Bh(name)).Append("</p></div>");
            sb.Append("<a class=\"back\" href=\"javascript:window.close()\">关闭页面</a></div>");

            if (rows.Count == 0)
            {
                sb.Append("<div class=\"empty ok-empty\">该考生暂无异常记录</div>");
            }
            else
            {
                sb.Append("<div class=\"summary\">共 <b>").Append(rows.Count).Append("</b> 条异常记录</div>");
                sb.Append("<table><thead><tr><th style=\"width:170px\">异常时间</th><th style=\"width:190px\">异常类型</th>");
                sb.Append("<th>详细情况</th><th style=\"width:120px\">截图</th></tr></thead><tbody>");
                foreach (var row in rows)
                {
                    int id = Db.Val<int>(row, "Id");
                    string btype = Db.Val<string>(row, "BType");
                    string detail = Db.Val<string>(row, "Detail");
                    string filePath = Db.Val<string>(row, "FilePath");
                    string ts = Db.Val<string>(row, "Ts");
                    sb.Append("<tr><td class=\"time\">").Append(Bh(ts)).Append("</td>");
                    sb.Append("<td><span class=\"type\">").Append(Bh(btype)).Append("</span></td>");
                    sb.Append("<td class=\"detail\">").Append(Bh(detail ?? "")).Append("</td>");
                    sb.Append("<td>");
                    var shots = Db.Query("SELECT Seq,FilePath FROM BehaviorShots WHERE BehaviorId=@p0 ORDER BY Seq", id);
                    if (shots.Count > 0)
                    {
                        foreach (var shot in shots)
                        {
                            int shotSeq = Db.Val<int>(shot, "Seq");
                            string shotPath = Db.Val<string>(shot, "FilePath");
                            if (!ScreenshotExists(shotPath)) continue;
                            var url = "/api/behavior/shot?id=" + id + "&seq=" + shotSeq + "&token=" + Uri.EscapeDataString(token ?? "");
                            sb.Append("<a class=\"shot\" href=\"").Append(Bh(url))
                              .Append("\" target=\"_blank\" rel=\"noopener\">截图").Append(shotSeq).Append("</a> ");
                        }
                    }
                    else if (ScreenshotExists(filePath))
                    {
                        var url = "/api/behavior/shot?id=" + id + "&token=" + Uri.EscapeDataString(token ?? "");
                        sb.Append("<a class=\"shot\" href=\"").Append(Bh(url))
                          .Append("\" target=\"_blank\" rel=\"noopener\">查看截图</a>");
                    }
                    else
                    {
                        sb.Append("<span class=\"muted\">无截图</span>");
                    }
                    sb.Append("</td></tr>");
                }
                sb.Append("</tbody></table>");
            }

            WriteBehaviorHtml(ctx, "异常情况 - " + name, sb.ToString(), 200);
        }

        private static bool ScreenshotExists(string relativePath)
        {
            if (ExamSystem.Common.TextCompat.IsBlank(relativePath)) return false;
            try
            {
                var full = Path.GetFullPath(ExamSystem.Common.PathCompat.Combine(Cfg.DataRoot, relativePath.Replace('/', '\\')));
                var root = Path.GetFullPath(Cfg.DataRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full);
            }
            catch { return false; }
        }

        /// <summary>GET /api/behavior/shot?id=... 输出违规截屏原图。</summary>
        private static void BehaviorShot(HttpListenerContext ctx)
        {
            int id = Qi(ctx, "id");
            if (id <= 0) { WriteImageError(ctx, "截图参数错误", 400); return; }
            int seq = Qi(ctx, "seq", 0);
            string rel = null;
            if (seq > 0)
            {
                var shotRows = Db.Query("SELECT FilePath FROM BehaviorShots WHERE BehaviorId=@p0 AND Seq=@p1", id, seq);
                if (shotRows.Count > 0) rel = Db.Val<string>(shotRows[0], "FilePath");
            }
            if (ExamSystem.Common.TextCompat.IsBlank(rel))
            {
                var rows = Db.Query("SELECT FilePath FROM Behaviors WHERE Id=@p0", id);
                if (rows.Count == 0) { WriteImageError(ctx, "截图记录不存在", 404); return; }
                rel = Db.Val<string>(rows[0], "FilePath");
            }
            if (ExamSystem.Common.TextCompat.IsBlank(rel)) { WriteImageError(ctx, "该异常没有留存截图", 404); return; }

            try
            {
                var full = Path.GetFullPath(ExamSystem.Common.PathCompat.Combine(Cfg.DataRoot, rel.Replace('/', '\\')));
                var root = Path.GetFullPath(Cfg.DataRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
                {
                    WriteImageError(ctx, "截图文件不存在", 404);
                    return;
                }

                var bytes = File.ReadAllBytes(full);
                string mime = "image/jpeg";
                if (bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
                    mime = "image/png";
                else if (bytes.Length >= 3 && bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46)
                    mime = "image/gif";

                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = mime;
                ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                ctx.Response.Close();
            }
            catch (Exception ex)
            {
                Db.Log("读取异常截图失败: " + ex.Message);
                WriteImageError(ctx, "读取截图失败", 500);
            }
        }

        private static void WriteImageError(HttpListenerContext ctx, string message, int status)
        {
            var bytes = Encoding.UTF8.GetBytes(message);
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        private static void WriteBehaviorHtml(HttpListenerContext ctx, string title, string body, int status)
        {
            string html = "<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">" +
                "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
                "<title>" + Bh(title) + "</title><style>" +
                "*{box-sizing:border-box}body{margin:0;background:#f5f7fb;color:#20242c;font:14px/1.6 Microsoft YaHei,Arial,sans-serif}" +
                ".page{max-width:1180px;margin:0 auto;padding:28px 24px 48px}" +
                ".page-head{display:flex;align-items:flex-start;justify-content:space-between;gap:16px;margin-bottom:18px}" +
                "h1{font-size:24px;margin:0 0 6px}p.sub{margin:0;color:#667085;font-size:13px}" +
                ".back{display:inline-block;padding:8px 14px;border:1px solid #d8e0ec;border-radius:8px;background:#fff;color:#344054;text-decoration:none;font-size:13px}" +
                ".back:hover{border-color:#b8c4d6}.summary{margin:0 0 12px;color:#475467;font-size:13px}" +
                ".summary b{color:#b42318}table{width:100%;border-collapse:collapse;background:#fff;border:1px solid #e4e9f1;border-radius:12px;overflow:hidden}" +
                "th,td{padding:12px 14px;border-bottom:1px solid #edf0f5;text-align:left;vertical-align:top}" +
                "th{background:#f8fafc;color:#475467;font-size:13px;font-weight:600;white-space:nowrap}" +
                "td.time{color:#475467;white-space:nowrap}td.detail{color:#344054}" +
                ".type{display:inline-block;padding:2px 9px;border-radius:6px;background:#fff1f1;color:#b42318;font-size:12px;white-space:nowrap}" +
                ".shot{display:inline-block;padding:5px 12px;border-radius:7px;background:#2f7ff0;color:#fff;text-decoration:none;font-size:12px;white-space:nowrap}" +
                ".shot:hover{background:#1769d2}.muted{color:#98a2b3;font-size:12px}" +
                ".empty{background:#fff;border:1px solid #e4e9f1;border-radius:12px;padding:56px 24px;text-align:center;color:#667085}" +
                ".ok-empty{color:#067647}.foot{margin-top:15px;color:#98a2b3;font-size:12px}" +
                "@media(max-width:720px){.page{padding:18px 12px}th:nth-child(1),td:nth-child(1){display:none}.page-head{flex-direction:column}}" +
                "</style></head><body><div class=\"page\">" + body +
                "<div class=\"foot\">异常记录来自考试端行为日志。</div></div></body></html>";

            var bytes = Encoding.UTF8.GetBytes(html);
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        private static string Bh(string value) => ExamSystem.Common.WebCompat.HtmlEncode(value ?? "");
    }
}
