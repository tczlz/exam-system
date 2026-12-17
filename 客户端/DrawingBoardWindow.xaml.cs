using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace ExamSystem.Client
{
    /// <summary>
    /// 画板：手写作图后保存为 PNG，供考生作答、教师出题插入图片使用。
    /// 只依赖 .NET 3.5 自带的 InkCanvas / RenderTargetBitmap，不引入任何第三方库。
    /// </summary>
    public partial class DrawingBoardWindow : Window
    {
        private enum Tool { Pen, Highlighter, Eraser, Line, Arrow, Rect, Ellipse, Text }

        /// <summary>矢量形状/文字的一条记录，撤销与重绘都靠它</summary>
        private class ShapeRec
        {
            public string Kind;
            public double X1, Y1, X2, Y2;
            public Color Color;
            public double Width;
            public string Text;
            public double FontSize;
            public double TW, TH;
        }

        private class State
        {
            public byte[] Isf;
            public readonly List<ShapeRec> Shapes = new List<ShapeRec>();
        }

        private static readonly Color[] Palette = new Color[]
        {
            Color.FromRgb(0x1F, 0x23, 0x28), Color.FromRgb(0xE0, 0x2B, 0x2B), Color.FromRgb(0xE8, 0x6A, 0x14),
            Color.FromRgb(0xF2, 0xB0, 0x05), Color.FromRgb(0x2E, 0xA0, 0x43), Color.FromRgb(0x0E, 0x9F, 0x9F),
            Color.FromRgb(0x2F, 0x7F, 0xF0), Color.FromRgb(0x5B, 0x3F, 0xC9), Color.FromRgb(0xD6, 0x2F, 0xB4),
            Color.FromRgb(0x8A, 0x5A, 0x2B), Color.FromRgb(0x6B, 0x72, 0x80), Color.FromRgb(0xFF, 0xFF, 0xFF)
        };

        private Tool _tool = Tool.Pen;
        private Color _color = Color.FromRgb(0x1F, 0x23, 0x28);
        private double _penWidth = 3;

        private readonly List<ShapeRec> _shapes = new List<ShapeRec>();
        private readonly List<State> _undo = new List<State>();

        private ShapeRec _drawing;
        private FrameworkElement _preview;
        private TextBox _textEditor;
        private bool _dragCapture;

        /// <summary>保存后的 PNG 字节；为 null 表示取消</summary>
        public byte[] ResultPng { get; private set; }

        public DrawingBoardWindow()
        {
            InitializeComponent();
            BuildPalette();
            ApplyTool();
            UpdateUndoUi();
            PreviewKeyDown += Board_PreviewKeyDown;
            Loaded += (s, e) => Ink.Focus();
        }

        // ==================== 工具与笔属性 ====================

        private void BuildPalette()
        {
            foreach (var c in Palette)
            {
                var b = new Button
                {
                    Style = (Style)FindResource("SwatchBtn"),
                    Background = new SolidColorBrush(c),
                    Tag = c.ToString()
                };
                b.ToolTip = c == Colors.White ? "白色（可当橡皮涂白）" : "选择颜色";
                var cc = c;
                b.Click += (s, e) => PickColor(cc, (Button)s);
                ColorPanel.Children.Add(b);
            }
            var first = ColorPanel.Children[0] as Button;
            if (first != null) first.Tag = "on";
        }

        private void PickColor(Color c, Button btn)
        {
            _color = c;
            foreach (var child in ColorPanel.Children)
            {
                var b = child as Button;
                if (b != null) b.Tag = b == btn ? "on" : "";
            }
            ApplyTool();
        }

        private void WidthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _penWidth = Math.Max(1, Math.Round(e.NewValue));
            if (TxtWidth != null) TxtWidth.Text = ((int)_penWidth).ToString();
            if (Ink != null) ApplyTool();
        }

        private void Tool_Checked(object sender, RoutedEventArgs e)
        {
            if (Ink == null) return;    // 初始化过程中可能先触发
            var rb = sender as RadioButton;
            if (rb == null || rb.Tag == null) return;
            Tool t;
            switch (Convert.ToString(rb.Tag))
            {
                case "Pen": t = Tool.Pen; break;
                case "Highlighter": t = Tool.Highlighter; break;
                case "Eraser": t = Tool.Eraser; break;
                case "Line": t = Tool.Line; break;
                case "Arrow": t = Tool.Arrow; break;
                case "Rect": t = Tool.Rect; break;
                case "Ellipse": t = Tool.Ellipse; break;
                case "Text": t = Tool.Text; break;
                default: return;
            }
            if (_tool == Tool.Text && t != Tool.Text) CommitText();
            _tool = t;
            ApplyTool();
        }

        private void ApplyTool()
        {
            if (Ink == null) return;

            switch (_tool)
            {
                case Tool.Pen:
                    Ink.EditingMode = InkCanvasEditingMode.Ink;
                    Ink.DefaultDrawingAttributes = PenAttrs(_color, _penWidth, false);
                    break;

                case Tool.Highlighter:
                    Ink.EditingMode = InkCanvasEditingMode.Ink;
                    Ink.DefaultDrawingAttributes = PenAttrs(_color, _penWidth, true);
                    break;

                case Tool.Eraser:
                    Ink.EditingMode = InkCanvasEditingMode.EraseByPoint;
                    Ink.EraserShape = new EllipseStylusShape(16, 16);
                    break;

                default:
                    Ink.EditingMode = InkCanvasEditingMode.None;
                    break;
            }

            if (_tool == Tool.Text) Cursor = Cursors.IBeam;
            else if (_tool == Tool.Eraser) Cursor = Cursors.Hand;
            else Cursor = Cursors.Cross;
        }

        private static DrawingAttributes PenAttrs(Color c, double w, bool highlighter)
        {
            var da = new DrawingAttributes
            {
                Color = highlighter ? Color.FromArgb(0x60, c.R, c.G, c.B) : c,
                Width = highlighter ? w * 4 : w,
                Height = highlighter ? w * 4 : w,
                FitToCurve = true,
                IgnorePressure = highlighter,
                StylusTip = highlighter ? StylusTip.Rectangle : StylusTip.Ellipse
            };
            return da;
        }

        // ==================== 鼠标：形状与文字 ====================

        private void Surface_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_textEditor != null) { CommitText(); e.Handled = true; return; }

            if (_tool == Tool.Pen || _tool == Tool.Highlighter || _tool == Tool.Eraser)
            {
                PushUndo();     // 记下这一笔/这次擦除之前的状态
                return;
            }

            var p = e.GetPosition(ShapeLayer);
            if (_tool == Tool.Text)
            {
                PushUndo();
                BeginText(p);
                e.Handled = true;
                return;
            }

            PushUndo();
            _drawing = new ShapeRec
            {
                Kind = _tool == Tool.Line ? "line" : _tool == Tool.Arrow ? "arrow" :
                       _tool == Tool.Rect ? "rect" : "ellipse",
                X1 = p.X, Y1 = p.Y, X2 = p.X, Y2 = p.Y,
                Color = _color, Width = _penWidth
            };
            _preview = BuildShape(_drawing);
            ShapeLayer.Children.Add(_preview);
            _dragCapture = true;
            Surface.CaptureMouse();
            e.Handled = true;
        }

        private void Surface_MouseMove(object sender, MouseEventArgs e)
        {
            if (_drawing == null) return;
            var p = e.GetPosition(ShapeLayer);
            _drawing.X2 = p.X;
            _drawing.Y2 = p.Y;
            if (_preview != null) ShapeLayer.Children.Remove(_preview);
            _preview = BuildShape(_drawing);
            ShapeLayer.Children.Add(_preview);
        }

        private void Surface_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_drawing == null) return;
            if (_dragCapture) { _dragCapture = false; Surface.ReleaseMouseCapture(); }

            double dx = Math.Abs(_drawing.X2 - _drawing.X1);
            double dy = Math.Abs(_drawing.Y2 - _drawing.Y1);
            if (dx < 3 && dy < 3)
            {
                // 只是点了一下，不留下痕迹
                if (_preview != null) ShapeLayer.Children.Remove(_preview);
            }
            else
            {
                _shapes.Add(_drawing);
            }
            _preview = null;
            _drawing = null;
            e.Handled = true;
        }

        private void Surface_MouseLeave(object sender, MouseEventArgs e)
        {
            if (!_dragCapture) return;
            // 捕获期间仍会收到移动事件，这里不取消
        }

        private FrameworkElement BuildShape(ShapeRec r)
        {
            var brush = new SolidColorBrush(r.Color);
            double x1 = Math.Min(r.X1, r.X2), x2 = Math.Max(r.X1, r.X2);
            double y1 = Math.Min(r.Y1, r.Y2), y2 = Math.Max(r.Y1, r.Y2);

            switch (r.Kind)
            {
                case "line":
                {
                    var ln = new Line
                    {
                        X1 = r.X1, Y1 = r.Y1, X2 = r.X2, Y2 = r.Y2,
                        Stroke = brush, StrokeThickness = r.Width,
                        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
                    };
                    return ln;
                }
                case "arrow":
                {
                    var path = new Path
                    {
                        Data = ArrowGeometry(new Point(r.X1, r.Y1), new Point(r.X2, r.Y2), r.Width),
                        Stroke = brush, StrokeThickness = r.Width,
                        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                        StrokeLineJoin = PenLineJoin.Round
                    };
                    return path;
                }
                case "rect":
                {
                    var rc = new Rectangle
                    {
                        Width = Math.Max(1, x2 - x1), Height = Math.Max(1, y2 - y1),
                        Stroke = brush, StrokeThickness = r.Width, Fill = Brushes.Transparent
                    };
                    Canvas.SetLeft(rc, x1);
                    Canvas.SetTop(rc, y1);
                    return rc;
                }
                case "ellipse":
                {
                    var el = new Ellipse
                    {
                        Width = Math.Max(1, x2 - x1), Height = Math.Max(1, y2 - y1),
                        Stroke = brush, StrokeThickness = r.Width, Fill = Brushes.Transparent
                    };
                    Canvas.SetLeft(el, x1);
                    Canvas.SetTop(el, y1);
                    return el;
                }
                default:
                {
                    var tb = new TextBlock
                    {
                        Text = r.Text ?? "",
                        FontSize = r.FontSize <= 0 ? 16 : r.FontSize,
                        Foreground = brush,
                        FontFamily = new FontFamily("Microsoft YaHei")
                    };
                    Canvas.SetLeft(tb, r.X1);
                    Canvas.SetTop(tb, r.Y1);
                    return tb;
                }
            }
        }

        private static Geometry ArrowGeometry(Point a, Point b, double w)
        {
            var g = new GeometryGroup();
            g.Children.Add(new LineGeometry(a, b));
            double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            if (len >= 4)
            {
                double head = Math.Min(len * 0.6, Math.Max(10, w * 4 + 7));
                double ang = Math.Atan2(b.Y - a.Y, b.X - a.X);
                const double spread = 0.42;
                g.Children.Add(new LineGeometry(b, new Point(b.X - head * Math.Cos(ang - spread), b.Y - head * Math.Sin(ang - spread))));
                g.Children.Add(new LineGeometry(b, new Point(b.X - head * Math.Cos(ang + spread), b.Y - head * Math.Sin(ang + spread))));
            }
            return g;
        }

        private void BeginText(Point p)
        {
            _textEditor = new TextBox
            {
                MinWidth = 120,
                MinHeight = 32,
                FontSize = 16,
                FontFamily = new FontFamily("Microsoft YaHei"),
                Padding = new Thickness(4, 2, 4, 2),
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x2F, 0x7F, 0xF0)),
                BorderThickness = new Thickness(1),
                Background = Brushes.White,
                Foreground = new SolidColorBrush(_color)
            };
            Canvas.SetLeft(_textEditor, p.X);
            Canvas.SetTop(_textEditor, p.Y);
            Surface.Children.Add(_textEditor);   // 加在 InkCanvas 之上，便于输入
            _textEditor.Focus();

            _textEditor.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
                {
                    CommitText();
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter)
                {
                    CommitText();
                    e.Handled = true;
                }
            };
            _textEditor.LostFocus += (s, e) => CommitText();
        }

        private void CommitText()
        {
            var tb = _textEditor;
            if (tb == null) return;
            _textEditor = null;
            string txt = tb.Text;
            double x = Canvas.GetLeft(tb), y = Canvas.GetTop(tb);
            Surface.Children.Remove(tb);
            if (string.IsNullOrEmpty(txt)) { UpdateUndoUi(); return; }

            var rec = new ShapeRec
            {
                Kind = "text", X1 = x, Y1 = y, Color = _color, Width = _penWidth,
                Text = txt, FontSize = 16
            };
            var blk = BuildShape(rec);
            blk.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            rec.TW = Math.Max(8, blk.DesiredSize.Width);
            rec.TH = Math.Max(8, blk.DesiredSize.Height);
            _shapes.Add(rec);
            ShapeLayer.Children.Add(blk);
            UpdateUndoUi();
        }

        // ==================== 撤销 / 清空 ====================

        private State Capture()
        {
            var st = new State();
            if (Ink.Strokes.Count > 0)
            {
                using (var ms = new System.IO.MemoryStream())
                {
                    Ink.Strokes.Save(ms);
                    st.Isf = ms.ToArray();
                }
            }
            foreach (var s in _shapes)
            {
                st.Shapes.Add(new ShapeRec
                {
                    Kind = s.Kind, X1 = s.X1, Y1 = s.Y1, X2 = s.X2, Y2 = s.Y2,
                    Color = s.Color, Width = s.Width, Text = s.Text,
                    FontSize = s.FontSize, TW = s.TW, TH = s.TH
                });
            }
            return st;
        }

        private void PushUndo()
        {
            _undo.Add(Capture());
            if (_undo.Count > 50) _undo.RemoveAt(0);
            UpdateUndoUi();
        }

        private void Restore(State st)
        {
            _shapes.Clear();
            ShapeLayer.Children.Clear();

            if (st.Isf != null && st.Isf.Length > 0)
            {
                using (var ms = new System.IO.MemoryStream(st.Isf))
                {
                    Ink.Strokes.Clear();
                    Ink.Strokes.Add(new StrokeCollection(ms));
                }
            }
            else
            {
                Ink.Strokes.Clear();
            }

            foreach (var s in st.Shapes)
            {
                _shapes.Add(s);
                ShapeLayer.Children.Add(BuildShape(s));
            }
        }

        private void UpdateUndoUi()
        {
            if (BtnUndo != null) BtnUndo.IsEnabled = _undo.Count > 0;
        }

        private void BtnUndo_Click(object sender, RoutedEventArgs e)
        {
            if (_undo.Count == 0) return;
            var st = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);
            Restore(st);
            UpdateUndoUi();
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            if (Ink.Strokes.Count == 0 && _shapes.Count == 0) return;
            if (MessageBox.Show("清空整块画板？", "确认", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                return;
            PushUndo();
            Ink.Strokes.Clear();
            _shapes.Clear();
            ShapeLayer.Children.Clear();
        }

        // ==================== 保存 ====================

        private Rect ContentBounds()
        {
            Rect b = Rect.Empty;
            if (Ink.Strokes.Count > 0) b = Ink.Strokes.GetBounds();

            foreach (var s in _shapes)
            {
                Rect r;
                if (s.Kind == "text") r = new Rect(s.X1, s.Y1, Math.Max(4, s.TW), Math.Max(4, s.TH));
                else
                {
                    double x1 = Math.Min(s.X1, s.X2), x2 = Math.Max(s.X1, s.X2);
                    double y1 = Math.Min(s.Y1, s.Y2), y2 = Math.Max(s.Y1, s.Y2);
                    r = new Rect(x1, y1, Math.Max(1, x2 - x1), Math.Max(1, y2 - y1));
                }
                b = b.IsEmpty ? r : Rect.Union(b, r);
            }
            return b;
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            if (_textEditor != null) CommitText();
            if (_drawing != null && _preview != null)
            {
                ShapeLayer.Children.Remove(_preview);
                _preview = null;
                _drawing = null;
            }

            var b = ContentBounds();
            if (b.IsEmpty || b.Width < 2 || b.Height < 2)
            {
                MessageBox.Show("画板还是空的，请先书写或作图。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            double w = Surface.ActualWidth, h = Surface.ActualHeight;
            if (w < 4 || h < 4) { MessageBox.Show("画板区域尚未就绪，请稍后再试。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning); return; }

            const double scale = 2.0;    // 2 倍像素，导出/放大查看都不糊
            b.Inflate(14, 14);
            double x = Math.Max(0, Math.Floor(b.X));
            double y = Math.Max(0, Math.Floor(b.Y));
            double right = Math.Min(w, Math.Ceiling(b.Right));
            double bottom = Math.Min(h, Math.Ceiling(b.Bottom));
            int px = (int)x, py = (int)y;
            int pw = (int)Math.Max(1, right - x), ph = (int)Math.Max(1, bottom - y);

            try
            {
                var rtb = new RenderTargetBitmap(
                    (int)Math.Ceiling(w * scale), (int)Math.Ceiling(h * scale),
                    96 * scale, 96 * scale, PixelFormats.Pbgra32);
                rtb.Render(Surface);

                int cx = Math.Max(0, Math.Min(rtb.PixelWidth - 1, (int)Math.Floor(px * scale)));
                int cy = Math.Max(0, Math.Min(rtb.PixelHeight - 1, (int)Math.Floor(py * scale)));
                int cw = (int)Math.Min(rtb.PixelWidth - cx, Math.Max(1, Math.Ceiling(pw * scale)));
                int ch = (int)Math.Min(rtb.PixelHeight - cy, Math.Max(1, Math.Ceiling(ph * scale)));

                var crop = new CroppedBitmap(rtb, new Int32Rect(cx, cy, cw, ch));
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(crop));
                using (var ms = new System.IO.MemoryStream())
                {
                    enc.Save(ms);
                    ResultPng = ms.ToArray();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("生成图片失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            DialogResult = true;
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            ResultPng = null;
            DialogResult = false;
        }

        private void Board_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (_textEditor != null) { Surface.Children.Remove(_textEditor); _textEditor = null; }
                else { ResultPng = null; DialogResult = false; }
                e.Handled = true;
                return;
            }
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && e.Key == Key.Z)
            {
                BtnUndo_Click(null, null);
                e.Handled = true;
            }
        }
    }
}
