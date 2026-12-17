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
            if (sessionId <= 0) { Fail(ctx, "考试不正确"); return; }

            var sessions = Db.Query(@"SELECT s.Id,s.Name,p.Name PaperName,s.Status,
                COALESCE(s.ExamArchiveAt,'') ExamArchiveAt,
                COALESCE(s.ReviewArchiveAt,'') ReviewArchiveAt,
                s.ExamArchiveDir,s.ReviewArchiveDir
                FROM Sessions s LEFT JOIN Papers p ON p.Id=s.PaperId WHERE s.Id=@p0", sessionId);
            if (sessions.Count == 0) { Fail(ctx, "考试不存在"); return; }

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
                { "content", packaged != null ? Encoding.UTF8.GetString(packaged) : File.ReadAllText(file) },
                { "html", packaged != null && LooksHtml(packaged) }
            });
        }

        /// <summary>GET /api/archive/image：在线输出归档包内的截图原图，供归档回看页直接显示。</summary>
        private static void ArchiveImageApi(HttpListenerContext ctx)
        {
            if (!RequireArchiveAccess(ctx)) return;
            int recordId = Qi(ctx, "recordId");
            int sessionId = Qi(ctx, "sessionId");
            string kind = Qs(ctx, "kind").Trim();
            string name = Qs(ctx, "name").Trim();
            string path = Qs(ctx, "path").Trim();

            string file = null;
            byte[] packed = null;
            string dir = null;
            if (recordId > 0 && name.Length > 0)
            {
                var recs = Db.Query("SELECT Path FROM SessionArchives WHERE Id=@p0", recordId);
                if (recs.Count > 0)
                {
                    dir = Db.Val<string>(recs[0], "Path");
                    if (ArchiveStorage.HasPackage(dir)) packed = ArchiveStorage.ReadEntry(ArchiveStorage.PackagePath(dir), name);
                }
                if (packed == null) file = SafeAnswerFile(dir, name);
            }
            else if (sessionId > 0 && kind.Length > 0 && path.Length > 0)
            {
                var sess = Db.Query("SELECT ExamArchiveDir,ReviewArchiveDir FROM Sessions WHERE Id=@p0", sessionId);
                if (sess.Count > 0)
                {
                    dir = kind == "review"
                        ? Db.Val<string>(sess[0], "ReviewArchiveDir")
                        : Db.Val<string>(sess[0], "ExamArchiveDir");
                    if (ArchiveStorage.HasPackage(dir)) packed = ArchiveStorage.ReadEntry(ArchiveStorage.PackagePath(dir), path);
                }
                if (packed == null) file = SafeBackupFile(dir, path);
            }

            if (packed == null && file == null) { Fail(ctx, "截图不存在或已被清理", 404); return; }
            byte[] bytes = packed;
            if (bytes == null)
            {
                try { bytes = File.ReadAllBytes(file); }
                catch { Fail(ctx, "截图读取失败", 500); return; }
            }
            string mime = ArchiveStorage.ImageMime(bytes);
            if (string.IsNullOrEmpty(mime)) { Fail(ctx, "该归档文件不是图片", 415); return; }

            string fileName = packed != null ? "shot." + ArchiveStorage.ImageKind(bytes) : Path.GetFileName(file);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = mime;
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["Content-Disposition"] =
                "inline; filename=\"shot.bin\"; filename*=UTF-8''" + Uri.EscapeDataString(fileName);
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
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
                // 归档包内条目用数字命名，下载时换成看得懂的文件名
                if (bytes != null)
                {
                    if (name == "1") fileName = "答卷.html";
                    else if (name == "2") fileName = "题目快照.txt";
                    else if (name == "3") fileName = "作答时间线.txt";
                    else if (name == "4") fileName = "归档摘要.txt";
                }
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
            bool html = LooksHtml(bytes);
            if (html && !fileName.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) fileName += ".html";
            // 第 2 版归档（断联补录后重归档）导出的文件加 -v2 后缀
            fileName = WithVersionTag(fileName, ArchiveVersionTag((dir ?? "") + "\\" + path));
            ctx.Response.ContentType = html ? "text/html; charset=utf-8"
                : (ArchiveStorage.LooksText(bytes) ? "text/plain; charset=utf-8" : MimeOf(fileName));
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
                        { "Title", rel },
                        { "FileName", fi.Name },
                        { "Size", fi.Length },
                        { "Modified", fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") },
                        { "Preview", IsPreviewText(fi.Name) },
                        { "Image", ImageExtKind(fi.Name) }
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
                LabelBundleFiles(files, package);
            }
            else files = ListArchiveFiles(dir, true);
            list.Add(new Dictionary<string, object>
            {
                { "Kind", kind },
                { "KindKey", kind == "阅卷归档" ? "review" : "exam" },
                { "Dir", dir },
                { "Exists", Directory.Exists(dir) },
                { "Packed", package != null },
                { "Files", files }
            });
        }

        /// <summary>把独立备份包的数字条目对应回清单中的原始文件路径，便于页面识别截图。</summary>
        private static void LabelBundleFiles(List<Dictionary<string, object>> files, string packagePath)
        {
            if (files == null || files.Count == 0) return;
            var records = new List<Dictionary<string, object>>();
            try
            {
                var bytes = ArchiveStorage.ReadEntry(packagePath, "1");
                var text = bytes == null ? "" : Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
                foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
                {
                    var line = raw.TrimEnd('\r');
                    if (line.Length == 0) continue;
                    var parts = line.Split('\t');
                    if (parts.Length < 3) continue;
                    if (parts[0] == "数据库" || parts[0] == "文件") continue;
                    if (parts[0].StartsWith("数据库_") || parts[0].EndsWith(".db"))
                    {
                        records.Add(new Dictionary<string, object> { { "Path", parts[0] }, { "Size", 0L } });
                    }
                    else
                    {
                        long size = 0;
                        long.TryParse(parts[1], out size);
                        records.Add(new Dictionary<string, object> { { "Path", parts[0] }, { "Size", size } });
                    }
                }
            }
            catch { }

            int next = 0;
            foreach (var f in files)
            {
                var name = Convert.ToString(f["Name"]);
                if (name == "1")
                {
                    f["Title"] = "文件清单";
                    continue;
                }
                bool manifestFile = false;
                if (Convert.ToBoolean(f["Preview"]))
                {
                    try
                    {
                        var bytes = ArchiveStorage.ReadEntry(packagePath, name);
                        var text = bytes == null ? "" : Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
                        manifestFile = text.StartsWith("归档阶段\t");
                    }
                    catch { }
                }
                if (manifestFile)
                {
                    f["Title"] = "文件清单";
                    continue;
                }
                if (next < records.Count)
                {
                    var path = Convert.ToString(records[next]["Path"]);
                    f["Title"] = path;
                    f["FileName"] = Path.GetFileName(path);
                    next++;
                }
            }
        }

        private static string ImageExtKind(string name)
        {
            switch (Path.GetExtension(name).ToLowerInvariant())
            {
                case ".png": return "png";
                case ".jpg":
                case ".jpeg": return "jpeg";
                case ".gif": return "gif";
                case ".bmp": return "bmp";
                default: return "";
            }
        }

        private static void LabelStudentFiles(List<Dictionary<string, object>> files)
        {
            foreach (var f in files)
            {
                var name = Convert.ToString(f["Name"]);
                if (name == "1") f["Label"] = "答卷（含作答图片）";
                else if (name == "2") f["Label"] = "题目快照";
                else if (name == "3") f["Label"] = "作答时间线";
                else if (name == "4") f["Label"] = "归档摘要";
            }
        }

        /// <summary>归档属于第 2 版及以上时，导出的文件名带 -v2 后缀，避免与第 1 版混淆。</summary>
        private static string ArchiveVersionTag(string archivePath)
        {
            if (string.IsNullOrEmpty(archivePath)) return "";
            var s = archivePath.Replace('/', '\\');
            return s.IndexOf("\\v2\\", StringComparison.OrdinalIgnoreCase) >= 0 ? "-v2" : "";
        }

        private static string WithVersionTag(string fileName, string tag)
        {
            if (string.IsNullOrEmpty(tag) || string.IsNullOrEmpty(fileName)) return fileName;
            if (fileName.IndexOf(tag, StringComparison.OrdinalIgnoreCase) >= 0) return fileName;
            var ext = Path.GetExtension(fileName);
            if (string.IsNullOrEmpty(ext)) return fileName + tag;
            return fileName.Substring(0, fileName.Length - ext.Length) + tag + ext;
        }

        private static string SafeAnswerFile(string dir, string name)
        {
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name)) return null;
            if (Path.GetFileName(name) != name) return null;
            var full = Path.GetFullPath(ExamSystem.Common.PathCompat.Combine(dir, name));
            var root = Path.GetFullPath(ExamSystem.Common.PathCompat.Combine(Cfg.DataRoot, "答案归档"));
            if (!UnderRoot(full, root)) return null;
            return File.Exists(full) ? full : null;
        }

        private static string SafeBackupFile(string dir, string rel)
        {
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(rel)) return null;
            if (Path.IsPathRooted(rel) || rel.Contains("..")) return null;
            var full = Path.GetFullPath(ExamSystem.Common.PathCompat.Combine(dir, rel));
            if (!UnderRoot(full, Path.GetFullPath(dir))) return null;
            return File.Exists(full) ? full : null;
        }

        private static bool UnderRoot(string full, string root)
        {
            var r = Path.GetFullPath(root).TrimEnd('\\') + Path.DirectorySeparatorChar;
            return full.StartsWith(r, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>归档答卷等自包含 HTML：用于回看页按网页渲染，而不是当纯文本显示。</summary>
        private static bool LooksHtml(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 15) return false;
            var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 64)).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
            return head.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
                || head.StartsWith("<html", StringComparison.OrdinalIgnoreCase);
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

