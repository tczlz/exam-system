using System;
using System.Collections.Generic;
using System.Data.SQLite;
using SqlConnection = System.Data.SQLite.SQLiteConnection;
using SqlTransaction = System.Data.SQLite.SQLiteTransaction;
using SqlCommand = System.Data.SQLite.SQLiteCommand;
using System.Net;
using ExamSystem.Common;

namespace ExamSystem.Server
{
    /// <summary>题库目录（多级文件夹）与题目编辑/移动/回收站</summary>
    internal static class Folder
    {
        /// <summary>按 “/计算机/子目录” 这样的路径创建（或复用）文件夹，返回最末级 Id</summary>
        public static int? EnsurePath(SqlConnection c, string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var p = path.Replace('\\', '/').Trim();
            var parts = p.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return null;
            int? parent = null;
            foreach (var name in parts)
            {
                var t = name.Trim();
                if (t.Length == 0) continue;
                parent = EnsureChild(c, parent, t);
            }
            return parent;
        }

        /// <summary>按完整路径恢复目录：同名目录已存在（哪怕在回收站）就恢复它，不存在则新建；返回最末级 Id</summary>
        public static int RestorePath(SqlConnection c, string path)
        {
            if (string.IsNullOrEmpty(path)) return 0;
            var parts = path.Replace('\\', '/').Trim().Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            int parentId = 0;
            foreach (var raw in parts)
            {
                var name = raw.Trim();
                if (name.Length == 0) continue;
                List<Dictionary<string, object>> rows = parentId > 0
                    ? Db.Query(c, "SELECT Id,Status FROM Folders WHERE Name=@p0 AND ParentId=@p1", name, parentId)
                    : Db.Query(c, "SELECT Id,Status FROM Folders WHERE Name=@p0 AND ParentId IS NULL", name);
                if (rows.Count > 0)
                {
                    int id = Db.Val<int>(rows[0], "Id");
                    if (!string.Equals(Db.Val<string>(rows[0], "Status"), "active", StringComparison.OrdinalIgnoreCase))
                        Db.ExecBoth("UPDATE Folders SET Status='active', DeletedAt=NULL WHERE Id=@p0", id);
                    parentId = id;
                }
                else
                {
                    parentId = EnsureChild(c, parentId > 0 ? (int?)parentId : null, name);
                }
            }
            return parentId;
        }

        /// <summary>把某文件夹及其已删除的上级目录恢复为在册状态</summary>
        public static void RestoreChain(SqlConnection c, int folderId)
        {
            int cur = folderId, guard = 0;
            while (cur > 0 && guard++ < 50)
            {
                var r = Db.Query(c, "SELECT ParentId,Status FROM Folders WHERE Id=@p0", cur);
                if (r.Count == 0) break;
                if (!string.Equals(Db.Val<string>(r[0], "Status"), "active", StringComparison.OrdinalIgnoreCase))
                    Db.ExecBoth("UPDATE Folders SET Status='active', DeletedAt=NULL WHERE Id=@p0", cur);
                object pid = r[0]["ParentId"];
                if (pid == null || pid == DBNull.Value) break;
                cur = Convert.ToInt32(pid);
            }
        }

        public static int EnsureChild(SqlConnection c, int? parentId, string name)
        {
            object pid = parentId.HasValue ? (object)parentId.Value : DBNull.Value;
            var rows = parentId.HasValue
                ? Db.Query(c, "SELECT Id FROM Folders WHERE Name=@p0 AND ParentId=@p1 AND Status='active'", name, parentId.Value)
                : Db.Query(c, "SELECT Id FROM Folders WHERE Name=@p0 AND ParentId IS NULL AND Status='active'", name);
            if (rows.Count > 0) return Db.Val<int>(rows[0], "Id");

            Db.Exec(c, "INSERT INTO Folders(ParentId,Name,Status) VALUES(@p0,@p1,'active')", pid, name);
            return Convert.ToInt32(Db.Query(c, "SELECT last_insert_rowid() id")[0]["id"]);
        }

