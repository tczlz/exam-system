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
        // ==================== 归档回看（教师端隐藏入口） ====================
        // 只读接口：所有路径都来自数据库记录，并限制在 DataRoot\答案归档 或 BackupRoot 内。

        private static bool RequireArchiveTeacher(HttpListenerContext ctx)
        {
            var token = Auth.Get(ctx);
            if (token == null || token.Role != "teacher")
            {
                Fail(ctx, "登录已失效，请从教师端重新进入", 401);
                return false;
            }
            return true;
        }

        private static bool RequireArchiveAccess(HttpListenerContext ctx)
        {
            if (!RequireArchiveTeacher(ctx)) return false;
            string atoken = ctx.Request.Headers["X-Archive-Token"];
            if (string.IsNullOrEmpty(atoken)) atoken = ctx.Request.QueryString["atoken"];
            if (!ArchiveAccess.Check(atoken))
            {
                Fail(ctx, "需要先验证归档查看口令", 401);
                return false;
            }
            return true;
        }

        private static void ArchiveUnlockApi(HttpListenerContext ctx)
        {
            if (!RequireArchiveTeacher(ctx)) return;
            var body = Body(ctx);
            var pwd = Conv.Get<string>(body, "pwd", "");
            if (pwd != ArchiveAccess.Password)
            {
                Fail(ctx, "口令错误");
                return;
            }
            Ok(ctx, new Dictionary<string, object>
            {
                { "ok", true },
                { "archiveToken", ArchiveAccess.Issue() }
            });
        }

        private static void ArchiveListApi(HttpListenerContext ctx)
        {
            if (!RequireArchiveAccess(ctx)) return;

            var sessions = Db.Query(@"SELECT s.Id,s.Name,p.Name PaperName,s.Status,
                COALESCE(s.ExamArchiveAt,'') ExamArchiveAt,
                COALESCE(s.ReviewArchiveAt,'') ReviewArchiveAt,
                s.ExamArchiveDir,s.ReviewArchiveDir,
                (SELECT COUNT(1) FROM SessionArchives sa WHERE sa.SessionId=s.Id) Records,
                (SELECT COUNT(DISTINCT sa.StudentId) FROM SessionArchives sa WHERE sa.SessionId=s.Id) Students,
                (SELECT COUNT(1) FROM SessionArchives sa WHERE sa.SessionId=s.Id AND sa.Phase='交卷归档') SubmitRecords,
                (SELECT COUNT(1) FROM SessionArchives sa WHERE sa.SessionId=s.Id AND sa.Phase='考试归档') ExamRecords,
                (SELECT COUNT(1) FROM SessionArchives sa WHERE sa.SessionId=s.Id AND sa.Phase='阅卷归档') ReviewRecords
                FROM Sessions s LEFT JOIN Papers p ON p.Id=s.PaperId
                WHERE s.ExamArchiveAt IS NOT NULL OR s.ReviewArchiveAt IS NOT NULL
                   OR EXISTS (SELECT 1 FROM SessionArchives sa WHERE sa.SessionId=s.Id)
                ORDER BY s.Id DESC");

            int total = 0;
            foreach (var s in sessions)
            {
                total += Db.Val<int>(s, "Records");
                s["Phases"] = Db.Query(@"SELECT Phase,COUNT(1) Count,COALESCE(MAX(CreatedAt),'') LastAt
                    FROM SessionArchives WHERE SessionId=@p0 GROUP BY Phase ORDER BY Phase", Db.Val<int>(s, "Id"));
            }

            Ok(ctx, new Dictionary<string, object>
            {
                { "sessions", sessions },
                { "totalRecords", total },
                { "generatedAt", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") }
            });
        }

        private static void ArchiveDetailApi(HttpListenerContext ctx)
        {
            if (!RequireArchiveAccess(ctx)) return;
            int sessionId = Qi(ctx, "sessionId");
            if (sessionId <= 0) { Fail(ctx, "场次不正确"); return; }

            var sessions = Db.Query(@"SELECT s.Id,s.Name,p.Name PaperName,s.Status,
                COALESCE(s.ExamArchiveAt,'') ExamArchiveAt,
                COALESCE(s.ReviewArchiveAt,'') ReviewArchiveAt,
                s.ExamArchiveDir,s.ReviewArchiveDir
                FROM Sessions s LEFT JOIN Papers p ON p.Id=s.PaperId WHERE s.Id=@p0", sessionId);
            if (sessions.Count == 0) { Fail(ctx, "考试场次不存在"); return; }

            var records = Db.Query(@"SELECT sa.Id,sa.Phase,sa.Path,sa.Sha256,sa.AnsweredCount,
                COALESCE(sa.CreatedAt,'') CreatedAt,st.Code,st.Name
                FROM SessionArchives sa LEFT JOIN Students st ON st.Id=sa.StudentId
                WHERE sa.SessionId=@p0
                ORDER BY sa.CreatedAt DESC,st.Code", sessionId);

            foreach (var r in records)
            {
                var dir = Db.Val<string>(r, "Path");
                r["Exists"] = Directory.Exists(dir);
                var package = ArchiveStorage.HasPackage(dir) ? ArchiveStorage.PackagePath(dir) : null;
                r["Packed"] = package != null;
                if (package != null)
                {
                    var files = ArchiveStorage.ListEntries(package);
                    LabelStudentFiles(files);
                    r["Files"] = files;
                    r["PackageSize"] = new FileInfo(package).Length;
                }
                else
                {
                    r["Files"] = ListArchiveFiles(dir, false);
                }
            }

            var backups = new List<object>();
            AddArchiveBackup(backups, "考试归档", Db.Val<string>(sessions[0], "ExamArchiveDir"));
            AddArchiveBackup(backups, "阅卷归档", Db.Val<string>(sessions[0], "ReviewArchiveDir"));

            Ok(ctx, new Dictionary<string, object>
            {
                { "session", sessions[0] },
                { "records", records },
                { "backups", backups },
                { "recordCount", records.Count }
            });
        }

        private static void ArchiveFileApi(HttpListenerContext ctx)
        {
            if (!RequireArchiveAccess(ctx)) return;
            int recordId = Qi(ctx, "recordId");
            int sessionId = Qi(ctx, "sessionId");
            string name = Qs(ctx, "name").Trim();
            string kind = Qs(ctx, "kind").Trim();
            string path = Qs(ctx, "path").Trim();

            string file = null;
            byte[] packaged = null;
            string dir = null;
            if (recordId > 0 && name.Length > 0)
            {
                var recs = Db.Query("SELECT Path FROM SessionArchives WHERE Id=@p0", recordId);
                if (recs.Count > 0)
                {
                    dir = Db.Val<string>(recs[0], "Path");
                    if (ArchiveStorage.HasPackage(dir)) packaged = ArchiveStorage.ReadEntry(ArchiveStorage.PackagePath(dir), name);
                }
                if (packaged == null) file = SafeAnswerFile(dir, name);
            }
            else if (sessionId > 0 && kind.Length > 0 && path.Length > 0)
            {
                var sess = Db.Query("SELECT ExamArchiveDir,ReviewArchiveDir FROM Sessions WHERE Id=@p0", sessionId);
                if (sess.Count > 0)
                {
                    dir = kind == "review"
                        ? Db.Val<string>(sess[0], "ReviewArchiveDir")
                        : Db.Val<string>(sess[0], "ExamArchiveDir");
                    if (ArchiveStorage.HasPackage(dir)) packaged = ArchiveStorage.ReadEntry(ArchiveStorage.PackagePath(dir), path);
                }
                if (packaged == null) file = SafeBackupFile(dir, path);
            }

            if (packaged == null && file == null) { Fail(ctx, "归档文件不存在或已被清理"); return; }
            if (packaged != null && !ArchiveStorage.LooksText(packaged)) { Fail(ctx, "该文件不支持在线预览，请下载"); return; }
            if (packaged == null && !IsPreviewText(file)) { Fail(ctx, "该文件不支持在线预览，请下载"); return; }

            Ok(ctx, new Dictionary<string, object>
            {
                { "name", packaged != null ? (name.Length > 0 ? name : path) : Path.GetFileName(file) },
                { "size", packaged != null ? packaged.Length : new FileInfo(file).Length },
                { "content", packaged != null ? Encoding.UTF8.GetString(packaged) : File.ReadAllText(file) }
            });
        }

        private static void ArchiveDownloadApi(HttpListenerContext ctx)
        {
            if (!RequireArchiveAccess(ctx)) return;
            int recordId = Qi(ctx, "recordId");
            int sessionId = Qi(ctx, "sessionId");
            string kind = Qs(ctx, "kind").Trim();
            string name = Qs(ctx, "name").Trim();
            string path = Qs(ctx, "path").Trim();

            string file = null;
            byte[] bytes = null;
            string dir = null;
            string fileName = name;
            if (recordId > 0 && name.Length > 0)
            {
                var recs = Db.Query("SELECT Path FROM SessionArchives WHERE Id=@p0", recordId);
                if (recs.Count > 0)
                {
                    dir = Db.Val<string>(recs[0], "Path");
                    if (ArchiveStorage.HasPackage(dir)) bytes = ArchiveStorage.ReadEntry(ArchiveStorage.PackagePath(dir), name);
                }
                if (bytes == null) file = SafeAnswerFile(dir, name);
            }
            else if (sessionId > 0 && kind.Length > 0 && path.Length > 0)
            {
                var sess = Db.Query("SELECT ExamArchiveDir,ReviewArchiveDir FROM Sessions WHERE Id=@p0", sessionId);
                if (sess.Count > 0)
                {
                    dir = kind == "review"
                        ? Db.Val<string>(sess[0], "ReviewArchiveDir")
                        : Db.Val<string>(sess[0], "ExamArchiveDir");
                    if (ArchiveStorage.HasPackage(dir)) bytes = ArchiveStorage.ReadEntry(ArchiveStorage.PackagePath(dir), path);
                }
                if (bytes == null) file = SafeBackupFile(dir, path);
                fileName = path;
            }

            if (bytes == null && file == null) { Fail(ctx, "归档文件不存在或已被清理"); return; }
            if (bytes == null)
            {
                try { bytes = File.ReadAllBytes(file); }
                catch { Fail(ctx, "归档文件读取失败"); return; }
                fileName = Path.GetFileName(file);
            }

            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = ArchiveStorage.LooksText(bytes) ? "text/plain; charset=utf-8" : MimeOf(fileName);
            ctx.Response.Headers["Content-Disposition"] =
                "attachment; filename=\"archive.bin\"; filename*=UTF-8''" + Uri.EscapeDataString(fileName);
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        private static List<Dictionary<string, object>> ListArchiveFiles(string dir, bool recursive)
        {
            var list = new List<Dictionary<string, object>>();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return list;
            var files = Directory.GetFiles(dir, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
            foreach (var f in files)
            {
                try
                {
                    var fi = new FileInfo(f);
                    var rel = recursive
                        ? Path.GetFullPath(f).Substring(Path.GetFullPath(dir).TrimEnd('\\').Length).TrimStart('\\')
                        : fi.Name;
                    list.Add(new Dictionary<string, object>
                    {
                        { "Name", rel },
                        { "Size", fi.Length },
                        { "Modified", fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") },
                        { "Preview", IsPreviewText(fi.Name) }
                    });
                }
                catch { }
                if (list.Count >= 3000) break;
            }
            return list;
        }

        private static void AddArchiveBackup(List<object> list, string kind, string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            var package = ArchiveStorage.HasPackage(dir) ? ArchiveStorage.PackagePath(dir) : null;
            List<Dictionary<string, object>> files;
            if (package != null)
            {
                files = ArchiveStorage.ListEntries(package);
                foreach (var f in files)
                    if (Convert.ToString(f["Name"]) == "1") f["Label"] = "文件清单";
            }
            else files = ListArchiveFiles(dir, true);
            list.Add(new Dictionary<string, object>
            {
                { "Kind", kind },
                { "Dir", dir },
                { "Exists", Directory.Exists(dir) },
                { "Packed", package != null },
                { "Files", files }
            });
        }

        private static void LabelStudentFiles(List<Dictionary<string, object>> files)
        {
            foreach (var f in files)
            {
                var name = Convert.ToString(f["Name"]);
                if (name == "1") f["Label"] = "答卷";
                else if (name == "2") f["Label"] = "题目快照";
                else if (name == "3") f["Label"] = "作答时间线";
                else if (name == "4") f["Label"] = "归档摘要";
            }
        }

        private static string SafeAnswerFile(string dir, string name)
        {
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name)) return null;
            if (Path.GetFileName(name) != name) return null;
            var full = Path.GetFullPath(Path.Combine(dir, name));
            var root = Path.GetFullPath(Path.Combine(Cfg.DataRoot, "答案归档"));
            if (!UnderRoot(full, root)) return null;
            return File.Exists(full) ? full : null;
        }

        private static string SafeBackupFile(string dir, string rel)
        {
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(rel)) return null;
            if (Path.IsPathRooted(rel) || rel.Contains("..")) return null;
            var full = Path.GetFullPath(Path.Combine(dir, rel));
            if (!UnderRoot(full, Path.GetFullPath(dir))) return null;
            return File.Exists(full) ? full : null;
        }

        private static bool UnderRoot(string full, string root)
        {
            var r = Path.GetFullPath(root).TrimEnd('\\') + Path.DirectorySeparatorChar;
            return full.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPreviewText(string name)
        {
            var ext = Path.GetExtension(name).ToLowerInvariant();
            return ext == ".txt" || ext == ".log" || ext == ".json" || ext == ".csv" || ext == ".md";
        }

        private static string MimeOf(string file)
        {
            switch (Path.GetExtension(file).ToLowerInvariant())
            {
                case ".txt": return "text/plain; charset=utf-8";
                case ".json": return "application/json; charset=utf-8";
                case ".csv": return "text/csv; charset=utf-8";
                case ".md": return "text/markdown; charset=utf-8";
                case ".png": return "image/png";
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".pdf": return "application/pdf";
                case ".zip": return "application/zip";
                default: return "application/octet-stream";
            }
        }
    }
}

