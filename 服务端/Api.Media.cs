using System;
using System.Collections.Generic;
using System.Data.SQLite;
using SqlConnection = System.Data.SQLite.SQLiteConnection;
using SqlTransaction = System.Data.SQLite.SQLiteTransaction;
using SqlCommand = System.Data.SQLite.SQLiteCommand;
using System.IO;
using System.Net;
using ExamSystem.Common;

namespace ExamSystem.Server
{
    public static partial class Api
    {
        // ==================== 图片媒体库 ====================
        // 题目正文、选项、答案、解析、考生主观题作答里的图片统一存 Media 表（主库+备份库同 Id），
        // 文本里用 [[img:Id]] 占位，渲染时替换为 /api/media/Id?token=...

        private const int MediaMaxBytes = 10 * 1024 * 1024;

        private static string MimeOf(string name, string ext)
        {
            ext = (ext ?? "").ToLowerInvariant();
            if (ext.StartsWith(".")) ext = ext.Substring(1);
            switch (ext)
            {
                case "png": return "image/png";
                case "jpg":
                case "jpeg": return "image/jpeg";
                case "gif": return "image/gif";
                case "bmp": return "image/bmp";
                case "webp": return "image/webp";
                default: return "application/octet-stream";
            }
        }

        private static byte[] DecodeBase64Image(string base64)
        {
            if (string.IsNullOrEmpty(base64)) return null;
            var comma = base64.IndexOf(',');
            if (base64.StartsWith("data:") && comma > 0) base64 = base64.Substring(comma + 1);
            return Convert.FromBase64String(base64);
        }

        private static int SaveMedia(string name, string ext, byte[] bytes, string owner)
        {
            var mime = MimeOf(name, ext);
            int id;
            using (var c = Db.OpenMain())
            {
                Db.Exec(c, "INSERT INTO Media(Name,Mime,Bytes,SizeBytes,Owner) VALUES(@p0,@p1,@p2,@p3,@p4)", name, mime, bytes, bytes.Length, owner);
                id = Convert.ToInt32(Db.Query(c, "SELECT last_insert_rowid() id")[0]["id"]);
            }
            try
            {
                using (var b = Db.OpenBak())
                {
                    Db.Exec(b, "INSERT INTO Media(Id,Name,Mime,Bytes,SizeBytes,Owner) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)",
                        id, name, mime, bytes, bytes.Length, owner);
                }
            }
            catch (Exception ex) { Db.Log("图片写入备份库失败: " + ex.Message); }
            return id;
        }

        /// <summary>教师端上传图片：{name, ext, base64} → {id, url}</summary>
        private static void MediaUpload(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var name = Conv.Get<string>(b, "name", "image.png");
            var ext = Conv.Get<string>(b, "ext", Path.GetExtension(name));
            var base64 = Conv.Get<string>(b, "base64", "");
            if (string.IsNullOrEmpty(base64)) { Fail(ctx, "图片内容为空"); return; }
            byte[] bytes;
            try { bytes = DecodeBase64Image(base64); }
            catch { Fail(ctx, "图片数据损坏，请重新复制或选择文件"); return; }
            if (bytes == null || bytes.Length == 0) { Fail(ctx, "图片内容为空"); return; }
            if (bytes.Length > MediaMaxBytes) { Fail(ctx, "单张图片不能超过 10MB"); return; }

            var id = SaveMedia(name, ext, bytes, "teacher");
            Ok(ctx, new Dictionary<string, object>
            {
                { "id", id }, { "size", bytes.Length }, { "url", "/api/media/" + id }
            });
        }

        /// <summary>考生端上传图片（主观题作答插图）</summary>
        private static void ClientMediaUpload(HttpListenerContext ctx)
        {
            var t = StudentToken(ctx);
            if (t == null) return;
            var b = Body(ctx);
            var name = Conv.Get<string>(b, "name", "image.png");
            var ext = Conv.Get<string>(b, "ext", Path.GetExtension(name));
            var base64 = Conv.Get<string>(b, "base64", "");
            if (string.IsNullOrEmpty(base64)) { Fail(ctx, "图片内容为空"); return; }
            byte[] bytes;
            try { bytes = DecodeBase64Image(base64); }
            catch { Fail(ctx, "图片数据损坏"); return; }
            if (bytes == null || bytes.Length == 0) { Fail(ctx, "图片内容为空"); return; }
            if (bytes.Length > 5 * 1024 * 1024) { Fail(ctx, "单张图片不能超过 5MB"); return; }

            int qid = Conv.Get<int>(b, "questionId", 0);
            var id = SaveMedia(name, ext, bytes, "student:" + t.StudentCode);
            Ok(ctx, new Dictionary<string, object>
            {
                { "id", id }, { "size", bytes.Length }, { "url", "/api/media/" + id }, { "questionId", qid }
            });
        }

        /// <summary>GET /api/media/{id}?token=... 输出图片原始字节</summary>
        private static void MediaGet(HttpListenerContext ctx, string path)
        {
            var seg = path.Substring("/api/media/".Length).Trim('/');
            int id;
            try { id = Convert.ToInt32(seg); } catch { ctx.Response.StatusCode = 400; ctx.Response.Close(); return; }

            var rows = Db.Query("SELECT Name,Mime,Bytes,SizeBytes FROM Media WHERE Id=@p0", id);
            if (rows.Count == 0) { ctx.Response.StatusCode = 404; ctx.Response.Close(); return; }

            var bytes = rows[0]["Bytes"] as byte[];
            var mime = Db.Val<string>(rows[0], "Mime");
            if (bytes == null) { ctx.Response.StatusCode = 404; ctx.Response.Close(); return; }
            ctx.Response.ContentType = string.IsNullOrEmpty(mime) ? "application/octet-stream" : mime;
            ctx.Response.Headers["Cache-Control"] = "public, max-age=86400";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }
    }
}