        /// <summary>取某文件夹及其全部子孙文件夹的 Id 集合</summary>
        public static List<int> Descendants(SqlConnection c, int rootId)
        {
            var all = Db.Query(c, "SELECT Id,ParentId FROM Folders WHERE Status='active'");
            var map = new Dictionary<int, int?>();
            foreach (var r in all)
            {
                int id = Db.Val<int>(r, "Id");
                object pid = r.ContainsKey("ParentId") ? r["ParentId"] : null;
                map[id] = (pid == null || pid == DBNull.Value) ? (int?)null : Convert.ToInt32(pid);
            }
            var result = new List<int>();
            foreach (var id in map.Keys)
            {
                int cur = id;
                int guard = 0;
                while (guard++ < 50)
                {
                    if (cur == rootId) { result.Add(id); break; }
                    int? p;
                    if (!map.TryGetValue(cur, out p) || !p.HasValue) break;
                    cur = p.Value;
                }
            }
            return result;
        }

        /// <summary>用“Id→ParentId”映射取某文件夹及其全部子孙</summary>
        public static List<int> DescendantsByMap(Dictionary<int, int?> map, int rootId)
        {
            var result = new List<int>();
            foreach (var id in map.Keys)
            {
                int cur = id, guard = 0;
                while (guard++ < 50)
                {
                    if (cur == rootId) { result.Add(id); break; }
                    int? p;
                    if (!map.TryGetValue(cur, out p) || !p.HasValue) break;
                    cur = p.Value;
                }
            }
            return result;
        }

        public static string PathOf(SqlConnection c, int folderId)
        {
            var names = new List<string>();
            int cur = folderId, guard = 0;
            while (cur > 0 && guard++ < 50)
            {
                var rows = Db.Query(c, "SELECT Id,Name,ParentId FROM Folders WHERE Id=@p0", cur);
                if (rows.Count == 0) break;
                names.Insert(0, Db.Val<string>(rows[0], "Name"));
                object pid = rows[0]["ParentId"];
                if (pid == null || pid == DBNull.Value) break;
                cur = Convert.ToInt32(pid);
            }
            return string.Join("/", names.ToArray());
        }
    }

    public static partial class Api
    {
        // ==================== 文件夹 ====================

        public static void FolderList(HttpListenerContext ctx)
        {
            if (Qi(ctx, "deleted", 0) == 1) { FolderDeletedList(ctx); return; }
            var rows = Db.Query("SELECT Id,ParentId,Name,Status FROM Folders WHERE Status='active' ORDER BY Id");
            var qcount = Db.Query("SELECT FolderId,COUNT(1) n FROM Questions WHERE Status='active' GROUP BY FolderId");
            var direct = new Dictionary<int, int>();
            int rootCount = 0;
            foreach (var r in qcount)
            {
                object fid = r.ContainsKey("FolderId") ? r["FolderId"] : null;
                int n = Convert.ToInt32(r["n"]);
                if (fid == null || fid == DBNull.Value) rootCount += n;
                else direct[Convert.ToInt32(fid)] = n;
            }
            var parents = new Dictionary<int, int?>();
            foreach (var r in rows)
            {
                int id = Db.Val<int>(r, "Id");
                object pid = r.ContainsKey("ParentId") ? r["ParentId"] : null;
                parents[id] = (pid == null || pid == DBNull.Value) ? (int?)null : Convert.ToInt32(pid);
            }

            var list = new List<Dictionary<string, object>>();
            foreach (var r in rows)
            {
                int id = Db.Val<int>(r, "Id");
                int total = 0;
                foreach (var sub in Folder.DescendantsByMap(parents, id))
                {
                    int d;
                    if (direct.TryGetValue(sub, out d)) total += d;
                }
                list.Add(new Dictionary<string, object>
                {
                    { "id", id }, { "parentId", r["ParentId"] }, { "name", Db.Val<string>(r, "Name") },
                    { "count", total }, { "direct", direct.ContainsKey(id) ? direct[id] : 0 }
                });
            }
            Ok(ctx, new Dictionary<string, object>
            {
                { "list", list }, { "rootCount", rootCount },
                { "total", Convert.ToInt32(Db.Query("SELECT COUNT(1) n FROM Questions WHERE Status='active'")[0]["n"]) }
            });
        }

