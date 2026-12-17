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

  var state = { sessions: [], detail: null, selected: 0, keyword: '', shotCode: null, shotGroups: [] };
  var $ = function (id) { return document.getElementById(id); };
  var listEl = $('arc-list'), detailEl = $('arc-detail'), emptyEl = $('arc-empty');
  var summaryEl = $('arc-summary'), countEl = $('arc-count');
  var modal = $('arc-modal'), previewEl = $('arc-preview'), modalTitle = $('arc-modal-title');
  var zoomBox = $('arc-zoom'), zoomLabel = $('arc-zoom-label');
  var shotZoom = { nw: 0, nh: 0, scale: 1, fit: 1, title: '' };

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
  function archiveImageUrl(kind, path) {
    return '/api/archive/image?sessionId=' + encodeURIComponent(state.selected) +
      '&kind=' + encodeURIComponent(kind) + '&path=' + encodeURIComponent(path) +
      '&token=' + encodeURIComponent(TOKEN) + '&atoken=' + encodeURIComponent(ATOKEN);
  }
  function shotStudentCode(title) {
    var parts = String(title || '').split(/[\\/]/);
    for (var i = parts.length - 2; i >= 0; i--) {
      if (/^[0-9]{4,}$/.test(parts[i])) return parts[i];
    }
    return '';
  }
  function shotCaption(f) {
    var title = String(f.title || f.Title || f.Name || '');
    var file = title.split(/[\\/]/).pop() || ('截图 ' + f.Name);
    var m = file.match(/^(\d{4})(\d{2})(\d{2})_(\d{2})(\d{2})(\d{2})_([0-9]+)/);
    if (m) return m[2] + '-' + m[3] + ' ' + m[4] + ':' + m[5] + ':' + m[6] + ' · 第' + Number(m[7]) + '张';
    return file;
  }
  function buildShotGroups(shots, records) {
    var names = {};
    (records || []).forEach(function (r) {
      var code = String(r.Code || '');
      if (code && r.Name) names[code] = String(r.Name);
    });
    var map = {}, groups = [];
    (shots || []).forEach(function (x) {
      var code = shotStudentCode(x.title);
      if (!map[code]) {
        map[code] = { code: code, name: names[code] || '', shots: [] };
        groups.push(map[code]);
      }
      map[code].shots.push(x);
    });
    groups.sort(function (a, b) {
      if (!a.code) return 1;
      if (!b.code) return -1;
      return a.code.localeCompare(b.code, 'zh-CN');
    });
    return groups;
  }
  function shotAreaHtml() {
    var groups = state.shotGroups || [];
    if (!groups.length) {
      return '<div class="arc-empty" style="margin:20px 0;font-size:12px">本次考试归档备份中没有截图文件</div>';
    }
    var g = groups.filter(function (x) { return x.code === state.shotCode; })[0] || groups[0];
    var tabs = '';
    if (groups.length > 1) {
      tabs = '<div class="arc-shot-tabs">' + groups.map(function (x) {
        var active = x.code === g.code ? ' active' : '';
        return '<button type="button" class="arc-shot-tab' + active + '" data-shot-student="' + esc(x.code) + '">' +
          '<b>' + esc(x.code || '未识别考生') + '</b><span>' + esc(x.name || '—') + ' · ' + x.shots.length + ' 张</span></button>';
      }).join('') + '</div>';
    }
    var head = '<div class="arc-shot-group-head"><b>' + esc(g.code || '未识别考生') + '</b>' +
      (g.name ? '<span>' + esc(g.name) + '</span>' : '') +
      '<em>' + g.shots.length + ' 张</em></div>';
    var grid = '<div class="arc-shots">' + g.shots.map(function (x) {
      return '<button type="button" class="arc-shot" data-shot="1" data-kind="' + esc(x.kind) +
        '" data-name="' + esc(x.name) + '" data-title="' + esc(x.title) + '" title="' + esc(x.title) + '">' +
        '<img loading="lazy" src="' + esc(archiveImageUrl(x.kind, x.name)) + '" alt="">' +
        '<div class="cap">' + esc(shotCaption(x)) + '<small>' + size(x.size) + '</small></div></button>';
    }).join('') + '</div>';
    return tabs + head + grid;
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
        (state.sessions.length ? '没有匹配的考试' : '暂无考试归档') + '</div>';
      return;
    }
    listEl.innerHTML = items.map(function (s) {
      var badges = '';
      if (Number(s.SubmitRecords || 0) > 0) badges += '<span class="badge">交卷 ' + s.SubmitRecords + '</span>';
      if (Number(s.ExamRecords || 0) > 0) badges += '<span class="badge">考试 ' + s.ExamRecords + '</span>';
      if (Number(s.ReviewRecords || 0) > 0) badges += '<span class="badge review">阅卷 ' + s.ReviewRecords + '</span>';
      return '<button class="arc-session' + (Number(s.Id) === state.selected ? ' active' : '') +
        '" data-session="' + s.Id + '"><div class="t">' + esc(s.Name || ('考试 ' + s.Id)) +
        '</div><div class="s">' + esc(s.PaperName || '未关联试卷') + ' · ' + s.Records + ' 条记录' +
        '<br>' + (badges || '<span style="color:#98a2b3">仅独立备份</span>') + '</div></button>';
    }).join('');
  }

  function renderDetail(d) {
    state.detail = d;
    var s = d.session || {};
    var statusNames = { prep: '未开始', scheduled: '待开考', running: '进行中', paused: '已暂停', finished: '已收卷', archived: '已完成', cleared: '已清场' };
    var statusText = statusNames[s.Status] || s.Status || '—';
    var records = d.records || [];
    var backups = d.backups || [];
    var html = '<div class="arc-detail-head"><h2>' + esc(s.Name || ('考试 ' + s.Id)) + '</h2>' +
      '<div class="meta">试卷：' + esc(s.PaperName || '—') + '　状态：' + esc(statusText) +
      '<br>考试归档：<b>' + esc(s.ExamArchiveAt || '未归档') + '</b>　阅卷归档：<b>' + esc(s.ReviewArchiveAt || '未归档') + '</b>' +
      '<br>共 ' + records.length + ' 条考生归档记录，' + backups.length + ' 份独立备份。所有文件只读，不会修改原始归档。</div></div>';

    var shots = [], seenShots = {};
    backups.forEach(function (b) {
      var kind = b.KindKey || (b.Kind === '阅卷归档' ? 'review' : 'exam');
      (b.Files || []).forEach(function (f) {
        if (!f.Image) return;
        var title = String(f.Title || '');
        if (title && title.indexOf('违规截屏') < 0 && title.indexOf('登录截图') < 0) return;
        var key = title + '|' + Number(f.Size || 0);
        if (seenShots[key]) return;
        seenShots[key] = 1;
        shots.push({ kind: kind, name: f.Name, title: title || f.Name, size: f.Size });
      });
    });
    state.shotGroups = buildShotGroups(shots, records);
    if (state.shotCode === null || !state.shotGroups.some(function (g) { return g.code === state.shotCode; })) {
      state.shotCode = state.shotGroups.length ? state.shotGroups[0].code : '';
    }
    html += '<div class="arc-section-title">考试截图 <span class="line"></span>' +
      (shots.length ? '<small>' + state.shotGroups.length + ' 位考生 · ' + shots.length + ' 张</small>' : '') +
      '</div><div id="arc-shot-area">' + shotAreaHtml() + '</div>';

    html += '<div class="arc-section-title">考生归档 <span class="line"></span></div>';
    if (!records.length) {
      html += '<div class="arc-empty" style="margin:26px 0;font-size:12px">本次考试没有考生归档记录</div>';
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
        var kindKey = b.KindKey || (b.Kind === '阅卷归档' ? 'review' : 'exam');
        var files = (b.Files || []).map(function (f) {
          var actions = '';
          var title = f.Title || f.Name;
          if (f.Image) actions += '<button type="button" data-shot="1" data-kind="' + esc(kindKey) +
            '" data-name="' + esc(f.Name) + '" data-title="' + esc(title) + '">查看图片</button>';
          if (f.Preview) actions += '<button type="button" data-backup-preview="' + s.Id + '" data-kind="' +
            kindKey + '" data-path="' + esc(f.Name) + '">查看</button>';
          actions += '<button type="button" data-backup="' + s.Id + '" data-kind="' + kindKey +
            '" data-path="' + esc(f.Name) + '">下载</button>';
          var label = f.Label ? '<span class="flabel">' + esc(f.Label) + '</span>'
            : (f.Image ? '<span class="flabel">截图</span>' : '');
          var display = f.FileName || f.Title || f.Name;
          return '<div class="bfile"><span class="n" title="' + esc(title) + '">' + esc(display) +
            ' ' + label + ' <span style="color:#98a2b3">(' + size(f.Size) + ')</span></span><span>' + actions + '</span></div>';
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
    state.shotCode = null;
    state.shotGroups = [];
    renderList();
    detailEl.classList.add('hidden');
    emptyEl.classList.remove('hidden');
    emptyEl.innerHTML = '<div class="big">▤</div>正在读取该考试归档…';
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
      summaryEl.textContent = '共 ' + state.sessions.length + ' 条考试归档 · ' + (d.totalRecords || 0) + ' 条归档记录 · 只读';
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

  function hideArchiveZoom() {
    if (zoomBox) zoomBox.style.display = 'none';
    shotZoom = { nw: 0, nh: 0, scale: 1, fit: 1, title: '' };
  }

  function applyArchiveZoom(scale) {
    var img = previewEl.querySelector('img.arc-img');
    if (!img || !shotZoom.nw) return;
    scale = Math.max(0.1, Math.min(4, scale));
    shotZoom.scale = scale;
    img.style.width = Math.round(shotZoom.nw * scale) + 'px';
    img.style.height = Math.round(shotZoom.nh * scale) + 'px';
    if (zoomLabel) zoomLabel.textContent = Math.round(scale * 100) + '%';
  }

  function setupArchiveZoom(img, title) {
    function run() {
      if (!img.naturalWidth || !img.naturalHeight) return;
      shotZoom.nw = img.naturalWidth;
      shotZoom.nh = img.naturalHeight;
      shotZoom.title = title || '归档截图';
      modalTitle.textContent = shotZoom.title + ' · ' + shotZoom.nw + '×' + shotZoom.nh;
      var body = previewEl.parentElement;
      var availW = Math.max(280, body.clientWidth > 200 ? body.clientWidth - 36 : window.innerWidth - 80);
      var availH = Math.max(220, Math.round(window.innerHeight * 0.76) - 40);
      var high = shotZoom.nw > availW || shotZoom.nh > availH;
      shotZoom.fit = Math.min(1, availW / shotZoom.nw, availH / shotZoom.nh);
      if (high) {
        zoomBox.style.display = 'flex';
        applyArchiveZoom(1); // 默认按原始分辨率显示
      } else {
        zoomBox.style.display = 'none';
        img.style.width = '';
        img.style.height = '';
      }
    }
    if (img.complete && img.naturalWidth) run();
    else img.onload = run;
  }

  var previewBlobUrl = '';
  function clearPreviewFrame() {
    if (previewBlobUrl) {
      try { URL.revokeObjectURL(previewBlobUrl); } catch (e) { }
      previewBlobUrl = '';
    }
  }
  function renderPreviewContent(d) {
    clearPreviewFrame();
    if (!d || !d.content) { previewEl.textContent = '（空文件）'; return; }
    if (d.html) {
      var blob = new Blob([d.content], { type: 'text/html;charset=utf-8' });
      previewBlobUrl = URL.createObjectURL(blob);
      previewEl.innerHTML = '<iframe class="arc-doc" title="归档答卷" src="' + esc(previewBlobUrl) + '"></iframe>';
      return;
    }
    previewEl.textContent = d.content;
  }

  async function previewRecord(id, name) {
    modalTitle.textContent = name;
    hideArchiveZoom();
    previewEl.textContent = '正在读取…';
    modal.classList.add('show');
    try {
      var d = await api('/api/archive/file?recordId=' + encodeURIComponent(id) + '&name=' + encodeURIComponent(name));
      renderPreviewContent(d);
    } catch (e) {
      previewEl.textContent = e.message;
    }
  }

  async function previewBackup(sessionId, kind, path) {
    modalTitle.textContent = path;
    hideArchiveZoom();
    previewEl.textContent = '正在读取…';
    modal.classList.add('show');
    try {
      var d = await api('/api/archive/file?sessionId=' + encodeURIComponent(sessionId) +
        '&kind=' + encodeURIComponent(kind) + '&path=' + encodeURIComponent(path));
      renderPreviewContent(d);
    } catch (e) {
      previewEl.textContent = e.message;
    }
  }

  function previewArchiveImage(kind, path, title) {
    hideArchiveZoom();
    modalTitle.textContent = title || '归档截图';
    previewEl.innerHTML = '<img class="arc-img" alt="" src="' + esc(archiveImageUrl(kind, path)) + '">';
    modal.classList.add('show');
    var img = previewEl.querySelector('img.arc-img');
    if (img) setupArchiveZoom(img, title);
  }

  listEl.addEventListener('click', function (e) {
    var b = e.target.closest('.arc-session');
    if (b) selectSession(b.getAttribute('data-session'));
  });
  detailEl.addEventListener('click', function (e) {
    var b = e.target.closest('button');
    if (!b) return;
    if (b.hasAttribute('data-shot-student')) {
      state.shotCode = b.getAttribute('data-shot-student');
      var area = $('arc-shot-area');
      if (area) area.innerHTML = shotAreaHtml();
      return;
    }
    if (b.hasAttribute('data-preview')) previewRecord(b.getAttribute('data-preview'), b.getAttribute('data-name'));
    else if (b.hasAttribute('data-download')) downloadRecord(b.getAttribute('data-download'), b.getAttribute('data-name'));
    else if (b.hasAttribute('data-shot')) previewArchiveImage(b.getAttribute('data-kind'), b.getAttribute('data-name'), b.getAttribute('data-title'));
    else if (b.hasAttribute('data-backup-preview')) previewBackup(b.getAttribute('data-backup-preview'), b.getAttribute('data-kind'), b.getAttribute('data-path'));
    else if (b.hasAttribute('data-backup')) downloadBackup(b.getAttribute('data-backup'), b.getAttribute('data-kind'), b.getAttribute('data-path'));
  });
  $('arc-search').addEventListener('input', function (e) { state.keyword = e.target.value; renderList(); });
  $('btn-refresh').addEventListener('click', function () { loadList(); });
  $('arc-modal-close').addEventListener('click', function () { modal.classList.remove('show'); hideArchiveZoom(); clearPreviewFrame(); });
  modal.addEventListener('click', function (e) { if (e.target === modal) { modal.classList.remove('show'); hideArchiveZoom(); clearPreviewFrame(); } });
  document.addEventListener('keydown', function (e) { if (e.key === 'Escape') { modal.classList.remove('show'); hideArchiveZoom(); clearPreviewFrame(); } });
  if (zoomBox) {
    zoomBox.addEventListener('click', function (e) {
      var b = e.target.closest('button');
      if (!b) return;
      if (b.hasAttribute('data-zoom-in')) applyArchiveZoom(shotZoom.scale + 0.1);
      else if (b.hasAttribute('data-zoom-out')) applyArchiveZoom(shotZoom.scale - 0.1);
      else if (b.hasAttribute('data-zoom-fit')) applyArchiveZoom(shotZoom.fit || 1);
      else if (b.hasAttribute('data-zoom-reset')) applyArchiveZoom(1);
    });
  }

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
