using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using ExamSystem.Common;

namespace ExamSystem.Server
{
    public static class Conv
    {
        public static JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 };

        public static string ToJson(object o) => Json.Serialize(o);

        public static Dictionary<string, object> Obj(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, object>();
            var o = Json.DeserializeObject(json);
            if (o is Dictionary<string, object>) return (Dictionary<string, object>)o;
            return new Dictionary<string, object>();
        }

        public static T Get<T>(Dictionary<string, object> d, string key, T def)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return def;
            object v = d[key];
            try
            {
                if (typeof(T) == typeof(string)) return (T)(object)Convert.ToString(v);
                if (typeof(T) == typeof(int)) return (T)(object)Convert.ToInt32(v);
                if (typeof(T) == typeof(decimal)) return (T)(object)Convert.ToDecimal(v);
                if (typeof(T) == typeof(bool)) return (T)(object)Convert.ToBoolean(v);
                if (typeof(T) == typeof(long)) return (T)(object)Convert.ToInt64(v);
            }
            catch { return def; }
            return (T)v;
        }

        /// <summary>把 JSON 反序列化得到的数组统一成 List&lt;object&gt;（兼容 ArrayList 与 object[]）</summary>
        public static List<object> Items(object o)
        {
            var res = new List<object>();
            if (o == null) return res;
            if (o is System.Collections.ArrayList)
            {
                foreach (var x in (System.Collections.ArrayList)o) res.Add(x);
                return res;
            }
            if (o is Array)
            {
                foreach (var x in (Array)o) res.Add(x);
                return res;
            }
            res.Add(o);
            return res;
        }

        public static List<Dictionary<string, object>> List(Dictionary<string, object> d, string key)
        {
            var res = new List<Dictionary<string, object>>();
            if (d == null || !d.ContainsKey(key) || d[key] == null) return res;
            foreach (var o in Items(d[key]))
                if (o is Dictionary<string, object>) res.Add((Dictionary<string, object>)o);
            return res;
        }

        public static string[] StrArray(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return new string[0];
            var list = new List<string>();
            foreach (var o in Items(d[key])) list.Add(o == null ? "" : Convert.ToString(o));
            return list.ToArray();
        }
    }

    public static class Shuffle
    {
        public static List<T> Order<T>(List<T> src, int seed)
        {
            var list = new List<T>(src);
            var rnd = new Random(seed);
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = rnd.Next(i + 1);
                var t = list[i]; list[i] = list[j]; list[j] = t;
            }
            return list;
        }

        public static int SeedOf(int sessionId, int studentId)
        {
            unchecked
            {
                int h = 17;
                h = h * 31 + sessionId;
                h = h * 31 + studentId;
                h ^= 0x5DEECE66;
                return h == int.MinValue ? 1 : Math.Abs(h);
            }
        }
    }

    public static class Scorer
    {
        /// <summary>小题得分保留一位小数，四舍五入</summary>
        public static decimal Round1(decimal v)
        {
            return Math.Round(v, 1, MidpointRounding.AwayFromZero);
        }

        /// <summary>客观题自动判分；主观题返回 0 并标记待人工评分。multiPartial=true 时多选漏选按比例得分。</summary>
        public static decimal Auto(string qtype, string standardJson, string answerJson, decimal full, bool multiPartial, out string note)
        {
            note = "";
            var std = Conv.Obj(standardJson);
            var ans = Conv.Obj(answerJson);
            var stdKeys = Conv.StrArray(std, "keys");
            var ansKeys = Conv.StrArray(ans, "keys");

            if (qtype == "term" || qtype == "short" || qtype == "essay" || qtype == "solution" || qtype == "calc" || qtype == "subjective")
            {
                note = "主观题待人工评分";
                return 0m;
            }

            decimal maxScore = Round1(full);

            if (qtype == "single" || qtype == "judge")
            {
                if (ansKeys.Length == 1 && stdKeys.Length >= 1 && ansKeys[0] == stdKeys[0]) return maxScore;
                return 0m;
            }

            if (qtype == "multi")
            {
                if (ansKeys.Length == 0) return 0m;
                var stdSet = new System.Collections.Generic.HashSet<string>(stdKeys);
                bool hasWrong = false;
                int hit = 0;
                foreach (var k in ansKeys)
                {
                    if (stdSet.Contains(k)) hit++;
                    else hasWrong = true;
                }
                if (hasWrong) { note = "多选含错选，不得分"; return 0m; }
                if (stdSet.Count > 0 && hit == stdSet.Count) return maxScore;
                if (!multiPartial)
                {
                    note = "多选须全部选对才得分";
                    return 0m;
                }
                if (stdSet.Count == 0) return 0m;
                decimal part = Round1(maxScore * hit / stdSet.Count);
                note = "漏选按比例得分（" + hit + "/" + stdSet.Count + "）";
                return part;
            }

            if (qtype == "fill")
            {
                // 标准答案：blanks[i] 是该空的等价答案列表；ignoreCase[i] 该空是否忽略大小写；ignoreOrder 整题是否忽略空顺序
                var stdRaw = new System.Collections.Generic.List<string[]>();
                if (std.ContainsKey("blanks"))
                {
                    foreach (var b in Conv.Items(std["blanks"]))
                    {
                        if (b is string) stdRaw.Add(new[] { (string)b });
                        else
                        {
                            var acc = new System.Collections.Generic.List<string>();
                            foreach (var x in Conv.Items(b)) acc.Add(Convert.ToString(x));
                            stdRaw.Add(acc.ToArray());
                        }
                    }
                }
                var ignoreCase = new System.Collections.Generic.List<bool>();
                if (std.ContainsKey("ignoreCase"))
                    foreach (var x in Conv.Items(std["ignoreCase"])) ignoreCase.Add(Convert.ToBoolean(x));
                bool ignoreOrder = std.ContainsKey("ignoreOrder") && Convert.ToBoolean(std["ignoreOrder"]);
                // 兼容旧数据：没有 ignoreCase 数组时按“忽略大小写”处理（与升级前行为一致）
                Func<int, bool> caseFor = i => ignoreCase.Count == 0 ? true : (i < ignoreCase.Count ? ignoreCase[i] : false);

                var ansBlanks = new string[0];
                if (ans.ContainsKey("blanks"))
                {
                    var l = new System.Collections.Generic.List<string>();
                    foreach (var x in Conv.Items(ans["blanks"])) l.Add(Convert.ToString(x));
                    ansBlanks = l.ToArray();
                }
                if (stdRaw.Count == 0) return 0m;

                Func<int, int, bool> hitBlank = (si, ai) =>
                {
                    string v = ai < ansBlanks.Length ? N(ansBlanks[ai], caseFor(si)) : "";
                    if (v.Length == 0) return false;
                    foreach (var s in stdRaw[si])
                        if (N(s, caseFor(si)) == v) return true;
                    return false;
                };

                int ok = 0;
                if (ignoreOrder)
                {
                    var used = new bool[stdRaw.Count];
                    for (int ai = 0; ai < ansBlanks.Length; ai++)
                    {
                        for (int si = 0; si < stdRaw.Count; si++)
                        {
                            if (used[si]) continue;
                            if (hitBlank(si, ai)) { used[si] = true; ok++; break; }
                        }
                    }
                    note = "忽略空顺序，" + ok + "/" + stdRaw.Count + " 空正确";
                }
                else
                {
                    for (int i = 0; i < stdRaw.Count; i++)
                        if (hitBlank(i, i)) ok++;
                    note = ok + "/" + stdRaw.Count + " 空正确";
                }
                decimal per = maxScore / stdRaw.Count;
                if (ok == stdRaw.Count) return maxScore;
                return Round1(per * ok);
            }
            return 0m;
        }

        /// <summary>答案规范化：去空白与全角标点；ignoreCase 为 false 时保留大小写</summary>
        private static string N(string s, bool ignoreCase)
        {
            if (s == null) return "";
            var sb = new StringBuilder();
            foreach (char ch in s.Trim())
            {
                char c = ch;
                if (c == '　') c = ' ';
                if (c >= '，' && c <= 'ｚ') continue;
                if (char.IsWhiteSpace(c)) continue;
                sb.Append(ignoreCase ? char.ToLowerInvariant(c) : c);
            }
            return sb.ToString();
        }
    }

    public static class FileStore
    {
        public static string SessionTag(int sessionId) => "S" + sessionId.ToString("D3");

        public static string Data(string sub) => System.IO.Path.Combine(Program.Cfg.DataRoot, sub);

        public static string SaveFile(string subDir, string fileName, byte[] bytes, out string sha)
        {
            var dir = System.IO.Path.Combine(Program.Cfg.DataRoot, subDir);
            System.IO.Directory.CreateDirectory(dir);
            var full = System.IO.Path.Combine(dir, fileName);
            int seq = 1;
            while (System.IO.File.Exists(full))
            {
                var nameNoExt = System.IO.Path.GetFileNameWithoutExtension(fileName);
                var ext = System.IO.Path.GetExtension(fileName);
                full = System.IO.Path.Combine(dir, nameNoExt + "_" + (++seq) + ext);
            }
            System.IO.File.WriteAllBytes(full, bytes);
            sha = Sha256Bytes(bytes);
            // 原始文件区双备份
            try
            {
                var bakDir = System.IO.Path.Combine(Program.Cfg.BackupRoot, "原始文件备份", subDir);
                System.IO.Directory.CreateDirectory(bakDir);
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(bakDir, System.IO.Path.GetFileName(full)), bytes);
            }
            catch (Exception ex) { Db.Log("原始文件备份失败: " + ex.Message); }
            return subDir.Replace('\\', '/') + "/" + System.IO.Path.GetFileName(full);
        }

        public static string Sha256Bytes(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                var h = sha.ComputeHash(bytes);
                var sb = new StringBuilder(64);
                foreach (var b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        public static string Sha256File(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = System.IO.File.OpenRead(path))
            {
                var h = sha.ComputeHash(fs);
                var sb = new StringBuilder(64);
                foreach (var b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }

    public static class BackupSvc
    {
        /// <summary>SQLite 数据库快照：先做 WAL 检查点，再复制主库文件。</summary>
        public static string DbSnapshot(string subDir, string tag)
        {
            try
            {
                var dir = System.IO.Path.Combine(Program.Cfg.BackupRoot, subDir);
                System.IO.Directory.CreateDirectory(dir);
                var file = System.IO.Path.Combine(dir, "数据库_" + tag + ".db");

                // 保证 WAL 中的数据已经合并到主库文件，再复制。
                using (var c = Db.OpenMain())
                {
                    try { Db.Exec(c, "PRAGMA wal_checkpoint(FULL)"); } catch { }
                }
                var mainPath = new SQLiteConnectionStringBuilder(Db.MainConn).DataSource;
                System.IO.File.Copy(mainPath, file, true);

                var sha = FileStore.Sha256File(file);
                var size = new System.IO.FileInfo(file).Length;
                using (var c = Db.OpenMain())
                    Db.Exec(c, "INSERT INTO BackupLogs(Kind,Path,SizeBytes,Sha256) VALUES(@p0,@p1,@p2,@p3)", "数据库快照", file, size, sha);
                Db.Log("数据库快照完成: " + file);
                return file;
            }
            catch (Exception ex)
            {
                Db.Log("数据库快照失败: " + ex.Message);
                try
                {
                    using (var c = Db.OpenMain())
                        Db.Exec(c, "INSERT INTO BackupLogs(Kind,Path,SizeBytes,Sha256) VALUES(@p0,@p1,NULL,NULL)", "快照失败", ex.Message);
                }
                catch { }
                return null;
            }
        }

        /// <summary>原始文件区全量镜像到备份目录，并生成文件清单（含校验值）</summary>
        public static string MirrorOriginalFiles(string tag)
        {
            try
            {
                var src = System.IO.Path.Combine(Program.Cfg.DataRoot, "原始文件");
                var dir = System.IO.Path.Combine(Program.Cfg.BackupRoot, tag);
                System.IO.Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                int count = 0;
                if (System.IO.Directory.Exists(src))
                {
                    foreach (var f in System.IO.Directory.GetFiles(src, "*", System.IO.SearchOption.AllDirectories))
                    {
                        var rel = f.Substring(src.Length).TrimStart('\\');
                        var dst = System.IO.Path.Combine(dir, "原始文件备份", rel);
                        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dst));
                        System.IO.File.Copy(f, dst, true);
                        sb.AppendLine(rel + "\t" + new System.IO.FileInfo(f).Length + "\t" + FileStore.Sha256File(f));
                        count++;
                    }
                }
                var manifest = System.IO.Path.Combine(dir, "文件清单_" + tag + ".txt");
                System.IO.File.WriteAllText(manifest, sb.ToString(), Encoding.UTF8);
                Db.Log("原始文件镜像完成，共 " + count + " 个文件");
                return manifest;
            }
            catch (Exception ex)
            {
                Db.Log("原始文件镜像失败: " + ex.Message);
                return null;
            }
        }
    }
}
