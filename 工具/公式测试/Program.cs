using System;
using System.Collections.Generic;
using System.IO;
using ExamSystem.Client;

namespace FormulaProbe
{
    /// <summary>
    /// 公式引擎回归测试：把一批代表性公式渲染成 PNG，人工目检排版是否正常。
    /// 用法：FormulaProbe.exe [输出目录]
    /// </summary>
    internal static class Program
    {
        private static readonly string[,] Cases = new string[,]
        {
            {"01-quadratic", @"x=\frac{-b\pm\sqrt{b^2-4ac}}{2a}"},
            {"02-sum", @"\sum_{i=1}^{n} i^{2}=\frac{n(n+1)(2n+1)}{6}"},
            {"03-integral", @"\int_{0}^{\infty} e^{-x^{2}}dx=\frac{\sqrt{\pi}}{2}"},
            {"04-root", @"\sqrt[3]{x+1}\leq\sqrt{x^{2}+1}"},
            {"05-delims", @"f(x)=\left(\frac{1}{2}\right)^{x}+\left[\frac{a}{b}\right]"},
            {"06-lim", @"\lim_{x\to 0}\frac{\sin x}{x}=1"},
            {"07-cjk", @"\text{面积}S=\pi r^{2}"},
            {"08-series", @"a_{1}x^{n}+a_{2}x^{n-1}+\cdots+a_{n}=0"},
            {"09-nested", @"\frac{\frac{1}{x}}{\frac{y}{z}}"},
            {"10-abs", @"\left|x\right|+\left\|y\right\|"},
            {"11-prod", @"\prod_{k=1}^{n}\left(1+\frac{1}{k}\right)"},
            {"12-greek", @"\alpha+\beta=\gamma,\ \Delta>0"},
            {"13-script", @"x_n^{2}+y_{k+1}^{3}"},
            {"14-spaces", @"a\times b\div c\approx 1.5\times 10^{3}"},
            {"15-plain", @"3x+2=8"}
        };

        [STAThread]
        private static int Main(string[] args)
        {
            string dir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "fxprobe");
            Directory.CreateDirectory(dir);

            Console.OutputEncoding = System.Text.Encoding.UTF8;
            int fail = 0;
            for (int i = 0; i < Cases.GetLength(0); i++)
            {
                string name = Cases[i, 0];
                string src = Cases[i, 1];
                try
                {
                    double w, h;
                    var png = FormulaEngine.RenderPng(src, 22);
                    var bmp = FormulaEngine.RenderBitmap(src, 22, 2.0, out w, out h);
                    File.WriteAllBytes(Path.Combine(dir, name + ".png"), png);
                    Console.WriteLine(string.Format("{0}\t{1}x{2}\t{3} B\t{4}",
                        name, (int)w, (int)h, png.Length, src));
                    if (png.Length < 200 || w < 8 || h < 8)
                    {
                        Console.WriteLine("  !! 输出过小，可能没画出来");
                        fail++;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine(string.Format("{0}\t异常：{1}", name, ex.Message));
                    fail++;
                }
            }

            // 边界用例：空串、只有空格、未闭合花括号、未知命令
            string[] edges = new string[] { "", "   ", @"\frac{1}{", @"\unknown{x}", "}", "{{{{" };
            for (int i = 0; i < edges.Length; i++)
            {
                try
                {
                    var png = FormulaEngine.RenderPng(edges[i], 22);
                    Console.WriteLine(string.Format("edge{0}\t{1} B\t[{2}]", i, png.Length, edges[i]));
                }
                catch (Exception ex)
                {
                    Console.WriteLine(string.Format("edge{0}\t异常（应为不抛）：{1}", i, ex.Message));
                    fail++;
                }
            }

            Console.WriteLine(fail == 0 ? "全部用例渲染成功" : ("失败 " + fail + " 例"));
            return fail == 0 ? 0 : 1;
        }
    }
}
