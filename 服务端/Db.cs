using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Text.RegularExpressions;

namespace ExamSystem.Server
{
    // 单机版数据访问层：SQLite 文件数据库，主库 + 实时备份副本库。
    // 对外仍保留原来的 Db.Exec/Query 方法签名，业务代码不需要改调用方式。
    public static class Db
    {
        public static string MainConn;
        public static string BakConn;
        public static string MainDb = "ExamSystem";
        public static string BakDb = "ExamSystem_Bak";

        public static void Init(string mainConn, string bakConn)
        {
            MainConn = mainConn;
            BakConn = bakConn;
            EnsureDbFile(mainConn);
            EnsureDbFile(bakConn);
            using (var c = OpenMain()) CreateSchema(c);
            using (var c = OpenBak()) CreateSchema(c);
            try { using (var c = OpenMain()) MigrateFolders(c); }
            catch (Exception ex) { Log("题库目录迁移失败: " + ex.Message); }
            try { using (var c = OpenMain()) MigratePaperSectionCount(c); }
            catch (Exception ex) { Log("试卷大题小题数量迁移失败: " + ex.Message); }
            try { using (var c = OpenBak()) MigratePaperSectionCount(c); }
            catch (Exception ex) { Log("备份库小题数量迁移失败: " + ex.Message); }
            try { using (var c = OpenMain()) MigratePaperTypes(c); }
            catch (Exception ex) { Log("题型与试卷结构迁移失败: " + ex.Message); }
            try { using (var c = OpenMain()) MigrateStudentClasses(c); }
            catch (Exception ex) { Log("考生班级合并迁移失败: " + ex.Message); }
            try { using (var c = OpenBak()) MigrateStudentClasses(c); }
            catch (Exception ex) { Log("备份库考生班级合并迁移失败: " + ex.Message); }
            try { using (var c = OpenMain()) MigrateSessionPause(c); }
            catch (Exception ex) { Log("考试暂停字段迁移失败: " + ex.Message); }
            try { using (var c = OpenBak()) MigrateSessionPause(c); }
            catch (Exception ex) { Log("备份库考试暂停字段迁移失败: " + ex.Message); }
            try { using (var c = OpenMain()) MigrateSessionReview(c); }
            catch (Exception ex) { Log("评阅状态字段迁移失败: " + ex.Message); }
            try { using (var c = OpenBak()) MigrateSessionReview(c); }
            catch (Exception ex) { Log("备份库评阅状态字段迁移失败: " + ex.Message); }
            try { using (var c = OpenMain()) MigrateSessionArchive(c); }
            catch (Exception ex) { Log("自动归档字段迁移失败: " + ex.Message); }
            try { using (var c = OpenBak()) MigrateSessionArchive(c); }
            catch (Exception ex) { Log("备份库自动归档字段迁移失败: " + ex.Message); }
            try { using (var c = OpenMain()) MigrateOffline(c); }
            catch (Exception ex) { Log("断联字段迁移失败: " + ex.Message); }
            try { using (var c = OpenBak()) MigrateOffline(c); }
            catch (Exception ex) { Log("备份库断联字段迁移失败: " + ex.Message); }
        }

        /// <summary>断联续传相关字段（旧库升级）</summary>
        private static void MigrateOffline(SQLiteConnection c)
        {
            var cols = new HashSet<string>();
            foreach (var r in Query(c, "PRAGMA table_info(Sessions)"))
                cols.Add(Val<string>(r, "name"));
            if (!cols.Contains("EndPending")) Exec(c, "ALTER TABLE Sessions ADD COLUMN EndPending INTEGER NOT NULL DEFAULT 0");
            if (!cols.Contains("EndHoldSince")) Exec(c, "ALTER TABLE Sessions ADD COLUMN EndHoldSince TEXT NULL");
            if (!cols.Contains("EndHoldReason")) Exec(c, "ALTER TABLE Sessions ADD COLUMN EndHoldReason TEXT NULL");

            var scols = new HashSet<string>();
            foreach (var r in Query(c, "PRAGMA table_info(SessionStudents)"))
                scols.Add(Val<string>(r, "name"));
            if (!scols.Contains("Lost")) Exec(c, "ALTER TABLE SessionStudents ADD COLUMN Lost INTEGER NOT NULL DEFAULT 0");
            if (!scols.Contains("LostAt")) Exec(c, "ALTER TABLE SessionStudents ADD COLUMN LostAt TEXT NULL");
            if (!scols.Contains("OfflineFrom")) Exec(c, "ALTER TABLE SessionStudents ADD COLUMN OfflineFrom TEXT NULL");
            if (!scols.Contains("LastResumeAt")) Exec(c, "ALTER TABLE SessionStudents ADD COLUMN LastResumeAt TEXT NULL");
        }