        /// <summary>回收站里的文件夹（与题目共用同一个回收站界面）</summary>
        private static void FolderDeletedList(HttpListenerContext ctx)
        {
            var rows = Db.Query(@"SELECT Id,ParentId,Name,Status,CONVERT(NVARCHAR(16),DeletedAt,120) DeletedAt
                                  FROM Folders WHERE Status='deleted' ORDER BY Id DESC");
            var list = new List<Dictionary<string, object>>();
            using (var c = Db.OpenMain())
            {
                foreach (var r in rows)
                {
                    int id = Db.Val<int>(r, "Id");
                    list.Add(new Dictionary<string, object>
                    {
                        { "id", id },
                        { "parentId", r["ParentId"] },
                        { "name", Db.Val<string>(r, "Name") },
                        { "path", Folder.PathOf(c, id) },
                        { "deletedAt", Db.Val<string>(r, "DeletedAt") }
                    });
                }
            }
            Ok(ctx, new Dictionary<string, object> { { "list", list }, { "total", list.Count } });
        }

        /// <summary>恢复文件夹：连同已删除的上级目录一起恢复，回到原来的位置</summary>
        public static void FolderRestore(HttpListenerContext ctx)
        {
            int id = Conv.Get<int>(Body(ctx), "id", 0);
            if (id <= 0) { Fail(ctx, "文件夹参数不正确"); return; }
            using (var c = Db.OpenMain())
            {
                var rows = Db.Query(c, "SELECT Id,ParentId,Status FROM Folders WHERE Id=@p0", id);
                if (rows.Count == 0) { Fail(ctx, "文件夹已不存在，无法恢复"); return; }
                int cur = id, guard = 0;
                while (cur > 0 && guard++ < 50)
                {
                    var r = Db.Query(c, "SELECT ParentId,Status FROM Folders WHERE Id=@p0", cur);
                    if (r.Count == 0) break;
                    if (!string.Equals(Db.Val<string>(r[0], "Status"), "active", StringComparison.OrdinalIgnoreCase))
                        Db.ExecBoth("UPDATE Folders SET Status='active', DeletedAt=NULL WHERE Id=@p0", cur);
                    object pid = r[0]["ParentId"];
                    if (pid == null || pid == DBNull.Value) break;
                    cur = Convert.ToInt32(pid);
                }
                Db.Log("恢复题库文件夹 Id=" + id);
            }
            Ok(ctx, null);
        }

        /// <summary>彻底删除文件夹：仍有子文件夹或“在册”题目时拒绝；回收站题目靠删除时记下的路径重建</summary>
        public static void FolderPurge(HttpListenerContext ctx)
        {
            int id = Conv.Get<int>(Body(ctx), "id", 0);
            if (id <= 0) { Fail(ctx, "文件夹参数不正确"); return; }
            using (var c = Db.OpenMain())
            {
                var kids = Db.Query(c, "SELECT COUNT(1) n FROM Folders WHERE ParentId=@p0", id);
                if (Convert.ToInt32(kids[0]["n"]) > 0) { Fail(ctx, "该文件夹下还有子文件夹（含回收站中的），请先处理子文件夹"); return; }
                var qn = Db.Query(c, "SELECT COUNT(1) n FROM Questions WHERE Status='active' AND FolderId=@p0", id);
                if (Convert.ToInt32(qn[0]["n"]) > 0) { Fail(ctx, "还有在册题目挂在该文件夹下，请先移动或删除这些题目"); return; }
                Db.ExecBoth("DELETE FROM Folders WHERE Id=@p0", id);
                Db.Log("彻底删除题库文件夹 Id=" + id);
            }
            Ok(ctx, null);
        }

        public static void FolderCreate(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var name = Conv.Get<string>(b, "name", "").Trim();
            if (name.Length == 0) { Fail(ctx, "文件夹名称不能为空"); return; }
            if (name.Length > 100) { Fail(ctx, "文件夹名称过长"); return; }
            string parentPath = Conv.Get<string>(b, "parentPath", "");
            int parentId = Conv.Get<int>(b, "parentId", 0);
            using (var c = Db.OpenMain())
            {
                int? pid = parentId > 0 ? (int?)parentId : null;
                if (parentId > 0 && Db.Query(c, "SELECT COUNT(1) n FROM Folders WHERE Id=@p0", parentId)[0]["n"].ToString() == "0")
                { Fail(ctx, "上级文件夹不存在"); return; }
                var dup = pid.HasValue
                    ? Db.Query(c, "SELECT COUNT(1) n FROM Folders WHERE Name=@p0 AND ParentId=@p1 AND Status='active'", name, pid.Value)
                    : Db.Query(c, "SELECT COUNT(1) n FROM Folders WHERE Name=@p0 AND ParentId IS NULL AND Status='active'", name);
                if (Convert.ToInt32(dup[0]["n"]) > 0) { Fail(ctx, "同级已有同名文件夹"); return; }
                int id = Folder.EnsureChild(c, pid, name);
                Db.Log("新建题库文件夹 " + Folder.PathOf(c, id));
                Ok(ctx, new Dictionary<string, object> { { "id", id } });
            }
        }

        public static void FolderRename(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "id", 0);
            var name = Conv.Get<string>(b, "name", "").Trim();
            if (name.Length == 0) { Fail(ctx, "文件夹名称不能为空"); return; }
            var rows = Db.Query("SELECT ParentId FROM Folders WHERE Id=@p0", id);
            if (rows.Count == 0) { Fail(ctx, "文件夹不存在"); return; }
            object pid = rows[0]["ParentId"];
            var dup = (pid == null || pid == DBNull.Value)
                ? Db.Query("SELECT COUNT(1) n FROM Folders WHERE Name=@p0 AND ParentId IS NULL AND Id<>@p1", name, id)
                : Db.Query("SELECT COUNT(1) n FROM Folders WHERE Name=@p0 AND ParentId=@p1 AND Id<>@p2", name, Convert.ToInt32(pid), id);
            if (Convert.ToInt32(dup[0]["n"]) > 0) { Fail(ctx, "同级已有同名文件夹"); return; }
            Db.ExecBoth("UPDATE Folders SET Name=@p0 WHERE Id=@p1", name, id);
            Ok(ctx, null);
        }

