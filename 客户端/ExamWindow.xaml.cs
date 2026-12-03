using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using ExamSystem.Common;
using Microsoft.Win32;

namespace ExamSystem.Client
{
    /// <summary>考生作答窗口：题目区 + 答题卡 + 自动保存 + 断网缓存 + 违规取证</summary>
    public partial class ExamWindow : Window
    {
        private readonly ClientApi _api;
        private readonly Dictionary<string, object> _state;

        private List<Dictionary<string, object>> _questions = new List<Dictionary<string, object>>();
        private readonly Dictionary<int, Dictionary<string, object>> _answers = new Dictionary<int, Dictionary<string, object>>();

        private readonly Dictionary<int, UIElement> _cards = new Dictionary<int, UIElement>();
        private readonly Dictionary<int, StackPanel> _optionPanels = new Dictionary<int, StackPanel>();
        private readonly Dictionary<int, List<TextBox>> _fillBoxes = new Dictionary<int, List<TextBox>>();
        private readonly Dictionary<int, TextBox> _subjectiveBoxes = new Dictionary<int, TextBox>();
        private readonly Dictionary<int, Button> _cardButtons = new Dictionary<int, Button>();

        private readonly HashSet<int> _dirty = new HashSet<int>();
        private readonly Queue<object> _violations = new Queue<object>();
        private readonly HashSet<string> _reportedActivities = new HashSet<string>();

        private DispatcherTimer _tick, _heartbeat, _save, _poll, _devices, _activities;
        private int _remaining = -1;
        private bool _loaded, _submitted, _loadingUi, _saving, _offline, _paused, _locked, _capturing, _exitReported, _scanning, _monitorEnabled = true, _forceLogout;
        private HashSet<string> _knownUsb = new HashSet<string>();
        private HashSet<string> _cheatOptions = CheatCatalog.AllSet();

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        private string CacheKey
        {
            get { return _api.SessionId + "-" + _api.StudentCode; }
        }

        public ExamWindow(ClientApi api, Dictionary<string, object> state)
        {
            InitializeComponent();
            _api = api;
            _state = state;
            _monitorEnabled = ClientApi.B(state, "cheatMonitor", true);
            _cheatOptions = OptionsFromState(state);

            TxtSession.Text = api.SessionName;
            TxtStudent.Text = api.StudentName + "　" + api.StudentCode;
            Title = "在线考试 · " + api.SessionName;

            _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _tick.Tick += Tick_Tick;

            _heartbeat = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _heartbeat.Tick += (s, e) => HeartbeatAsync();

            _save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _save.Tick += (s, e) => { _save.Stop(); FlushAsync(); };

            _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _poll.Tick += (s, e) => PollAsync();

            _devices = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _devices.Tick += (s, e) => CheckUsb();

            _activities = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _activities.Tick += (s, e) => CheckActivityAsync();

            Loaded += async (s, e) => await StartAsync();
            Deactivated += (s, e) => OnWindowDeactivated();
            Closing += OnClosing;
        }

        // ==================== 启动 ====================

        private async Task StartAsync()
        {
            UpdateNet(true);
            try
            {
                var st = await TaskEx.Run(() => _api.GetState());
                ApplyCheatMonitorState(st);
                if (ClientApi.B(st, "locked") && ApplyViolationLock(st))
                {
                    _poll.Start();
                    return;
                }
            }
            catch { }
            var status = ClientApi.S(_state, "status");
            if (status == "paused")
            {
                _paused = true;
                SetExamLocked(true);
                ShowMask("考试已暂停", "监考教师暂停了本次考试，恢复后计时继续");
                _poll.Start();
                await CheckStateAsync();
                return;
            }
            if (status != "running")
            {
                ShowMask("等待监考教师开始考试", "请保持本页面开启，考试开始后自动加载试卷");
                _poll.Start();
                await CheckStateAsync();
                return;
            }
            await LoadPaperAsync();
        }

        private async Task PollAsync()
        {
            try
            {
                var st = await TaskEx.Run(() => _api.GetState());
                var status = ClientApi.S(st, "status");
                ApplyCheatMonitorState(st);
                if (ClientApi.B(st, "needsClear"))
                {
                    var removed = LocalCache.ClearAll();
                    try { await TaskEx.Run(() => _api.ClearReceipt(true, "考试端收到清除指令，删除缓存 " + removed + " 个文件")); } catch { }
                }
                if (ClientApi.B(st, "locked") && ApplyViolationLock(st))
                {
                    EnsureMonitorTimers();
                    return;
                }
                if (_locked)
                {
                    _locked = false;
                    UnlockPanel.Visibility = Visibility.Collapsed;
                    if (status == "running")
                    {
                        SetExamLocked(false);
                        ShowMask(false);
                        if (_loaded) _tick.Start();
                    }
                }
                if (status == "running")
                {
                    if (!_loaded || _paused)
                    {
                        _poll.Stop();
                        _paused = false;
                        await LoadPaperAsync();
                    }
                    else
                    {
                        // 教师延时或调整结束时间后，刷新剩余时间，避免按旧时间提前交卷
                        int rem = ClientApi.I(st, "remaining", -1);
                        _remaining = rem;
                        UpdateTimerText();
                        if (_remaining > 0) _tick.Start();
                        else if (_remaining == 0 && _loaded && !_submitted)
                        {
                            _tick.Stop();
                            TxtStatus.Text = "考试时间到，正在自动交卷";
                            DoSubmit(true);
                        }
                    }
                }
                else if (status == "paused")
                {
                    _paused = true;
                    _tick.Stop();
                    SetExamLocked(true);
                    int rem = ClientApi.I(st, "remaining", -1);
                    if (rem >= 0) { _remaining = rem; UpdateTimerText(); }
                    ShowMask("考试已暂停", "监考教师暂停了本次考试，恢复后计时继续");
                }
                else if (status == "finished" || status == "archived" || status == "cleared")
                {
                    _poll.Stop();
                    _tick.Stop();
                    _activities.Stop();
                    _devices.Stop();
                    SetExamLocked(true);
                    MaskTitle.Text = "本次考试已结束";
                    MaskSub.Text = "监考教师已收卷，你的作答以服务端记录为准";
                    Mask.Visibility = Visibility.Visible;
                }
                EnsureMonitorTimers();
            }
            catch { /* 网络抖动，继续轮询 */ }
        }

