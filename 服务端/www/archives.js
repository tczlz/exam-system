(function () {
  'use strict';

  var TOKEN = '';
  var ATOKEN = '';
  try {
    var qs = new URLSearchParams(location.search);
    TOKEN = qs.get('token') || sessionStorage.getItem('exam_archive_token') || '';
    if (qs.get('token')) {
      sessionStorage.setItem('exam_archive_token', TOKEN);
      history.replaceState({}, '', location.pathname);
    }
  } catch (e) { TOKEN = ''; }

  var state = { sessions: [], detail: null, selected: 0, keyword: '' };
  var $ = function (id) { return document.getElementById(id); };
  var listEl = $('arc-list'), detailEl = $('arc-detail'), emptyEl = $('arc-empty');
  var summaryEl = $('arc-summary'), countEl = $('arc-count');
  var modal = $('arc-modal'), previewEl = $('arc-preview'), modalTitle = $('arc-modal-title');

  function esc(v) {
    return String(v == null ? '' : v).replace(/[&<>"']/g, function (c) {
      return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
    });
  }
  function size(n) {
    n = Number(n || 0);
    if (n < 1024) return n + ' B';
    if (n < 1024 * 1024) return (n / 1024).toFixed(1) + ' KB';
    return (n / 1024 / 1024).toFixed(1) + ' MB';
  }
  function toast(msg) {
    var t = $('arc-toast');
    t.textContent = msg;
    t.classList.add('show');
    clearTimeout(t._timer);
    t._timer = setTimeout(function () { t.classList.remove('show'); }, 2400);
  }
  function failBox(msg) {
    emptyEl.classList.remove('hidden');
    emptyEl.innerHTML = '<div class="big">!</div>' + esc(msg);
    detailEl.classList.add('hidden');
  }

  async function api(path, options) {
    var headers = { 'X-Token': TOKEN };
    if (ATOKEN) headers['X-Archive-Token'] = ATOKEN;
    var opts = options || {};
    opts.headers = headers;
    opts.cache = 'no-store';
    var r = await fetch(path, opts);
    var text = await r.text();
    var data;
    try { data = JSON.parse(text); } catch (e) { throw new Error('服务返回异常（' + r.status + '）'); }
    if (!data.ok) throw new Error(data.msg || ('读取失败（' + r.status + '）'));
    return data;
  }

  function phaseClass(p) {
    if (p === '考试归档') return 'phase exam';
    if (p === '阅卷归档') return 'phase review';
    return 'phase';
  }

  function renderList() {
    var kw = state.keyword.trim().toLowerCase();
    var items = state.sessions.filter(function (s) {
      if (!kw) return true;
      return (String(s.Name || '') + ' ' + String(s.PaperName || '')).toLowerCase().indexOf(kw) >= 0;
    });
    countEl.textContent = items.length + ' / ' + state.sessions.length;
    if (!items.length) {
      listEl.innerHTML = '<div class="arc-empty" style="margin:36px 10px;font-size:12px">' +
        (state.sessions.length ? '没有匹配的场次' : '暂无归档场次') + '</div>';
      return;
    }
    listEl.innerHTML = items.map(function (s) {
      var badges = '';
      if (Number(s.SubmitRecords || 0) > 0) badges += '<span class="badge">交卷 ' + s.SubmitRecords + '</span>';
      if (Number(s.ExamRecords || 0) > 0) badges += '<span class="badge">考试 ' + s.ExamRecords + '</span>';
      if (Number(s.ReviewRecords || 0) > 0) badges += '<span class="badge review">阅卷 ' + s.ReviewRecords + '</span>';
      return '<button class="arc-session' + (Number(s.Id) === state.selected ? ' active' : '') +
        '" data-session="' + s.Id + '"><div class="t">' + esc(s.Name || ('场次 ' + s.Id)) +
        '</div><div class="s">' + esc(s.PaperName || '未关联试卷') + ' · ' + s.Records + ' 条记录' +
        '<br>' + (badges || '<span style="color:#98a2b3">仅独立备份</span>') + '</div></button>';
    }).join('');
  }

  function renderDetail(d) {
    state.detail = d;
    var s = d.session || {};
    var records = d.records || [];
    var backups = d.backups || [];
    var html = '<div class="arc-detail-head"><h2>' + esc(s.Name || ('场次 ' + s.Id)) + '</h2>' +
      '<div class="meta">试卷：' + esc(s.PaperName || '—') + '　状态：' + esc(s.Status || '—') +
      '<br>考试归档：<b>' + esc(s.ExamArchiveAt || '未归档') + '</b>　阅卷归档：<b>' + esc(s.ReviewArchiveAt || '未归档') + '</b>' +
      '<br>共 ' + records.length + ' 条考生归档记录，' + backups.length + ' 份独立备份。所有文件只读，不会修改原始归档。</div></div>';

    html += '<div class="arc-section-title">考生归档 <span class="line"></span></div>';
    if (!records.length) {
      html += '<div class="arc-empty" style="margin:26px 0;font-size:12px">本场次没有考生归档记录</div>';
    } else {
      html += records.map(function (r) {
        var files = (r.Files || []).map(function (f) {
          var actions = '';
          if (f.Preview) actions += '<button type="button" data-preview="' + r.Id + '" data-name="' + esc(f.Name) + '">查看</button>';
          actions += '<button type="button" data-download="' + r.Id + '" data-name="' + esc(f.Name) + '">下载</button>';
          var label = f.Label ? '<span class="flabel">' + esc(f.Label) + '</span>' : '';
          return '<span class="arc-file"><span>' + esc(f.Name) + '</span>' + label + '<span class="sz">' + size(f.Size) + '</span>' + actions + '</span>';
        }).join('');
        if (!r.Exists) files = '<span class="miss">归档目录不存在或已清理</span>';
        else if (!files) files = '<span class="miss">目录中没有文件</span>';
        return '<div class="arc-record"><div class="arc-record-head"><div><div class="who">' +
          esc(r.Code || '—') + '<span>' + esc(r.Name || '') + '</span></div>' +
          '<div style="margin-top:5px"><span class="' + phaseClass(r.Phase) + '">' + esc(r.Phase || '归档') + '</span>' +
          '<span style="font-size:11px;color:#8a94a6">已答 ' + Number(r.AnsweredCount || 0) + ' 题</span></div></div>' +
          '<div class="when">' + esc(r.CreatedAt || '') + '<br>' + (r.Exists ? '已归档' : '目录缺失') + '</div></div>' +
          '<div class="arc-files">' + files + '</div><div class="path">' + esc(r.Path || '') + '</div></div>';
      }).join('');
    }

    html += '<div class="arc-section-title">独立备份 <span class="line"></span></div>';
    if (!backups.length) {
      html += '<div class="arc-empty" style="margin:26px 0;font-size:12px">暂无独立备份</div>';
    } else {
      html += backups.map(function (b) {
        var files = (b.Files || []).map(function (f) {
          var actions = '';
          if (f.Preview) actions += '<button type="button" data-backup-preview="' + s.Id + '" data-kind="' +
            (b.Kind === '阅卷归档' ? 'review' : 'exam') + '" data-path="' + esc(f.Name) + '">查看</button>';
          actions += '<button type="button" data-backup="' + s.Id + '" data-kind="' + (b.Kind === '阅卷归档' ? 'review' : 'exam') +
            '" data-path="' + esc(f.Name) + '">下载</button>';
          return '<div class="bfile"><span class="n" title="' + esc(f.Name) + '">' + esc(f.Name) +
            ' <span style="color:#98a2b3">(' + size(f.Size) + ')</span></span><span>' + actions + '</span></div>';
        }).join('');
        return '<div class="arc-backup"><div class="bhead">' + esc(b.Kind) + '<span>' +
          (b.Exists ? (b.Files || []).length + ' 个文件' : '目录缺失') + '</span></div>' +
          '<div class="bpath">' + esc(b.Dir || '') + '</div>' +
          (b.Exists ? ('<div class="bfiles">' + (files || '<span class="miss">目录为空</span>') + '</div>') : '<span class="miss">独立备份目录不存在</span>') +
          '</div>';
      }).join('');
    }

    detailEl.innerHTML = html;
    detailEl.classList.remove('hidden');
    emptyEl.classList.add('hidden');
  }

  async function selectSession(id) {
    state.selected = Number(id);
    renderList();
    detailEl.classList.add('hidden');
    emptyEl.classList.remove('hidden');
    emptyEl.innerHTML = '<div class="big">▤</div>正在读取该场次归档…';
    try {
      var d = await api('/api/archive/detail?sessionId=' + encodeURIComponent(id));
      if (state.selected !== Number(id)) return;
      renderDetail(d);
    } catch (e) {
      if (state.selected === Number(id)) failBox(e.message);
    }
  }

  async function loadList() {
    if (!TOKEN) { failBox('请从教师端首页的“概览”入口进入归档回看。'); return; }
    if (!ATOKEN) { failBox('请先完成口令验证。'); return; }
    summaryEl.textContent = '正在读取…';
    try {
      var d = await api('/api/archive/list');
      state.sessions = (d.sessions || []).map(function (s) {
        s.Id = Number(s.Id); s.Records = Number(s.Records || 0);
        s.SubmitRecords = Number(s.SubmitRecords || 0);
        s.ExamRecords = Number(s.ExamRecords || 0);
        s.ReviewRecords = Number(s.ReviewRecords || 0);
        return s;
      });
      summaryEl.textContent = '共 ' + state.sessions.length + ' 个场次 · ' + (d.totalRecords || 0) + ' 条归档记录 · 只读';
      renderList();
      if (state.sessions.length) {
        var first = state.sessions[0].Id;
        if (!state.selected || !state.sessions.some(function (x) { return x.Id === state.selected; })) selectSession(first);
      } else {
        state.selected = 0;
        emptyEl.classList.remove('hidden');
        detailEl.classList.add('hidden');
        emptyEl.innerHTML = '<div class="big">▤</div>系统内暂无归档数据<br><span style="font-size:12px">考生交卷、考试结束和阅卷完成后会自动生成归档。</span>';
      }
    } catch (e) {
      summaryEl.textContent = '读取失败';
      failBox(e.message);
    }
  }

  function downloadRecord(id, name) {
    var url = '/api/archive/download?recordId=' + encodeURIComponent(id) +
      '&name=' + encodeURIComponent(name) + '&token=' + encodeURIComponent(TOKEN) +
      '&atoken=' + encodeURIComponent(ATOKEN);
    var w = window.open(url, '_blank');
    if (!w) toast('浏览器拦截了新窗口，请允许后重试');
  }
  function downloadBackup(sessionId, kind, path) {
    var url = '/api/archive/download?sessionId=' + encodeURIComponent(sessionId) +
      '&kind=' + encodeURIComponent(kind) + '&path=' + encodeURIComponent(path) +
      '&token=' + encodeURIComponent(TOKEN) + '&atoken=' + encodeURIComponent(ATOKEN);
    var w = window.open(url, '_blank');
    if (!w) toast('浏览器拦截了新窗口，请允许后重试');
  }

  async function previewRecord(id, name) {
    modalTitle.textContent = name;
    previewEl.textContent = '正在读取…';
    modal.classList.add('show');
    try {
      var d = await api('/api/archive/file?recordId=' + encodeURIComponent(id) + '&name=' + encodeURIComponent(name));
      previewEl.textContent = d.content || '（空文件）';
    } catch (e) {
      previewEl.textContent = e.message;
    }
  }

  async function previewBackup(sessionId, kind, path) {
    modalTitle.textContent = path;
    previewEl.textContent = '正在读取…';
    modal.classList.add('show');
    try {
      var d = await api('/api/archive/file?sessionId=' + encodeURIComponent(sessionId) +
        '&kind=' + encodeURIComponent(kind) + '&path=' + encodeURIComponent(path));
      previewEl.textContent = d.content || '（空文件）';
    } catch (e) {
      previewEl.textContent = e.message;
    }
  }

  listEl.addEventListener('click', function (e) {
    var b = e.target.closest('.arc-session');
    if (b) selectSession(b.getAttribute('data-session'));
  });
  detailEl.addEventListener('click', function (e) {
    var b = e.target.closest('button');
    if (!b) return;
    if (b.hasAttribute('data-preview')) previewRecord(b.getAttribute('data-preview'), b.getAttribute('data-name'));
    else if (b.hasAttribute('data-download')) downloadRecord(b.getAttribute('data-download'), b.getAttribute('data-name'));
    else if (b.hasAttribute('data-backup-preview')) previewBackup(b.getAttribute('data-backup-preview'), b.getAttribute('data-kind'), b.getAttribute('data-path'));
    else if (b.hasAttribute('data-backup')) downloadBackup(b.getAttribute('data-backup'), b.getAttribute('data-kind'), b.getAttribute('data-path'));
  });
  $('arc-search').addEventListener('input', function (e) { state.keyword = e.target.value; renderList(); });
  $('btn-refresh').addEventListener('click', function () { loadList(); });
  $('arc-modal-close').addEventListener('click', function () { modal.classList.remove('show'); });
  modal.addEventListener('click', function (e) { if (e.target === modal) modal.classList.remove('show'); });
  document.addEventListener('keydown', function (e) { if (e.key === 'Escape') modal.classList.remove('show'); });

  function initLock() {
    var pwd = $('arc-lock-pwd'), btn = $('arc-lock-btn');
    if (!pwd || !btn) return;
    var busy = false;
    function syncLockButton() {
      btn.disabled = busy || !pwd.value.trim();
    }
    function submit() {
      if (busy || !pwd.value) return;
      busy = true;
      syncLockButton();
      fetch('/api/archive/unlock', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-Token': TOKEN },
        cache: 'no-store',
        body: JSON.stringify({ pwd: pwd.value })
      }).then(function (r) {
        return r.text().then(function (text) {
          var d = null;
          try { d = JSON.parse(text); } catch (e) { d = null; }
          if (!r.ok || !d || !d.ok) throw new Error('denied');
          return d;
        });
      }).then(function (d) {
        ATOKEN = d.archiveToken || '';
        if (!ATOKEN) throw new Error('denied');
        pwd.value = '';
        document.body.classList.remove('locked');
        document.title = '归档回看';
        loadList();
      }).catch(function () {
        pwd.value = '';
        pwd.classList.add('bad');
        setTimeout(function () { pwd.classList.remove('bad'); pwd.focus(); }, 420);
      }).then(function () {
        busy = false;
        syncLockButton();
      });
    }
    btn.addEventListener('click', submit);
    pwd.addEventListener('input', syncLockButton);
    pwd.addEventListener('keydown', function (e) { if (e.key === 'Enter') submit(); });
    syncLockButton();
    pwd.focus();
  }

  initLock();
})();