        private static void EnsureDbFile(string conn)
        {
            var b = new SQLiteConnectionStringBuilder(conn);
            var path = b.DataSource;
            if (!string.IsNullOrEmpty(path))
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            }
            using (var c = new SQLiteConnection(conn)) c.Open();
        }

        /// <summary>把历史数据里 Questions.Directory 的路径（如 /计算机/子目录）迁移成 Folders 层级</summary>
        private static void MigrateFolders(SQLiteConnection c)
        {
            var rows = Query(c, "SELECT Id,Directory FROM Questions WHERE FolderId IS NULL AND Directory IS NOT NULL AND TRIM(Directory)<>''");
            if (rows.Count == 0) return;
            int moved = 0;
            foreach (var r in rows)
            {
                var path = Val<string>(r, "Directory") ?? "";
                var fid = Folder.EnsurePath(c, path);
                if (fid.HasValue)
                {
                    Exec(c, "UPDATE Questions SET FolderId=@p0 WHERE Id=@p1", fid.Value, Val<int>(r, "Id"));
                    moved++;
                }
            }
            if (moved > 0) Log("题库目录迁移：把 " + moved + " 道题的目录路径转成文件夹层级");
        }

        /// <summary>把旧版导入留下的“原表班级”合并为系统班级，避免出现两套班级字段</summary>
        private static void MigrateStudentClasses(SQLiteConnection c)
        {
            var rows = Query(c, @"SELECT DISTINCT ClassName FROM Students
                WHERE Status='active' AND ClassName IS NOT NULL AND TRIM(ClassName)<>''
                  AND (ClassId IS NULL OR ClassId NOT IN (SELECT Id FROM Classes WHERE Status<>'deleted'))");
            int created = 0, moved = 0;
            foreach (var r in rows)
            {
                var name = (Val<string>(r, "ClassName") ?? "").Trim();
                if (name.Length == 0 || name.Length > 50) continue;
                int id = 0;
                var found = Query(c, @"SELECT Id FROM Classes WHERE Name=@p0 AND Status<>'deleted'
                    ORDER BY CASE Status WHEN 'active' THEN 0 ELSE 1 END, Id LIMIT 1", name);
                if (found.Count > 0) id = Val<int>(found[0], "Id");
                else
                {
                    Exec(c, "INSERT INTO Classes(Name,Note,Status) VALUES(@p0,@p1,'active')", name, "导入班级自动合并");
                    id = Convert.ToInt32(Query(c, "SELECT last_insert_rowid() Id")[0]["Id"]);
                    created++;
                }
                moved += Exec(c, @"UPDATE Students SET ClassId=@p0, ClassName=@p1
                    WHERE Status='active' AND TRIM(ClassName)=@p2
                      AND (ClassId IS NULL OR ClassId NOT IN (SELECT Id FROM Classes WHERE Status<>'deleted'))",
                    id, name, name);
            }
            if (created > 0 || moved > 0)
                Log("考生班级合并：新建班级 " + created + " 个，归入系统班级 " + moved + " 人");
        }

        /// <summary>主观作答题统一归为“解答题”</summary>
        private static void MigratePaperTypes(SQLiteConnection c)
        {
            int q = Exec(c, "UPDATE Questions SET QType='solution', DisplayName=CASE WHEN DisplayName IN ('主观作答题','主观题') THEN '解答题' ELSE DisplayName END WHERE QType='subjective'");
            int pi = Exec(c, "UPDATE PaperItems SET QType='solution' WHERE QType='subjective'");
            int sn = Exec(c, "UPDATE Snapshots SET QType='solution' WHERE QType='subjective'");
            int sp = Exec(c, "UPDATE Papers SET Spec=REPLACE(Spec,'\"subjective\"','\"solution\"') WHERE Spec LIKE '%subjective%'");
            if (q + pi + sn + sp > 0) Log("题型迁移：主观作答题→解答题（题目 " + q + "、试卷题 " + pi + "、快照 " + sn + "、组卷配置 " + sp + "）");
            var papers = Query(c, "SELECT Id FROM Papers");
            foreach (var p in papers) EnsurePaperSections(c, Val<int>(p, "Id"));
            Exec(c, @"UPDATE Snapshots SET SectionName=(
                SELECT ps.Name FROM Sessions se
                JOIN PaperSections ps ON ps.PaperId=se.PaperId AND ps.QType=Snapshots.QType
                WHERE se.Id=Snapshots.SessionId AND ps.Name IS NOT NULL LIMIT 1)
                WHERE SectionName IS NULL");
        }

        /// <summary>试卷大题计划小题数量字段（旧库升级）</summary>
        private static void MigratePaperSectionCount(SQLiteConnection c)
        {
            var cols = new HashSet<string>();
            foreach (var r in Query(c, "PRAGMA table_info(PaperSections)"))
                cols.Add(Val<string>(r, "name"));
            if (!cols.Contains("ItemCount"))
                Exec(c, "ALTER TABLE PaperSections ADD COLUMN ItemCount INTEGER NOT NULL DEFAULT 0");
            Exec(c, @"UPDATE PaperSections SET ItemCount=(
                SELECT COUNT(1) FROM PaperItems pi WHERE pi.PaperId=PaperSections.PaperId AND pi.QType=PaperSections.QType)
                WHERE ItemCount<=0");
        }

        /// <summary>考试暂停/延时字段（旧库升级）</summary>
        private static void MigrateSessionPause(SQLiteConnection c)
        {
            var cols = new HashSet<string>();
            foreach (var r in Query(c, "PRAGMA table_info(Sessions)"))
                cols.Add(Val<string>(r, "name"));
            if (!cols.Contains("PausedAt")) Exec(c, "ALTER TABLE Sessions ADD COLUMN PausedAt TEXT NULL");
            if (!cols.Contains("PausedRemainingSec")) Exec(c, "ALTER TABLE Sessions ADD COLUMN PausedRemainingSec INTEGER NULL");
            if (!cols.Contains("ExtraMinutes")) Exec(c, "ALTER TABLE Sessions ADD COLUMN ExtraMinutes INTEGER NOT NULL DEFAULT 0");
            if (!cols.Contains("AutoGradeObjective")) Exec(c, "ALTER TABLE Sessions ADD COLUMN AutoGradeObjective INTEGER NOT NULL DEFAULT 1");
            if (!cols.Contains("MultiPartialScore")) Exec(c, "ALTER TABLE Sessions ADD COLUMN MultiPartialScore INTEGER NOT NULL DEFAULT 0");
            if (!cols.Contains("CheatMonitorEnabled")) Exec(c, "ALTER TABLE Sessions ADD COLUMN CheatMonitorEnabled INTEGER NOT NULL DEFAULT 1");
            if (!cols.Contains("CheatMonitorOptions")) Exec(c, "ALTER TABLE Sessions ADD COLUMN CheatMonitorOptions TEXT NULL");
            if (!cols.Contains("CodeGen")) Exec(c, "ALTER TABLE Sessions ADD COLUMN CodeGen INTEGER NOT NULL DEFAULT 0");
            if (!cols.Contains("CodeSalt")) Exec(c, "ALTER TABLE Sessions ADD COLUMN CodeSalt INTEGER NOT NULL DEFAULT 0");
        }

        /// <summary>评阅完成字段（旧库升级）：只有所有作答题目都有有效分数才会置 1</summary>
        private static void MigrateSessionReview(SQLiteConnection c)
        {
            var cols = new HashSet<string>();
            foreach (var r in Query(c, "PRAGMA table_info(SessionStudents)"))
                cols.Add(Val<string>(r, "name"));
            if (!cols.Contains("Reviewed")) Exec(c, "ALTER TABLE SessionStudents ADD COLUMN Reviewed INTEGER NOT NULL DEFAULT 0");
            if (!cols.Contains("ReviewAt")) Exec(c, "ALTER TABLE SessionStudents ADD COLUMN ReviewAt TEXT NULL");
        }

        /// <summary>自动归档 / 缺考字段（旧库升级）</summary>
        private static void MigrateSessionArchive(SQLiteConnection c)
        {
            var cols = new HashSet<string>();
            foreach (var r in Query(c, "PRAGMA table_info(Sessions)"))
                cols.Add(Val<string>(r, "name"));
            if (!cols.Contains("ExamArchiveAt")) Exec(c, "ALTER TABLE Sessions ADD COLUMN ExamArchiveAt TEXT NULL");
            if (!cols.Contains("ExamArchiveDir")) Exec(c, "ALTER TABLE Sessions ADD COLUMN ExamArchiveDir TEXT NULL");
            if (!cols.Contains("ReviewArchiveAt")) Exec(c, "ALTER TABLE Sessions ADD COLUMN ReviewArchiveAt TEXT NULL");
            if (!cols.Contains("ReviewArchiveDir")) Exec(c, "ALTER TABLE Sessions ADD COLUMN ReviewArchiveDir TEXT NULL");
            if (!cols.Contains("ArchiveRun")) Exec(c, "ALTER TABLE Sessions ADD COLUMN ArchiveRun TEXT NULL");

            var ssCols = new HashSet<string>();
            foreach (var r in Query(c, "PRAGMA table_info(SessionStudents)"))
                ssCols.Add(Val<string>(r, "name"));
            if (!ssCols.Contains("Absent")) Exec(c, "ALTER TABLE SessionStudents ADD COLUMN Absent INTEGER NOT NULL DEFAULT 0");
            if (!ssCols.Contains("AbsentAt")) Exec(c, "ALTER TABLE SessionStudents ADD COLUMN AbsentAt TEXT NULL");
            if (!ssCols.Contains("ArchiveAt")) Exec(c, "ALTER TABLE SessionStudents ADD COLUMN ArchiveAt TEXT NULL");
            if (!ssCols.Contains("ArchivePhase")) Exec(c, "ALTER TABLE SessionStudents ADD COLUMN ArchivePhase TEXT NULL");
        }

        /// <summary>题型在卷面上的默认大题名称</summary>
        public static string QTypeName(string t)
        {
            switch (t)
            {
                case "single": return "单项选择题";
                case "multi": return "多项选择题";
                case "fill": return "填空题";
                case "judge": return "判断题";
                case "term": return "名词解释";
                case "short": return "简答题";
                case "essay": return "论述题";
                case "calc": return "计算题";
                case "solution": return "解答题";
                default: return "解答题";
            }
        }

        /// <summary>为历史试卷补齐大题结构（按原来题目顺序生成），新试卷在组卷时写入</summary>
        public static void EnsurePaperSections(SQLiteConnection c, int paperId)
        {
            var existing = Query(c, "SELECT QType,Seq FROM PaperSections WHERE PaperId=@p0 ORDER BY Seq", paperId);
            var types = Query(c, @"SELECT QType,MIN(Seq) mn FROM PaperItems WHERE PaperId=@p0
                                  GROUP BY QType ORDER BY MIN(Seq)", paperId);
            if (types.Count == 0) return;
            int seq = 0;
            foreach (var e in existing) { int s = Val<int>(e, "Seq"); if (s > seq) seq = s; }
            foreach (var t in types)
            {
                var qt = Val<string>(t, "QType");
                bool found = false;
                foreach (var e in existing) if (string.Equals(Val<string>(e, "QType"), qt, StringComparison.OrdinalIgnoreCase)) { found = true; break; }
                if (found) continue;
                seq++;
                Exec(c, "INSERT INTO PaperSections(PaperId,QType,Name,Seq,Score,ItemCount) VALUES(@p0,@p1,@p2,@p3,COALESCE((SELECT SUM(Score) FROM PaperItems WHERE PaperId=@p0 AND QType=@p1),0),COALESCE((SELECT COUNT(1) FROM PaperItems WHERE PaperId=@p0 AND QType=@p1),0))",
                    paperId, qt, QTypeName(qt), seq);
            }
        }

        public static SQLiteConnection OpenMain()
        {
            var c = new SQLiteConnection(MainConn);
            c.Open();
            return c;
        }

        public static SQLiteConnection OpenBak()
        {
            var c = new SQLiteConnection(BakConn);
            c.Open();
            return c;
        }

        // SQLite 建表语句：列名与旧 SQL Server 表保持一致，导出/业务层无需改字段。
        private static readonly string[] Schema = new string[]
        {
            "CREATE TABLE IF NOT EXISTS Teachers(Id INTEGER PRIMARY KEY AUTOINCREMENT, UserName TEXT NOT NULL, Pwd TEXT NOT NULL, DisplayName TEXT, Roles TEXT, CreatedAt TEXT DEFAULT (datetime('now','localtime')))",
            "CREATE TABLE IF NOT EXISTS Questions(Id INTEGER PRIMARY KEY AUTOINCREMENT, QType TEXT NOT NULL, DisplayName TEXT, Stem TEXT NOT NULL, OptionsJson TEXT, AnswerJson TEXT, Score NUMERIC NULL, ScopeTag TEXT NULL, CreatedAt TEXT DEFAULT (datetime('now','localtime')), Directory TEXT NULL, Difficulty TEXT NULL, Knowledge TEXT NULL, Tags TEXT NULL, Analysis TEXT NULL, TrashFolderPath TEXT NULL, FolderId INTEGER NULL, Status TEXT NOT NULL DEFAULT 'active', DeletedAt TEXT NULL)",
            "CREATE TABLE IF NOT EXISTS Folders(Id INTEGER PRIMARY KEY AUTOINCREMENT, ParentId INTEGER NULL, Name TEXT NOT NULL, Status TEXT NOT NULL DEFAULT 'active', CreatedAt TEXT DEFAULT (datetime('now','localtime')), DeletedAt TEXT NULL)",
            "CREATE TABLE IF NOT EXISTS Papers(Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, TotalScore NUMERIC NOT NULL, Status TEXT NOT NULL DEFAULT 'draft', Spec TEXT NULL, PublishedAt TEXT NULL, CreatedAt TEXT DEFAULT (datetime('now','localtime')), Reviewer TEXT NULL)",
            "CREATE TABLE IF NOT EXISTS PaperItems(Id INTEGER PRIMARY KEY AUTOINCREMENT, PaperId INTEGER NOT NULL, QuestionId INTEGER NOT NULL, QType TEXT NOT NULL, Seq INTEGER NOT NULL, Score NUMERIC NOT NULL)",
            "CREATE TABLE IF NOT EXISTS PaperSections(Id INTEGER PRIMARY KEY AUTOINCREMENT, PaperId INTEGER NOT NULL, QType TEXT NOT NULL, Name TEXT NOT NULL, Seq INTEGER NOT NULL, Score NUMERIC NOT NULL DEFAULT 0, ItemCount INTEGER NOT NULL DEFAULT 0, CreatedAt TEXT DEFAULT (datetime('now','localtime')))",
            "CREATE TABLE IF NOT EXISTS Sessions(Id INTEGER PRIMARY KEY AUTOINCREMENT, PaperId INTEGER NOT NULL, Name TEXT NOT NULL, Mode TEXT NOT NULL, StartAt TEXT NULL, EndAt TEXT NULL, DurationMin INTEGER NULL, Status TEXT NOT NULL DEFAULT 'prep', Code TEXT NULL, CodeGen INTEGER NOT NULL DEFAULT 0, CodeSalt INTEGER NOT NULL DEFAULT 0, ClearStatus TEXT NULL, CreatedAt TEXT DEFAULT (datetime('now','localtime')), ShuffleSmall INTEGER NOT NULL DEFAULT 0, ShuffleOptions INTEGER NOT NULL DEFAULT 1, ReviewerText TEXT NULL, ReviewerMediaId INTEGER NULL, PausedAt TEXT NULL, PausedRemainingSec INTEGER NULL, ExtraMinutes INTEGER NOT NULL DEFAULT 0, AutoGradeObjective INTEGER NOT NULL DEFAULT 1, MultiPartialScore INTEGER NOT NULL DEFAULT 0, CheatMonitorEnabled INTEGER NOT NULL DEFAULT 1, CheatMonitorOptions TEXT NULL, ExamArchiveAt TEXT NULL, ExamArchiveDir TEXT NULL, ReviewArchiveAt TEXT NULL, ReviewArchiveDir TEXT NULL, ArchiveRun TEXT NULL)",
            "CREATE TABLE IF NOT EXISTS Students(Id INTEGER PRIMARY KEY AUTOINCREMENT, Code TEXT NOT NULL UNIQUE, Name TEXT NOT NULL, ClassName TEXT NULL, Pwd TEXT NOT NULL DEFAULT '123456', Major TEXT NULL, ClassId INTEGER NULL, Status TEXT NOT NULL DEFAULT 'active', DeletedAt TEXT NULL)",
            "CREATE TABLE IF NOT EXISTS Classes(Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Note TEXT NULL, Status TEXT NOT NULL DEFAULT 'active', CreatedAt TEXT DEFAULT (datetime('now','localtime')), ArchivedAt TEXT NULL)",
            "CREATE TABLE IF NOT EXISTS SessionStudents(SessionId INTEGER NOT NULL, StudentId INTEGER NOT NULL, Seed INTEGER NOT NULL, Status TEXT NOT NULL DEFAULT 'joined', JoinedAt TEXT NULL, SubmitAt TEXT NULL, Submitted INTEGER NOT NULL DEFAULT 0, TotalScore NUMERIC NULL, SnapAnswered INTEGER NULL, SnapHash TEXT NULL, LastSeen TEXT NULL, MachineName TEXT NULL, Reviewed INTEGER NOT NULL DEFAULT 0, ReviewAt TEXT NULL, Absent INTEGER NOT NULL DEFAULT 0, AbsentAt TEXT NULL, ArchiveAt TEXT NULL, ArchivePhase TEXT NULL, PRIMARY KEY(SessionId,StudentId))",
            "CREATE TABLE IF NOT EXISTS Snapshots(SessionId INTEGER NOT NULL, QuestionId INTEGER NOT NULL, Seq INTEGER NOT NULL, QType TEXT NOT NULL, DisplayName TEXT NULL, Stem TEXT NOT NULL, OptionsJson TEXT NULL, AnswerJson TEXT NULL, Score NUMERIC NOT NULL, SectionName TEXT NULL, PRIMARY KEY(SessionId,QuestionId))",
            "CREATE TABLE IF NOT EXISTS Answers(SessionId INTEGER NOT NULL, StudentId INTEGER NOT NULL, QuestionId INTEGER NOT NULL, AnswerJson TEXT NOT NULL, AnswerText TEXT NULL, ClientTs INTEGER NOT NULL, UpdatedAt TEXT DEFAULT (datetime('now','localtime')), PRIMARY KEY(SessionId,StudentId,QuestionId))",
            "CREATE TABLE IF NOT EXISTS Scores(SessionId INTEGER NOT NULL, StudentId INTEGER NOT NULL, QuestionId INTEGER NOT NULL, Score NUMERIC NOT NULL, AutoScore NUMERIC NULL, Comment TEXT NULL, AdjustReason TEXT NULL, Operator TEXT NULL, UpdatedAt TEXT DEFAULT (datetime('now','localtime')), PRIMARY KEY(SessionId,StudentId,QuestionId))",
            "CREATE TABLE IF NOT EXISTS Behaviors(Id INTEGER PRIMARY KEY AUTOINCREMENT, SessionId INTEGER NOT NULL, StudentId INTEGER NOT NULL, BType TEXT NOT NULL, Detail TEXT NULL, FilePath TEXT NULL, Ts TEXT DEFAULT (datetime('now','localtime')))",
            "CREATE TABLE IF NOT EXISTS BehaviorShots(BehaviorId INTEGER NOT NULL, Seq INTEGER NOT NULL, FilePath TEXT NOT NULL, ClientPath TEXT NULL, Ts TEXT DEFAULT (datetime('now','localtime')), PRIMARY KEY(BehaviorId,Seq))",
            "CREATE TABLE IF NOT EXISTS BehaviorAlerts(Id INTEGER PRIMARY KEY AUTOINCREMENT, SessionId INTEGER NOT NULL, StudentId INTEGER NOT NULL, BehaviorId INTEGER NULL, BType TEXT NOT NULL, Detail TEXT NULL, Ts TEXT DEFAULT (datetime('now','localtime')), Notified INTEGER NOT NULL DEFAULT 0)",
            "CREATE TABLE IF NOT EXISTS StudentLocks(SessionId INTEGER NOT NULL, StudentId INTEGER NOT NULL, Locked INTEGER NOT NULL DEFAULT 0, Reason TEXT NULL, BehaviorId INTEGER NULL, LockedAt TEXT NULL, UnlockedAt TEXT NULL, PRIMARY KEY(SessionId,StudentId))",
            "CREATE TABLE IF NOT EXISTS LoginShots(Id INTEGER PRIMARY KEY AUTOINCREMENT, SessionId INTEGER NOT NULL, StudentId INTEGER NOT NULL, MachineName TEXT NULL, Kind TEXT NOT NULL, FilePath TEXT NOT NULL, ClientPath TEXT NULL, Keep INTEGER NOT NULL DEFAULT 0, Ts TEXT DEFAULT (datetime('now','localtime')))",
            "CREATE TABLE IF NOT EXISTS Media(Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NULL, Mime TEXT NULL, Bytes BLOB NOT NULL, SizeBytes INTEGER NULL, Owner TEXT NULL, CreatedAt TEXT DEFAULT (datetime('now','localtime')))",
            "CREATE TABLE IF NOT EXISTS Attachments(Id INTEGER PRIMARY KEY AUTOINCREMENT, SessionId INTEGER NOT NULL, StudentId INTEGER NOT NULL, QuestionId INTEGER NOT NULL, RelPath TEXT NOT NULL, Format TEXT NULL, SizeBytes INTEGER NULL, Sha256 TEXT NULL, UploadedAt TEXT DEFAULT (datetime('now','localtime')))",
            "CREATE TABLE IF NOT EXISTS Archives(SessionId INTEGER NOT NULL, StudentId INTEGER NOT NULL, Path TEXT NOT NULL, Sha256 TEXT NULL, AnsweredCount INTEGER NULL, CreatedAt TEXT DEFAULT (datetime('now','localtime')), PRIMARY KEY(SessionId,StudentId))",
            "CREATE TABLE IF NOT EXISTS SessionArchives(Id INTEGER PRIMARY KEY AUTOINCREMENT, SessionId INTEGER NOT NULL, StudentId INTEGER NOT NULL, Phase TEXT NOT NULL, Path TEXT NOT NULL, Sha256 TEXT NULL, AnsweredCount INTEGER NULL, CreatedAt TEXT DEFAULT (datetime('now','localtime')))",
            "CREATE TABLE IF NOT EXISTS SessionNotices(Id INTEGER PRIMARY KEY AUTOINCREMENT, SessionId INTEGER NOT NULL, Kind TEXT NOT NULL, Message TEXT NOT NULL, Ts TEXT DEFAULT (datetime('now','localtime')), Acknowledged INTEGER NOT NULL DEFAULT 0)",
            "CREATE TABLE IF NOT EXISTS ClearTasks(SessionId INTEGER NOT NULL, StudentId INTEGER NOT NULL, Status TEXT NOT NULL DEFAULT 'pending', ReceiptAt TEXT NULL, Reason TEXT NULL, PRIMARY KEY(SessionId,StudentId))",
            "CREATE TABLE IF NOT EXISTS ClientResume(SessionId INTEGER NOT NULL, StudentId INTEGER NOT NULL, Key TEXT NOT NULL, MachineId TEXT NULL, CodeGen INTEGER NOT NULL DEFAULT 0, IssuedAt TEXT NOT NULL, LastUsedAt TEXT NULL, Revoked INTEGER NOT NULL DEFAULT 0, PRIMARY KEY(SessionId,StudentId))",
            "CREATE TABLE IF NOT EXISTS ServerTicks(Id INTEGER PRIMARY KEY AUTOINCREMENT, At TEXT NOT NULL, Clean INTEGER NOT NULL DEFAULT 0)",
            "CREATE TABLE IF NOT EXISTS ServerInterrupts(Id INTEGER PRIMARY KEY AUTOINCREMENT, FromAt TEXT NOT NULL, ToAt TEXT NOT NULL, Seconds INTEGER NOT NULL, Sessions TEXT NULL, Ts TEXT DEFAULT (datetime('now','localtime')))",
            "CREATE TABLE IF NOT EXISTS ArchiveVersions(SessionId INTEGER NOT NULL, StudentId INTEGER NOT NULL, Version INTEGER NOT NULL, Path TEXT NOT NULL, Sha256 TEXT NULL, AnsweredCount INTEGER NULL, Note TEXT NULL, CreatedAt TEXT DEFAULT (datetime('now','localtime')), PRIMARY KEY(SessionId,StudentId,Version))",
            "CREATE TABLE IF NOT EXISTS OpLogs(Id INTEGER PRIMARY KEY AUTOINCREMENT, Operator TEXT, Action TEXT, Detail TEXT, Ts TEXT DEFAULT (datetime('now','localtime')))",
            "CREATE TABLE IF NOT EXISTS BackupLogs(Id INTEGER PRIMARY KEY AUTOINCREMENT, Kind TEXT, Path TEXT, SizeBytes INTEGER NULL, Sha256 TEXT NULL, Ts TEXT DEFAULT (datetime('now','localtime')))",
            "CREATE INDEX IF NOT EXISTS IX_Attachments_SessionStudent ON Attachments(SessionId,StudentId)",
            "CREATE INDEX IF NOT EXISTS IX_Behaviors_SessionStudent ON Behaviors(SessionId,StudentId)"
        };

        public static void CreateSchema(SQLiteConnection c)
        {
            foreach (var sql in Schema) Exec(c, sql);
        }

        public static void SeedTeacher(SQLiteConnection c)
        {
            var n = Convert.ToInt32(Query(c, "SELECT COUNT(1) AS n FROM Teachers")[0]["n"]);
            if (n == 0)
                Exec(c, "INSERT INTO Teachers(UserName,Pwd,DisplayName,Roles) VALUES(@p0,@p1,@p2,@p3)",
                    "admin", "", "管理员", "命题/监考/阅卷/管理员");
        }

        /// <summary>
        /// 把旧业务 SQL 中少量 SQL Server 方言翻译成 SQLite：TOP、GETDATE、ISNULL、LEN、
        /// CONVERT(...,120)、NEWID。调用位置集中在 Db，业务代码继续写原 SQL。
        /// </summary>
        public static string TranslateSql(string sql)
        {
            if (string.IsNullOrEmpty(sql)) return sql;
            sql = Regex.Replace(sql, @"\bISNULL\(", "COALESCE(", RegexOptions.IgnoreCase);
            sql = Regex.Replace(sql, @"\bLEN\(", "LENGTH(", RegexOptions.IgnoreCase);
            sql = Regex.Replace(sql, @"GETDATE\(\)", "datetime('now','localtime')", RegexOptions.IgnoreCase);
            sql = Regex.Replace(sql, @"N'", "'", RegexOptions.IgnoreCase);
            sql = Regex.Replace(sql, @"NEWID\(\)", "random()", RegexOptions.IgnoreCase);

            // CONVERT(NVARCHAR(20),Col,120) -> strftime('%Y-%m-%d %H:%M:%S',Col)
            sql = Regex.Replace(sql, @"CONVERT\s*\(\s*NVARCHAR\s*\(\s*(\d+)\s*\)\s*,\s*([^)]+)\s*,\s*120\s*\)",
                m => {
                    int n = Convert.ToInt32(m.Groups[1].Value);
                    string fmt = n <= 16 ? "%Y-%m-%d %H:%M" : "%Y-%m-%d %H:%M:%S";
                    return "strftime('" + fmt + "'," + m.Groups[2].Value.Trim() + ")";
                }, RegexOptions.IgnoreCase);

            // SELECT TOP n / TOP (@p) -> SELECT ... LIMIT n / LIMIT @p
            var top = Regex.Match(sql, @"SELECT\s+TOP\s+(\(\s*[^)]+\s*\)|[0-9]+)\s+", RegexOptions.IgnoreCase);
            if (top.Success)
            {
                string n = top.Groups[1].Value.Trim();
                if (n.StartsWith("(") && n.EndsWith(")")) n = n.Substring(1, n.Length - 2).Trim();
                sql = sql.Substring(0, top.Index) + "SELECT " + sql.Substring(top.Index + top.Length);
                sql = sql.TrimEnd();
                if (sql.EndsWith(";")) sql = sql.Substring(0, sql.Length - 1);
                sql += " LIMIT " + n;
            }
            return sql;
        }

        public static int Exec(SQLiteConnection c, string sql, params object[] args)
        {
            return Exec(c, null, sql, args);
        }

        public static int Exec(SQLiteConnection c, SQLiteTransaction tx, string sql, params object[] args)
        {
            using (var cmd = new SQLiteCommand(TranslateSql(sql), c))
            {
                if (tx != null) cmd.Transaction = tx;
                Bind(cmd, args);
                return cmd.ExecuteNonQuery();
            }
        }

        /// <summary>写入主库，同时把同一条写操作应用到备份副本库（实时备份）</summary>
        public static int ExecBoth(string sql, params object[] args)
        {
            int r;
            using (var c = OpenMain()) r = Exec(c, sql, args);
            try
            {
                using (var b = OpenBak()) Exec(b, sql, args);
            }
            catch (Exception ex)
            {
                Log("备份副本写入失败: " + ex.Message);
            }
            return r;
        }

        public static List<Dictionary<string, object>> Query(string sql, params object[] args)
        {
            using (var c = OpenMain()) return Query(c, sql, args);
        }

        public static List<Dictionary<string, object>> Query(SQLiteConnection c, string sql, params object[] args)
        {
            return Query(c, null, sql, args);
        }

        public static List<Dictionary<string, object>> Query(SQLiteConnection c, SQLiteTransaction tx, string sql, params object[] args)
        {
            var list = new List<Dictionary<string, object>>();
            using (var cmd = new SQLiteCommand(TranslateSql(sql), c))
            {
                if (tx != null) cmd.Transaction = tx;
                Bind(cmd, args);
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        var d = new Dictionary<string, object>();
                        for (int i = 0; i < r.FieldCount; i++)
                        {
                            object v = r.GetValue(i);
                            if (v == DBNull.Value) v = null;
                            else if (v is DateTime) v = ((DateTime)v).ToString("yyyy-MM-dd HH:mm:ss");
                            d[r.GetName(i)] = v;
                        }
                        list.Add(d);
                    }
                }
            }
            return list;
        }

        public static void Bind(SQLiteCommand cmd, object[] args)
        {
            if (args == null) return;
            for (int i = 0; i < args.Length; i++)
            {
                object v = args[i] ?? DBNull.Value;
                cmd.Parameters.AddWithValue("@p" + i, v);
            }
        }

        public static T Val<T>(Dictionary<string, object> row, string key)
        {
            if (row == null || !row.ContainsKey(key) || row[key] == null) return default(T);
            object v = row[key];
            if (typeof(T) == typeof(string)) return (T)(object)Convert.ToString(v);
            if (typeof(T) == typeof(int)) return (T)(object)Convert.ToInt32(v);
            if (typeof(T) == typeof(decimal)) return (T)(object)Convert.ToDecimal(v);
            if (typeof(T) == typeof(double)) return (T)(object)Convert.ToDouble(v);
            if (typeof(T) == typeof(bool)) return (T)(object)Convert.ToBoolean(v);
            if (typeof(T) == typeof(long)) return (T)(object)Convert.ToInt64(v);
            return (T)v;
        }

        private static readonly object _logLock = new object();

        public static void Log(string msg)
        {
            try
            {
                var dir = ExamSystem.Common.PathCompat.Combine(Program.Cfg.DataRoot, "日志");
                System.IO.Directory.CreateDirectory(dir);
                lock (_logLock)
                {
                    System.IO.File.AppendAllText(ExamSystem.Common.PathCompat.Combine(dir, "server-" + DateTime.Now.ToString("yyyyMMdd") + ".log"),
                        DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + Environment.NewLine, System.Text.Encoding.UTF8);
                }
            }
            catch { }
        }
    }
}
