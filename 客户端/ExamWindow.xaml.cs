using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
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
        private readonly List<int> _order = new List<int>();
        private readonly Dictionary<int, QMeta> _meta = new Dictionary<int, QMeta>();
        private readonly Dictionary<int, decimal> _secScore = new Dictionary<int, decimal>();
        private readonly List<CardGroup> _cardGroups = new List<CardGroup>();
        private readonly HashSet<int> _marked = new HashSet<int>();
        private bool _onlyMarked;
        private int _currentQid;
        private bool _uiLocked;

        private readonly HashSet<int> _dirty = new HashSet<int>();
        private readonly Queue<object> _violations = new Queue<object>();
        private readonly HashSet<string> _reportedActivities = new HashSet<string>();

        private DispatcherTimer _tick, _heartbeat, _save, _poll, _devices, _activities;
        private int _remaining = -1;
        private bool _loaded, _submitted, _loadingUi, _saving, _offline, _paused, _locked, _capturing, _exitReported, _scanning, _monitorEnabled = true, _forceLogout;
        /// <summary>服务端中断过、结束时间被挂起等待教师确定：客户端不认结束状态，保持可答</summary>
        private bool _endPending;
        /// <summary>已发起交卷但网络中断：恢复联系后自动补交，期间不提示考生</summary>
        private bool _pendingSubmit;
        /// <summary>本机自己锁的屏（断联违规）：只认教师密码或服务端解锁，不会因为恢复联系自动解锁</summary>
        private bool _selfLocked;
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
            TxtStuName.Text = api.StudentName;
            TxtStuNo.Text = "学号：" + api.StudentCode;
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

            RestorePendingMedia();
            RestoreLocalLock();
        }

        /// <summary>重新进入考试时把上次断联残留的待传图片接回来，继续补传</summary>
        private void RestorePendingMedia()
        {
            try
            {
                var p = LocalCache.LoadPending();
                if (p.Count == 0) return;
                if (ClientApi.I(p, "sessionId") != _api.SessionId) return;
                if (ClientApi.S(p, "studentCode") != _api.StudentCode) return;
                _localMedia.Clear();
                foreach (var o in ClientApi.Arr(p, "media"))
                {
                    var d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    int id = ClientApi.I(d, "id");
                    var path = ClientApi.S(d, "path");
                    if (id >= 0 || string.IsNullOrEmpty(path)) continue;
                    _localMedia[id] = new LocalMedia { Qid = ClientApi.I(d, "qid"), Path = path, Name = ClientApi.S(d, "name") };
                    if (id <= _nextTempMedia) _nextTempMedia = id - 1;
                }
            }
            catch { }
        }

        /// <summary>断联期间被锁屏的，重进考试时仍然锁着，直到教师解锁</summary>
        private void RestoreLocalLock()
        {
            try
            {
                var l = LocalCache.LoadLock();
                if (l.Count == 0) return;
                if (ClientApi.I(l, "sessionId") != _api.SessionId) return;
                var reason = ClientApi.S(l, "reason");
                if (string.IsNullOrEmpty(reason)) return;
                _locked = true;
                _selfLocked = true;
                _tick.Stop();
                SetExamLocked(true);
                ShowAnomalyLockMask();
            }
            catch { }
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
                    // 本机因断联违规自己锁的屏：网络恢复也不能自动解锁，必须由监考教师处理
                    if (_selfLocked) { EnsureMonitorTimers(); return; }
                    _locked = false;
                    UnlockPanel.Visibility = Visibility.Collapsed;
                    LocalCache.ClearLock();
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
                        bool endPending = ClientApi.B(st, "endPending");
                        _endPending = endPending;
                        int rem = ClientApi.I(st, "remaining", -1);
                        if (endPending)
                        {
                            // 服务端中断过、教师还没定结束时间：计时停在 00:00，保持可答，不自动交卷
                            _tick.Stop();
                            _remaining = 0;
                            UpdateTimerText();
                            if (_locked) { }
                            else { SetExamLocked(false); if (!_uiLocked) ShowMask(false); }
                            TxtStatus.Text = "考试时间已到，请等待监考教师安排";
                        }
                        else
                        {
                            _remaining = rem;
                            UpdateTimerText();
                            if (_remaining > 0) _tick.Start();
                            else if (_remaining == 0 && _loaded && !_submitted)
                            {
                                _tick.Stop();
                                TxtStatus.Text = "考试时间到，正在提交…";
                                DoSubmit(true);
                            }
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
                // 断联期间点过交卷：恢复联系后自动补交，不再打扰考生
                if (_pendingSubmit && !_submitted && status == "running" && !_endPending)
                {
                    _pendingSubmit = false;
                    DoSubmit(true);
                    return;
                }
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

                // 左侧卷面信息：题量、满分、考试时间
                decimal full = 0;
                foreach (var q in _questions) full += Convert.ToDecimal(ClientApi.O(q, "score") ?? 0m);
                TxtQTotal.Text = _questions.Count.ToString();
                TxtFullScore.Text = full.ToString("0.##");
                TxtExamSpan.Text = ExamSpanText(ClientApi.S(paper, "startAt"), ClientApi.S(paper, "endAt"));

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
            _uiLocked = locked;
            QuestionsPanel.IsEnabled = !locked;
            CardPanel.IsEnabled = !locked;
            BtnSubmit.IsEnabled = !locked;
            UpdateNavState();
        }

        // ==================== 界面构建 ====================

        private void BuildQuestions()
        {
            QuestionsPanel.Children.Clear();
            CardPanel.Children.Clear();
            _cards.Clear(); _optionPanels.Clear(); _fillBoxes.Clear(); _subjectiveBoxes.Clear(); _cardButtons.Clear();
            _meta.Clear(); _order.Clear(); _secScore.Clear(); _cardGroups.Clear(); _currentQid = 0;

            // 大题分组：同一大题的小题连续排列，小题号在大题内从 1 重新开始
            var groups = new List<KeyValuePair<string, List<Dictionary<string, object>>>>();
            foreach (var q in _questions)
            {
                string sec = ClientApi.S(q, "section");
                if (groups.Count == 0 || !string.Equals(groups[groups.Count - 1].Key, sec, StringComparison.Ordinal))
                    groups.Add(new KeyValuePair<string, List<Dictionary<string, object>>>(sec, new List<Dictionary<string, object>>()));
                groups[groups.Count - 1].Value.Add(q);
            }

            int secNo = 0;
            foreach (var g in groups)
            {
                secNo++;
                decimal secSum = 0;
                for (int i = 0; i < g.Value.Count; i++)
                {
                    _meta[ClientApi.I(g.Value[i], "questionId")] = new QMeta
                    {
                        SecNo = secNo,
                        Section = g.Key,
                        NoInSec = i + 1,
                        SecCount = g.Value.Count
                    };
                    secSum += Convert.ToDecimal(ClientApi.O(g.Value[i], "score") ?? 0m);
                }
                _secScore[secNo] = secSum;
            }

            // 答题卡：大题标题（含题数、分值）+ 该大题的小题号
            secNo = 0;
            foreach (var g in groups)
            {
                secNo++;
                string secName = string.IsNullOrEmpty(g.Key) ? "本卷题目" : g.Key;
                string secLabel = CnNo(secNo) + "、" + secName;
                var title = new TextBlock
                {
                    Text = secLabel + "（" + g.Value.Count + " 题，" + _secScore[secNo].ToString("0.##") + " 分）",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x47, 0x54, 0x67)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, secNo == 1 ? 4 : 14, 0, 6)
                };
                CardPanel.Children.Add(title);
                var wrap = new WrapPanel();
                var cg = new CardGroup { Title = title, Panel = wrap };
                foreach (var q in g.Value)
                {
                    int qid = ClientApi.I(q, "questionId");
                    var btn = new Button
                    {
                        Content = _meta[qid].NoInSec.ToString(),
                        Width = 36,
                        Height = 32,
                        Margin = new Thickness(0, 0, 6, 6),
                        Cursor = Cursors.Hand,
                        FontSize = 13,
                        Tag = qid,
                        ToolTip = secLabel + " 第 " + _meta[qid].NoInSec + " 题"
                    };
                    btn.Click += (s, e) => ShowQuestion((int)((Button)s).Tag);
                    wrap.Children.Add(btn);
                    _cardButtons[qid] = btn;
                    cg.Qids.Add(qid);
                }
                CardPanel.Children.Add(wrap);
                _cardGroups.Add(cg);
            }

            // 逐题建卡片：先建好放在内存里，切换题目时才放进题目区
            foreach (var q in _questions)
            {
                int qid = ClientApi.I(q, "questionId");
                QMeta meta = _meta[qid];
                string type = ClientApi.S(q, "type");
                string display = ClientApi.S(q, "display");
                decimal score = Convert.ToDecimal(ClientApi.O(q, "score") ?? 0m);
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

                // 题号与分值同排，如「8.（简答题，5.0 分）」
                stack.Children.Add(new TextBlock
                {
                    Text = meta.NoInSec + ".（" + display + "，" + score.ToString("0.##") + " 分）",
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x20, 0x24, 0x2C)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 4)
                });

                var stem = BuildRich(ClientApi.S(q, "stem"), 15);
                stem.Margin = new Thickness(0, 8, 0, 6);
                stack.Children.Add(stem);

                var saved = _answers.ContainsKey(qid) ? _answers[qid] : new Dictionary<string, object>();

                if (type == "single" || type == "multi" || type == "judge")
                {
                    var panel = new StackPanel();
                    _optionPanels[qid] = panel;
                    var options = ClientApi.ListOf(q, "options");

                    int shown = 0;
                    foreach (var o in options)
                    {
                        var key = ClientApi.S(o, "key");
                        var text = ClientApi.S(o, "text");
                        // 选项字母永远按显示顺序 A、B、C、D 排列（判断题也用 A 对 / B 错）：
                        // 开启乱序时只打乱选项内容，字母仍然连续；内部仍记原选项 key，判分口径不变
                        AddOptionRow(panel, qid, type, key, text, OptionLetter(shown));
                        shown++;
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

                    var btnBoard = new Button
                    {
                        Content = "画板（手写作图）",
                        Style = (Style)Application.Current.Resources["GhostButton"],
                        Padding = new Thickness(12, 0, 12, 0),
                        Margin = new Thickness(8, 0, 0, 0),
                        Tag = qid
                    };
                    btnBoard.Click += BtnBoard_Click;
                    toolRow.Children.Add(btnBoard);

                    var btnFormula = new Button
                    {
                        Content = "公式（分式/根式/上下标）",
                        Style = (Style)Application.Current.Resources["GhostButton"],
                        Padding = new Thickness(12, 0, 12, 0),
                        Margin = new Thickness(8, 0, 0, 0),
                        Tag = qid
                    };
                    btnFormula.Click += BtnFormula_Click;
                    toolRow.Children.Add(btnFormula);
                    var btnDraw = new Button
                    {
                        Content = "流程图/结构图（绘图工具）",
                        Style = (Style)Application.Current.Resources["GhostButton"],
                        Padding = new Thickness(12, 0, 12, 0),
                        Margin = new Thickness(8, 0, 0, 0),
                        Tag = qid
                    };
                    btnDraw.Click += BtnDrawTool_Click;
                    toolRow.Children.Add(btnDraw);

                    var imgTip = new TextBlock
                    {
                        Text = "支持 jpg / png / bmp，单张不超过 5MB；手写作图用画板，数学式子用公式",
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
                _cards[qid] = card;
            }

            foreach (var qid in _subjectiveBoxes.Keys.ToList()) RenderAttachments(qid);
            foreach (var qid in _cardButtons.Keys) UpdateCard(qid);

            _order.Clear();
            foreach (var q in _questions) _order.Add(ClientApi.I(q, "questionId"));
            if (_order.Count > 0) ShowQuestion(_order[0]);
            else { TxtQIndex.Text = "本场考试没有题目"; UpdateNavState(); }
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

        /// <summary>原图尺寸显示（不缩放），超宽时横向滚动；点击图片单独开窗查看大图</summary>
        private void AddMediaImage(Panel host, int mediaId, double indentPx = 0)
        {
            var img = new Image
            {
                Stretch = Stretch.None,
                HorizontalAlignment = HorizontalAlignment.Left,
                Cursor = Cursors.Hand,
                ToolTip = "点击查看大图"
            };
            img.MouseLeftButtonUp += (s, e) => ShowImageWindow(img, mediaId);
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

        /// <summary>单独查看一张图片：独立窗口按屏幕大小适配显示，Esc 或标题栏关闭</summary>
        private void ShowImageWindow(Image thumb, int mediaId)
        {
            var src = thumb == null ? null : thumb.Source;
            if (src == null) return;
            var big = new Image { Source = src, Stretch = Stretch.Uniform };
            var shell = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x21, 0x27)),
                Padding = new Thickness(10),
                Child = big
            };
            var win = new Window
            {
                Title = mediaId > 0 ? "查看图片 #" + mediaId + "（Esc 关闭）" : "查看图片（Esc 关闭）",
                Content = shell,
                Width = Math.Min(1024, SystemParameters.WorkArea.Width * 0.9),
                Height = Math.Min(800, SystemParameters.WorkArea.Height * 0.9),
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x21, 0x27))
            };
            win.KeyDown += (s, e) => { if (e.Key == Key.Escape) win.Close(); };
            win.Show();
        }

        private async void LoadMediaAsync(int mediaId, Image img)
        {
            try
            {
                byte[] bytes;
                if (mediaId < 0)
                {
                    // 断联时插入的图片：还没上传，直接从本机 outbox 读
                    LocalMedia lm;
                    if (!_localMedia.TryGetValue(mediaId, out lm) || !File.Exists(lm.Path)) return;
                    bytes = File.ReadAllBytes(lm.Path);
                }
                else
                {
                    bytes = await TaskEx.Run(() => _api.DownloadMedia(mediaId));
                }
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = new MemoryStream(bytes);
                bmp.EndInit();
                bmp.Freeze();
                img.Source = bmp;
                // 画板等按 2 倍像素保存的图片带 192 DPI，按逻辑尺寸显示才和手写时一样大；普通照片（96 DPI）不受影响
                double dpiScale = bmp.DpiX > 0 ? 96.0 / bmp.DpiX : 1.0;
                img.Width = bmp.PixelWidth * dpiScale;
                img.Height = bmp.PixelHeight * dpiScale;
            }
            catch (Exception ex) { Dbg("图片加载失败 id=" + mediaId + " " + ex.Message); }
        }

        /// <summary>显示用选项字母：按显示位置 A、B、C……（选项内容打乱时字母仍连续）</summary>
        private static string OptionLetter(int i)
        {
            if (i >= 0 && i < 26) return ((char)('A' + i)).ToString();
            return "A" + (i + 1);
        }

        /// <summary>选项行：自绘，点击即选中（不依赖 CheckBox/RadioButton）</summary>
        private void AddOptionRow(StackPanel panel, int qid, string type, string key, string text, string letter)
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

            // 选项字母与正文同一行：字母定宽、正文自动换行
            var t = new Grid
            {
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            t.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            t.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            t.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(letter) ? "" : letter + ".",
                FontSize = 14,
                TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 6, 0)
            });
            var optBody = BuildRich(text, 14);
            Grid.SetColumn(optBody, 1);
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

        // ==================== 单题显示与切题 ====================

        private class QMeta
        {
            public int SecNo;
            public string Section;
            public int NoInSec;
            public int SecCount;
        }

        /// <summary>答题卡里的一组：大题标题 + 小题按钮容器</summary>
        private class CardGroup
        {
            public TextBlock Title;
            public WrapPanel Panel;
            public readonly List<int> Qids = new List<int>();
        }

        /// <summary>大题中文序号：一、二、三……</summary>
        private static string CnNo(int n)
        {
            string[] d = { "零", "一", "二", "三", "四", "五", "六", "七", "八", "九", "十" };
            if (n >= 0 && n <= 10) return d[n];
            if (n < 20) return "十" + d[n - 10];
            return n.ToString();
        }

        /// <summary>左侧“考试时间”两行显示：2026-12-05 16:15 至 23:15</summary>
        private static string ExamSpanText(string startAt, string endAt)
        {
            DateTime s, e;
            bool hasS = DateTime.TryParse(startAt, out s);
            bool hasE = DateTime.TryParse(endAt, out e);
            if (!hasS && !hasE) return "不限时";
            if (hasS && hasE)
            {
                string tail = s.Date == e.Date ? e.ToString("HH:mm") : e.ToString("MM-dd HH:mm");
                return s.ToString("yyyy-MM-dd HH:mm") + "\n至 " + tail;
            }
            if (hasS) return s.ToString("yyyy-MM-dd HH:mm") + " 起\n不限时";
            if (hasE) return "至 " + e.ToString("yyyy-MM-dd HH:mm");
            return "不限时";
        }

        /// <summary>只把当前题目的卡片放进题目区，其余题目留在内存里，切回来时状态和图片都还在</summary>
        private void ShowQuestion(int qid)
        {
            if (!_cards.ContainsKey(qid)) return;
            _currentQid = qid;
            QuestionsPanel.Children.Clear();
            QuestionsPanel.Children.Add(_cards[qid]);
            Scroll.ScrollToTop();
            UpdateNavState();
        }

        private void UpdateNavState()
        {
            int i = _order.IndexOf(_currentQid);
            bool canNav = !_uiLocked && _order.Count > 0;
            BtnPrev.IsEnabled = canNav && i > 0;
            BtnNext.IsEnabled = canNav && i >= 0 && i < _order.Count - 1;

            QMeta m;
            if (i >= 0 && _meta.TryGetValue(_currentQid, out m))
            {
                TxtQIndex.Text = "本大题第 " + m.NoInSec + " / " + m.SecCount + " 题";
                // 顶部大题标题：一、单项选择题（共 3 题，15.0 分）
                decimal secScore;
                _secScore.TryGetValue(m.SecNo, out secScore);
                string name = string.IsNullOrEmpty(m.Section) ? "本卷题目" : m.Section;
                TxtSecTitle.Text = CnNo(m.SecNo) + "、" + name + "（共 " + m.SecCount + " 题"
                    + (m.SecCount > 0 ? "，" + secScore.ToString("0.##") + " 分" : "") + "）";
            }
            else
            {
                TxtQIndex.Text = "";
                TxtSecTitle.Text = "";
            }

            // 标记按钮跟随当前题
            bool marked = _marked.Contains(_currentQid);
            BtnMark.Content = marked ? "★ 已标记" : "标记";
            BtnMark.IsEnabled = !_uiLocked && _order.Count > 0;

            foreach (var qid in _cardButtons.Keys.ToList()) UpdateCard(qid);
            UpdateMarkedUi();
        }

        private void BtnMark_Click(object sender, RoutedEventArgs e)
        {
            if (_currentQid == 0 || _uiLocked) return;
            if (!_marked.Remove(_currentQid)) _marked.Add(_currentQid);
            UpdateNavState();
            ApplyCardFilter();
        }

        private void ChkOnlyMarked_Click(object sender, RoutedEventArgs e)
        {
            _onlyMarked = ChkOnlyMarked.IsChecked == true;
            ApplyCardFilter();
        }

        /// <summary>只看已标记时，把没有标记的大题整组收起；切题不受影响</summary>
        private void ApplyCardFilter()
        {
            foreach (var g in _cardGroups)
            {
                bool hasMarked = g.Qids.Exists(q => _marked.Contains(q));
                g.Title.Visibility = !_onlyMarked || hasMarked ? Visibility.Visible : Visibility.Collapsed;
                g.Panel.Visibility = g.Title.Visibility;
                foreach (var b in g.Panel.Children.OfType<Button>())
                {
                    int qid = (int)b.Tag;
                    b.Visibility = !_onlyMarked || _marked.Contains(qid) ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        }

        private void UpdateMarkedUi()
        {
            TxtMarkedCount.Text = "已标记 " + _marked.Count + " 题";
        }

        private void Navigate(int delta)
        {
            int i = _order.IndexOf(_currentQid);
            if (i < 0) return;
            int j = i + delta;
            if (j < 0 || j >= _order.Count) return;
            FlushAsync();
            ShowQuestion(_order[j]);
        }

        private void BtnPrev_Click(object sender, RoutedEventArgs e) { Navigate(-1); }
        private void BtnNext_Click(object sender, RoutedEventArgs e) { Navigate(1); }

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
            bool on = qid == _currentQid;
            bool marked = _marked.Contains(qid);
            btn.Background = answered ? new SolidColorBrush(Color.FromRgb(0x2F, 0x7F, 0xF0)) : new SolidColorBrush(Color.FromRgb(0xE5, 0xE8, 0xEE));
            btn.Foreground = answered ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
            // 当前题蓝边 > 已标记橙边 > 未作答浅红边 > 普通灰边
            if (on)
            {
                btn.BorderBrush = new SolidColorBrush(Color.FromRgb(0x2F, 0x7F, 0xF0));
                btn.BorderThickness = new Thickness(2);
            }
            else if (marked)
            {
                btn.BorderBrush = new SolidColorBrush(Color.FromRgb(0xF7, 0x90, 0x09));
                btn.BorderThickness = new Thickness(2);
            }
            else if (!answered)
            {
                btn.BorderBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x9A, 0x9A));
                btn.BorderThickness = new Thickness(1.5);
            }
            else
            {
                btn.BorderBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0xE8, 0xEE));
                btn.BorderThickness = new Thickness(1);
            }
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
                // 断联期间插入的图片先补传，传完才把作答里的临时图片ID换成正式ID
                await FlushLocalMediaAsync();
                foreach (var qid in batch)
                {
                    if (HasTempMedia(qid)) { _dirty.Add(qid); continue; }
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
                // 顺序：媒体 → 答案 → 违规
                await FlushPendingViolationsAsync();
            }
            catch (Exception ex)
            {
                Dbg("Flush fail: " + ex.Message);
                UpdateNet(false);
                // 断联期间不提示、不弹窗：作答继续留在待存队列，本机缓存照常写入。
                _save.Start();
            }
            finally
            {
                _saving = false;
                SaveCache();
                UpdateProgress();
            }
        }

        /// <summary>该题是否还有没传上去的本地图片（有就先不存答案，避免服务端拿到无效图片ID）</summary>
        private bool HasTempMedia(int qid)
        {
            Dictionary<string, object> ans;
            if (!_answers.TryGetValue(qid, out ans)) return false;
            foreach (var o in ClientApi.ListOf(ans, "images"))
            {
                var d = o as Dictionary<string, object>;
                if (d != null && ClientApi.I(d, "id") < 0) return true;
            }
            return false;
        }

        private void SaveCache()
        {            var dict = new Dictionary<string, object>();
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
                    // 服务端重启会让内存令牌全部失效；先静默续期，续不上才回登录页。
                    bool resumed = false;
                    try { resumed = await TaskEx.Run(new Func<bool>(TrySilentResume)); } catch { }
                    if (resumed)
                    {
                        foreach (var v in batch) _violations.Enqueue(v);
                        return;
                    }
                    ForceRelogin("当前登录状态已失效，请重新登录。");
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
            // 断联不提示：指示灯与文字始终保持“已连接”，考生无从判断服务器是否在线。
            DotNet.Fill = new SolidColorBrush(Color.FromRgb(0x12, 0xB7, 0x6A));
            TxtNet.Text = "已连接";
        }

        /// <summary>令牌失效时先凭本机 resumeKey 静默换新令牌；失败才回登录页。</summary>
        private bool TrySilentResume()
        {
            try { return _api.TryResume(); }
            catch { return false; }
        }

        /// <summary>区分“服务器联系不上”和“服务器明确拒绝”：前者静默重试，后者才提示。</summary>
        private static bool IsNetworkError(Exception ex)
        {
            var m = ex == null ? "" : (ex.Message ?? "");
            return m.Contains("无法连接") || m.Contains("超时") || m.Contains("远程服务器")
                || m.Contains("连接失败") || m.Contains("基础连接") || m.Contains("无法访问");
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
            // 断联时服务端还不知道这条违规，先自己锁住；恢复联系、违规补传成功后由教师解锁
            _selfLocked = true;
            _tick.Stop();
            SetExamLocked(true);
            ShowAnomalyLockMask();
            TxtStatus.Text = "";
            try
            {
                LocalCache.SaveLock(new Dictionary<string, object>
                {
                    { "sessionId", _api.SessionId },
                    { "reason", "检测到考试违规，已锁定屏幕，请举手示意监考教师" },
                    { "at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") }
                });
            }
            catch { }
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
                if (last != null)
                {
                    Dbg("异常记录上传失败: " + last.Message + "；截图已存本机，转入待补传");
                    // 断联期间的违规照常生成证据、照常锁屏，只是先不上传；恢复联系后按序补传
                    if (IsNetworkError(last)) StashPendingViolation(type, detail, shots);
                }
            }
            finally { _capturing = false; }
        }

        /// <summary>断联期间的违规先进待传清单（截图路径已在本地），恢复联系后补传</summary>
        private void StashPendingViolation(string type, string detail, List<object> shots)
        {
            try
            {
                var p = LocalCache.LoadPending();
                var paths = new List<object>();
                foreach (var o in shots)
                {
                    var d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    var path = ClientApi.S(d, "clientPath");
                    if (!string.IsNullOrEmpty(path)) paths.Add(path);
                }
                var arr = new List<object>();
                foreach (var o in ClientApi.Arr(p, "violations")) arr.Add(o);
                arr.Add(new Dictionary<string, object>
                {
                    { "type", type },
                    { "detail", detail },
                    { "shots", paths },
                    { "ts", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") }
                });
                p["violations"] = arr;
                p["sessionId"] = _api.SessionId;
                p["studentCode"] = _api.StudentCode;
                LocalCache.SavePending(p);
            }
            catch (Exception ex) { Dbg("违规入待传队列失败: " + ex.Message); }
        }

        /// <summary>补传断联期间的违规记录（含四张截图）；失败的留在清单里下次再传</summary>
        private async Task FlushPendingViolationsAsync()
        {
            Dictionary<string, object> p;
            try
            {
                p = LocalCache.LoadPending();
                if (p.Count == 0) return;
            }
            catch { return; }
            var list = ClientApi.Arr(p, "violations");
            if (list.Count == 0) return;

            var remain = new List<object>();
            foreach (var o in list)
            {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                var shots = new List<object>();
                foreach (var s in ClientApi.Arr(d, "shots"))
                {
                    var path = Convert.ToString(s);
                    if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
                    try
                    {
                        shots.Add(new Dictionary<string, object>
                        {
                            { "base64", Convert.ToBase64String(File.ReadAllBytes(path)) },
                            { "clientPath", path }
                        });
                    }
                    catch { }
                }
                try
                {
                    await TaskEx.Run(() => _api.ReportViolationBatch(ClientApi.S(d, "type"), ClientApi.S(d, "detail"), shots));
                }
                catch (Exception ex)
                {
                    if (IsNetworkError(ex)) { remain.Add(d); continue; }
                    Dbg("补传违规被服务端拒绝: " + ex.Message);
                }
            }
            try
            {
                var fresh = LocalCache.LoadPending();
                fresh["violations"] = remain;
                LocalCache.SavePending(fresh);
            }
            catch { }
        }

        private string SaveLocalShot(string base64, string type, int seq)        {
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
            _selfLocked = true;
            _tick.Stop();
            SetExamLocked(true);
            ShowAnomalyLockMask();
            TxtStatus.Text = "";
            // 锁定状态落盘：断联锁定后即使重启客户端也仍然锁着
            try
            {
                LocalCache.SaveLock(new Dictionary<string, object>
                {
                    { "sessionId", _api.SessionId },
                    { "reason", reason },
                    { "at", ClientApi.S(st, "lockAt") }
                });
            }
            catch { }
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
                _selfLocked = false;
                LocalCache.ClearLock();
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

        private async void Tick_Tick(object sender, EventArgs e)
        {
            if (_paused) return;
            if (_remaining > 0)
            {
                _remaining--;
                UpdateTimerText();
                if (_remaining <= 0)
                {
                    _tick.Stop();
                    // 到点只是“本机计时归零”，是否收卷由服务端确认；断联时保持可答，不自动交卷。
                    TxtStatus.Text = "考试时间已到，正在提交…";
                    await PollAsync();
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
            var missing = new List<int>();
            foreach (var qid in _order)
            {
                Dictionary<string, object> a;
                if (!_answers.TryGetValue(qid, out a) || !HasAnswer(a)) missing.Add(qid);
            }

            // 有漏答时单独提示，逐个大题列出未答题号，默认焦点停在“取消”上，避免误交卷
            if (missing.Count > 0)
            {
                var sb = new StringBuilder();
                sb.Append("还有 " + missing.Count + " 题未作答：\n");
                string lastSec = null;
                var nums = new List<string>();
                Action flush = delegate
                {
                    if (lastSec == null) { nums.Clear(); return; }
                    sb.Append("\n" + lastSec + " 第 " + string.Join("、", nums.ToArray()) + " 题");
                    nums.Clear();
                };
                foreach (var qid in missing)
                {
                    QMeta m;
                    _meta.TryGetValue(qid, out m);
                    string sec = m == null ? "其他题目" : CnNo(m.SecNo) + "、" + m.Section;
                    if (sec != lastSec) { flush(); lastSec = sec; }
                    nums.Add(m == null ? "?" : m.NoInSec.ToString());
                }
                flush();
                sb.Append("\n\n交卷后试卷立即锁定，不能再修改。确定要交卷吗？");

                var r1 = MessageBox.Show(sb.ToString(), "有题目未作答", MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning, MessageBoxResult.Cancel);
                if (r1 == MessageBoxResult.OK) DoSubmit(false);
                // 取消后直接跳到第一道漏答题，省得考生自己找
                else ShowQuestion(missing[0]);
                return;
            }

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

            // 交卷前把断联期间的图片、答案、违规全部补传干净，再提交
            try { await FlushLocalMediaAsync(); } catch { }
            try { await FlushPendingViolationsAsync(); } catch { }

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
                    if (IsNetworkError(ex))
                    {
                        // 断联期间不弹窗：交卷请求转为待补交，恢复联系后自动重发
                        _pendingSubmit = true;
                        _submitted = false;
                        TxtStatus.Text = "正在提交…";
                        _heartbeat.Start();
                        _poll.Start();
                        return;
                    }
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
            int mediaId = 0;
            try
            {
                var res = await TaskEx.Run(() => _api.UploadAnswerImage(qid, bytes, ext, name));
                mediaId = ClientApi.I(res, "id");
            }
            catch (Exception ex)
            {
                if (!IsNetworkError(ex)) throw;
                // 断联：图片先落本机 outbox，用负数临时 ID 显示，恢复联系后自动补传并换成正式媒体ID
                mediaId = StashLocalMedia(qid, bytes, ext, name);
            }
            var ans = _answers.ContainsKey(qid) ? _answers[qid] : new Dictionary<string, object>();
            var imgs = ClientApi.ListOf(ans, "images");
            var arr = new List<object>();
            foreach (var im in imgs) arr.Add(im);
            arr.Add(new Dictionary<string, object>
            {
                { "id", mediaId },
                { "name", name }
            });
            ans["images"] = arr;
            _answers[qid] = ans;
            MarkDirty(qid);
            RenderAttachments(qid);
            TxtStatus.Text = "图片已插入（" + arr.Count + " 张）";
        }

        private class LocalMedia
        {
            public int Qid;
            public string Path;
            public string Name;
        }

        private readonly Dictionary<int, LocalMedia> _localMedia = new Dictionary<int, LocalMedia>();
        private int _nextTempMedia = -1;

        /// <summary>把断联期间产生的图片写进本机 outbox，并登记到待传清单</summary>
        private int StashLocalMedia(int qid, byte[] bytes, string ext, string name)
        {
            var id = _nextTempMedia--;
            var fileName = "m" + Math.Abs(id) + "_" + DateTime.Now.ToString("HHmmssfff") + (string.IsNullOrEmpty(ext) ? ".png" : ext);
            var path = ExamSystem.Common.PathCompat.Combine(LocalCache.OutboxDir, fileName);
            File.WriteAllBytes(path, bytes);
            _localMedia[id] = new LocalMedia { Qid = qid, Path = path, Name = name };
            SavePendingMedia();
            return id;
        }

        private void SavePendingMedia()
        {
            var p = LocalCache.LoadPending();
            var list = new List<object>();
            foreach (var kv in _localMedia)
                list.Add(new Dictionary<string, object>
                {
                    { "id", kv.Key }, { "qid", kv.Value.Qid }, { "path", kv.Value.Path }, { "name", kv.Value.Name }
                });
            p["media"] = list;
            p["sessionId"] = _api.SessionId;
            p["studentCode"] = _api.StudentCode;
            LocalCache.SavePending(p);
        }

        /// <summary>恢复联系后补传：先把 outbox 里的图片传完，再改写作答里的图片ID</summary>
        private async Task<bool> FlushLocalMediaAsync()
        {
            if (_localMedia.Count == 0) return true;
            var done = new List<int>();
            foreach (var kv in _localMedia.ToList())
            {
                var lm = kv.Value;
                int real = 0;
                try
                {
                    if (!File.Exists(lm.Path)) { done.Add(kv.Key); continue; }
                    var bytes = File.ReadAllBytes(lm.Path);
                    var res = await TaskEx.Run(() => _api.UploadAnswerImage(lm.Qid, bytes, Path.GetExtension(lm.Path), lm.Name));
                    real = ClientApi.I(res, "id");
                }
                catch { }
                if (real <= 0) continue;
                ReplaceMediaId(lm.Qid, kv.Key, real);
                done.Add(kv.Key);
                try { File.Delete(lm.Path); } catch { }
            }
            foreach (var id in done) _localMedia.Remove(id);
            SavePendingMedia();
            return _localMedia.Count == 0;
        }

        private void ReplaceMediaId(int qid, int tempId, int realId)
        {
            Dictionary<string, object> ans;
            if (!_answers.TryGetValue(qid, out ans)) return;
            var list = ClientApi.ListOf(ans, "images");
            bool hit = false;
            foreach (var o in list)
            {
                var d = o as Dictionary<string, object>;
                if (d != null && ClientApi.I(d, "id") == tempId) { d["id"] = realId; hit = true; }
            }
            if (hit) { _answers[qid] = ans; MarkDirty(qid); }
        }

        // ==================== 画板 ====================

        private async void BtnBoard_Click(object sender, RoutedEventArgs e)
        {
            var qid = Convert.ToInt32(((Button)sender).Tag);
            if (_uiLocked) return;

            var dlg = new DrawingBoardWindow { Owner = this };
            bool ok;
            try { ok = dlg.ShowDialog() == true; }
            catch (Exception ex)
            {
                MessageBox.Show("打开画板失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!ok || dlg.ResultPng == null || dlg.ResultPng.Length == 0) return;

            try
            {
                if (dlg.ResultPng.Length > 5 * 1024 * 1024)
                {
                    MessageBox.Show("画板图片超过 5MB，请减少内容后再插入。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                await UploadAnswerImageAsync(qid, dlg.ResultPng, ".png", "手写作图.png");
            }
            catch (Exception ex)
            {
                MessageBox.Show("画板图片上传失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // ==================== 公式（结构化输入，插入为图片） ====================

        private async void BtnFormula_Click(object sender, RoutedEventArgs e)
        {
            var qid = Convert.ToInt32(((Button)sender).Tag);
            if (_uiLocked) return;

            var dlg = new FormulaWindow { Owner = this };
            bool ok;
            try { ok = dlg.ShowDialog() == true; }
            catch (Exception ex)
            {
                MessageBox.Show("打开公式编辑器失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!ok || dlg.ResultPng == null || dlg.ResultPng.Length == 0) return;

            try
            {
                await UploadAnswerImageAsync(qid, dlg.ResultPng, ".png", "公式.png");
            }
            catch (Exception ex)
            {
                MessageBox.Show("公式插入失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // ==================== 绘图/结构图工具（打开本地 HTML 原型） ====================

        private void BtnDrawTool_Click(object sender, RoutedEventArgs e)
        {
            if (_uiLocked) return;
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string html = Path.Combine(Path.Combine(baseDir, "drawtool"), "index.html");
                if (!File.Exists(html))
                {
                    MessageBox.Show("绘图工具文件缺失：drawtool\\index.html", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                Process.Start(new ProcessStartInfo { FileName = html, UseShellExecute = true });
                MessageBox.Show("已在浏览器打开绘图工具。画好后截图（Win+Shift+S），回到本题按 Ctrl+V 粘贴，或用「插入图片」。",
                    "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("打开绘图工具失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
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
