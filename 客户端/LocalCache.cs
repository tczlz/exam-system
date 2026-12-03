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
            return n;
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
