using System;
using System.Collections.Generic;
using System.IO;

namespace ExamSystem.Client
{
    /// <summary>本机作答缓存。断网、崩溃后重进可恢复，清除指令执行时删除</summary>
    public static class LocalCache
    {
        public static string Dir
        {
            get
            {
                var dir = ExamSystem.Common.PathCompat.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExamSystemClient");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static string PathOf(string key)
        {
            var safe = key.Replace("\\", "_").Replace("/", "_");
            return ExamSystem.Common.PathCompat.Combine(Dir, "cache-" + safe + ".json");
        }

        public static void Save(string key, Dictionary<string, object> answers)
        {
            try { File.WriteAllText(PathOf(key), Json.Stringify(answers)); }
            catch { /* 缓存失败不影响作答 */ }
        }

        public static Dictionary<string, object> Load(string key)
        {
            try
            {
                var f = PathOf(key);
                if (!File.Exists(f)) return new Dictionary<string, object>();
                var o = Json.Parse(File.ReadAllText(f)) as Dictionary<string, object>;
                return o ?? new Dictionary<string, object>();
            }
            catch { return new Dictionary<string, object>(); }
        }

        /// <summary>清除全部缓存文件（服务端下发清除指令后调用），返回删除数量</summary>
        public static int ClearAll()
        {
            int n = 0;
            try
            {
                foreach (var f in Directory.GetFiles(Dir, "cache-*.json"))
                {
                    try { File.Delete(f); n++; } catch { }
                }
            }
            catch { }
            try { if (File.Exists(PendingPath)) { File.Delete(PendingPath); n++; } } catch { }
            try { if (File.Exists(LockPath)) { File.Delete(LockPath); n++; } } catch { }
            try { if (File.Exists(ResumePath)) { File.Delete(ResumePath); n++; } } catch { }
            try { if (Directory.Exists(OutboxDir)) Directory.Delete(OutboxDir, true); } catch { }
            return n;
        }

        // ---------- 续期凭证（服务端重启后静默换新令牌用） ----------
        private static string ResumePath { get { return ExamSystem.Common.PathCompat.Combine(Dir, "resume.json"); } }

        public static Dictionary<string, object> LoadResume()
        {
            try
            {
                if (!File.Exists(ResumePath)) return new Dictionary<string, object>();
                var o = Json.Parse(File.ReadAllText(ResumePath)) as Dictionary<string, object>;
                return o ?? new Dictionary<string, object>();
            }
            catch { return new Dictionary<string, object>(); }
        }

        public static void SaveResume(Dictionary<string, object> o)
        {
            try { File.WriteAllText(ResumePath, Json.Stringify(o)); } catch { }
        }

        public static void ClearResume()
        {
            try { if (File.Exists(ResumePath)) File.Delete(ResumePath); } catch { }
        }

        // ---------- 断联期间的待传清单与待传文件 ----------
        /// <summary>%LOCALAPPDATA%\ExamSystemClient\pending.json：断联期间累积的待上传记录</summary>
        private static string PendingPath { get { return ExamSystem.Common.PathCompat.Combine(Dir, "pending.json"); } }

        /// <summary>%LOCALAPPDATA%\ExamSystemClient\outbox\：断联期间产生的作答图片、违规截图</summary>
        public static string OutboxDir
        {
            get
            {
                var d = ExamSystem.Common.PathCompat.Combine(Dir, "outbox");
                if (!Directory.Exists(d)) Directory.CreateDirectory(d);
                return d;
            }
        }

        public static Dictionary<string, object> LoadPending()
        {
            try
            {
                if (!File.Exists(PendingPath)) return new Dictionary<string, object>();
                var o = Json.Parse(File.ReadAllText(PendingPath)) as Dictionary<string, object>;
                return o ?? new Dictionary<string, object>();
            }
            catch { return new Dictionary<string, object>(); }
        }

        public static void SavePending(Dictionary<string, object> o)
        {
            try { File.WriteAllText(PendingPath, Json.Stringify(o)); } catch { }
        }

        public static bool HasPending()
        {
            try { return File.Exists(PendingPath); } catch { return false; }
        }

        // ---------- 违规锁定状态（断联锁定后仍需在重启时生效） ----------
        private static string LockPath { get { return ExamSystem.Common.PathCompat.Combine(Dir, "lock.json"); } }

        public static Dictionary<string, object> LoadLock()
        {
            try
            {
                if (!File.Exists(LockPath)) return new Dictionary<string, object>();
                var o = Json.Parse(File.ReadAllText(LockPath)) as Dictionary<string, object>;
                return o ?? new Dictionary<string, object>();
            }
            catch { return new Dictionary<string, object>(); }
        }

        public static void SaveLock(Dictionary<string, object> o)
        {
            try { File.WriteAllText(LockPath, Json.Stringify(o)); } catch { }
        }

        public static void ClearLock()
        {
            try { if (File.Exists(LockPath)) File.Delete(LockPath); } catch { }
        }

        // ---------- 本机档案（记住学号/机器名） ----------
        private static string ProfilePath { get { return ExamSystem.Common.PathCompat.Combine(Dir, "profile.json"); } }

        public static Dictionary<string, object> LoadProfile()
        {
            try
            {
                if (!File.Exists(ProfilePath)) return new Dictionary<string, object>();
                var o = Json.Parse(File.ReadAllText(ProfilePath)) as Dictionary<string, object>;
                return o ?? new Dictionary<string, object>();
            }
            catch { return new Dictionary<string, object>(); }
        }

        public static void SaveProfile(Dictionary<string, object> profile)
        {
            try { File.WriteAllText(ProfilePath, Json.Stringify(profile)); } catch { }
        }
    }
}