        /// <summary>删除文件夹：移入回收站（可恢复）；要求没有在册题目、没有在册子文件夹</summary>
        public static void FolderDelete(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "id", 0);
            if (id <= 0) { Fail(ctx, "文件夹参数不正确"); return; }
            using (var c = Db.OpenMain())
            {
                var rows = Db.Query(c, "SELECT Status FROM Folders WHERE Id=@p0", id);
                if (rows.Count == 0) { Fail(ctx, "文件夹不存在"); return; }
                var sub = Folder.Descendants(c, id);
                var qn = Db.Query(c, "SELECT COUNT(1) n FROM Questions WHERE Status='active' AND FolderId IN (" + ExamSystem.Common.TextCompat.JoinInts(sub) + ")");
                if (Convert.ToInt32(qn[0]["n"]) > 0) { Fail(ctx, "该文件夹（含子文件夹）下还有题目，请先移动或删除题目"); return; }
                if (sub.Count > 1) { Fail(ctx, "该文件夹下还有子文件夹，请先删除子文件夹"); return; }
                Db.ExecBoth("UPDATE Folders SET Status='deleted', DeletedAt=GETDATE() WHERE Id=@p0", id);
                Db.Log("删除题库文件夹（进回收站） " + Folder.PathOf(c, id));
            }
            Ok(ctx, null);
        }

