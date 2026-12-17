using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ExamSystem.Client
{
    /// <summary>
    /// 公式排版引擎（.NET 3.5 / WPF，无第三方依赖）。
    ///
    /// 输入是一小段 LaTeX 子集：\frac{}{}、\sqrt{}、\sqrt[n]{}、^{}、_{}、
    /// \left( \right)、\text{}、\sum_{}^{}、\prod_{}^{}、\int_{}^{}、
    /// \alpha 等希腊字母与 \leq \times \infty 等符号；其余字符原样排版，中文可直接写。
    ///
    /// 度量与绘制参数和服务端 www/app.js 里的 fmMeasure / fmPaint 完全一致，
    /// 教师端和考生端出的图看起来是同一个东西。
    /// </summary>
    public static class FormulaEngine
    {
        private const string FontName = "Times New Roman";

        private static readonly Dictionary<string, string> Symbols = new Dictionary<string, string>
        {
            {"alpha", "α"}, {"beta", "β"}, {"gamma", "γ"}, {"delta", "δ"}, {"epsilon", "ε"},
            {"varepsilon", "ε"}, {"zeta", "ζ"}, {"eta", "η"}, {"theta", "θ"}, {"vartheta", "ϑ"},
            {"iota", "ι"}, {"kappa", "κ"}, {"lambda", "λ"}, {"mu", "μ"}, {"nu", "ν"}, {"xi", "ξ"},
            {"pi", "π"}, {"rho", "ρ"}, {"sigma", "σ"}, {"tau", "τ"}, {"upsilon", "υ"},
            {"phi", "φ"}, {"varphi", "ϕ"}, {"chi", "χ"}, {"psi", "ψ"}, {"omega", "ω"},
            {"Gamma", "Γ"}, {"Delta", "Δ"}, {"Theta", "Θ"}, {"Lambda", "Λ"}, {"Xi", "Ξ"},
            {"Pi", "Π"}, {"Sigma", "Σ"}, {"Phi", "Φ"}, {"Psi", "Ψ"}, {"Omega", "Ω"},
            {"pm", "±"}, {"mp", "∓"}, {"times", "×"}, {"div", "÷"}, {"cdot", "·"}, {"ast", "∗"},
            {"leq", "≤"}, {"le", "≤"}, {"geq", "≥"}, {"ge", "≥"}, {"neq", "≠"}, {"ne", "≠"},
            {"approx", "≈"}, {"equiv", "≡"}, {"infty", "∞"}, {"propto", "∝"},
            {"therefore", "∴"}, {"because", "∵"}, {"in", "∈"}, {"notin", "∉"},
            {"subset", "⊂"}, {"subseteq", "⊆"}, {"cup", "∪"}, {"cap", "∩"}, {"emptyset", "Ø"},
            {"forall", "∀"}, {"exists", "∃"}, {"partial", "∂"}, {"nabla", "∇"}, {"angle", "∠"},
            {"perp", "⊥"}, {"parallel", "∥"}, {"triangle", "△"}, {"square", "□"},
            {"degree", "°"}, {"prime", "′"}, {"circ", "∘"}, {"cdots", "⋯"}, {"ldots", "…"},
            {"dots", "…"}, {"rightarrow", "→"}, {"Rightarrow", "⇒"}, {"leftarrow", "←"},
            {"leftrightarrow", "↔"}, {"uparrow", "↑"}, {"downarrow", "↓"},
            {"to", "→"}, {"gets", "←"}, {"mapsto", "↦"}, {"sim", "∼"}, {"mid", "|"}, {"colon", ":"}
        };

        private static readonly string[] Funcs = new string[]
        {
            "sin","cos","tan","cot","sec","csc","arcsin","arccos","arctan",
            "log","ln","lg","exp","lim","max","min","sup","inf","det","gcd","mod"
        };

        // ==================== 节点 ====================

        private abstract class Node
        {
            public double W, Asc, Desc, MSize;
            public double PadL;         // 行内左侧自动留白（运算符、中文与字母之间）
            public abstract void Measure(double size);
            public abstract void Paint(DrawingContext dc, double x, double y, double size);
        }

        private sealed class RowNode : Node
        {
            public readonly List<Node> Items = new List<Node>();
            public override void Measure(double size)
            {
                MSize = size;
                W = 0; Asc = 0; Desc = 0;
                for (int k = 0; k < Items.Count; k++)
                {
                    var it = Items[k];
                    it.Measure(size);
                    it.PadL = GapOf(Items, k, size);
                    W += it.PadL + it.W;
                    if (it.Asc > Asc) Asc = it.Asc;
                    if (it.Desc > Desc) Desc = it.Desc;
                }
            }
            public override void Paint(DrawingContext dc, double x, double y, double size)
            {
                double cx = x;
                foreach (var it in Items)
                {
                    cx += it.PadL;
                    it.Paint(dc, cx, y, size);
                    cx += it.W;
                }
            }
        }

        private static readonly string RelChars = "=<>≤≥≠≈≡⇒→←↔∴∵∈∉⊂⊆∝";
        private static readonly string BinChars = "+-±∓×÷·∪∩";

        private static string CharClass(string ch)
        {
            if (string.IsNullOrEmpty(ch)) return "";
            char c = ch[ch.Length - 1];
            if (RelChars.IndexOf(c) >= 0) return "rel";
            if (BinChars.IndexOf(c) >= 0) return "bin";
            if (c >= 0x4E00 && c <= 0x9FFF) return "cjk";
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) return "lat";
            if ("([{".IndexOf(c) >= 0) return "open";
            return "";
        }

        private static string LastChar(Node n)
        {
            var t = n as TextNode;
            if (t == null || string.IsNullOrEmpty(t.S)) return "";
            return t.S.Substring(t.S.Length - 1);
        }

        private static string FirstChar(Node n)
        {
            var t = n as TextNode;
            if (t == null || string.IsNullOrEmpty(t.S)) return "";
            return t.S.Substring(0, 1);
        }

        /// <summary>同一行里相邻两个元素之间要不要留白（与 app.js 的 fmGapOf 一致）</summary>
        private static double GapOf(List<Node> items, int k, double size)
        {
            if (k <= 0) return 0;
            var cur = items[k];
            var prev = items[k - 1];
            string a = LastChar(prev), b = FirstChar(cur);
            string ca = CharClass(a), cb = CharClass(b);
            if (a.Length == 0 && b.Length == 0) return 0.10 * size;
            if (ca == "rel" || cb == "rel") return 0.24 * size;
            if (ca == "bin" || cb == "bin")
            {
                if (ca == "bin" && (a == "-" || a == "+"))
                {
                    Node p2 = k >= 2 ? items[k - 2] : null;
                    string c2 = p2 != null ? CharClass(LastChar(p2)) : "";
                    if (p2 == null || c2 == "bin" || c2 == "rel" || c2 == "open") return 0.04 * size;
                }
                return 0.20 * size;
            }
            if ((ca == "cjk" && cb == "lat") || (ca == "lat" && cb == "cjk")) return 0.14 * size;
            if (!(prev is TextNode) && (cb == "lat" || cb == "")) return 0.10 * size;
            return 0;
        }

        private sealed class SpaceNode : Node
        {
            public double Factor;
            public override void Measure(double size) { MSize = size; W = Factor * size; Asc = 0; Desc = 0; }
            public override void Paint(DrawingContext dc, double x, double y, double size) { }
        }

        private sealed class TextNode : Node
        {
            public string S;
            public bool Upright;
            public override void Measure(double size)
            {
                MSize = size;
                var ft = MakeText(S, size, Italic);
                W = ft.WidthIncludingTrailingWhitespace;
                bool cjk = IsCjk(S);
                Asc = (cjk ? 0.88 : 0.72) * size;
                Desc = (cjk ? 0.14 : 0.22) * size;
            }
            private bool Italic
            {
                get
                {
                    if (Upright) return false;
                    return S != null && S.Length == 1 && IsLatinLetter(S[0]);
                }
            }
            public override void Paint(DrawingContext dc, double x, double y, double size)
            {
                if (string.IsNullOrEmpty(S)) return;
                var ft = MakeText(S, size, Italic);
                var geo = ft.BuildGeometry(new Point(x, y - ft.Baseline));
                dc.DrawGeometry(Brushes.Black, null, geo);
            }
        }

        private sealed class FracNode : Node
        {
            public Node Num, Den;
            public override void Measure(double size)
            {
                MSize = size;
                double s2 = Math.Max(9, size * 0.9);
                Num.Measure(s2); Den.Measure(s2);
                double axis = 0.28 * size, gap = 0.16 * size, bar = Math.Max(1, 0.045 * size);
                W = Math.Max(Num.W, Den.W) + 0.24 * size;
                Asc = axis + gap + bar / 2 + Num.Asc + Num.Desc;
                Desc = Den.Asc + Den.Desc + gap + bar / 2 - axis;
            }
            public override void Paint(DrawingContext dc, double x, double y, double size)
            {
                double s2 = Math.Max(9, size * 0.9);
                double axis = 0.28 * size, gap = 0.16 * size, bar = Math.Max(1, 0.045 * size);
                double barY = y - axis;
                double barW = Math.Max(Num.W, Den.W) + 0.24 * size;
                dc.DrawRectangle(Brushes.Black, null,
                    new Rect(x + (W - barW) / 2, barY - bar / 2, barW, bar));
                Num.Paint(dc, x + (W - Num.W) / 2, barY - bar / 2 - gap - Num.Desc, s2);
                Den.Paint(dc, x + (W - Den.W) / 2, barY + bar / 2 + gap + Den.Asc, s2);
            }
        }

        private sealed class SqrtNode : Node
        {
            public Node Body, Index;
            public override void Measure(double size)
            {
                MSize = size;
                double s2 = size * 0.98;
                Body.Measure(s2);
                double signW = 0.52 * size;
                W = signW + Body.W + 0.10 * size;
                Asc = Body.Asc + 0.16 * size;
                Desc = Body.Desc + 0.06 * size;
                if (Index != null)
                {
                    Index.Measure(Math.Max(9, size * 0.62));
                    W += Index.W;
                }
            }
            public override void Paint(DrawingContext dc, double x, double y, double size)
            {
                double s2 = size * 0.98;
                double signW = 0.52 * size;
                double idxW = Index != null ? Index.W : 0;
                double top = y - (Body.Asc + 0.16 * size);
                double bx = x + idxW;

                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(new Point(bx, y - Math.Max(0.16 * size, Body.Asc * 0.34)), false, false);
                    g.LineTo(new Point(bx + 0.22 * signW, y - Math.Max(0.10 * size, Body.Asc * 0.18)), true, false);
                    g.LineTo(new Point(bx + 0.52 * signW, y + 0.10 * size), true, false);
                    g.LineTo(new Point(bx + signW, top), true, false);
                    g.LineTo(new Point(bx + signW + Body.W + 0.10 * size, top), true, false);
                }
                var pen = new Pen(Brushes.Black, Math.Max(1, 0.05 * size))
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round
                };
                dc.DrawGeometry(null, pen, geo);

                if (Index != null)
                    Index.Paint(dc, x, top + 0.02 * size + Index.Asc * 0.55, Math.Max(9, size * 0.62));
                Body.Paint(dc, bx + signW + 0.04 * size, y, s2);
            }
        }

        private sealed class ScriptNode : Node
        {
            public Node Base, Sup, Sub;
            public override void Measure(double size)
            {
                MSize = size;
                double s2 = Math.Max(9, size * 0.7);
                Base.Measure(size);
                double supOff = 0.40 * size, subOff = 0.14 * size;
                double supW = 0, subW = 0;
                Asc = Base.Asc; Desc = Base.Desc;
                if (Sup != null)
                {
                    Sup.Measure(s2);
                    supW = Sup.W;
                    Asc = Math.Max(Asc, supOff + Sup.Asc);
                }
                if (Sub != null)
                {
                    Sub.Measure(s2);
                    subW = Sub.W;
                    Desc = Math.Max(Desc, subOff + Sub.Desc);
                }
                W = Base.W + 0.03 * size + Math.Max(supW, subW);
            }
            public override void Paint(DrawingContext dc, double x, double y, double size)
            {
                double s2 = Math.Max(9, size * 0.7);
                Base.Paint(dc, x, y, size);
                double sx = x + Base.W + 0.02 * size;
                if (Sup != null) Sup.Paint(dc, sx, y - 0.40 * size, s2);
                if (Sub != null) Sub.Paint(dc, sx, y + 0.14 * size, s2);
            }
        }

        private sealed class BigNode : Node
        {
            public string Op;
            public Node Sup, Sub;
            public override void Measure(double size)
            {
                MSize = size;
                double gs = 1.55 * size;
                double gw = MakeText(Op, gs, false).WidthIncludingTrailingWhitespace;
                W = gw;
                Asc = 0.70 * gs - 0.28 * size;
                Desc = 0.25 * gs + 0.28 * size;
                double s2 = Math.Max(9, size * 0.66);
                if (Sup != null)
                {
                    Sup.Measure(s2);
                    W = Math.Max(W, Sup.W);
                    Asc += 0.10 * size + Sup.Asc + Sup.Desc;
                }
                if (Sub != null)
                {
                    Sub.Measure(s2);
                    W = Math.Max(W, Sub.W);
                    Desc += 0.10 * size + Sub.Asc + Sub.Desc;
                }
            }
            public override void Paint(DrawingContext dc, double x, double y, double size)
            {
                double gs = 1.55 * size;
                double baseY = y + 0.28 * size;
                var ft = MakeText(Op, gs, false);
                double gw = ft.WidthIncludingTrailingWhitespace;
                var geo = ft.BuildGeometry(new Point(x + (W - gw) / 2, baseY - ft.Baseline));
                dc.DrawGeometry(Brushes.Black, null, geo);

                double s2 = Math.Max(9, size * 0.66);
                if (Sup != null)
                    Sup.Paint(dc, x + (W - Sup.W) / 2, baseY - 0.70 * gs - 0.10 * size - Sup.Desc, s2);
                if (Sub != null)
                    Sub.Paint(dc, x + (W - Sub.W) / 2, baseY + 0.25 * gs + 0.10 * size + Sub.Asc, s2);
            }
        }

        private sealed class DelimNode : Node
        {
            public string L, R;
            public Node Body;
            public override void Measure(double size)
            {
                MSize = size;
                Body.Measure(size);
                W = Body.W + 2 * (0.22 * size + 0.06 * size);
                Asc = Math.Max(Body.Asc, 0.78 * size);
                Desc = Math.Max(Body.Desc, 0.26 * size);
            }
            public override void Paint(DrawingContext dc, double x, double y, double size)
            {
                double sw = 0.22 * size, pad = 0.06 * size;
                double top = y - Body.Asc, bot = y + Body.Desc;
                if (!string.IsNullOrEmpty(L)) DrawBracket(dc, L, x, top, bot, sw, size);
                if (!string.IsNullOrEmpty(R)) DrawBracket(dc, R, x + W - sw, top, bot, sw, size);
                Body.Paint(dc, x + sw + pad, y, size);
            }
        }

        // ==================== 绘制工具 ====================

        private static FormattedText MakeText(string s, double size, bool italic)
        {
            var tf = new Typeface(new FontFamily(FontName),
                italic ? FontStyles.Italic : FontStyles.Normal,
                FontWeights.Normal, FontStretches.Normal);
            return new FormattedText(s ?? string.Empty, CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, tf, size, Brushes.Black);
        }

        private static bool IsLatinLetter(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
        }

        private static bool IsCjk(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (var c in s)
            {
                if ((c >= 0x2E80 && c <= 0x9FFF) || (c >= 0xF900 && c <= 0xFAFF) ||
                    (c >= 0xFF00 && c <= 0xFFEF)) return true;
            }
            return false;
        }

        private static void DrawBracket(DrawingContext dc, string ch, double x, double top,
            double bot, double w, double size)
        {
            var pen = new Pen(Brushes.Black, Math.Max(1, 0.055 * size))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            double mid = (top + bot) / 2;
            var geo = new StreamGeometry();

            if (ch == "(" || ch == ")" || ch == "{" || ch == "}" || ch == "〈" || ch == "〉")
            {
                bool right = ch == ")" || ch == "}" || ch == "〉";
                double spine = x + w * (right ? 0.28 : 0.72);
                double bulge = x + w * (right ? 0.88 : 0.12);
                using (var g = geo.Open())
                {
                    g.BeginFigure(new Point(spine, top), false, false);
                    g.QuadraticBezierTo(new Point(bulge, mid), new Point(spine, bot), true, true);
                }
                dc.DrawGeometry(null, pen, geo);
                return;
            }
            if (ch == "[" || ch == "]")
            {
                bool right = ch == "]";
                double spine = x + w * (right ? 0.80 : 0.20);
                double tip = x + w * (right ? 0.32 : 0.68);
                using (var g = geo.Open())
                {
                    g.BeginFigure(new Point(tip, top), false, false);
                    g.LineTo(new Point(spine, top), true, false);
                    g.LineTo(new Point(spine, bot), true, false);
                    g.LineTo(new Point(tip, bot), true, false);
                }
                dc.DrawGeometry(null, pen, geo);
                return;
            }
            if (ch == "‖")
            {
                using (var g = geo.Open())
                {
                    g.BeginFigure(new Point(x + w * 0.32, top), false, false);
                    g.LineTo(new Point(x + w * 0.32, bot), true, false);
                    g.BeginFigure(new Point(x + w * 0.68, top), false, false);
                    g.LineTo(new Point(x + w * 0.68, bot), true, false);
                }
                dc.DrawGeometry(null, pen, geo);
                return;
            }
            using (var g2 = geo.Open())
            {
                g2.BeginFigure(new Point(x + w * 0.5, top), false, false);
                g2.LineTo(new Point(x + w * 0.5, bot), true, false);
            }
            dc.DrawGeometry(null, pen, geo);
        }

        // ==================== 词法 ====================

        private struct Tok
        {
            public char Kind;   // c=命令 b={ e=} ^ _ [ ] s=空白 t=字符
            public string V;
        }

        private static List<Tok> Tokenize(string src)
        {
            var list = new List<Tok>();
            int i = 0;
            src = src ?? string.Empty;
            while (i < src.Length)
            {
                char c = src[i];
                if (c == '\\')
                {
                    int j = i + 1; string name = "";
                    if (j < src.Length && IsLatinLetter(src[j]))
                    {
                        while (j < src.Length && IsLatinLetter(src[j])) name += src[j++];
                    }
                    else if (j < src.Length) { name = src[j].ToString(); j++; }
                    list.Add(new Tok { Kind = 'c', V = name });
                    i = j; continue;
                }
                if (c == '{' || c == '}' || c == '^' || c == '_' || c == '[' || c == ']')
                {
                    list.Add(new Tok { Kind = c, V = null }); i++; continue;
                }
                if (char.IsWhiteSpace(c)) { list.Add(new Tok { Kind = 's', V = null }); i++; continue; }
                list.Add(new Tok { Kind = 't', V = c.ToString() }); i++;
            }
            return list;
        }

        // ==================== 语法 ====================

        private sealed class Parser
        {
            private readonly List<Tok> _tk;
            private int _i;

            public Parser(List<Tok> tk) { _tk = tk; }

            private bool End { get { return _i >= _tk.Count; } }
            private Tok Cur { get { return _tk[_i]; } }

            public RowNode ParseAll()
            {
                var r = ParseRow(null);
                return r;
            }

            private RowNode ParseRow(Func<Tok, bool> stop)
            {
                var row = new RowNode();
                while (!End)
                {
                    var t = Cur;
                    if (stop != null && stop(t)) break;
                    if (t.Kind == '}' || t.Kind == ']') break;
                    if (t.Kind == 's')
                    {
                        _i++;
                        if (row.Items.Count > 0) row.Items.Add(new SpaceNode { Factor = 0.18 });
                        continue;
                    }
                    var atom = ParseAtom();
                    if (atom == null) { _i++; continue; }
                    row.Items.Add(ParseScripts(atom));
                }
                return row;
            }

            private RowNode ParseGroupArg()
            {
                if (!End && Cur.Kind == '{')
                {
                    _i++;
                    var r = ParseRow(null);
                    if (!End && Cur.Kind == '}') _i++;
                    return r;
                }
                if (End) return new RowNode();
                var t = Cur;
                if (t.Kind == 't')
                {
                    _i++;
                    var r0 = new RowNode();
                    r0.Items.Add(new TextNode { S = t.V });
                    return r0;
                }
                if (t.Kind == 'c')
                {
                    _i++;
                    string sym;
                    var r1 = new RowNode();
                    r1.Items.Add(new TextNode
                    {
                        S = Symbols.TryGetValue(t.V ?? "", out sym) ? sym : (t.V ?? ""),
                        Upright = true
                    });
                    return r1;
                }
                return new RowNode();
            }

            private Node ParseScripts(Node baseNode)
            {
                Node sup = null, sub = null;
                while (!End && (Cur.Kind == '^' || Cur.Kind == '_'))
                {
                    char k = Cur.Kind; _i++;
                    var g = ParseGroupArg();
                    if (k == '^') sup = g; else sub = g;
                }
                if (sup == null && sub == null) return baseNode;
                var big = baseNode as BigNode;
                if (big != null)            // 求和/积分/连乘的上下限放到正上/正下
                {
                    if (sup != null) big.Sup = sup;
                    if (sub != null) big.Sub = sub;
                    return big;
                }
                return new ScriptNode { Base = baseNode, Sup = sup, Sub = sub };
            }

            private string DelimOf()
            {
                if (End) return "";
                var t = Cur;
                if (t.Kind == 't') { _i++; return t.V; }
                if (t.Kind == '[') { _i++; return "["; }
                if (t.Kind == ']') { _i++; return "]"; }
                if (t.Kind == '{') { _i++; return "{"; }
                if (t.Kind == '}') { _i++; return "}"; }
                if (t.Kind == 'c')
                {
                    _i++;
                    switch (t.V)
                    {
                        case "lbrace": return "{";
                        case "rbrace": return "}";
                        case "langle": return "〈";
                        case "rangle": return "〉";
                        case "vert": return "|";
                        case "Vert": return "‖";
                        case "|": return "‖";
                        default: return "|";
                    }
                }
                _i++; return "";
            }

            private string RawGroup()
            {
                var sb = new System.Text.StringBuilder();
                if (!End && Cur.Kind == '{')
                {
                    _i++;
                    int depth = 1;
                    while (!End)
                    {
                        var x = Cur;
                        if (x.Kind == '{') depth++;
                        else if (x.Kind == '}') { depth--; if (depth == 0) { _i++; break; } }
                        if (x.Kind == 'c') sb.Append('\\').Append(x.V ?? "");
                        else if (x.Kind == 's') sb.Append(' ');
                        else if (x.Kind == 't') sb.Append(x.V);
                        else sb.Append(x.Kind);
                        _i++;
                    }
                }
                return sb.ToString();
            }

            private Node ParseAtom()
            {
                if (End) return null;
                var t = Cur;
                if (t.Kind == 't') { _i++; return new TextNode { S = t.V }; }
                if (t.Kind == '{')
                {
                    _i++;
                    var r = ParseRow(null);
                    if (!End && Cur.Kind == '}') _i++;
                    return r;
                }
                if (t.Kind != 'c') return null;

                _i++;
                string n = t.V ?? "";
                switch (n)
                {
                    case "frac":
                        {
                            var a = ParseGroupArg();
                            var b = ParseGroupArg();
                            return new FracNode { Num = a, Den = b };
                        }
                    case "sqrt":
                        {
                            Node idx = null;
                            if (!End && Cur.Kind == '[')
                            {
                                _i++;
                                idx = ParseRow(delegate (Tok x) { return x.Kind == ']'; });
                                if (!End && Cur.Kind == ']') _i++;
                            }
                            var body = ParseGroupArg();
                            return new SqrtNode { Index = idx, Body = body };
                        }
                    case "text":
                        return new TextNode { S = RawGroup(), Upright = true };
                    case "left":
                        {
                            string l = DelimOf();
                            var body = ParseRow(delegate (Tok x) { return x.Kind == 'c' && x.V == "right"; });
                            string r = "";
                            if (!End && Cur.Kind == 'c' && Cur.V == "right") { _i++; r = DelimOf(); }
                            return new DelimNode { L = l, R = r, Body = body };
                        }
                    case "sum": return new BigNode { Op = "∑" };
                    case "prod": return new BigNode { Op = "∏" };
                    case "int": return new BigNode { Op = "∫" };
                    case "oint": return new BigNode { Op = "∮" };
                    case " ": case ",": case ";": case ":":
                        return new SpaceNode { Factor = n == " " ? 0.22 : 0.16 };
                    case "quad": return new SpaceNode { Factor = 1.0 };
                    case "qquad": return new SpaceNode { Factor = 2.0 };
                    case "!":
                        return new SpaceNode { Factor = -0.12 };
                }
                string sym;
                if (Symbols.TryGetValue(n, out sym)) return new TextNode { S = sym, Upright = true };
                for (int k = 0; k < Funcs.Length; k++)
                    if (Funcs[k] == n) return new TextNode { S = n, Upright = true };
                return new TextNode { S = n, Upright = true };
            }
        }

        // ==================== 对外接口 ====================

        /// <summary>公式是否为空（只有空白也算空）</summary>
        public static bool IsEmpty(string src)
        {
            return string.IsNullOrEmpty(src) || src.Trim().Length == 0;
        }

        /// <summary>生成矢量图形：以公式基线为原点、左下角为 (padX, padY+asc) 的整幅图</summary>
        public static DrawingGroup BuildDrawing(string src, double size, out double width, out double height)
        {
            var parser = new Parser(Tokenize(src));
            var root = parser.ParseAll();
            root.Measure(size);

            double padX = Math.Round(size * 0.26);
            double padY = Math.Round(size * 0.16);
            width = Math.Max(1, Math.Ceiling(root.W + padX * 2));
            height = Math.Max(1, Math.Ceiling(root.Asc + root.Desc + padY * 2));

            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                var content = new DrawingGroup();
                using (var cdc = content.Open())
                {
                    root.Paint(cdc, padX, padY + root.Asc, size);
                }
                dc.PushTransform(new TranslateTransform(0, 0));
                dc.DrawDrawing(content);
                dc.Pop();
            }
            group.Freeze();
            return group;
        }

        /// <summary>渲染为位图，scale=2 时按 2 倍像素出图（192 DPI），插入与打印都清晰</summary>
        public static BitmapSource RenderBitmap(string src, double size, double scale,
            out double width, out double height)
        {
            var drawing = BuildDrawing(src, size, out width, out height);
            int pw = Math.Max(1, (int)Math.Round(width * scale));
            int ph = Math.Max(1, (int)Math.Round(height * scale));

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                // 位图本身按 96*scale 的 DPI 出图，这里不能再叠加缩放，否则会被放大两次
                dc.DrawDrawing(drawing);
            }
            var rtb = new RenderTargetBitmap(pw, ph, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>渲染为 PNG 字节</summary>
        public static byte[] RenderPng(string src, double size)
        {
            double w, h;
            var bmp = RenderBitmap(src, size, 2.0, out w, out h);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var ms = new System.IO.MemoryStream())
            {
                enc.Save(ms);
                return ms.ToArray();
            }
        }
    }
}
