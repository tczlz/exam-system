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
    /// <summary>班级与考生名册：分班管理、导入、修改、批量删除/转移、回收站与彻底清空</summary>
    public static partial class Api
    {
        private const string StudentTemplateName = "考生信息导入格式.xlsx";

        // ==================== 模板下载 ====================

        public static void StudentTemplate(HttpListenerContext ctx)
        {
            var path = ExamSystem.Common.PathCompat.Combine(AppDomain.CurrentDomain.BaseDirectory, "www", "template", StudentTemplateName);
            if (!File.Exists(path)) path = ExamSystem.Common.PathCompat.Combine(AppDomain.CurrentDomain.BaseDirectory, "template", StudentTemplateName);
            if (!File.Exists(path)) { Fail(ctx, "服务端缺少考生信息导入模板文件"); return; }
            var bytes = File.ReadAllBytes(path);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
            ctx.Response.AddHeader("Content-Disposition", "attachment; filename*=UTF-8''" + Uri.EscapeDataString(StudentTemplateName));
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.Close();
        }

        // ==================== 班级 ====================

        private static void ClassList(HttpListenerContext ctx)
        {
            var rows = Db.Query(@"SELECT c.Id,c.Name,c.Note,c.Status,c.ArchivedAt,
                (SELECT COUNT(1) FROM Students s WHERE s.ClassId=c.Id AND s.Status='active') ActiveCount,
                (SELECT COUNT(1) FROM Students s WHERE s.ClassId=c.Id AND s.Status='deleted') DeletedCount
                FROM Classes c ORDER BY c.Id");
            var active = new List<Dictionary<string, object>>();
            var archived = new List<Dictionary<string, object>>();
            var deleted = new List<Dictionary<string, object>>();
            foreach (var r in rows)
            {
                var st = Db.Val<string>(r, "Status");
                if (st == "archived") archived.Add(r);
                else if (st == "deleted") deleted.Add(r);
                else active.Add(r);
            }
            var unassigned = Db.Query(@"SELECT
                (SELECT COUNT(1) FROM Students s WHERE s.Status='active' AND (s.ClassId IS NULL OR s.ClassId NOT IN (SELECT Id FROM Classes))) n1,
                (SELECT COUNT(1) FROM Students s WHERE s.Status='deleted' AND (s.ClassId IS NULL OR s.ClassId NOT IN (SELECT Id FROM Classes))) n2");
            Ok(ctx, new Dictionary<string, object>
            {
                { "active", active }, { "archived", archived }, { "deleted", deleted },
                { "unassignedActive", unassigned.Count > 0 ? unassigned[0]["n1"] : 0 },
                { "unassignedDeleted", unassigned.Count > 0 ? unassigned[0]["n2"] : 0 }
            });
        }

        private static void ClassCreate(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var name = Conv.Get<string>(b, "name", "").Trim();
            if (name.Length == 0) { Fail(ctx, "班级名称不能为空"); return; }
            if (name.Length > 50) { Fail(ctx, "班级名称过长（最多 50 字）"); return; }
            var exists = Db.Query("SELECT COUNT(1) n FROM Classes WHERE Name=@p0 AND Status<>'deleted'", name);
            if (Convert.ToInt32(exists[0]["n"]) > 0) { Fail(ctx, "已存在同名班级"); return; }
            using (var c = Db.OpenMain())
            {
                Db.Exec(c, "INSERT INTO Classes(Name,Note,Status) VALUES(@p0,@p1,'active')", name, Conv.Get<string>(b, "note", null));
                var id = Convert.ToInt32(Db.Query(c, "SELECT MAX(Id) Id FROM Classes")[0]["Id"]);
                Db.Log("新建班级 " + name);
                Ok(ctx, new Dictionary<string, object> { { "id", id } });
            }
        }

        private static void ClassUpdate(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "id", 0);
            var name = Conv.Get<string>(b, "name", "").Trim();
            if (name.Length == 0) { Fail(ctx, "班级名称不能为空"); return; }
            var dup = Db.Query("SELECT COUNT(1) n FROM Classes WHERE Name=@p0 AND Id<>@p1 AND Status<>'deleted'", name, id);
            if (Convert.ToInt32(dup[0]["n"]) > 0) { Fail(ctx, "已存在同名班级"); return; }
            Db.ExecBoth("UPDATE Classes SET Name=@p0, Note=@p1 WHERE Id=@p2", name, Conv.Get<string>(b, "note", null), id);
            Db.ExecBoth("UPDATE Students SET ClassName=@p0 WHERE ClassId=@p1", name, id);
            Db.Log("修改班级 " + name);
            Ok(ctx, null);
        }

        private static void ClassArchive(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "id", 0);
            var rows = Db.Query("SELECT Id,Status FROM Classes WHERE Id=@p0", id);
            if (rows.Count == 0) { Fail(ctx, "班级不存在"); return; }
            var cur = Db.Val<string>(rows[0], "Status");
            if (cur != "active") { Fail(ctx, "只有正常状态的班级才能停用"); return; }
            var running = CountClassInRunningSession(id);
            if (running > 0) { Fail(ctx, "该班级有考生正在进行中的考试，暂不能停用"); return; }
            Db.ExecBoth("UPDATE Classes SET Status='archived', ArchivedAt=GETDATE() WHERE Id=@p0", id);
            Db.Log("归档班级 Id=" + id);
            Ok(ctx, null);
        }

        private static void ClassRestore(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "id", 0);
            var rows = Db.Query("SELECT Id,Status FROM Classes WHERE Id=@p0", id);
            if (rows.Count == 0) { Fail(ctx, "班级不存在"); return; }
            var cur = Db.Val<string>(rows[0], "Status");
            if (cur == "active") { Ok(ctx, null); return; }

            using (var c = Db.OpenMain())
            {
                Db.Exec(c, "UPDATE Classes SET Status='active', ArchivedAt=NULL WHERE Id=@p0", id);
                if (cur == "deleted")
                    Db.Exec(c, "UPDATE Students SET Status='active', DeletedAt=NULL WHERE ClassId=@p0 AND Status='deleted'", id);
                Db.Log("恢复班级 Id=" + id + "（原状态 " + cur + "）");
            }
            Ok(ctx, null);
        }

        /// <summary>删除班级（进回收站，可恢复）：连同班内考生一起进回收站</summary>
        private static void ClassDelete(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "id", 0);
            var rows = Db.Query("SELECT Id,Status FROM Classes WHERE Id=@p0", id);
            if (rows.Count == 0) { Fail(ctx, "班级不存在"); return; }
            if (Db.Val<string>(rows[0], "Status") == "deleted") { Ok(ctx, null); return; }
            var running = CountClassInRunningSession(id);
            if (running > 0) { Fail(ctx, "该班级有考生正在进行中的考试，请先结束考试再删除"); return; }

            using (var c = Db.OpenMain())
            {
                Db.Exec(c, "UPDATE Classes SET Status='deleted' WHERE Id=@p0", id);
                Db.Exec(c, "UPDATE Students SET Status='deleted', DeletedAt=GETDATE() WHERE ClassId=@p0 AND Status='active'", id);
                Db.Log("删除班级（回收站）Id=" + id);
            }
            Ok(ctx, null);
        }

        /// <summary>彻底清空班级：班级、班内考生及其考试数据全部物理删除</summary>
        private static void ClassPurge(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "id", 0);
            var rows = Db.Query("SELECT Id,Name FROM Classes WHERE Id=@p0", id);
            if (rows.Count == 0) { Ok(ctx, null); return; }

            using (var c = Db.OpenMain())
            {
                var ids = new List<int>();
                foreach (var s in Db.Query(c, "SELECT Id FROM Students WHERE ClassId=@p0", id)) ids.Add(Db.Val<int>(s, "Id"));
                foreach (var sid in ids)
                    if (InLiveSession(c, sid)) { Fail(ctx, "该班级有考生正在进行或待开考的考试，请先结束考试再彻底清空"); return; }
                PurgeStudents(c, ids);
                Db.Exec(c, "DELETE FROM Classes WHERE Id=@p0", id);
                Db.Log("彻底清空班级 " + Db.Val<string>(rows[0], "Name") + "（含考生 " + ids.Count + " 人）");
            }
            Ok(ctx, new Dictionary<string, object> { { "purged", true } });
        }

        private static int CountClassInRunningSession(int classId)
        {
            var rows = Db.Query(@"SELECT COUNT(1) n FROM SessionStudents ss
                JOIN Students st ON st.Id=ss.StudentId JOIN Sessions se ON se.Id=ss.SessionId
                WHERE st.ClassId=@p0 AND se.Status IN ('running','scheduled','prep')", classId);
            return Convert.ToInt32(rows[0]["n"]);
        }

        // ==================== 考生 ====================

        private static void StudentList(HttpListenerContext ctx)
        {
            int classId = Qi(ctx, "classId", -2);   // -2=全部，-1=未分班，>0=指定班级
            int deleted = Qi(ctx, "deleted", 0);
            string keyword = Qs(ctx, "keyword", "").Trim();
            var conds = new List<string>();
            var args = new List<object>();
            conds.Add(deleted == 1 ? "s.Status='deleted'" : "s.Status='active'");
            if (classId == -1) conds.Add("(s.ClassId IS NULL OR s.ClassId NOT IN (SELECT Id FROM Classes WHERE Status<>'deleted'))");
            else if (classId > 0) conds.Add("s.ClassId=" + classId);
            if (keyword.Length > 0)
            {
                conds.Add("(s.Code LIKE @p0 OR s.Name LIKE @p0 OR IFNULL(s.Major,'') LIKE @p0 OR IFNULL(c.Name,'') LIKE @p0)");
                args.Add("%" + keyword + "%");
            }

            var rows = Db.Query(@"SELECT s.Id,s.Code,s.Name,s.Major,s.ClassName,s.ClassId,s.Pwd,s.Status,
                CONVERT(NVARCHAR(20),s.DeletedAt,120) DeletedAt,c.Name SysClass
                FROM Students s LEFT JOIN Classes c ON c.Id=s.ClassId
                WHERE " + string.Join(" AND ", conds.ToArray()) + " ORDER BY s.Code", args.ToArray());
            Ok(ctx, new Dictionary<string, object> { { "list", rows }, { "total", rows.Count } });
        }

        /// <summary>新增单个考生</summary>
        private static void StudentCreate(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var code = Conv.Get<string>(b, "code", "").Trim();
            var name = Conv.Get<string>(b, "name", "").Trim();
            if (code.Length == 0) { Fail(ctx, "学号不能为空"); return; }
            if (name.Length == 0) { Fail(ctx, "姓名不能为空"); return; }
            var dup = Db.Query("SELECT COUNT(1) n FROM Students WHERE Code=@p0", code);
            if (Convert.ToInt32(dup[0]["n"]) > 0) { Fail(ctx, "该学号已存在（含回收站中的考生）"); return; }

            int classId = Conv.Get<int>(b, "classId", 0);
            string className = null;
            if (classId > 0)
            {
                var classes = Db.Query("SELECT Name FROM Classes WHERE Id=@p0 AND Status='active'", classId);
                if (classes.Count == 0) { Fail(ctx, "所选班级不存在或已停用"); return; }
                className = Db.Val<string>(classes[0], "Name");
            }

            var pwd = Conv.Get<string>(b, "pwd", "").Trim();
            if (pwd.Length == 0) pwd = code;
            var major = Conv.Get<string>(b, "major", "").Trim();
            Db.ExecBoth("INSERT INTO Students(Code,Name,Major,ClassName,ClassId,Pwd,Status) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,'active')",
                code, name, major.Length > 0 ? (object)major : null, className,
                classId > 0 ? (object)classId : DBNull.Value, pwd);
            Db.Log("新增考生 " + code);
            Ok(ctx, null);
        }

        private static void StudentUpdate(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            int id = Conv.Get<int>(b, "id", 0);
            var code = Conv.Get<string>(b, "code", "").Trim();
            var name = Conv.Get<string>(b, "name", "").Trim();
            if (code.Length == 0) { Fail(ctx, "学号不能为空"); return; }
            if (name.Length == 0) { Fail(ctx, "姓名不能为空"); return; }
            var dup = Db.Query("SELECT COUNT(1) n FROM Students WHERE Code=@p0 AND Id<>@p1", code, id);
            if (Convert.ToInt32(dup[0]["n"]) > 0) { Fail(ctx, "该学号已被其他考生占用"); return; }
            int classId = Conv.Get<int>(b, "classId", 0);
            string className = null;
            if (classId > 0)
            {
                var classes = Db.Query("SELECT Name,Status FROM Classes WHERE Id=@p0", classId);
                if (classes.Count == 0) { Fail(ctx, "所选班级不存在"); return; }
                if (Db.Val<string>(classes[0], "Status") == "deleted") { Fail(ctx, "所选班级已删除，不能选择"); return; }
                className = Db.Val<string>(classes[0], "Name");
            }
            var pwd = Conv.Get<string>(b, "pwd", "");
            if (pwd.Length == 0) pwd = code;
            Db.ExecBoth("UPDATE Students SET Code=@p0, Name=@p1, Major=@p2, ClassName=@p3, ClassId=@p4, Pwd=@p5 WHERE Id=@p6",
                code, name, Conv.Get<string>(b, "major", null), className,
                classId > 0 ? (object)classId : DBNull.Value, pwd, id);
            Db.Log("修改考生 " + code);
            Ok(ctx, null);
        }

        private static List<int> IDS(Dictionary<string, object> body, string key = "ids")
        {
            var ids = new List<int>();
            if (body.ContainsKey(key))
            {
                foreach (var x in Conv.Items(body[key]))
                {
                    int v;
                    if (int.TryParse(Convert.ToString(x), out v) && v > 0) ids.Add(v);
                }
            }
            if (ids.Count == 0)
            {
                int single = Conv.Get<int>(body, "id", 0);
                if (single > 0) ids.Add(single);
            }
            return ids;
        }

        /// <summary>批量删除考生（进回收站，可恢复）</summary>
        private static void StudentDelete(HttpListenerContext ctx)
        {
            var ids = IDS(Body(ctx));
            if (ids.Count == 0) { Fail(ctx, "请选择要删除的考生"); return; }
            int done = 0, blocked = 0;
            using (var c = Db.OpenMain())
            {
                foreach (var id in ids)
                {
                    if (InLiveSession(c, id)) { blocked++; continue; }
                    Db.Exec(c, "UPDATE Students SET Status='deleted', DeletedAt=GETDATE() WHERE Id=@p0 AND Status='active'", id);
                    done++;
                }
            }
            Db.Log("批量删除考生 " + done + " 人（进回收站），跳过 " + blocked);
            Ok(ctx, new Dictionary<string, object> { { "deleted", done }, { "blocked", blocked } });
        }

        private static void StudentRestore(HttpListenerContext ctx)
        {
            var ids = IDS(Body(ctx));
            if (ids.Count == 0) { Fail(ctx, "请选择要恢复的考生"); return; }
            int done = 0;
            using (var c = Db.OpenMain())
            {
                foreach (var id in ids)
                {
                    Db.Exec(c, "UPDATE Students SET Status='active', DeletedAt=NULL WHERE Id=@p0 AND Status='deleted'", id);
                    done++;
                }
            }
            Db.Log("恢复考生 " + done + " 人");
            Ok(ctx, new Dictionary<string, object> { { "restored", done } });
        }

        /// <summary>彻底清空考生：物理删除考生与其全部考试数据（答卷、成绩、违规、附件），以及因此变空的考试及其试卷</summary>
        private static void StudentPurge(HttpListenerContext ctx)
        {
            var ids = IDS(Body(ctx));
            if (ids.Count == 0) { Fail(ctx, "请选择要彻底清空的考生"); return; }
            using (var c = Db.OpenMain())
            {
                foreach (var id in ids)
                    if (InLiveSession(c, id)) { Fail(ctx, "选中的考生里有正在进行或待开考的考试，请先结束考试再彻底清空"); return; }
                PurgeStudents(c, ids);
                Db.Log("彻底清空考生 " + ids.Count + " 人");
            }
            Ok(ctx, null);
        }

        /// <summary>批量转移班级</summary>
        private static void StudentTransfer(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var ids = IDS(b);
            if (ids.Count == 0) { Fail(ctx, "请选择要转移的考生"); return; }
            int classId = Conv.Get<int>(b, "classId", 0);   // 0 表示转到“未分班”
            string className = null;
            if (classId > 0)
            {
                var cls = Db.Query("SELECT Id,Name,Status FROM Classes WHERE Id=@p0", classId);
                if (cls.Count == 0) { Fail(ctx, "目标班级不存在"); return; }
                if (Db.Val<string>(cls[0], "Status") == "deleted") { Fail(ctx, "目标班级已删除，不能转入"); return; }
                className = Db.Val<string>(cls[0], "Name");
            }
            using (var c = Db.OpenMain())
            {
                foreach (var id in ids)
                    Db.Exec(c, "UPDATE Students SET ClassId=@p0, ClassName=@p1 WHERE Id=@p2",
                        classId > 0 ? (object)classId : DBNull.Value,
                        classId > 0 ? (object)className : DBNull.Value, id);
                Db.Log("转移考生 " + ids.Count + " 人到班级 " + (classId > 0 ? classId.ToString() : "未分班"));
            }
            Ok(ctx, new Dictionary<string, object> { { "moved", ids.Count } });
        }

        // ==================== 名册导入（.xlsx/.xls）====================

        internal static List<XlsSheet> ReadWorkbook(byte[] bytes, string ext)
        {
            if (ext == ".xlsx") return XlsxReader.Read(bytes);
            return XlsReader.Read(bytes);
        }

        private class StuHeader
        {
            public int Row;
            public Dictionary<string, int> Cols = new Dictionary<string, int>();
        }

        private static StuHeader LocateStudentHeader(XlsSheet sheet)
        {
            int limit = Math.Min(sheet.MaxRow, 8);
            for (int r = 0; r <= limit; r++)
            {
                var cols = new Dictionary<string, int>();
                for (int c = 0; c < 20; c++)
                {
                    var v = sheet.Get(r, c);
                    if (string.IsNullOrEmpty(v)) continue;
                    var t = Clean(v);
                    if (t.Length > 12) continue;
                    if (!cols.ContainsKey(t)) cols[t] = c;
                }
                if (cols.ContainsKey("学号") && cols.ContainsKey("姓名")) return new StuHeader { Row = r, Cols = cols };
            }
            return null;
        }

        private static Dictionary<string, string> StudentRow(XlsSheet sheet, int r, StuHeader header)
        {
            var d = new Dictionary<string, string>();
            foreach (var kv in header.Cols)
            {
                var v = sheet.Get(r, kv.Value);
                d[kv.Key] = v == null ? "" : Clean(v);
            }
            return d;
        }

        /// <summary>兼容浏览器的 data URL、URL 编码、URL-safe Base64 和缺失的结尾填充。</summary>
        private static byte[] DecodeBase64(string raw)
        {
            var s = (raw ?? "").Trim();
            if (s.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = s.IndexOf(',');
                if (comma < 0) throw new InvalidDataException("data URL 缺少内容");
                s = s.Substring(comma + 1);
            }
            if (s.IndexOf('%') >= 0) s = Uri.UnescapeDataString(s);
            s = s.Replace('-', '+').Replace('_', '/');
            var lines = s.Replace("\r", "").Replace("\n", "").Replace("\t", "");

            // 依次尝试：保留空格（Convert 会忽略空白）、把空格当被表单编码吞掉的“+”、去掉全部空格。
            foreach (var candidate in new[] { lines, lines.Replace(' ', '+'), lines.Replace(" ", "") })
            {
                if (candidate.Length == 0) continue;
                var padded = candidate;
                switch (padded.Length % 4)
                {
                    case 2: padded += "=="; break;
                    case 3: padded += "="; break;
                }
                try { return Convert.FromBase64String(padded); }
                catch (FormatException) { }
            }
            throw new FormatException("不是合法的 Base64 数据");
        }

        public static void StudentImportFile(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            var name = Conv.Get<string>(b, "filename", "");
            var b64 = Conv.Get<string>(b, "base64", "");
            if (string.IsNullOrEmpty(b64)) { Fail(ctx, "没有收到文件内容"); return; }
            var ext = Path.GetExtension(name ?? "").ToLowerInvariant();
            if (ext != ".xlsx" && ext != ".xls") { Fail(ctx, "请使用 .xlsx 或 .xls 格式的考生信息模板"); return; }

            // 兼容旧客户端：Excel 未填班级时，可回退到请求里指定的班级；新版不再使用该参数。
            int fallbackClassId = Conv.Get<int>(b, "classId", 0);
            string fallbackClassName = null;
            if (fallbackClassId > 0)
            {
                var cls = Db.Query("SELECT Id,Name,Status FROM Classes WHERE Id=@p0", fallbackClassId);
                if (cls.Count == 0) { Fail(ctx, "目标班级不存在"); return; }
                if (Db.Val<string>(cls[0], "Status") == "deleted") { Fail(ctx, "目标班级已删除，不能导入"); return; }
                fallbackClassName = Db.Val<string>(cls[0], "Name");
            }

            byte[] bytes;
            try { bytes = DecodeBase64(b64); }
            catch (Exception ex)
            {
                Db.Log("考生名单 Base64 解码失败，长度=" + (b64 ?? "").Length + "，原因=" + ex.Message);
                Fail(ctx, "文件内容不是合法的 Base64 数据"); return;
            }
            if (bytes.Length < 512) { Fail(ctx, "文件为空或已损坏"); return; }

            List<XlsSheet> sheets;
            try { sheets = ReadWorkbook(bytes, ext); }
            catch (Exception ex) { Fail(ctx, "解析表格失败：" + ex.Message); return; }
            if (sheets.Count == 0) { Fail(ctx, "未在文件中找到工作表"); return; }

            var sheet = sheets[0];
            var header = LocateStudentHeader(sheet);
            if (header == null)
            {
                Fail(ctx, "未找到表头。请使用系统提供的考生信息模板（首行须含 学号/姓名/专业/班级/登录密码）");
                return;
            }

            var rows = new List<Dictionary<string, object>>();
            int added = 0, updated = 0, failed = 0, createdClasses = 0;
            var seenCodes = new Dictionary<string, int>();

            using (var c = Db.OpenMain())
            {
                var classIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var classNames = new Dictionary<int, string>();

                // Excel 的“班级”就是系统班级：已存在则直接使用，不存在则自动创建。
                Func<string, int> resolveClass = importClass =>
                {
                    int id;
                    if (classIds.TryGetValue(importClass, out id)) return id;
                    var found = Db.Query(c, @"SELECT Id,Name FROM Classes
                        WHERE Name=@p0 AND Status<>'deleted'
                        ORDER BY CASE Status WHEN 'active' THEN 0 ELSE 1 END, Id LIMIT 1", importClass);
                    if (found.Count > 0)
                    {
                        id = Db.Val<int>(found[0], "Id");
                        classIds[importClass] = id;
                        classNames[id] = Db.Val<string>(found[0], "Name");
                        return id;
                    }
                    Db.Exec(c, "INSERT INTO Classes(Name,Note,Status) VALUES(@p0,@p1,'active')", importClass, "Excel导入自动创建");
                    id = Convert.ToInt32(Db.Query(c, "SELECT last_insert_rowid() Id")[0]["Id"]);
                    classIds[importClass] = id;
                    classNames[id] = importClass;
                    createdClasses++;
                    return id;
                };

                for (int r = header.Row + 1; r <= sheet.MaxRow; r++)
                {
                    var cells = StudentRow(sheet, r, header);
                    var code = CellText(cells, "学号");
                    var sname = CellText(cells, "姓名");
                    if (code.Length == 0 && sname.Length == 0) continue;

                    var res = new Dictionary<string, object>();
                    res["row"] = r + 1;
                    res["code"] = code;
                    res["name"] = sname;

                    if (code.Length == 0) { res["status"] = "failed"; res["msg"] = "学号为空"; failed++; rows.Add(res); continue; }
                    if (sname.Length == 0) { res["status"] = "failed"; res["msg"] = "姓名为空"; failed++; rows.Add(res); continue; }
                    if (seenCodes.ContainsKey(code))
                    {
                        res["status"] = "failed"; res["msg"] = "学号与第 " + seenCodes[code] + " 行重复"; failed++; rows.Add(res); continue;
                    }
                    seenCodes[code] = r + 1;

                    var major = CellText(cells, "专业");
                    var importClass = CellText(cells, "班级");
                    var pwd = CellText(cells, "登录密码");
                    if (pwd.Length == 0) pwd = code;

                    int targetClassId = 0;
                    string targetClassName = null;
                    if (importClass.Length > 0)
                    {
                        if (importClass.Length > 50)
                        {
                            res["status"] = "failed"; res["msg"] = "班级名称过长（最多 50 字）"; failed++; rows.Add(res); continue;
                        }
                        try
                        {
                            targetClassId = resolveClass(importClass);
                            targetClassName = classNames[targetClassId];
                        }
                        catch (Exception ex)
                        {
                            res["status"] = "failed"; res["msg"] = "创建班级失败：" + ex.Message; failed++; rows.Add(res); continue;
                        }
                    }
                    else if (fallbackClassId > 0)
                    {
                        targetClassId = fallbackClassId;
                        targetClassName = fallbackClassName;
                    }
                    res["className"] = targetClassName ?? "";
                    res["classId"] = targetClassId;

                    try
                    {
                        var exists = Db.Query(c, "SELECT COUNT(1) n FROM Students WHERE Code=@p0", code)[0]["n"];
                        if (Convert.ToInt32(exists) > 0)
                        {
                            Db.Exec(c, @"UPDATE Students SET Name=@p0, Major=@p1,
                                         ClassName=CASE WHEN @p2 IS NULL THEN ClassName ELSE @p2 END,
                                         Pwd=@p3, ClassId=COALESCE(@p4,ClassId), Status='active', DeletedAt=NULL WHERE Code=@p5",
                                sname, major, targetClassId > 0 ? (object)targetClassName : DBNull.Value,
                                pwd, targetClassId > 0 ? (object)targetClassId : DBNull.Value, code);
                            res["status"] = "updated";
                            updated++;
                        }
                        else
                        {
                            Db.Exec(c, "INSERT INTO Students(Code,Name,Major,ClassName,ClassId,Pwd,Status) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,'active')",
                                code, sname, major, targetClassId > 0 ? (object)targetClassName : DBNull.Value,
                                targetClassId > 0 ? (object)targetClassId : DBNull.Value, pwd);
                            res["status"] = "added";
                            added++;
                        }
                    }
                    catch (Exception ex)
                    {
                        res["status"] = "failed"; res["msg"] = ex.Message; failed++;
                    }
                    rows.Add(res);
                }
            }

            Db.Log("考生名册导入 文件=" + name + " 新建班级=" + createdClasses
                + " 新增=" + added + " 更新=" + updated + " 失败=" + failed);
            Ok(ctx, new Dictionary<string, object>
            {
                { "total", rows.Count }, { "added", added }, { "updated", updated }, { "failed", failed },
                { "classesCreated", createdClasses }, { "rows", rows }
            });
        }

        // ==================== 内部工具 ====================

        private static bool InLiveSession(SqlConnection c, int studentId)
        {
            var rows = Db.Query(c, @"SELECT COUNT(1) n FROM SessionStudents ss JOIN Sessions s ON s.Id=ss.SessionId
                WHERE ss.StudentId=@p0 AND s.Status IN ('running','scheduled')", studentId);
            return Convert.ToInt32(rows[0]["n"]) > 0;
        }

        /// <summary>物理删除考生及其考试数据；连带清理因此空场的考试与不再被引用的试卷</summary>
        internal static void PurgeStudents(SqlConnection c, List<int> ids)
        {
            if (ids == null || ids.Count == 0) return;
            var affectedSessions = new HashSet<int>();
            foreach (var id in ids)
            {
                foreach (var r in Db.Query(c, "SELECT SessionId FROM SessionStudents WHERE StudentId=@p0", id))
                    affectedSessions.Add(Db.Val<int>(r, "SessionId"));
                Db.Exec(c, "DELETE FROM Answers WHERE StudentId=@p0", id);
                Db.Exec(c, "DELETE FROM Scores WHERE StudentId=@p0", id);
                Db.Exec(c, "DELETE FROM Behaviors WHERE StudentId=@p0", id);
                Db.Exec(c, "DELETE FROM Attachments WHERE StudentId=@p0", id);
                Db.Exec(c, "DELETE FROM SessionStudents WHERE StudentId=@p0", id);
                Db.Exec(c, "DELETE FROM Students WHERE Id=@p0", id);
            }

            var paperIds = new HashSet<int>();
            foreach (var sid in affectedSessions)
            {
                var remain = Db.Query(c, "SELECT COUNT(1) n FROM SessionStudents WHERE SessionId=@p0", sid);
                if (Convert.ToInt32(remain[0]["n"]) > 0) continue;
                var p = Db.Query(c, "SELECT PaperId FROM Sessions WHERE Id=@p0", sid);
                if (p.Count > 0) paperIds.Add(Db.Val<int>(p[0], "PaperId"));
                Db.Exec(c, "DELETE FROM Snapshots WHERE SessionId=@p0", sid);
                Db.Exec(c, "DELETE FROM Sessions WHERE Id=@p0", sid);
                Db.Log("考试 " + sid + " 已无考生，随考生清空一并删除");
            }
            foreach (var pid in paperIds)
            {
                var used = Db.Query(c, "SELECT COUNT(1) n FROM Sessions WHERE PaperId=@p0", pid);
                if (Convert.ToInt32(used[0]["n"]) > 0) continue;
                Db.Exec(c, "DELETE FROM PaperItems WHERE PaperId=@p0", pid);
                Db.Exec(c, "DELETE FROM Papers WHERE Id=@p0", pid);
                Db.Log("试卷 " + pid + " 已无考试引用，随清空一并删除");
            }
        }
    }
}