        public static void FolderMove(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "id", 0);
            int parentId = Conv.Get<int>(b, "parentId", 0);
            if (id == parentId) { Fail(ctx, "不能移动到自身"); return; }
            using (var c = Db.OpenMain())
            {
                if (parentId > 0)
                {
                    if (Folder.Descendants(c, id).Contains(parentId)) { Fail(ctx, "不能移动到自己的子文件夹"); return; }
                }
                Db.Exec(c, "UPDATE Folders SET ParentId=@p0 WHERE Id=@p1", parentId > 0 ? (object)parentId : DBNull.Value, id);
            }
            Ok(ctx, null);
        }

        // ==================== 题目：编辑 / 移动 / 回收站 ====================

        public static void QUpdate(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "id", 0);
            var rows = Db.Query("SELECT Id,QType FROM Questions WHERE Id=@p0", id);
            if (rows.Count == 0) { Fail(ctx, "题目不存在"); return; }
            var type = Conv.Get<string>(b, "type", Db.Val<string>(rows[0], "QType"));
            if (Array.IndexOf(ValidTypes, type) < 0) { Fail(ctx, "题型不正确"); return; }
            var stem = Conv.Get<string>(b, "stem", "").Trim();
            if (stem.Length == 0) { Fail(ctx, "题干不能为空"); return; }

            var options = b.ContainsKey("options") ? Conv.List(b, "options") : new List<Dictionary<string, object>>();
            string optionsJson = Conv.ToJson(new Dictionary<string, object> { { "list", options } });
            string answerJson;
            if (type == "single" || type == "multi" || type == "judge")
            {
                var keys = Conv.StrArray(b, "keys");
                if (keys.Length == 0) { Fail(ctx, "标准答案不能为空"); return; }
                answerJson = Conv.ToJson(new Dictionary<string, object> { { "keys", keys } });
            }
            else if (type == "fill")
            {
                if (!b.ContainsKey("blanks")) { Fail(ctx, "填空题需要给出可接受答案"); return; }
                answerJson = Conv.ToJson(new Dictionary<string, object>
                {
                    { "blanks", b["blanks"] },
                    { "ignoreCase", b.ContainsKey("ignoreCase") ? b["ignoreCase"] : new List<object>() },
                    { "ignoreOrder", b.ContainsKey("ignoreOrder") ? b["ignoreOrder"] : false },
                    { "manual", b.ContainsKey("manual") ? b["manual"] : false }
                });
            }
            else
            {
                answerJson = Conv.ToJson(new Dictionary<string, object> { { "reference", Conv.Get<string>(b, "reference", "") } });
            }

            int folderId = Conv.Get<int>(b, "folderId", 0);
            using (var c = Db.OpenMain())
            {
                var display = Conv.Get<string>(b, "display", DefaultDisplay(type));
                Db.Exec(c, @"UPDATE Questions SET QType=@p0, DisplayName=@p1, Stem=@p2, OptionsJson=@p3, AnswerJson=@p4,
                    Score=NULL, FolderId=@p5, Difficulty=@p6, Knowledge=@p7, Tags=@p8, Analysis=@p9 WHERE Id=@p10",
                    type, display, stem, optionsJson, answerJson,
                    folderId > 0 ? (object)folderId : DBNull.Value,
                    Conv.Get<string>(b, "difficulty", null), Conv.Get<string>(b, "knowledge", null),
                    Conv.Get<string>(b, "tags", null), Conv.Get<string>(b, "analysis", null), id);
                Db.Log("修改题目 Id=" + id);
            }
            Ok(ctx, null);
        }

        public static void QMove(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var ids = IDS(b);
            if (ids.Count == 0) { Fail(ctx, "请选择要移动的题目"); return; }
            int folderId = Conv.Get<int>(b, "folderId", 0);
            using (var c = Db.OpenMain())
            {
                if (folderId > 0 && Db.Query(c, "SELECT COUNT(1) n FROM Folders WHERE Id=@p0", folderId)[0]["n"].ToString() == "0")
                { Fail(ctx, "目标文件夹不存在"); return; }
                foreach (var id in ids)
                    Db.Exec(c, "UPDATE Questions SET FolderId=@p0 WHERE Id=@p1", folderId > 0 ? (object)folderId : DBNull.Value, id);
                Db.Log("移动题目 " + ids.Count + " 道到文件夹 " + (folderId > 0 ? folderId.ToString() : "根目录"));
            }
            Ok(ctx, new Dictionary<string, object> { { "moved", ids.Count } });
        }

        public static void QSoftDelete(HttpListenerContext ctx)
        {
            var ids = IDS(Body(ctx));
            if (ids.Count == 0) { Fail(ctx, "请选择要删除的题目"); return; }
            using (var c = Db.OpenMain())
            {
                foreach (var id in ids)
                {
                    var r = Db.Query(c, "SELECT FolderId FROM Questions WHERE Id=@p0 AND Status='active'", id);
                    if (r.Count == 0) continue;
                    object fidObj = r[0]["FolderId"];
                    string path = (fidObj == null || fidObj == DBNull.Value) ? null : Folder.PathOf(c, Convert.ToInt32(fidObj));
                    Db.Exec(c, "UPDATE Questions SET Status='deleted', DeletedAt=GETDATE(), TrashFolderPath=@p0 WHERE Id=@p1", path, id);
                }
                Db.Log("删除题目 " + ids.Count + " 道（进回收站）");
            }
            Ok(ctx, new Dictionary<string, object> { { "deleted", ids.Count } });
        }

        /// <summary>恢复题目：回到原文件夹；原文件夹已被彻底删掉时按删除时记下的路径重建</summary>
        public static void QRestore(HttpListenerContext ctx)
        {
            var ids = IDS(Body(ctx));
            if (ids.Count == 0) { Fail(ctx, "请选择要恢复的题目"); return; }
            using (var c = Db.OpenMain())
            {
                foreach (var id in ids)
                {
                    var r = Db.Query(c, "SELECT FolderId,TrashFolderPath FROM Questions WHERE Id=@p0 AND Status='deleted'", id);
                    if (r.Count == 0) continue;
                    string snap = Db.Val<string>(r[0], "TrashFolderPath");
                    object fidObj = r[0]["FolderId"];
                    int? fid = (fidObj == null || fidObj == DBNull.Value) ? (int?)null : Convert.ToInt32(fidObj);

                    int target = 0;
                    if (!string.IsNullOrEmpty(snap))
                    {
                        target = Folder.RestorePath(c, snap);
                    }
                    else if (fid.HasValue)
                    {
                        var fr = Db.Query(c, "SELECT Id FROM Folders WHERE Id=@p0", fid.Value);
                        if (fr.Count > 0) { Folder.RestoreChain(c, fid.Value); target = fid.Value; }
                    }
                    Db.Exec(c, "UPDATE Questions SET Status='active', DeletedAt=NULL, TrashFolderPath=NULL, FolderId=@p0 WHERE Id=@p1",
                        target > 0 ? (object)target : DBNull.Value, id);
                }
                Db.Log("恢复题目 " + ids.Count + " 道");
            }
            Ok(ctx, new Dictionary<string, object> { { "restored", ids.Count } });
        }

        /// <summary>彻底删除题目：已被考试使用的题目不允许物理删除，避免阅卷/归档数据对不上</summary>
        public static void QPurge(HttpListenerContext ctx)
        {
            var ids = IDS(Body(ctx));
            if (ids.Count == 0) { Fail(ctx, "请选择要彻底删除的题目"); return; }
            using (var c = Db.OpenMain())
            {
                foreach (var id in ids)
                {
                    var used = Db.Query(c, @"SELECT COUNT(1) n FROM PaperItems pi JOIN Sessions se ON se.PaperId=pi.PaperId
                                             WHERE pi.QuestionId=@p0", id);
                    if (Convert.ToInt32(used[0]["n"]) > 0)
                    {
                        Fail(ctx, "第 " + id + " 题已被考试使用（" + used[0]["n"] + " 次），为保住阅卷与考试数据，不能彻底删除；可先删除相关考试再清空");
                        return;
                    }
                }
                foreach (var id in ids)
                {
                    Db.Exec(c, "DELETE FROM PaperItems WHERE QuestionId=@p0", id);
                    Db.Exec(c, "DELETE FROM Questions WHERE Id=@p0", id);
                }
                Db.Log("彻底删除题目 " + ids.Count + " 道");
            }
            Ok(ctx, null);
        }
    }
}