        private async Task CheckStateAsync()
        {
            try
            {
                var st = await TaskEx.Run(() => _api.GetState());
                ApplyCheatMonitorState(st);
                if (ClientApi.B(st, "locked") && ApplyViolationLock(st))
                {
                    _poll.Start();
                    return;
                }
                if (ClientApi.B(st, "submitted"))
                {
                    _poll.Stop();
                    MaskTitle.Text = "你已交卷";
                    MaskSub.Text = "本次考试已锁定，无需再次作答";
                }
                else if (ClientApi.S(st, "status") == "paused")
                {
                    _paused = true;
                    SetExamLocked(true);
                    ShowMask("考试已暂停", "监考教师暂停了本次考试，恢复后计时继续");
                }
                else if (ClientApi.S(st, "status") == "running")
                {
                    _poll.Stop();
                    await LoadPaperAsync();
                }
            }
            catch { }
        }

        private async Task LoadPaperAsync()
        {
            try
            {
                var paper = await TaskEx.Run(() => _api.GetPaper());
                _questions = ClientApi.ListOf(paper, "questions");
                _remaining = ClientApi.I(paper, "remaining", -1);

                // 合并本机缓存：服务端没有、本机有的作答，恢复并补传
                var cached = LocalCache.Load(CacheKey);
                var needPush = new List<int>();

                foreach (var q in _questions)
                {
                    int qid = ClientApi.I(q, "questionId");
                    var server = ClientApi.O(q, "answer") as Dictionary<string, object>;
                    Dictionary<string, object> cachedAns = null;
                    if (cached.ContainsKey(qid.ToString()))
                    {
                        var raw = cached[qid.ToString()] as Dictionary<string, object>;
                        if (raw != null) cachedAns = raw;
                    }

                    bool serverEmpty = server == null || !HasAnswer(server);
                    if (serverEmpty && cachedAns != null && HasAnswer(cachedAns))
                    {
                        _answers[qid] = cachedAns;
                        needPush.Add(qid);
                    }
                    else if (server != null && server.Count > 0)
                    {
                        _answers[qid] = server;
                    }
                    else
                    {
                        _answers[qid] = new Dictionary<string, object>();
                    }
                }

                _loadingUi = true;
                BuildQuestions();
                _loadingUi = false;
                RefreshAllCards();
                ShowMask(false, null, null);
                SetExamLocked(false);

                _loaded = true;
                _paused = false;
                _knownUsb = RemovableDrives();
                _tick.Start();
                _heartbeat.Start();
                _poll.Start();
                EnsureMonitorTimers();
                UpdateTimerText();
                TxtStatus.Text = "试卷已加载，作答自动保存";
                TxtLocal.Text = "本机缓存：" + CacheKey;
                if (_monitorEnabled) CheckActivityAsync();

                foreach (var qid in needPush) _dirty.Add(qid);
                if (needPush.Count > 0)
                {
                    TxtStatus.Text = "发现本机缓存作答 " + needPush.Count + " 题，正在补传到服务器";
                    FlushAsync();
                }
            }
            catch (Exception ex)
            {
                ShowMask("试卷加载失败", ex.Message + "\n请点击重新检测，或联系监考教师");
                _poll.Start();
            }
        }

        private void ShowMask(string title, string sub = null) { ShowMask(true, title, sub); }
        private void ShowMask(bool show, string title = null, string sub = null)
        {
            Mask.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show)
            {
                ImgMask.Visibility = Visibility.Visible;
                BtnRecheck.Visibility = Visibility.Visible;
                MaskSub.Visibility = Visibility.Visible;
            }
            if (title != null) MaskTitle.Text = title;
            if (sub != null) MaskSub.Text = sub;
        }

        /// <summary>异常/停考锁屏：只显示一句中性提示，不显示原因和任何操作。</summary>
        private void ShowAnomalyLockMask()
        {
            ShowMask("因某些原因你的考试暂停了，请联系监考老师。", "");
            ImgMask.Visibility = Visibility.Collapsed;
            BtnRecheck.Visibility = Visibility.Collapsed;
            MaskSub.Visibility = Visibility.Collapsed;
            UnlockPanel.Visibility = Visibility.Collapsed;
            PwdUnlock.Password = "";
        }

        /// <summary>暂停/结束时锁定题目和交卷按钮，避免键盘焦点仍在输入框里继续作答</summary>
        private void SetExamLocked(bool locked)
        {
            QuestionsPanel.IsEnabled = !locked;
            CardGrid.IsEnabled = !locked;
            BtnSubmit.IsEnabled = !locked;
        }

        // ==================== 界面构建 ====================

        private void BuildQuestions()
        {
            QuestionsPanel.Children.Clear();
            CardGrid.Children.Clear();
            _cards.Clear(); _optionPanels.Clear(); _fillBoxes.Clear(); _subjectiveBoxes.Clear(); _cardButtons.Clear();

            string lastSection = null;
            foreach (var q in _questions)
            {
                int qid = ClientApi.I(q, "questionId");
                int index = ClientApi.I(q, "index");
                string type = ClientApi.S(q, "type");
                string display = ClientApi.S(q, "display");
                string section = ClientApi.S(q, "section");
                decimal score = Convert.ToDecimal(ClientApi.O(q, "score") ?? 0m);

                // 同题型集中展示：进入新大题时加一条大题标题
                if (!string.IsNullOrEmpty(section) && section != lastSection)
                {
                    var secTitle = new Border
                    {
                        Background = new SolidColorBrush(Color.FromRgb(0xEA, 0xF2, 0xFF)),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(12, 8, 12, 8),
                        Margin = new Thickness(0, 6, 0, 10)
                    };
                    secTitle.Child = new TextBlock
                    {
                        Text = section,
                        FontSize = 15,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0xD8))
                    };
                    QuestionsPanel.Children.Add(secTitle);
                    lastSection = section;
                }

