using System;
using System.Collections.Generic;

namespace ExamSystem.Server
{
    /// <summary>
    /// 归档回看口令校验。公开仓库版本不包含真实口令，部署时通过环境变量
    /// EXAMSYSTEM_ARCHIVE_PASSWORD 设置；未设置时归档入口不可解锁。
    /// </summary>
    internal static class ArchiveAccess
    {
        internal static readonly string Password =
            Environment.GetEnvironmentVariable("EXAMSYSTEM_ARCHIVE_PASSWORD") ?? "CHANGE_ME";

        private static readonly Dictionary<string, DateTime> _tokens = new Dictionary<string, DateTime>();
        private static readonly object _lock = new object();

        internal static bool IsDigits(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            for (int i = 0; i < value.Length; i++)
                if (value[i] < '0' || value[i] > '9') return false;
            return true;
        }

        internal static string Issue()
        {
            var token = Guid.NewGuid().ToString("N");
            lock (_lock)
            {
                Cleanup();
                _tokens[token] = DateTime.Now.AddHours(12);
            }
            return token;
        }

        internal static bool Check(string token)
        {
            if (string.IsNullOrEmpty(token)) return false;
            lock (_lock)
            {
                Cleanup();
                DateTime expire;
                if (!_tokens.TryGetValue(token, out expire)) return false;
                return expire >= DateTime.Now;
            }
        }

        private static void Cleanup()
        {
            var dead = new List<string>();
            foreach (var kv in _tokens)
                if (kv.Value < DateTime.Now) dead.Add(kv.Key);
            foreach (var k in dead) _tokens.Remove(k);
        }
    }
}
