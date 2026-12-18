using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ExamSystem.Client
{
    /// <summary>
    /// 公式窗口：左侧模板/符号/函数面板，右侧输入框 + 实时预览，插入后作为图片进入作答。
    /// 排版交给 FormulaEngine，与服务端 www/app.js 的公式引擎同一套度量。
    /// </summary>
    public partial class FormulaWindow : Window
    {
        private const double BaseSize = 22;

        private static readonly string[,] Templates = new string[,]
        {
            {"分式", @"\frac{}{}"},
            {"根式", @"\sqrt{}"},
            {"n 次根", @"\sqrt[3]{}"},
            {"上标", "^{}"},
            {"下标", "_{}"},
            {"角标", "_{}^{}"},
            {"求和", @"\sum_{i=1}^{n} "},
            {"连乘", @"\prod_{i=1}^{n} "},
            {"积分", @"\int_{a}^{b} "},
            {"圆括号", @"\left( \right)"},
            {"方括号", @"\left[ \right]"},
            {"绝对值", @"\left| \right|"},
            {"文字", @"\text{}"},
            {"约等", @"\approx "},
            {"不等", @"\neq "},
            {"小于等于", @"\leq "},
            {"大于等于", @"\geq "},
            {"无穷", @"\infty "},
            {"正负", @"\pm "},
            {"乘号", @"\times "}
        };

        private static readonly string[,] SymbolChips = new string[,]
        {
            {"α", @"\alpha "}, {"β", @"\beta "}, {"γ", @"\gamma "}, {"δ", @"\delta "},
            {"ε", @"\varepsilon "}, {"θ", @"\theta "}, {"λ", @"\lambda "}, {"μ", @"\mu "},
            {"π", @"\pi "}, {"ρ", @"\rho "}, {"σ", @"\sigma "}, {"φ", @"\varphi "},
            {"ω", @"\omega "}, {"Δ", @"\Delta "}, {"Σ", @"\Sigma "}, {"Ω", @"\Omega "},
            {"±", @"\pm "}, {"×", @"\times "}, {"÷", @"\div "}, {"·", @"\cdot "},
            {"≤", @"\leq "}, {"≥", @"\geq "}, {"≠", @"\neq "}, {"≈", @"\approx "},
            {"≡", @"\equiv "}, {"∞", @"\infty "}, {"∝", @"\propto "}, {"∈", @"\in "},
            {"∉", @"\notin "}, {"⊂", @"\subset "}, {"∪", @"\cup "}, {"∩", @"\cap "},
            {"∀", @"\forall "}, {"∃", @"\exists "}, {"∂", @"\partial "}, {"∇", @"\nabla "},
            {"→", @"\rightarrow "}, {"⇒", @"\Rightarrow "}, {"↔", @"\leftrightarrow "},
            {"∴", @"\therefore "}, {"∵", @"\because "}, {"∠", @"\angle "}, {"⊥", @"\perp "},
            {"∥", @"\parallel "}, {"△", @"\triangle "}, {"°", @"\degree "}, {"′", @"\prime "},
            {"···", @"\cdots "}
        };

        private static readonly string[] Functions = new string[]
        {
            "sin","cos","tan","cot","sec","csc","arcsin","arccos","arctan",
            "log","ln","lg","exp","lim","max","min","sup","inf","det","gcd","mod"
        };

        /// <summary>保存后的 PNG 字节；null 表示取消</summary>
        public byte[] ResultPng { get; private set; }

        private readonly DispatcherTimer _timer;
        private double _previewW, _previewH;

        public FormulaWindow()
        {
            InitializeComponent();
            BuildPalette();

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _timer.Tick += delegate { _timer.Stop(); RefreshPreview(); };

            Loaded += delegate { TxtSrc.Focus(); };
            PreviewKeyDown += OnKeyDown;
            RefreshPreview();
        }

        private void BuildPalette()
        {
            for (int i = 0; i < Templates.GetLength(0); i++)
            {
                var text = Templates[i, 0];
                var snippet = Templates[i, 1];
                var b = new Button { Content = text, Style = (Style)FindResource("Chip") };
                b.ToolTip = snippet.Trim();
                b.Click += delegate { InsertSnippet(snippet); };
                PalTpl.Children.Add(b);
            }
            for (int i = 0; i < SymbolChips.GetLength(0); i++)
            {
                var text = SymbolChips[i, 0];
                var snippet = SymbolChips[i, 1];
                var b = new Button { Content = text, Style = (Style)FindResource("SymChip") };
                b.ToolTip = snippet.Trim();
                b.Click += delegate { InsertSnippet(snippet); };
                PalSym.Children.Add(b);
            }
            for (int i = 0; i < Functions.Length; i++)
            {
                var name = Functions[i];
                var b = new Button { Content = name, Style = (Style)FindResource("Chip") };
                b.ToolTip = @"\" + name;
                b.Click += delegate { InsertSnippet(@"\" + name + " "); };
                PalFn.Children.Add(b);
            }
        }

        private void InsertSnippet(string snippet)
        {
            int s = TxtSrc.SelectionStart;
            int len = TxtSrc.SelectionLength;
            string text = TxtSrc.Text ?? string.Empty;
            TxtSrc.Text = text.Substring(0, s) + snippet + text.Substring(s + len);

            int caret = s + snippet.Length;
            int hollow = snippet.IndexOf("{}", StringComparison.Ordinal);
            if (hollow >= 0) caret = s + hollow + 1;
            TxtSrc.SelectionStart = caret;
            TxtSrc.SelectionLength = 0;
            TxtSrc.Focus();
            RefreshPreview();
        }

        private void TxtSrc_TextChanged(object sender, TextChangedEventArgs e)
        {
            _timer.Stop();
            _timer.Start();
        }

        private void RefreshPreview()
        {
            string src = TxtSrc.Text ?? string.Empty;
            if (src.Trim().Length == 0)
            {
                PreviewImage.Source = null;
                _previewW = _previewH = 0;
                SetMsg("还没有输入公式。点左侧模板或直接键入，例如 \\frac{1}{2}。", Brushes.Gray);
                return;
            }
            try
            {
                double w, h;
                var bmp = FormulaEngine.RenderBitmap(src, BaseSize, 2.0, out w, out h);
                PreviewImage.Source = bmp;
                _previewW = w; _previewH = h;
                if (w > 3600)
                    SetMsg("公式太宽（" + (int)w + " 像素），建议拆成两行或缩短。", Brushes.DarkOrange);
                else
                    SetMsg("预览尺寸 " + (int)w + "×" + (int)h + " 像素；插入后按图片保存，导出与打印都按原样显示。", Brushes.Gray);
            }
            catch (Exception ex)
            {
                PreviewImage.Source = null;
                SetMsg("公式排版失败：" + ex.Message, Brushes.Firebrick);
            }
        }

        private void SetMsg(string text, Brush color)
        {
            TxtMsg.Text = text;
            TxtMsg.Foreground = color;
        }

        private void BtnOk_Click(object sender, RoutedEventArgs e)
        {
            string src = (TxtSrc.Text ?? string.Empty).Trim();
            if (src.Length == 0)
            {
                MessageBox.Show("请先输入公式。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                if (_previewW == 0 || _previewH == 0) RefreshPreview();
                if (_previewW > 6000)
                {
                    MessageBox.Show("公式太宽，请拆成两行后再插入。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                var bytes = FormulaEngine.RenderPng(src, BaseSize);
                if (bytes == null || bytes.Length == 0)
                {
                    MessageBox.Show("公式图片生成失败，请缩短后重试。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (bytes.Length > 5 * 1024 * 1024)
                {
                    MessageBox.Show("公式图片超过 5MB，请拆成更短的公式。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                ResultPng = bytes;
                DialogResult = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show("公式图片生成失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            ResultPng = null;
            DialogResult = false;
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                ResultPng = null;
                DialogResult = false;
                e.Handled = true;
                return;
            }
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && e.Key == Key.Enter)
            {
                BtnOk_Click(null, null);
                e.Handled = true;
            }
        }
    }
}
