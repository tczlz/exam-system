using System;
using ExamSystem.Server;

namespace ScoreProbe
{
    internal static class Program
    {
        private static void Run(string title, string std, string ans, decimal full)
        {
            string note;
            var got = Scorer.Auto("fill", std, ans, full, out note);
            Console.WriteLine(title + " => " + got + "  (" + note + ")");
        }

        private static void Main()
        {
            Run("1 忽略大小写仅第1空", "{\"blanks\":[[\"Color\",\"colour\"],[\"Red\"]],\"ignoreCase\":[true,false],\"ignoreOrder\":false}",
                "{\"blanks\":[\"COLOR\",\"red\"]}", 10m);
            Run("2 忽略空顺序", "{\"blanks\":[[\"Color\",\"colour\"],[\"Red\"]],\"ignoreCase\":[true,false],\"ignoreOrder\":true}",
                "{\"blanks\":[\"Red\",\"color\"]}", 10m);
            Run("3 区分大小写", "{\"blanks\":[\"Color\",\"Red\"],\"ignoreCase\":[false,false],\"ignoreOrder\":false}",
                "{\"blanks\":[\"color\",\"Red\"]}", 10m);
            Run("4 旧数据无标记按忽略大小写", "{\"blanks\":[\"Color\"]}",
                "{\"blanks\":[\"color\"]}", 5m);
            Run("5 旧数据顺序不可颠倒", "{\"blanks\":[\"北京\",\"上海\"]}",
                "{\"blanks\":[\"上海\",\"北京\"]}", 10m);
        }
    }
}