                // 题号按钮
                var btn = new Button
                {
                    Content = index.ToString(),
                    Height = 34,
                    Margin = new Thickness(0, 0, 6, 6),
                    Cursor = Cursors.Hand,
                    FontSize = 13,
                    Tag = qid
                };
                btn.Click += (s, e) => ScrollToQuestion((int)((Button)s).Tag);
                CardGrid.Children.Add(btn);
                _cardButtons[qid] = btn;

                // 题目卡片
                var card = new Border
                {
                    Background = Brushes.White,
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(20, 16, 20, 18),
                    Margin = new Thickness(0, 0, 0, 14),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0xE8, 0xEE)),
                    BorderThickness = new Thickness(1)
                };

                var stack = new StackPanel();

                var head = new Grid();
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var title = new TextBlock
                {
                    Text = "第 " + index + " 题　" + display,
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x20, 0x24, 0x2C))
                };
                head.Children.Add(title);

                var scoreText = new TextBlock
                {
                    Text = score.ToString("0.##") + " 分",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
                    HorizontalAlignment = HorizontalAlignment.Right
                };
                Grid.SetColumn(scoreText, 1);
                head.Children.Add(scoreText);
                stack.Children.Add(head);

                var stem = BuildRich(ClientApi.S(q, "stem"), 15);
                stem.Margin = new Thickness(0, 12, 0, 6);
                stack.Children.Add(stem);

                var saved = _answers.ContainsKey(qid) ? _answers[qid] : new Dictionary<string, object>();

                if (type == "single" || type == "multi" || type == "judge")
                {
                    var panel = new StackPanel();
                    _optionPanels[qid] = panel;
                    var options = ClientApi.ListOf(q, "options");

                    foreach (var o in options)
                    {
                        var key = ClientApi.S(o, "key");
                        var text = ClientApi.S(o, "text");
                        AddOptionRow(panel, qid, type, key, text);
                    }
                    stack.Children.Add(panel);
                    RefreshOptions(qid);
                }
                else if (type == "fill")
                {
                    int blankCount = ClientApi.I(q, "blankCount", 1);
                    if (blankCount <= 0) blankCount = 1;
                    var boxes = new List<TextBox>();
                    _fillBoxes[qid] = boxes;
                    var savedBlanks = BlanksOf(saved);

                    for (int i = 0; i < blankCount; i++)
                    {
                        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                        row.Children.Add(new TextBlock
                        {
                            Text = "第 " + (i + 1) + " 空",
                            FontSize = 13,
                            Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
                            VerticalAlignment = VerticalAlignment.Center,
                            Width = 56
                        });
                        var tb = new TextBox
                        {
                            Width = 320,
                            Height = 36,
                            FontSize = 14,
                            Text = i < savedBlanks.Count ? savedBlanks[i] : ""
                        };
                        tb.TextChanged += (s, e) => OnFillChanged(qid);
                        row.Children.Add(tb);
                        boxes.Add(tb);
                        stack.Children.Add(row);
                    }
                }
                else
                {
                    var tb = new TextBox
                    {
                        Height = 140,
                        AcceptsReturn = true,
                        TextWrapping = TextWrapping.Wrap,
                        VerticalContentAlignment = VerticalAlignment.Top,
                        Padding = new Thickness(10, 8, 10, 8),
                        FontSize = 14,
                        Margin = new Thickness(0, 10, 0, 0),
                        Text = ClientApi.S(saved, "text")
                    };
                    tb.TextChanged += (s, e) => OnSubjectiveChanged(qid);
                    tb.PreviewKeyDown += (s, e) =>
                    {
                        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control &&
                            (e.Key == Key.V || e.Key == Key.Insert))
                        {
                            if (Clipboard.ContainsImage())
                            {
                                e.Handled = true;
                                PasteImageAsync(qid);
                            }
                        }
                    };
                    _subjectiveBoxes[qid] = tb;
                    stack.Children.Add(tb);

                    var toolRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
                    var btnImg = new Button
                    {
                        Content = "插入图片（拍照/截图）",
                        Style = (Style)Application.Current.Resources["GhostButton"],
                        Padding = new Thickness(12, 0, 12, 0),
                        Tag = qid
                    };
                    btnImg.Click += BtnImage_Click;
                    toolRow.Children.Add(btnImg);
                    var imgTip = new TextBlock
                    {
                        Text = "支持 jpg / png / bmp，单张不超过 5MB",
                        FontSize = 11,
                        Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(10, 0, 0, 0)
                    };
                    toolRow.Children.Add(imgTip);
                    stack.Children.Add(toolRow);

                    var imgList = new StackPanel { Margin = new Thickness(0, 6, 0, 0), Tag = qid };
                    stack.Children.Add(imgList);
                }

                card.Child = stack;
                QuestionsPanel.Children.Add(card);
                _cards[qid] = card;
            }

            foreach (var qid in _subjectiveBoxes.Keys.ToList()) RenderAttachments(qid);
            foreach (var qid in _cardButtons.Keys) UpdateCard(qid);
        }

        // ==================== 富文本：文字 + 原尺寸图片 ====================

        private static readonly System.Text.RegularExpressions.Regex ImgRx =
            new System.Text.RegularExpressions.Regex(@"\[\[img:(\d+)\]\]");

        private TextBlock MakeText(string text, double fontSize)
        {
            return new TextBlock
            {
                Text = text ?? "",
                FontSize = fontSize,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = fontSize + 9
            };
        }

        /// <summary>把 [[img:Id]] 占位拆成文字块 + 图片块</summary>
        private StackPanel BuildRich(string text, double fontSize)
        {
            var panel = new StackPanel();
            var s = text ?? "";
            int last = 0;
            foreach (System.Text.RegularExpressions.Match m in ImgRx.Matches(s))
            {
                var pre = s.Substring(last, m.Index - last);
                double indent = 0;
                var trail = System.Text.RegularExpressions.Regex.Match(pre, "[ \t\u3000]+$");
                if (trail.Success)
                {
                    // 图片前的空格换算成左缩进（WPF 文本块会丢弃行尾空格）
                    foreach (char ch in trail.Value)
                        indent += ch == '\u3000' ? fontSize : (ch == '\t' ? fontSize * 2 : fontSize * 0.5);
                    pre = pre.Substring(0, pre.Length - trail.Value.Length);
                }
                if (pre.Length > 0) panel.Children.Add(MakeText(pre, fontSize));
                try { AddMediaImage(panel, Convert.ToInt32(m.Groups[1].Value), indent); }
                catch { }
                last = m.Index + m.Length;
            }
            if (last < s.Length) panel.Children.Add(MakeText(s.Substring(last), fontSize));
            if (panel.Children.Count == 0) panel.Children.Add(MakeText("", fontSize));
            return panel;
        }

        /// <summary>原图尺寸显示（不缩放），超宽时横向滚动</summary>
        private void AddMediaImage(Panel host, int mediaId, double indentPx = 0)
        {
            var img = new Image
            {
                Stretch = Stretch.None,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            var scroller = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(indentPx, 8, 0, 4),
                Content = img
            };
            host.Children.Add(scroller);
            LoadMediaAsync(mediaId, img);
        }

        private async void LoadMediaAsync(int mediaId, Image img)
        {
            try
            {
                var bytes = await TaskEx.Run(() => _api.DownloadMedia(mediaId));
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = new MemoryStream(bytes);
                bmp.EndInit();
                bmp.Freeze();
                img.Source = bmp;
                img.Width = bmp.PixelWidth;
                img.Height = bmp.PixelHeight;
            }
            catch (Exception ex) { Dbg("图片加载失败 id=" + mediaId + " " + ex.Message); }
        }

        /// <summary>选项行：自绘，点击即选中（不依赖 CheckBox/RadioButton）</summary>
        private void AddOptionRow(StackPanel panel, int qid, string type, string key, string text)
        {
            var row = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 6, 0, 0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Tag = key
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var marker = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1.5),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xC8, 0xCD, 0xD8)),
                Background = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            };
            g.Children.Add(marker);

            var t = new StackPanel
            {
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            t.Children.Add(new TextBlock
            {
                Text = key + ".  ",
                FontSize = 14,
                TextWrapping = TextWrapping.Wrap
            });
            var optBody = BuildRich(text, 14);
            t.Children.Add(optBody);
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            row.Child = g;
            row.MouseLeftButtonUp += (s, e) =>
            {
                Dbg("opt click qid=" + qid + " key=" + key + " type=" + type);
                ToggleOption(qid, type, key);
            };
            panel.Children.Add(row);
        }

        private void ToggleOption(int qid, string type, string key)
        {
            var ans = _answers.ContainsKey(qid) ? _answers[qid] : new Dictionary<string, object>();
            var keys = KeysOf(ans);
            if (type == "multi")
            {
                if (keys.Contains(key)) keys.Remove(key); else keys.Add(key);
            }
            else
            {
                keys.Clear();
                keys.Add(key);
            }
            ans["keys"] = keys;
            _answers[qid] = ans;
            RefreshOptions(qid);
            MarkDirty(qid);
        }

        private void RefreshOptions(int qid)
        {
            var panel = _optionPanels.ContainsKey(qid) ? _optionPanels[qid] : null;
            if (panel == null) return;
            var keys = KeysOf(_answers.ContainsKey(qid) ? _answers[qid] : null);
            var accent = new SolidColorBrush(Color.FromRgb(0x2F, 0x7F, 0xF0));
            var accentBg = new SolidColorBrush(Color.FromRgb(0xEA, 0xF2, 0xFF));
            var gray = new SolidColorBrush(Color.FromRgb(0xC8, 0xCD, 0xD8));
            foreach (var child in panel.Children)
            {
                var row = child as Border;
                if (row == null) continue;
                bool on = keys.Contains(Convert.ToString(row.Tag));
                row.Background = on ? accentBg : Brushes.Transparent;
                row.BorderBrush = on ? accent : Brushes.Transparent;
                row.BorderThickness = new Thickness(1);
                var g = row.Child as Grid;
                if (g == null || g.Children.Count == 0) continue;
                var marker = g.Children[0] as Border;
                if (marker == null) continue;
                marker.Background = on ? accent : Brushes.White;
                marker.BorderBrush = on ? accent : gray;
            }
        }

        private void RenderAttachments(int qid)
        {
            var card = _cards.ContainsKey(qid) ? _cards[qid] as Border : null;
            if (card == null) return;
            var stack = card.Child as StackPanel;
            if (stack == null) return;

            var ans = _answers.ContainsKey(qid) ? _answers[qid] : null;
            var imgs = ans != null ? ClientApi.ListOf(ans, "images") : new List<Dictionary<string, object>>();

            foreach (var child in stack.Children)
            {
                var sp = child as StackPanel;
                if (sp != null && sp.Tag is int && (int)sp.Tag == qid)
                {
                    sp.Children.Clear();
                    if (imgs.Count == 0) return;
                    sp.Children.Add(new TextBlock
                    {
                        Text = "已插入 " + imgs.Count + " 张图片（按原图大小显示）",
                        FontSize = 12,
                        Foreground = new SolidColorBrush(Color.FromRgb(0x2F, 0x7F, 0xF0))
                    });
                    foreach (var im in imgs)
                    {
                        var id = ClientApi.I(im, "id");
                        if (id > 0) AddMediaImage(sp, id);
                        else
                        {
                            var rel = ClientApi.S(im, "RelPath");
                            if (!string.IsNullOrEmpty(rel))
                                sp.Children.Add(new TextBlock
                                {
                                    Text = "图片文件：" + rel,
                                    FontSize = 12,
                                    Foreground = new SolidColorBrush(Color.FromRgb(0x2F, 0x7F, 0xF0)),
                                    TextWrapping = TextWrapping.Wrap
                                });
                        }
                    }
                    return;
                }
            }
        }

        private void ScrollToQuestion(int qid)
        {
            var card = _cards.ContainsKey(qid) ? _cards[qid] : null;
            if (card != null) ((FrameworkElement)card).BringIntoView();
        }

        // ==================== 作答变化 ====================

        private void OnFillChanged(int qid)
        {
            if (_loadingUi) return;
            var boxes = _fillBoxes[qid];
            var blanks = boxes.Select(b => b.Text).ToList();
            var ans = new Dictionary<string, object> { { "blanks", blanks } };
            _answers[qid] = ans;
            MarkDirty(qid);
        }

        private void OnSubjectiveChanged(int qid)
        {
            if (_loadingUi) return;
            var text = _subjectiveBoxes[qid].Text;
            var ans = _answers.ContainsKey(qid) ? _answers[qid] : new Dictionary<string, object>();
            ans["text"] = text;
            _answers[qid] = ans;
            MarkDirty(qid);
        }

        private void MarkDirty(int qid)
        {
            Dbg("MarkDirty qid=" + qid);
            _dirty.Add(qid);
            UpdateCard(qid);
            _save.Stop();
            _save.Start();
        }

        internal static void Dbg(string s)
        {
            try
            {
                System.IO.File.AppendAllText(@"D:\在建项目\考试系统\源码\客户端\bin\Debug\client-debug.log",
                    DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s + "\r\n");
            }
            catch { }
        }

        private void RefreshAllCards()
        {
            foreach (var qid in _cardButtons.Keys) UpdateCard(qid);
            UpdateProgress();
        }

        private void UpdateCard(int qid)
        {
            var btn = _cardButtons.ContainsKey(qid) ? _cardButtons[qid] : null;
            if (btn == null) return;
            bool answered = _answers.ContainsKey(qid) && HasAnswer(_answers[qid]);
            btn.Background = answered ? new SolidColorBrush(Color.FromRgb(0x2F, 0x7F, 0xF0)) : new SolidColorBrush(Color.FromRgb(0xE5, 0xE8, 0xEE));
            btn.Foreground = answered ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
            btn.BorderBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0xE8, 0xEE));
            btn.BorderThickness = new Thickness(1);
        }

        private void UpdateProgress()
        {
            int answered = _answers.Values.Count(HasAnswer);
            TxtProgress.Text = "已答 " + answered + " / " + _questions.Count + " 题";
        }

        private static bool HasAnswer(Dictionary<string, object> a)
        {
            if (a == null) return false;
            var keys = ClientApi.Arr(a, "keys");
            if (keys.Count > 0) return true;
            var blanks = ClientApi.Arr(a, "blanks");
            if (blanks.Any(b => !ExamSystem.Common.TextCompat.IsBlank(Convert.ToString(b)))) return true;
            var text = ClientApi.S(a, "text");
            if (!ExamSystem.Common.TextCompat.IsBlank(text)) return true;
            return ClientApi.Arr(a, "images").Count > 0;
        }

        // ==================== 保存 ====================

        private async void FlushAsync()
        {
            if (_saving) { _save.Start(); return; }
            var batch = _dirty.ToList();
            if (batch.Count == 0) { SaveCache(); return; }
            Dbg("Flush batch=" + batch.Count);
            _dirty.Clear();
            _saving = true;
            TxtAutoSave.Text = "正在保存…";
            try
            {
                foreach (var qid in batch)
                {
                    var ans = _answers.ContainsKey(qid) ? _answers[qid] : new Dictionary<string, object>();
                    var text = AnswerTextOf(ans);
                    try
                    {
                        await TaskEx.Run(() => _api.SaveAnswer(qid, ans, text));
                    }
                    catch (Exception)
                    {
                        _dirty.Add(qid); // 失败留在待存队列
                        throw;
                    }
                }
                TxtAutoSave.Text = "已保存 " + DateTime.Now.ToString("HH:mm:ss");
                UpdateNet(true);
            }
            catch (Exception ex)
            {
                Dbg("Flush fail: " + ex.Message);
                UpdateNet(false);
                TxtAutoSave.Text = "保存失败，已存本机";
                TxtStatus.Text = "网络异常：" + ex.Message + "（正在重试，作答已缓存本机）";
                _save.Start();
            }
            finally
            {
                _saving = false;
                SaveCache();
                UpdateProgress();
            }
        }

        private void SaveCache()
        {
            var dict = new Dictionary<string, object>();
            foreach (var kv in _answers) dict[kv.Key.ToString()] = kv.Value;
            LocalCache.Save(CacheKey, dict);
        }

        private static string AnswerTextOf(Dictionary<string, object> a)
        {
            if (a == null) return "";
            var keys = ClientApi.Arr(a, "keys");
            if (keys.Count > 0) return string.Join("|", keys.Select(Convert.ToString).ToArray());
            var blanks = ClientApi.Arr(a, "blanks");
            if (blanks.Count > 0) return string.Join("|", blanks.Select(Convert.ToString).ToArray());
            return ClientApi.S(a, "text");
        }

        private static List<string> KeysOf(Dictionary<string, object> a)
        {
            var list = new List<string>();
            foreach (var k in ClientApi.Arr(a, "keys")) list.Add(Convert.ToString(k));
            return list;
        }

        private static List<string> BlanksOf(Dictionary<string, object> a)
        {
            var list = new List<string>();
            foreach (var b in ClientApi.Arr(a, "blanks")) list.Add(Convert.ToString(b));
            return list;
        }

        // ==================== 心跳 / 违规 ====================

        private async void HeartbeatAsync()
        {
            var batch = new List<object>();
            while (_violations.Count > 0) batch.Add(_violations.Dequeue());
            try
            {
                await TaskEx.Run(() => _api.Heartbeat(batch));
                UpdateNet(true);
                if (_dirty.Count > 0) FlushAsync();
            }
            catch (Exception ex)
            {
                if (ex.Message != null && ex.Message.EndsWith("|401"))
                {
                    ForceRelogin("考试码已重置，当前登录状态已失效，请使用监考教师公布的新考试码重新登录。");
                    return;
                }
                UpdateNet(false);
                foreach (var v in batch) _violations.Enqueue(v);
            }
        }

        /// <summary>服务端重置考试并吊销令牌后，不再把关闭窗口记成“中途退出”，直接回登录页。</summary>
        private void ForceRelogin(string message)
        {
            if (_forceLogout) return;
            _forceLogout = true;
            try { _heartbeat.Stop(); } catch { }
            try { _save.Stop(); } catch { }
            try { _poll.Stop(); } catch { }
            try { _devices.Stop(); } catch { }
            try { _activities.Stop(); } catch { }
            try { _tick.Stop(); } catch { }
            MessageBox.Show(message, "考试码已更新", MessageBoxButton.OK, MessageBoxImage.Information);
            var login = new LoginWindow();
            login.Show();
            Close();
        }

        private void UpdateNet(bool ok)
        {
            _offline = !ok;
            DotNet.Fill = new SolidColorBrush(ok ? Color.FromRgb(0x12, 0xB7, 0x6A) : Color.FromRgb(0xE5, 0x48, 0x4D));
            TxtNet.Text = ok ? "已连接" : "网络中断，重试中";
        }

        private void OnWindowDeactivated()
        {
            if (!_monitorEnabled || !_loaded || _submitted || _locked || _capturing) return;
            var type = DetectForegroundAnomaly();
            if (type == null) return;
            if (!CheatCatalog.IsEnabled(_cheatOptions, type)) return;
            var detail = type + " " + DateTime.Now.ToString("HH:mm:ss");
            StartViolationCapture(type, detail);
        }

        private static string DetectForegroundAnomaly()
        {
            try
            {
                var h = GetForegroundWindow();
                if (h == IntPtr.Zero) return null;
                uint pid = 0;
                GetWindowThreadProcessId(h, out pid);
                if (pid == 0) return null;
                var name = Process.GetProcessById((int)pid).ProcessName.ToLowerInvariant();
                if (name == "examsystem.client" || name == "examsystem") return null;

                if (name.Contains("chrome") || name.Contains("msedge") || name.Contains("firefox")
                    || name.Contains("iexplore") || name.Contains("opera") || name.Contains("brave")
                    || name.Contains("360se") || name.Contains("360chrome") || name.Contains("sogouexplorer")
                    || name.Contains("qqbrowser") || name.Contains("browser"))
                    return "打开浏览器";

                if (name == "winword" || name == "wps" || name == "et" || name == "wpp")
                    return "打开Word文档";

                if (name.Contains("acrord") || name.Contains("acrobat") || name.Contains("foxit")
                    || name.Contains("pdf"))
                    return "打开PDF文档";

                if (ActivityMonitor.IsAiProcess(name))
                    return "运行人工智能客户端";

                if (name == "notepad" || name.Contains("notepad++") || name == "sublime_text"
                    || name == "code" || name == "gvim" || name == "vim" || name == "ultraedit")
                    return "打开文本文档";
            }
            catch { }
            return null;
        }

        private static HashSet<string> RemovableDrives()
        {
            var set = new HashSet<string>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    if (d.DriveType != DriveType.Removable) continue;
                    try { if (d.IsReady) set.Add(d.Name.ToUpperInvariant()); } catch { }
                }
            }
            catch { }
            return set;
        }

        /// <summary>服务端监考页开关：关闭后停止浏览器、文档、USB、远程、通讯、虚拟机、AI 客户端监控。</summary>
        private void ApplyCheatMonitorState(Dictionary<string, object> state)
        {
            bool enabled = ClientApi.B(state, "cheatMonitor", true);
            var nextOptions = OptionsFromState(state);
            bool optionsChanged = !SameSet(_cheatOptions, nextOptions);
            if (enabled == _monitorEnabled && !optionsChanged) return;
            _monitorEnabled = enabled;
            _cheatOptions = nextOptions;
            if (enabled)
            {
                _reportedActivities.Clear();
                _knownUsb = RemovableDrives();
            }
            EnsureMonitorTimers();
            if (enabled && _loaded && !_submitted && !_paused && !_locked) CheckActivityAsync();
        }

        /// <summary>状态接口带回的 cheatOptions 是已选键名数组；字段缺失时按默认全选。</summary>
        private static HashSet<string> OptionsFromState(Dictionary<string, object> state)
        {
            if (state == null || !state.ContainsKey("cheatOptions")) return CheatCatalog.AllSet();
            var set = new HashSet<string>();
            foreach (var item in ClientApi.Arr(state, "cheatOptions"))
            {
                var key = Convert.ToString(item);
                if (CheatCatalog.IsKnown(key)) set.Add(key);
            }
            return set;
        }

        private static bool SameSet(HashSet<string> a, HashSet<string> b)
        {
            if (a == null || b == null) return a == b;
            return a.Count == b.Count && a.SetEquals(b);
        }

        private void EnsureMonitorTimers()
        {
            bool shouldRun = _monitorEnabled && _loaded && !_submitted && !_paused && !_locked && _poll.IsEnabled;
            if (shouldRun)
            {
                if (!_activities.IsEnabled) _activities.Start();
                if (!_devices.IsEnabled) _devices.Start();
            }
            else
            {
                if (_activities.IsEnabled) _activities.Stop();
                if (_devices.IsEnabled) _devices.Stop();
            }
        }

        private async void CheckActivityAsync()
        {
            if (!_monitorEnabled || !_loaded || _submitted || _paused || _locked || _capturing || _scanning) return;
            _scanning = true;
            try
            {
                var hits = await TaskEx.Run(() => ActivityMonitor.Detect());
                if (!_monitorEnabled || !_loaded || _submitted || _paused || _locked || _capturing) return;
                foreach (var hit in hits)
                {
                    if (ExamSystem.Common.TextCompat.IsBlank(hit.Signature)) continue;
                    if (!CheatCatalog.IsEnabled(_cheatOptions, hit.Type)) continue;
                    if (!_reportedActivities.Add(hit.Signature)) continue;
                    StartViolationCapture(hit.Type, hit.Detail);
                    break;
                }
            }
            catch (Exception ex) { Dbg("环境监控失败: " + ex.Message); }
            finally { _scanning = false; }
        }

        private void CheckUsb()
        {
            if (!_monitorEnabled || !_loaded || _submitted || _locked || _capturing) return;
            if (!CheatCatalog.IsEnabled(_cheatOptions, "使用USB存储器")) return;
            var now = RemovableDrives();
            foreach (var d in now)
            {
                if (!_knownUsb.Contains(d))
                {
                    _knownUsb = now;
                    StartViolationCapture("使用USB存储器", "检测到可移动存储设备 " + d + " " + DateTime.Now.ToString("HH:mm:ss"));
                    return;
                }
            }
            _knownUsb = now;
        }

        /// <summary>首次截屏后立即暂停界面并锁屏，后续截图仍在后台完成。</summary>
        private void LockForViolation()
        {
            if (_locked) return;
            _locked = true;
            _tick.Stop();
            SetExamLocked(true);
            ShowAnomalyLockMask();
            TxtStatus.Text = "";
            EnsureMonitorTimers();
        }

        private async void StartViolationCapture(string type, string detail)
        {
            if (!_monitorEnabled || _capturing || _locked || _submitted || !_loaded) return;
            if (!CheatCatalog.IsEnabled(_cheatOptions, type)) return;
            _capturing = true;
            var shots = new List<object>();
            try
            {
                for (int i = 1; i <= 4; i++)
                {
                    if (i > 1) await TaskEx.Delay(15000);
                    if (_submitted) break;
                    if (!_monitorEnabled) return;
                    string b64 = null;
                    try { b64 = await TaskEx.Run(() => Guard.CaptureBase64(type, _api.StudentName, _api.StudentCode)); }
                    catch { }
                    if (i == 1) LockForViolation();
                    if (ExamSystem.Common.TextCompat.IsBlank(b64)) continue;
                    var local = SaveLocalShot(b64, type, i);
                    shots.Add(new Dictionary<string, object>
                    {
                        { "base64", b64 },
                        { "clientPath", local ?? "" }
                    });
                }

                if (!_monitorEnabled) return;

                Exception last = null;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        var res = await TaskEx.Run(() => _api.ReportViolationBatch(type, detail, shots));
                        last = null;
                        break;
                    }
                    catch (Exception ex) { last = ex; await TaskEx.Delay(2000); }
                }
                if (last != null) Dbg("异常记录上传失败: " + last.Message + "；截图已存本机");
            }
            finally { _capturing = false; }
        }

        private string SaveLocalShot(string base64, string type, int seq)
        {
            try
            {
                var safeType = type.Replace("\\", "_").Replace("/", "_").Replace(":", "_").Replace("*", "_")
                    .Replace("?", "_").Replace("\"", "_").Replace("<", "_").Replace(">", "_").Replace("|", "_");
                var dir = ExamSystem.Common.PathCompat.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ExamSystem", "违规截图", _api.SessionId.ToString(), _api.StudentCode, safeType);
                Directory.CreateDirectory(dir);
                var file = ExamSystem.Common.PathCompat.Combine(dir, DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + seq + ".png");
                File.WriteAllBytes(file, Convert.FromBase64String(base64));
                return file;
            }
            catch (Exception ex) { Dbg("本地截图保存失败: " + ex.Message); return null; }
        }

        private bool ApplyViolationLock(Dictionary<string, object> st)
        {
            var reason = ClientApi.S(st, "lockReason");
            if (ExamSystem.Common.TextCompat.IsBlank(reason)) return false;
            if (_locked) return true;
            _locked = true;
            _tick.Stop();
            SetExamLocked(true);
            ShowAnomalyLockMask();
            TxtStatus.Text = "";
            return true;
        }

        private async void BtnUnlock_Click(object sender, RoutedEventArgs e)
        {
            if (!_locked) return;
            var pwd = PwdUnlock.Password;
            if (ExamSystem.Common.TextCompat.IsBlank(pwd))
            {
                MessageBox.Show("请输入服务器登录密码。", "解锁", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                await TaskEx.Run(() => _api.Unlock(pwd));
                PwdUnlock.Password = "";
                _locked = false;
                UnlockPanel.Visibility = Visibility.Collapsed;
                var st = await TaskEx.Run(() => _api.GetState());
                if (ClientApi.B(st, "locked") && ApplyViolationLock(st))
                {
                    return;
                }
                if (ClientApi.S(st, "status") == "running" && _loaded)
                {
                    SetExamLocked(false);
                    ShowMask(false);
                    _tick.Start();
                    EnsureMonitorTimers();
                }
                TxtStatus.Text = "已解锁，可以继续答题";
            }
            catch (Exception ex)
            {
                MessageBox.Show("解锁失败：" + ex.Message, "解锁", MessageBoxButton.OK, MessageBoxImage.Warning);
                PwdUnlock.SelectAll();
            }
        }

        // ==================== 计时 ====================

        private void Tick_Tick(object sender, EventArgs e)
        {
            if (_paused) return;
            if (_remaining > 0)
            {
                _remaining--;
                UpdateTimerText();
                if (_remaining <= 0)
                {
                    _tick.Stop();
                    TxtStatus.Text = "考试时间到，正在自动交卷";
                    DoSubmit(true);
                }
                else if (_remaining == 300)
                {
                    MessageBox.Show("距离考试结束还有 5 分钟，请及时检查并交卷。", "时间提醒", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }

        private void UpdateTimerText()
        {
            if (_remaining < 0) { TxtTimer.Text = "不限时"; TxtTimer.FontSize = 20; return; }
            TxtTimer.FontSize = 26;
            int m = _remaining / 60, s = _remaining % 60;
            TxtTimer.Text = string.Format("{0:00}:{1:00}", m, s);
            TxtTimer.Foreground = _remaining <= 300
                ? new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D))
                : new SolidColorBrush(Color.FromRgb(0x2F, 0x7F, 0xF0));
        }

        // ==================== 交卷 ====================

        private void BtnSubmit_Click(object sender, RoutedEventArgs e)
        {
            int answered = _answers.Values.Count(HasAnswer);
            var r = MessageBox.Show("已作答 " + answered + " / " + _questions.Count + " 题。\n交卷后试卷立即锁定，确定交卷？",
                "确认交卷", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.OK) DoSubmit(false);
        }

        private async void DoSubmit(bool auto)
        {
            if (_submitted) return;
            _submitted = true;
            BtnSubmit.IsEnabled = false;
            _tick.Stop();
            _heartbeat.Stop();
            _save.Stop();
            _devices.Stop();
            _activities.Stop();
            TxtStatus.Text = auto ? "时间到，正在提交…" : "正在提交…";

            FlushAsync();
            await TaskEx.Delay(400);

            int answered = _answers.Values.Count(HasAnswer);
            var items = new List<KeyValuePair<int, string>>();
            foreach (var kv in _answers)
            {
                if (!HasAnswer(kv.Value)) continue;
                items.Add(new KeyValuePair<int, string>(kv.Key, AnswerTextOf(kv.Value)));
            }
            var digest = AnswerDigest.Digest(items);

            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var result = await TaskEx.Run(() => _api.Submit(answered, digest));
                    bool archived = ClientApi.B(result, "archived");
                    if (archived)
                    {
                        // 服务端已把本生数据归档，才清除本机作答缓存；违规截图等证据不删除。
                        var removed = LocalCache.ClearAll();
                        try { await TaskEx.Run(() => _api.ClearReceipt(true, "交卷归档后清除缓存 " + removed + " 个文件")); } catch { }
                        MessageBox.Show("交卷成功，考试数据已归档。\n请带好随身物品离开考场。", "交卷完成", MessageBoxButton.OK, MessageBoxImage.Information);
                        Close();
                        return;
                    }

                    MessageBox.Show("交卷已提交，但归档未完成，暂时不能清除本机数据。\n请留在座位并举手示意监考教师处理。",
                        "归档未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
                    TxtStatus.Text = "交卷已提交，等待归档";
                    _poll.Start();
                    return;
                }
                catch (Exception ex)
                {
                    if (ex.Message.Contains("考试已结束")) break;
                    if (attempt < 2) { await TaskEx.Delay(2000); continue; }
                    _submitted = false;
                    BtnSubmit.IsEnabled = true;
                    _tick.Start();
                    _heartbeat.Start();
                    MessageBox.Show("交卷未成功：" + ex.Message + "\n作答已保存在本机，请检查网络后重试或举手示意监考教师。",
                        "交卷失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    TxtStatus.Text = "交卷失败，请重试";
                    return;
                }
            }

            MessageBox.Show("本次考试已由监考教师结束，你的作答已随服务端记录提交。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            Close();
        }

        private async void PasteImageAsync(int qid)
        {
            try
            {
                var src = Clipboard.GetImage();
                if (src == null) { MessageBox.Show("剪贴板里没有图片。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(src));
                byte[] bytes;
                using (var ms = new MemoryStream()) { enc.Save(ms); bytes = ms.ToArray(); }
                if (bytes.Length > 5 * 1024 * 1024)
                {
                    MessageBox.Show("粘贴的图片超过 5MB，请压缩后再插入。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                await UploadAnswerImageAsync(qid, bytes, ".png", "粘贴图片.png");
            }
            catch (Exception ex)
            {
                MessageBox.Show("粘贴图片失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private async Task UploadAnswerImageAsync(int qid, byte[] bytes, string ext, string name)
        {
            TxtStatus.Text = "正在上传图片…";
            var res = await TaskEx.Run(() => _api.UploadAnswerImage(qid, bytes, ext, name));
            var ans = _answers.ContainsKey(qid) ? _answers[qid] : new Dictionary<string, object>();
            var imgs = ClientApi.ListOf(ans, "images");
            var arr = new List<object>();
            foreach (var im in imgs) arr.Add(im);
            arr.Add(new Dictionary<string, object>
            {
                { "id", ClientApi.I(res, "id") },
                { "name", name }
            });
            ans["images"] = arr;
            _answers[qid] = ans;
            MarkDirty(qid);
            RenderAttachments(qid);
            TxtStatus.Text = "图片已插入（" + arr.Count + " 张）";
        }

        // ==================== 附件 ====================

        private async void BtnImage_Click(object sender, RoutedEventArgs e)
        {
            var qid = Convert.ToInt32(((Button)sender).Tag);
            var dlg = new OpenFileDialog
            {
                Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp",
                Title = "选择要插入的图片"
            };
            if (dlg.ShowDialog() != true) return;

            try
            {
                var bytes = File.ReadAllBytes(dlg.FileName);
                if (bytes.Length > 5 * 1024 * 1024)
                {
                    MessageBox.Show("图片超过 5MB，请压缩后再插入。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                var ext = Path.GetExtension(dlg.FileName);
                TxtStatus.Text = "正在上传图片…";
                await UploadAnswerImageAsync(qid, bytes, ext, Path.GetFileName(dlg.FileName));
            }
            catch (Exception ex)
            {
                MessageBox.Show("图片上传失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // ==================== 关闭 ====================

        private void BtnRecheck_Click(object sender, RoutedEventArgs e) { PollAsync(); }

        private void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_forceLogout) { e.Cancel = false; return; }
            if (_exitReported || _submitted || !_loaded) return;
            if (_capturing)
            {
                e.Cancel = true;
                return;
            }
            var r = MessageBox.Show("确定退出考试？退出后本次考试作答可能无法继续。",
                "确认退出", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (r != MessageBoxResult.OK) { e.Cancel = true; return; }
            e.Cancel = true;
            ReportExitThenClose();
        }

        private async void ReportExitThenClose()
        {
            try
            {
                await TaskEx.Run(() => _api.ReportViolationBatch("中途退出",
                    "考生关闭考试窗口 " + DateTime.Now.ToString("HH:mm:ss"), new List<object>()));
            }
            catch { /* 网络异常时以服务端心跳和本地日志为准 */ }
            _exitReported = true;
            Close();
        }
    }
}
