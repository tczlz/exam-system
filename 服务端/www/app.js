/* 考试系统 · 教师端前端 */
let TOKEN = '';
let PAGE = 'overview';
let CUR_SESSION = 0;
let CUR_PAPER = 0;
let CUR_SESSION_PAPER = 0;
let RV_REVIEWER_TEXT = 'xxx';
let RV_REVIEWER_MEDIA = 0;
let RV_REVIEWER_PREVIEW_TIMER = null;
let RV_GRADING = { autoGradeObjective: true, multiPartialScore: false };
let RV_SHEET = null;
let RV_STUDENTS = [];
let CUR_STUDENT = '';
let EXAM = { paperId: 0, sessionId: 0, paperName: '', sessionName: '', paperStatus: '', sessionStatus: '', students: 0, submitted: 0 };
let EXAM_PROMISE = null;
let COMPOSE_EXPORT_STATE = { ready: false, submitted: 0, reviewed: 0, reason: '尚未读取考试数据' };
let MONITOR_ID = 0;
let MONITOR_NAME = '';
let MONITOR_STATUS = '';
let MONITOR_TIMER = null;
let MONITOR_LAST_ALERT = 0;
let CHEAT_OPTIONS_META = { sessionId: 0, items: [], selected: new Set() };
let MONITOR_ALERTS = [];
let MONITOR_ALERT_TIMER = null;
let MONITOR_MSG_BUSY = false;
let MONITOR_BEHAVIOR_CACHE = {};
let MONITOR_BEHAVIOR_STUDENT = 0;
let MONITOR_BEHAVIOR_STUDENT_NAME = '';
let MONITOR_CHEAT_ON = true;
let MONITOR_SWITCH_BUSY = false;
let MONITOR_DATA = [];
let MONITOR_SEARCH = '';
let MONITOR_SESSION = {};
let MONITOR_HOLD_BUSY = false;
const MONITOR_LOCK_BUSY = new Set();
let EXAM_NOTICE_TIMER = null;

/* 题型：主观作答题已拆为 名词解释 / 简答题 / 论述题 / 解答题 / 计算题 */
const QTYPE_NAMES = {
  single: '单项选择题', multi: '多项选择题', fill: '填空题', judge: '判断题',
  term: '名词解释', short: '简答题', essay: '论述题', solution: '解答题', calc: '计算题', subjective: '解答题'
};
const MANUAL_TYPES = ['term', 'short', 'essay', 'solution', 'calc', 'subjective'];

const $ = s => document.querySelector(s);
const $$ = s => Array.from(document.querySelectorAll(s));

/* 按钮可用性：不满足当前操作条件的按钮统一灰显 */
function setActionDisabled(selector, disabled) {
  const el = typeof selector === 'string' ? $(selector) : selector;
  if (!el) return;
  const off = !!disabled;
  el.disabled = off;
  if (off) el.setAttribute('aria-disabled', 'true');
  else el.removeAttribute('aria-disabled');
}
function syncLoginActionState() {
  const setupPwd = ($('#lg-new-pwd')?.value || '').trim();
  const setupPwd2 = ($('#lg-new-pwd2')?.value || '').trim();
  const loginPwd = ($('#lg-pwd')?.value || '').trim();
  setActionDisabled('#lg-setup-btn', !(setupPwd.length >= 6 && setupPwd === setupPwd2));
  setActionDisabled('#lg-btn', !loginPwd);
}
function syncQuestionActionState() {
  const hasSelected = Q_SELECTED.size > 0;
  setActionDisabled('#btn-q-move', !hasSelected);
  setActionDisabled('#btn-q-del', !hasSelected);
  setActionDisabled('#btn-q-restore', !hasSelected);
  setActionDisabled('#btn-q-purge', !hasSelected);
  const rows = $('#q-list') ? $('#q-list').querySelectorAll('.q-chk').length : 0;
  setActionDisabled('#q-all', rows === 0);
}
function syncStudentActionState() {
  const hasSelected = STU_SELECTED.size > 0;
  setActionDisabled('#btn-del-sel', !hasSelected);
  setActionDisabled('#btn-transfer', !hasSelected);
  setActionDisabled('#btn-restore-sel', !hasSelected);
  setActionDisabled('#btn-purge-sel', !hasSelected);
  const rows = $('#stu-list') ? $('#stu-list').querySelectorAll('.stu-chk').length : 0;
  setActionDisabled('#stu-all', rows === 0);
}
function syncComposeActionState() {
  const hasPaper = Number(EXAM.paperId || CUR_PAPER || 0) > 0;
  setActionDisabled('#btn-edit-paper', !hasPaper);
  const ready = !!COMPOSE_EXPORT_STATE.ready;
  setActionDisabled('#btn-export-package', !ready);
  setActionDisabled('#btn-export-paper', !ready);
  setActionDisabled('#package-format', !ready);
}
function syncExamActionState() {
  const hasSession = Number(EXAM.sessionId || CUR_SESSION || 0) > 0;
  setActionDisabled('#btn-gen-code', !hasSession);
  const hasMonitor = Number(MONITOR_ID || 0) > 0;
  setActionDisabled('#btn-refresh-mon', !hasMonitor);
}
function syncScoreActionState() {
  const hasRows = SCORES_DATA.length > 0 && Number(EXAM.sessionId || CUR_SESSION || 0) > 0;
  setActionDisabled('#btn-score-search', !hasRows);
  setActionDisabled('#btn-export', !hasRows);
}
function syncPageActionStates() {
  syncLoginActionState();
  syncQuestionActionState();
  syncStudentActionState();
  syncComposeActionState();
  syncExamActionState();
  syncScoreActionState();
}

/* 分数统一保留一位小数，四舍五入；整数不显示 .0 */
function roundScore1(v) {
  const n = Number(v);
  if (!Number.isFinite(n)) return 0;
  return Math.round((n + 1e-9) * 10) / 10;
}
function fmtScore(v) {
  if (v === null || v === undefined || v === '') return '—';
  const n = Number(v);
  if (!Number.isFinite(n)) return String(v);
  const r = roundScore1(n);
  return Number.isInteger(r) ? String(r) : r.toFixed(1);
}
function fmtScore2(v) {
  const n = Number(v);
  if (!Number.isFinite(n)) return String(v);
  const r = Math.round((n + 1e-9) * 100) / 100;
  if (Number.isInteger(r)) return String(r);
  return r.toFixed(2).replace(/0+$/, '').replace(/\.$/, '');
}

/* ---------- 基础 ---------- */
function toast(msg, ms = 2200) {
  const t = $('#toast'); t.textContent = msg; t.classList.remove('hidden');
  clearTimeout(t._t); t._t = setTimeout(() => t.classList.add('hidden'), ms);
}
function showModal(title, html, wide) {
  $('#modal-title').textContent = title; $('#modal-body').innerHTML = html;
  const box = $('#modal .modal');
  if (box) box.style.width = wide ? 'min(920px,94vw)' : 'min(560px,90vw)';
  $('#modal').classList.remove('hidden');
}
function closeModal() { $('#modal').classList.add('hidden'); }

async function api(path, body, method = 'POST') {
  const opt = { method, headers: { 'Content-Type': 'application/json; charset=utf-8' } };
  if (TOKEN) opt.headers['X-Token'] = TOKEN;
  if (body !== undefined && method !== 'GET') opt.body = JSON.stringify(body);
  const res = await fetch(path, opt);
  if (res.status === 401) { logout(); throw new Error('登录已过期'); }
  const ct = res.headers.get('content-type') || '';
  if (ct.indexOf('application/json') < 0) return res;
  const data = await res.json();
  if (!data.ok) throw new Error(data.msg || '操作失败');
  return data;
}
function esc(s) {
  return String(s == null ? '' : s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

/* ---------- 登录 ---------- */
function showLogin() {
  $('#app').classList.add('hidden');
  $('#login').classList.remove('hidden');
}
function enterSystem(d) {
  TOKEN = d.token;
  $('#login').classList.add('hidden');
  $('#app').classList.remove('hidden');
  init();
}
async function checkAuthState() {
  try {
    const r = await fetch('/api/auth/status');
    const d = await r.json();
    $('#login-setup').classList.toggle('hidden', !d.needsSetup);
    $('#login-normal').classList.toggle('hidden', !!d.needsSetup);
    if (d.needsSetup) $('#lg-new-pwd').focus();
    else $('#lg-pwd').focus();
    syncLoginActionState();
  } catch (e) {
    $('#lg-msg').textContent = '无法读取登录状态，请确认服务端已启动';
  }
}
function logout() {
  TOKEN = '';
  showLogin();
  checkAuthState();
}

/* ---------- 侧边菜单收起/展开 ---------- */
const SIDEBAR_KEY = 'exam_sidebar_collapsed';
function sidebarSavedState() {
  try { return localStorage.getItem(SIDEBAR_KEY) === '1'; } catch (e) { return false; }
}
function applySidebarState(collapsed) {
  const side = $('#sidebar');
  if (!side) return;
  side.classList.toggle('collapsed', collapsed);
  const btn = $('#btn-side-toggle');
  if (btn) {
    btn.textContent = collapsed ? '›' : '‹';
    btn.title = collapsed ? '展开菜单' : '收起菜单';
    btn.setAttribute('aria-label', btn.title);
    btn.setAttribute('aria-expanded', collapsed ? 'false' : 'true');
  }
}
function initSidebar() {
  applySidebarState(sidebarSavedState());
  const btn = $('#btn-side-toggle');
  if (!btn) return;
  btn.onclick = () => {
    const side = $('#sidebar');
    if (!side) return;
    const collapsed = !side.classList.contains('collapsed');
    applySidebarState(collapsed);
    try { localStorage.setItem(SIDEBAR_KEY, collapsed ? '1' : '0'); } catch (e) {}
  };
}

async function setupPassword() {
  const btn = $('#lg-setup-btn'); btn.disabled = true; $('#lg-msg').textContent = '';
  const pwd = $('#lg-new-pwd').value.trim();
  const pwd2 = $('#lg-new-pwd2').value.trim();
  try {
    if (pwd.length < 6) throw new Error('密码至少 6 位');
    if (pwd !== pwd2) throw new Error('两次输入的密码不一致');
    const r = await fetch('/api/auth/setup', { method: 'POST', headers: { 'Content-Type': 'application/json; charset=utf-8' },
      body: JSON.stringify({ pwd }) });
    const d = await r.json();
    if (!d.ok) throw new Error(d.msg || '设置失败');
    enterSystem(d);
  } catch (e) { $('#lg-msg').textContent = e.message; }
  finally { syncLoginActionState(); }
}

async function doLogin() {
  const btn = $('#lg-btn'); btn.disabled = true; $('#lg-msg').textContent = '';
  try {
    const pwd = $('#lg-pwd').value.trim();
    if (!pwd) throw new Error('请输入密码');
    const r = await fetch('/api/login', { method: 'POST', headers: { 'Content-Type': 'application/json; charset=utf-8' },
      body: JSON.stringify({ pwd }) });
    const d = await r.json();
    if (!d.ok) throw new Error(d.msg || '登录失败');
    enterSystem(d);
  } catch (e) { $('#lg-msg').textContent = e.message; }
  finally { syncLoginActionState(); }
}

/* ---------- 导航 ---------- */
function go(page) {
  PAGE = page;
  if (page !== 'sessions') stopExamNoticePolling();
  if (page !== 'monitor') stopMonitorPolling();
  $$('.page').forEach(p => p.classList.add('hidden'));
  $('#page-' + page).classList.remove('hidden');
  $$('.nav-item').forEach(n => n.classList.toggle('active', n.dataset.page === page));
  const names = { overview: '概览', questions: '题库', students: '考生', compose: '试卷', sessions: '考试', monitor: '监考', review: '阅卷', scores: '成绩', network: '设置' };
  $('#crumb').textContent = names[page];
  $('#btn-archive-center').style.visibility = page === 'overview' ? 'visible' : 'hidden';
  if (page === 'overview') loadOverview();
  if (page === 'questions') { refreshQuestionPage(); }
  if (page === 'students') { refreshStudentPage(); }
  if (page === 'compose') loadSinglePaper();
  if (page === 'sessions') loadExamPanel();
  if (page === 'monitor') loadMonitorPage();
  if (page === 'review') loadReview();
  if (page === 'scores') loadScores();
  if (page === 'network') { loadNetwork(); loadCheatOptionsPage(); }
  syncPageActionStates();
}

/* ---------- 概览 ---------- */
function applyExam(d) {
  const p = d.currentPaper || {};
  const s = d.currentSession || {};
  EXAM = {
    paperId: Number(p.Id || 0),
    sessionId: Number(s.Id || 0),
    paperName: p.Name || '',
    sessionName: s.Name || '',
    paperStatus: p.Status || '',
    sessionStatus: s.Status || '',
    students: Number(d.currentStudents || 0),
    submitted: Number(d.currentSubmitted || 0)
  };
  CUR_PAPER = EXAM.paperId;
  CUR_SESSION = EXAM.sessionId;
  CUR_SESSION_PAPER = EXAM.paperId;
  return EXAM;
}
async function ensureExam() {
  if (EXAM.sessionId && EXAM.paperId) return EXAM;
  if (!EXAM_PROMISE) {
    EXAM_PROMISE = api('/api/overview', undefined, 'GET').then(d => applyExam(d)).catch(e => { EXAM_PROMISE = null; throw e; });
  }
  return await EXAM_PROMISE;
}
function examSummaryHtml() {
  if (!EXAM.sessionId || !EXAM.paperId) return '<div class="empty">尚未初始化考试数据</div>';
  return `<div style="display:grid;grid-template-columns:140px 1fr;gap:10px 18px;align-items:baseline;padding:4px 2px">
    <span class="hint">试卷</span><span><b>${esc(EXAM.paperName)}</b>　<span class="badge ${EXAM.paperStatus === 'published' ? 'ok' : 'warn'}">${EXAM.paperStatus === 'published' ? '已发布' : '草稿'}</span></span>
    <span class="hint">考试</span><span><b>${esc(EXAM.sessionName)}</b>　${statusBadge(EXAM.sessionStatus)}</span>
    <span class="hint">人数</span><span>${EXAM.students} 人，已交卷 ${EXAM.submitted} 人</span>
  </div>`;
}
async function loadOverview() {
  const d = await api('/api/overview', undefined, 'GET');
  applyExam(d);
  $('#side-foot').innerHTML = '本机地址 ' + esc(d.serverIp) + ':' + d.port;
  $('#stats').innerHTML = [
    ['题库题目', d.questions], ['试卷', d.papers], ['考试人数', d.currentStudents], ['已交卷', d.currentSubmitted]
  ].map(([k, v]) => `<div class="stat"><div class="k">${k}</div><div class="v">${v}</div></div>`).join('');
  $('#exam-summary').innerHTML = examSummaryHtml();
}
function statusBadge(s) {
  const map = { prep: ['未开始', 'warn'], scheduled: ['待开考', 'warn'], running: ['进行中', 'ok'], paused: ['已暂停', 'warn'], finished: ['已收卷', 'ok'], archived: ['已完成', 'ok'], cleared: ['已清场', 'ok'] };
  const [t, c] = map[s] || [s, 'warn'];
  return `<span class="badge ${c}">${t}</span>`;
}

/* ---------- 网络设置 ---------- */
const NET_TYPE_NAMES = {
  Ethernet: '有线', GigabitEthernet: '有线千兆', Wireless80211: '无线 Wi-Fi',
  Loopback: '回环', Tunnel: '隧道', Unknown: '其他'
};
function renderNetwork(d) {
  const c = d.current || {};
  const adapters = d.adapters || [];
  const usable = adapters.filter(a => a.canUse);
  let selected = c.serverIp || '';
  if (!usable.some(a => a.ip === selected)) {
    const rec = usable.find(a => a.isRecommended) || usable[0];
    selected = rec ? rec.ip : '';
  }

  $('#net-current').innerHTML = `
    <span class="net-now">当前用于考试码</span>
    <span class="net-ip">${esc(c.effectiveIp)}:${esc(c.port)}</span>
    <span class="net-host">${c.mode === 'auto' ? '自动识别（未固定）' : '已固定'} · 主机 ${esc(c.hostName)}</span>`;

  $('#net-list').innerHTML = adapters.length ? adapters.map(a => {
    const isCurrent = a.isCurrent || (!c.serverIp && a.isEffective);
    const tags = [];
    if (a.isRecommended) tags.push('<span class="net-badge recommend">推荐</span>');
    if (isCurrent) tags.push('<span class="net-badge current">当前</span>');
    if (a.isVirtual) tags.push('<span class="net-badge virtual">虚拟网卡</span>');
    if (!a.isUp) tags.push('<span class="net-badge">未连接</span>');
    else if (!a.gateway) tags.push('<span class="net-badge">无网关</span>');
    const disabled = a.canUse ? '' : 'disabled';
    const cls = a.canUse ? (a.isRecommended ? 'is-recommended' : '') : 'is-disabled';
    return `<label class="net-item ${cls} ${isCurrent ? 'is-current' : ''}" title="${esc(a.description)}">
      <input type="radio" name="net-ip" value="${esc(a.ip)}" ${disabled} ${a.ip === selected ? 'checked' : ''}>
      <div class="net-main">
        <div class="net-title"><span>${esc(a.name)}</span>${tags.join('')}</div>
        <div class="net-ip-line">${esc(a.ip)}<span class="hint"> /${esc(a.prefixLength)}</span></div>
        <div class="net-meta">${esc(NET_TYPE_NAMES[a.type] || a.type)} · 网关 ${esc(a.gateway || '无')}</div>
        <div class="net-meta">${esc(a.description)}</div>
      </div>
    </label>`;
  }).join('') : '<div class="empty">未检测到可用的 IPv4 网卡</div>';

  const warns = [];
  if (c.mode === 'auto') warns.push(`当前未固定地址，系统自动识别为 <b>${esc(c.autoIp)}</b>；多网卡环境建议选中推荐网卡后保存。`);
  if (c.serverIp && !adapters.some(a => a.ip === c.serverIp && a.canUse)) {
    warns.push(`当前固定的 <b>${esc(c.serverIp)}</b> 不在本机可用的物理网卡上，可能已经失效。`);
  }
  const warnBox = $('#net-warn');
  warnBox.classList.toggle('hidden', warns.length === 0);
  warnBox.classList.toggle('danger', !!(c.serverIp && !adapters.some(a => a.ip === c.serverIp && a.canUse)));
  warnBox.innerHTML = warns.map(w => `<div>${w}</div>`).join('');

  $('#btn-net-save').disabled = !selected;
}
async function loadNetwork() {
  try {
    const d = await api('/api/network', undefined, 'GET');
    renderNetwork(d);
  } catch (e) {
    $('#net-current').innerHTML = '<span class="net-now">读取失败</span>';
    $('#net-list').innerHTML = `<div class="empty">${esc(e.message)}</div>`;
    $('#net-warn').classList.add('hidden');
    $('#btn-net-save').disabled = true;
  }
}
async function saveNetwork() {
  const pick = $('#net-list input[name="net-ip"]:checked');
  if (!pick) { toast('请先选择一个网卡地址'); return; }
  const btn = $('#btn-net-save');
  btn.disabled = true;
  try {
    const d = await api('/api/network', {
      serverIp: pick.value,
      refreshCodes: true
    });
    $('#side-foot').innerHTML = '本机地址 ' + esc(d.current.effectiveIp) + ':' + d.current.port;
    let msg = '网络地址已保存';
    if (d.refreshed) msg += '，本次考试码已更新';
    toast(msg, 3200);
    await loadNetwork();
  } catch (e) {
    toast(e.message, 3500);
  } finally {
    btn.disabled = !$('#net-list input[name="net-ip"]:checked');
  }
}

/* ---------- 异常作弊选项 ---------- */
async function loadCheatOptionsPage() {
  const examLabel = $('#cheat-option-exam');
  try {
    await ensureExam();
    const sid = Number(EXAM.sessionId || 0);
    if (!sid) {
      if (examLabel) examLabel.textContent = '尚未创建考试';
      $('#cheat-option-list').innerHTML = '';
      $('#cheat-option-empty').classList.remove('hidden');
      $('#cheat-option-state').textContent = '';
      $('#btn-cheat-save').disabled = true;
      return;
    }
    if (examLabel) examLabel.textContent = '本次考试：' + (EXAM.sessionName || EXAM.paperName || '未命名');
    $('#cheat-option-empty').classList.add('hidden');
    await loadCheatOptions(sid);
  } catch (e) {
    if (examLabel) examLabel.textContent = '';
    $('#cheat-option-list').innerHTML = '';
    $('#cheat-option-empty').classList.remove('hidden');
    $('#cheat-option-empty').textContent = '读取异常作弊选项失败：' + e.message;
    $('#btn-cheat-save').disabled = true;
  }
}
async function loadCheatOptions(sessionId) {
  if (!sessionId) return;
  const d = await api('/api/session/cheat-options?sessionId=' + encodeURIComponent(sessionId), undefined, 'GET');
  CHEAT_OPTIONS_META = {
    sessionId: Number(d.sessionId || sessionId),
    items: d.items || [],
    selected: new Set((d.selected || []).map(String))
  };
  renderCheatOptions();
}
function renderCheatOptions() {
  const list = $('#cheat-option-list');
  const items = CHEAT_OPTIONS_META.items || [];
  if (!items.length) {
    list.innerHTML = '<div class="empty">本次考试没有可配置的选项</div>';
    $('#btn-cheat-save').disabled = true;
    return;
  }
  let html = '', lastGroup = '';
  items.forEach(it => {
    if (it.group !== lastGroup) {
      lastGroup = it.group;
      html += `<div class="cheat-option-group">${esc(it.group)}</div>`;
    }
    const on = CHEAT_OPTIONS_META.selected.has(String(it.key));
    html += `<label class="cheat-option-item ${on ? 'is-on' : ''}">
      <input type="checkbox" class="cheat-option-chk" data-key="${esc(it.key)}" ${on ? 'checked' : ''}>
      <span>${esc(it.label)}</span>
    </label>`;
  });
  list.innerHTML = html;
  list.querySelectorAll('.cheat-option-chk').forEach(chk => {
    chk.onchange = () => {
      chk.closest('.cheat-option-item').classList.toggle('is-on', chk.checked);
      updateCheatOptionState();
    };
  });
  updateCheatOptionState();
}
function updateCheatOptionState() {
  const total = ($('#cheat-option-list').querySelectorAll('.cheat-option-chk') || []).length;
  const checked = ($('#cheat-option-list').querySelectorAll('.cheat-option-chk:checked') || []).length;
  $('#cheat-option-state').textContent = total ? `已选 ${checked} / ${total} 项` : '';
  $('#btn-cheat-save').disabled = !CHEAT_OPTIONS_META.sessionId || total === 0;
}
function setCheatOptionAll(on) {
  $('#cheat-option-list').querySelectorAll('.cheat-option-chk').forEach(chk => {
    chk.checked = on;
    chk.closest('.cheat-option-item').classList.toggle('is-on', on);
  });
  updateCheatOptionState();
}
async function saveCheatOptions() {
  const sid = Number(CHEAT_OPTIONS_META.sessionId || 0);
  if (!sid) { toast('尚未创建考试'); return; }
  const keys = Array.from($('#cheat-option-list').querySelectorAll('.cheat-option-chk:checked')).map(c => c.dataset.key);
  if (!keys.length && !confirm('当前没有勾选任何异常/作弊情况。保存后本次考试将不再把任何情况判为异常/作弊，确定保存吗？')) return;
  const btn = $('#btn-cheat-save');
  btn.disabled = true;
  try {
    const d = await api('/api/session/cheat-options', { sessionId: sid, options: keys });
    toast(d.msg || '异常作弊选项已保存', 3200);
    await loadCheatOptions(sid);
  } catch (e) {
    toast(e.message, 3500);
  } finally {
    updateCheatOptionState();
  }
}

/* ---------- 富文本：文字 + 原尺寸图片 ---------- */
function mediaUrl(id) {
  return `/api/media/${id}${TOKEN ? '?token=' + encodeURIComponent(TOKEN) : ''}`;
}

/** 空格实际宽度（用于图片缩进）：浏览器会把行尾空格“挂起”不显示，这里换算成左外边距 */
let SPACE_W = null;
function spaceWidths() {
  if (SPACE_W) return SPACE_W;
  const mk = txt => {
    const s = document.createElement('span');
    s.style.cssText = 'position:absolute;left:-9999px;top:0;white-space:pre;font-size:13px';
    s.textContent = txt;
    document.body.appendChild(s);
    const w = s.getBoundingClientRect().width;
    s.remove();
    return w;
  };
  SPACE_W = { normal: mk(' '.repeat(40)) / 40, full: mk('\u3000'.repeat(20)) / 20 };
  return SPACE_W;
}

/** 把 [[img:12]] 占位渲染成原尺寸图片（图片前输入的空格转成缩进） */
function richHtml(text) {
  const s = String(text == null ? '' : text);
  let out = '', last = 0;
  const re = /\[\[img:(\d+)\]\]/g;
  let m;
  while ((m = re.exec(s))) {
    let pre = s.slice(last, m.index);
    let indent = 0;
    const trail = /[ \t\u3000]+$/.exec(pre);
    if (trail) {
      const w = spaceWidths();
      for (const ch of trail[0]) indent += ch === '\u3000' ? w.full : (ch === '\t' ? w.normal * 4 : w.normal);
      pre = pre.slice(0, pre.length - trail[0].length);
    }
    out += esc(pre).replace(/\n/g, '<br>');
    out += `<img class="rich-img" style="margin-left:${Math.round(indent)}px" src="${mediaUrl(m[1])}" alt="题目图片">`;
    last = m.index + m[0].length;
  }
  out += esc(s.slice(last)).replace(/\n/g, '<br>');
  return `<span class="rich-text">${out}</span>`;
}

function answerImageUrl(im) {
  if (!im) return '';
  const id = im.id != null ? im.id : im.Id;
  if (id) return mediaUrl(id);
  const rel = im.RelPath || im.relPath || im.path || '';
  if (!rel) return '';
  return `/api/file?path=${encodeURIComponent(rel)}&token=${encodeURIComponent(TOKEN)}`;
}

function answerImageUrls(it) {
  const ans = (it && it.answer) || {};
  const urls = [];
  const re = /\[\[img:(\d+)\]\]/g;
  let m;
  while ((m = re.exec(String(ans.text || '')))) urls.push(mediaUrl(m[1]));
  (ans.images || []).forEach(im => {
    const url = answerImageUrl(im);
    if (url) urls.push(url);
  });
  return urls;
}

function answerThumbButton(qid, url, index) {
  return `<button type="button" class="answer-thumb-btn" onclick="openAnswerImages(${qid},${index})" title="查看第 ${index + 1} 张原图">
    <img class="answer-thumb" src="${esc(url)}" alt="作答图片 ${index + 1}" loading="lazy">
  </button>`;
}

function renderAnswerHtml(it) {
  const ans = (it && it.answer) || {};
  const text = String(ans.text || '');
  const urls = answerImageUrls(it);
  const re = /\[\[img:(\d+)\]\]/g;
  let html = '', last = 0, inlineCount = 0;
  let m;
  while ((m = re.exec(text))) {
    html += esc(text.slice(last, m.index)).replace(/\n/g, '<br>');
    if (urls[inlineCount]) html += answerThumbButton(it.questionId, urls[inlineCount], inlineCount);
    inlineCount++;
    last = m.index + m[0].length;
  }
  html += esc(text.slice(last)).replace(/\n/g, '<br>');

  const thumbs = [];
  let attachmentIndex = inlineCount;
  (ans.images || []).forEach(im => {
    const url = answerImageUrl(im);
    if (url) {
      thumbs.push(answerThumbButton(it.questionId, url, attachmentIndex));
      attachmentIndex++;
    }
  });
  if (thumbs.length) html += `<div class="answer-thumbs">${thumbs.join('')}</div>`;
  if (urls.length) html += `<span class="hint answer-thumb-tip">共 ${urls.length} 张图片，点击缩略图查看原图</span>`;
  return html;
}

function buildAnswerGalleryHtml(urls, start) {
  const json = JSON.stringify(urls).replace(/</g, '\\u003c').replace(/\u2028/g, '\\u2028').replace(/\u2029/g, '\\u2029');
  const index = Math.max(0, Math.min(urls.length - 1, Number(start) || 0));
  return `<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>查看作答图片</title>
<style>
*{box-sizing:border-box}
html,body{margin:0;min-height:100%;background:#111;color:#eee;font-family:system-ui,-apple-system,"Microsoft YaHei",sans-serif}
.bar{height:44px;display:flex;align-items:center;justify-content:space-between;padding:0 18px;background:#1b1b1b;font-size:13px}
.bar .tip{color:#9ca3af}
.stage{height:calc(100vh - 44px);overflow:auto;display:flex;align-items:center;justify-content:center;padding:12px 12px 76px}
.stage img{display:block;width:auto;height:auto;max-width:100%;max-height:calc(100vh - 132px);object-fit:contain}
.nav{position:fixed;left:50%;bottom:16px;transform:translateX(-50%);display:flex;gap:10px;align-items:center;padding:8px 12px;background:rgba(28,28,28,.92);border:1px solid #333;border-radius:10px}
.nav button{padding:8px 16px;border:0;border-radius:8px;background:#2f6fed;color:#fff;font-size:14px;cursor:pointer}
.nav button:hover{background:#3b7cff}
.nav button:disabled{opacity:.35;cursor:not-allowed}
.nav button.close{background:#444}
.nav button.close:hover{background:#555}
</style></head><body>
<div class="bar"><span id="counter"></span><span class="tip">← → 切换，Esc 关闭</span></div>
<div class="stage"><img id="img" alt="作答图片"></div>
<div class="nav">
  <button id="prev">上一张</button>
  <button id="next">下一张</button>
  <button id="close" class="close">关闭</button>
</div>
<script>
var imgs = ${json};
var idx = ${index};
var img = document.getElementById('img');
var counter = document.getElementById('counter');
var prev = document.getElementById('prev');
var next = document.getElementById('next');
function render() {
  img.src = imgs[idx];
  img.alt = '作答图片 ' + (idx + 1);
  counter.textContent = '第 ' + (idx + 1) + ' / ' + imgs.length + ' 张';
  prev.disabled = idx <= 0;
  next.disabled = idx >= imgs.length - 1;
  document.title = '作答图片 ' + (idx + 1) + ' / ' + imgs.length;
}
prev.onclick = function () { if (idx > 0) { idx--; render(); } };
next.onclick = function () { if (idx < imgs.length - 1) { idx++; render(); } };
document.getElementById('close').onclick = function () { window.close(); };
document.addEventListener('keydown', function (e) {
  if (e.key === 'ArrowLeft') { if (idx > 0) { idx--; render(); } }
  if (e.key === 'ArrowRight') { if (idx < imgs.length - 1) { idx++; render(); } }
  if (e.key === 'Escape') window.close();
});
render();
</script>
</body></html>`;
}

function openAnswerImages(qid, index) {
  const it = (RV_SHEET && RV_SHEET.items || []).find(x => x.questionId === Number(qid));
  const urls = answerImageUrls(it);
  if (!urls.length) { toast('该题没有可查看的图片'); return; }
  const start = Math.max(0, Math.min(urls.length - 1, Number(index) || 0));
  const win = window.open('', '_blank', 'popup=yes,width=1100,height=850,resizable=yes,scrollbars=yes');
  if (!win) { toast('浏览器阻止了弹出窗口，请允许本站弹出窗口后重试', 5000); return; }
  win.document.open();
  win.document.write(buildAnswerGalleryHtml(urls, start));
  win.document.close();
  win.focus();
}

function uploadImageFile(file) {
  return new Promise((resolve, reject) => {
    const r = new FileReader();
    r.onload = async () => {
      try {
        const ext = (file.name || '').split('.').pop() || 'png';
        const d = await api('/api/media/upload', { name: file.name || 'paste.png', ext, base64: r.result });
        resolve(d.id);
      } catch (e) { reject(e); }
    };
    r.onerror = () => reject(new Error('读取图片失败'));
    r.readAsDataURL(file);
  });
}

function insertAtCursor(el, text) {
  const start = el.selectionStart == null ? el.value.length : el.selectionStart;
  const end = el.selectionEnd == null ? start : el.selectionEnd;
  el.value = el.value.slice(0, start) + text + el.value.slice(end);
  el.selectionStart = el.selectionEnd = start + text.length;
  el.dispatchEvent(new Event('input'));
}

/** 绑定：粘贴图片 → 上传 → 插入占位；并维护预览区 */
function setupRichField(el, preview) {
  if (!el) return;
  if (typeof el === 'string') el = $(el);
  if (!el) return;
  if (typeof preview === 'string') preview = $(preview);
  if (!el._richBound) {
    el._richBound = true;
    el.addEventListener('paste', async ev => {
      const cd = ev.clipboardData || window.clipboardData;
      const items = cd ? (cd.items || []) : [];
      let file = null;
      for (let i = 0; i < items.length; i++) {
        const it = items[i];
        if (it.kind === 'file' && /^image\//.test(it.type)) { file = it.getAsFile(); break; }
      }
      if (!file) return;
      ev.preventDefault();
      toast('图片上传中…');
      try {
        const id = await uploadImageFile(file);
        insertAtCursor(el, `[[img:${id}]]`);
        toast('图片已插入');
      } catch (e) { toast('图片上传失败：' + e.message, 3500); }
    });
  }
  const upd = () => {
    if (!preview) return;
    preview.innerHTML = el.value.trim() ? richHtml(el.value) : '<span class="hint">可粘贴截图</span>';
  };
  el.oninput = upd;
  upd();
}

let IMG_TARGET = null;
function pickImageFor(sel) {
  IMG_TARGET = typeof sel === 'string' ? $(sel) : sel;
  if (!IMG_TARGET) return;
  const inp = $('#img-file');
  if (!inp) { toast('页面缺少图片选择控件'); return; }
  inp.value = '';
  inp.click();
}
async function onImgFilePicked(e) {
  const f = e.target.files && e.target.files[0];
  if (!f || !IMG_TARGET) return;
  toast('图片上传中…');
  try {
    const id = await uploadImageFile(f);
    insertAtCursor(IMG_TARGET, `[[img:${id}]]`);
    toast('图片已插入');
  } catch (err) { toast('图片上传失败：' + err.message, 3500); }
}

/* ---------- 画板：手写作图后作为图片插入题干 / 参考答案 ---------- */
let BD = null;
let BD_TARGET = null;
const BD_COLORS = ['#1f2328', '#e02b2b', '#e86a14', '#f2b005', '#2ea043', '#0e9f9f',
  '#2f7ff0', '#5b3fc9', '#d62fb4', '#8a5a2b', '#6b7280'];

function openBoard(sel) {
  const target = typeof sel === 'string' ? $(sel) : sel;
  if (!target) { toast('找不到画板要插入的位置'); return; }
  if (!BD) buildBoard();
  BD_TARGET = target;
  // 打开画板前没有把光标放进输入框时，插入到末尾，避免图片跑到题干最前面
  if (document.activeElement !== target && target.setSelectionRange) {
    try { target.setSelectionRange(target.value.length, target.value.length); } catch (e) { }
  }
  BD.tool = 'pen';
  BD.color = BD_COLORS[0];
  BD.width = 3;
  BD.ops = [];
  BD.live = null;
  BD.erasing = false;
  BD.eraseHits = null;
  BD.textPos = null;
  BD.textEl.classList.add('hidden');
  BD.mask.classList.remove('hidden');
  BD.widthInput.value = '3';
  BD.widthVal.textContent = '3';
  syncBoardTools();
  syncBoardSwatches();
  requestAnimationFrame(() => {
    sizeBoard();
    redrawBoard();
    updateBoardUndo();
  });
}
function closeBoard() {
  if (!BD) return;
  BD.textEl.classList.add('hidden');
  BD.mask.classList.add('hidden');
  BD_TARGET = null;
}

function buildBoard() {
  const mask = document.createElement('div');
  mask.className = 'bd-mask hidden';
  mask.innerHTML = `
    <div class="bd-win" role="dialog" aria-label="画板">
      <div class="bd-head">
        <span class="bd-title">画板</span>
        <span class="bd-tip">用鼠标书写或作图，保存后作为图片插入；Esc 关闭</span>
        <button type="button" class="bd-x" id="bd-x" title="关闭">×</button>
      </div>
      <div class="bd-body">
        <div class="bd-tools" id="bd-tools">
          <button type="button" class="bd-tool on" data-tool="pen" title="自由书写">画笔</button>
          <button type="button" class="bd-tool" data-tool="hl" title="半透明荧光笔">高亮</button>
          <button type="button" class="bd-tool" data-tool="eraser" title="擦除整笔笔迹或整块图形">橡皮</button>
          <span class="bd-sep"></span>
          <button type="button" class="bd-tool" data-tool="line" title="直线">直线</button>
          <button type="button" class="bd-tool" data-tool="arrow" title="箭头">箭头</button>
          <button type="button" class="bd-tool" data-tool="rect" title="矩形">矩形</button>
          <button type="button" class="bd-tool" data-tool="ellipse" title="椭圆">椭圆</button>
          <button type="button" class="bd-tool" data-tool="text" title="点一下画布输入文字">文字</button>
        </div>
        <div class="bd-stage" id="bd-stage">
          <canvas class="bd-canvas" id="bd-canvas"></canvas>
          <canvas class="bd-overlay" id="bd-overlay"></canvas>
          <textarea class="bd-text hidden" id="bd-text" spellcheck="false" placeholder="输入文字"></textarea>
        </div>
      </div>
      <div class="bd-foot">
        <div class="bd-swatches" id="bd-swatches"></div>
        <label class="bd-width">粗细
          <input type="range" id="bd-width" min="1" max="12" step="1" value="3">
          <b id="bd-wv">3</b>
        </label>
        <button type="button" class="btn" id="bd-undo">撤销</button>
        <button type="button" class="btn" id="bd-clear">清空</button>
        <span class="bd-grow"></span>
        <button type="button" class="btn" id="bd-cancel">取消</button>
        <button type="button" class="btn primary" id="bd-save">保存并插入</button>
      </div>
    </div>`;
  document.body.appendChild(mask);

  BD = {
    mask: mask,
    stage: mask.querySelector('#bd-stage'),
    canvas: mask.querySelector('#bd-canvas'),
    overlay: mask.querySelector('#bd-overlay'),
    textEl: mask.querySelector('#bd-text'),
    widthInput: mask.querySelector('#bd-width'),
    widthVal: mask.querySelector('#bd-wv'),
    swatches: mask.querySelector('#bd-swatches'),
    undoBtn: mask.querySelector('#bd-undo'),
    tool: 'pen',
    color: BD_COLORS[0],
    width: 3,
    ops: [],
    live: null,
    erasing: false,
    eraseHits: null,
    textPos: null,
    dpr: 2,
    w: 0,
    h: 0
  };
  BD.ctx = BD.canvas.getContext('2d');
  BD.octx = BD.overlay.getContext('2d');

  mask.querySelector('#bd-x').onclick = closeBoard;
  mask.querySelector('#bd-cancel').onclick = closeBoard;
  mask.querySelector('#bd-undo').onclick = undoBoard;
  mask.querySelector('#bd-clear').onclick = () => {
    if (!BD.ops.length) return;
    if (!confirm('清空整块画板？')) return;
    BD.ops = [];
    redrawBoard();
    updateBoardUndo();
  };
  mask.querySelector('#bd-save').onclick = saveBoard;
  mask.querySelector('#bd-tools').addEventListener('click', ev => {
    const b = ev.target.closest('.bd-tool');
    if (!b) return;
    BD.tool = b.dataset.tool;
    if (BD.tool !== 'text') boardCommitText();
    syncBoardTools();
    updateBoardCursor();
  });
  BD.widthInput.oninput = () => {
    BD.width = Number(BD.widthInput.value) || 3;
    BD.widthVal.textContent = BD.width;
    updateBoardCursor();
  };

  BD_COLORS.concat(['#ffffff']).forEach(c => {
    const b = document.createElement('button');
    b.type = 'button';
    b.className = 'bd-swatch' + (c === '#ffffff' ? ' white' : '');
    b.style.background = c;
    b.dataset.color = c;
    b.title = c === '#ffffff' ? '白色（擦除后补白）' : '选择颜色';
    b.onclick = () => {
      BD.color = c;
      syncBoardSwatches();
    };
    BD.swatches.appendChild(b);
  });

  const ov = BD.overlay;
  ov.addEventListener('pointerdown', boardDown);
  ov.addEventListener('pointermove', boardMove);
  ov.addEventListener('pointerup', boardUp);
  ov.addEventListener('pointercancel', boardUp);
  ov.addEventListener('pointerleave', e => { if (!BD.live && !BD.erasing) BD.octx.clearRect(0, 0, BD.w, BD.h); });

  BD.textEl.addEventListener('blur', boardCommitText);
  BD.textEl.addEventListener('keydown', e => {
    if (e.key === 'Escape') { e.stopPropagation(); BD.textEl.classList.add('hidden'); }
    else if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); boardCommitText(); }
  });

  window.addEventListener('resize', () => {
    if (!BD || BD.mask.classList.contains('hidden')) return;
    const snapshot = BD.ops;
    sizeBoard();
    BD.ops = snapshot;
    redrawBoard();
  });
  document.addEventListener('keydown', e => {
    if (!BD || BD.mask.classList.contains('hidden')) return;
    if (e.key === 'Escape') { e.stopPropagation(); closeBoard(); }
    else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'z') { e.preventDefault(); undoBoard(); }
  });

  updateBoardCursor();
}

function updateBoardCursor() {
  if (!BD) return;
  const t = BD.tool;
  BD.overlay.style.cursor = t === 'text' ? 'text' : (t === 'eraser' ? 'cell' : 'crosshair');
  BD.overlay.style.touchAction = 'none';
}

function syncBoardTools() {
  if (!BD) return;
  BD.mask.querySelectorAll('.bd-tool').forEach(b => b.classList.toggle('on', b.dataset.tool === BD.tool));
  updateBoardCursor();
}

function syncBoardSwatches() {
  if (!BD) return;
  BD.swatches.querySelectorAll('.bd-swatch').forEach(b => b.classList.toggle('on', b.dataset.color === BD.color));
}

function sizeBoard() {
  const stage = BD.stage;
  const w = Math.max(320, Math.floor(stage.clientWidth));
  const h = Math.max(240, Math.floor(stage.clientHeight));
  const dpr = 2;
  [BD.canvas, BD.overlay].forEach(cv => {
    cv.width = Math.floor(w * dpr);
    cv.height = Math.floor(h * dpr);
    cv.style.width = w + 'px';
    cv.style.height = h + 'px';
  });
  BD.dpr = dpr;
  BD.w = w;
  BD.h = h;
  BD.ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  BD.octx.setTransform(dpr, 0, 0, dpr, 0, 0);
}

function boardPos(e) {
  const r = BD.overlay.getBoundingClientRect();
  return { x: e.clientX - r.left, y: e.clientY - r.top };
}

function hexA(hex, a) {
  const s = String(hex || '#000000').replace('#', '');
  const n = s.length === 3 ? s.split('').map(c => c + c).join('') : s;
  const r = parseInt(n.slice(0, 2), 16) || 0;
  const g = parseInt(n.slice(2, 4), 16) || 0;
  const b = parseInt(n.slice(4, 6), 16) || 0;
  return `rgba(${r},${g},${b},${a})`;
}

function applyStroke(ctx, op) {
  ctx.lineCap = 'round';
  ctx.lineJoin = 'round';
  ctx.strokeStyle = op.hl ? hexA(op.color, 0.35) : op.color;
  ctx.fillStyle = ctx.strokeStyle;
  ctx.lineWidth = op.hl ? Math.max(6, op.width * 4) : op.width;
}

function drawOp(ctx, op) {
  ctx.save();
  if (op.kind === 'stroke') {
    applyStroke(ctx, op);
    const pts = op.pts;
    if (pts.length === 1) {
      ctx.beginPath();
      ctx.arc(pts[0][0], pts[0][1], Math.max(0.6, ctx.lineWidth / 2), 0, Math.PI * 2);
      ctx.fill();
    } else {
      ctx.beginPath();
      ctx.moveTo(pts[0][0], pts[0][1]);
      for (let i = 1; i < pts.length; i++) ctx.lineTo(pts[i][0], pts[i][1]);
      ctx.stroke();
    }
  } else if (op.kind === 'text') {
    ctx.fillStyle = op.color;
    ctx.textBaseline = 'top';
    ctx.font = `${op.size}px "Microsoft YaHei", system-ui, sans-serif`;
    String(op.text).split('\n').forEach((line, i) => ctx.fillText(line, op.x, op.y + i * (op.size * 1.35)));
  } else {
    applyStroke(ctx, op);
    const a = op.a, b = op.b;
    ctx.beginPath();
    if (op.kind === 'line') {
      ctx.moveTo(a[0], a[1]); ctx.lineTo(b[0], b[1]);
    } else if (op.kind === 'arrow') {
      ctx.moveTo(a[0], a[1]); ctx.lineTo(b[0], b[1]);
      const ang = Math.atan2(b[1] - a[1], b[0] - a[0]);
      const len = Math.hypot(b[0] - a[0], b[1] - a[1]);
      const head = Math.min(len * 0.6, Math.max(10, ctx.lineWidth * 4 + 7));
      const sp = 0.42;
      ctx.moveTo(b[0], b[1]); ctx.lineTo(b[0] - head * Math.cos(ang - sp), b[1] - head * Math.sin(ang - sp));
      ctx.moveTo(b[0], b[1]); ctx.lineTo(b[0] - head * Math.cos(ang + sp), b[1] - head * Math.sin(ang + sp));
    } else if (op.kind === 'rect') {
      ctx.rect(Math.min(a[0], b[0]), Math.min(a[1], b[1]), Math.abs(b[0] - a[0]), Math.abs(b[1] - a[1]));
    } else if (op.kind === 'ellipse') {
      const cx = (a[0] + b[0]) / 2, cy = (a[1] + b[1]) / 2;
      const rx = Math.abs(b[0] - a[0]) / 2, ry = Math.abs(b[1] - a[1]) / 2;
      ctx.ellipse(cx, cy, Math.max(0.5, rx), Math.max(0.5, ry), 0, 0, Math.PI * 2);
    }
    ctx.stroke();
  }
  ctx.restore();
}

function redrawBoard() {
  const ctx = BD.ctx;
  ctx.save();
  ctx.setTransform(BD.dpr, 0, 0, BD.dpr, 0, 0);
  ctx.fillStyle = '#fff';
  ctx.fillRect(0, 0, BD.w, BD.h);
  ctx.restore();
  BD.ops.forEach(op => drawOp(ctx, op));
  BD.octx.clearRect(0, 0, BD.w, BD.h);
}

function boardDown(e) {
  if (e.button !== 0) return;
  const p = boardPos(e);
  BD.overlay.setPointerCapture(e.pointerId);

  if (BD.tool === 'text') {
    boardCommitText();
    BD.textPos = p;
    const ta = BD.textEl;
    ta.value = '';
    ta.style.left = p.x + 'px';
    ta.style.top = p.y + 'px';
    ta.style.color = BD.color;
    ta.style.fontSize = (14 + BD.width * 2) + 'px';
    ta.classList.remove('hidden');
    setTimeout(() => ta.focus(), 0);
    return;
  }

  if (BD.tool === 'eraser') {
    BD.erasing = true;
    BD.eraseHits = new Set();
    boardEraseAt(p);
    return;
  }

  if (BD.tool === 'pen' || BD.tool === 'hl') {
    BD.live = { kind: 'stroke', hl: BD.tool === 'hl', color: BD.color, width: BD.width, pts: [[p.x, p.y]] };
    return;
  }

  BD.live = { kind: BD.tool, color: BD.color, width: BD.width, a: [p.x, p.y], b: [p.x, p.y] };
}

function boardMove(e) {
  if (!BD.live && !BD.erasing) return;
  const p = boardPos(e);

  if (BD.erasing) { boardEraseAt(p); return; }

  const op = BD.live;
  if (op.kind === 'stroke') {
    const last = op.pts[op.pts.length - 1];
    if (Math.hypot(p.x - last[0], p.y - last[1]) < 1.2) return;
    op.pts.push([p.x, p.y]);
    BD.ctx.save();
    applyStroke(BD.ctx, op);
    BD.ctx.beginPath();
    BD.ctx.moveTo(last[0], last[1]);
    BD.ctx.lineTo(p.x, p.y);
    BD.ctx.stroke();
    BD.ctx.restore();
  } else {
    op.b = [p.x, p.y];
    BD.octx.clearRect(0, 0, BD.w, BD.h);
    drawOp(BD.octx, op);
  }
}

function boardUp(e) {
  if (BD.erasing) {
    BD.erasing = false;
    if (BD.eraseHits && BD.eraseHits.size) {
      BD.ops = BD.ops.filter((_, i) => !BD.eraseHits.has(i));
      redrawBoard();
      updateBoardUndo();
    }
    BD.eraseHits = null;
    BD.octx.clearRect(0, 0, BD.w, BD.h);
    return;
  }
  if (!BD.live) return;
  const op = BD.live;
  BD.live = null;
  BD.octx.clearRect(0, 0, BD.w, BD.h);

  if (op.kind === 'stroke') {
    if (op.pts.length === 0) return;
    BD.ops.push(op);
    if (op.pts.length === 1) drawOp(BD.ctx, op);
  } else {
    const dx = Math.abs(op.b[0] - op.a[0]), dy = Math.abs(op.b[1] - op.a[1]);
    if (dx < 3 && dy < 3) return;
    BD.ops.push(op);
    drawOp(BD.ctx, op);
  }
  updateBoardUndo();
}

function boardEraseAt(p) {
  const radius = 10 + BD.width;
  const ctx = BD.octx;
  ctx.clearRect(0, 0, BD.w, BD.h);
  ctx.save();
  ctx.strokeStyle = '#c0c6d2';
  ctx.lineWidth = 1;
  ctx.beginPath();
  ctx.arc(p.x, p.y, radius, 0, Math.PI * 2);
  ctx.stroke();
  ctx.restore();

  let changed = false;
  BD.ops.forEach((op, i) => {
    if (BD.eraseHits.has(i)) return;
    if (opHitTest(op, p, radius)) { BD.eraseHits.add(i); changed = true; }
  });
  if (changed) {
    const keep = BD.ops.filter((_, i) => !BD.eraseHits.has(i));
    const ctx2 = BD.ctx;
    ctx2.save();
    ctx2.setTransform(BD.dpr, 0, 0, BD.dpr, 0, 0);
    ctx2.fillStyle = '#fff';
    ctx2.fillRect(0, 0, BD.w, BD.h);
    ctx2.restore();
    keep.forEach(o => drawOp(ctx2, o));
  }
}

function segDist(px, py, ax, ay, bx, by) {
  const dx = bx - ax, dy = by - ay;
  const len2 = dx * dx + dy * dy;
  let t = len2 === 0 ? 0 : ((px - ax) * dx + (py - ay) * dy) / len2;
  t = Math.max(0, Math.min(1, t));
  return Math.hypot(px - (ax + t * dx), py - (ay + t * dy));
}

function opHitTest(op, p, r) {
  if (op.kind === 'stroke') {
    const pts = op.pts;
    for (let i = 0; i < pts.length; i++) {
      if (Math.hypot(p.x - pts[i][0], p.y - pts[i][1]) <= r + op.width / 2) return true;
      if (i > 0 && segDist(p.x, p.y, pts[i - 1][0], pts[i - 1][1], pts[i][0], pts[i][1]) <= r + op.width / 2) return true;
    }
    return false;
  }
  if (op.kind === 'text') {
    const w = Math.max(24, String(op.text).length * op.size * 0.9);
    const h = op.size * 1.4 * String(op.text).split('\n').length;
    return p.x >= op.x - r && p.x <= op.x + w + r && p.y >= op.y - r && p.y <= op.y + h + r;
  }
  const x1 = Math.min(op.a[0], op.b[0]), x2 = Math.max(op.a[0], op.b[0]);
  const y1 = Math.min(op.a[1], op.b[1]), y2 = Math.max(op.a[1], op.b[1]);
  if (op.kind === 'rect' || op.kind === 'ellipse') {
    return p.x >= x1 - r && p.x <= x2 + r && p.y >= y1 - r && p.y <= y2 + r;
  }
  return segDist(p.x, p.y, op.a[0], op.a[1], op.b[0], op.b[1]) <= r + op.width / 2;
}

function boardCommitText() {
  if (!BD) return;
  const ta = BD.textEl;
  if (ta.classList.contains('hidden')) return;
  const txt = ta.value;
  ta.classList.add('hidden');
  if (!txt.trim() || !BD.textPos) return;
  const op = { kind: 'text', color: BD.color, size: 14 + BD.width * 2, x: BD.textPos.x, y: BD.textPos.y, text: txt };
  BD.ops.push(op);
  drawOp(BD.ctx, op);
  updateBoardUndo();
  BD.textPos = null;
}

function undoBoard() {
  if (!BD || !BD.ops.length) { toast('没有可撤销的操作'); return; }
  const last = BD.ops[BD.ops.length - 1];
  if (last.kind === 'text') boardCommitText();
  BD.ops.pop();
  redrawBoard();
  updateBoardUndo();
}

function updateBoardUndo() {
  if (!BD) return;
  BD.undoBtn.disabled = !BD.ops.length;
}

function boardTrim() {
  const cv = BD.canvas;
  const ctx = BD.ctx;
  const w = cv.width, h = cv.height;
  const data = ctx.getImageData(0, 0, w, h).data;
  let minX = w, minY = h, maxX = -1, maxY = -1;
  for (let y = 0; y < h; y++) {
    const row = y * w * 4;
    for (let x = 0; x < w; x++) {
      const i = row + x * 4;
      if (data[i] < 246 || data[i + 1] < 246 || data[i + 2] < 246) {
        if (x < minX) minX = x;
        if (x > maxX) maxX = x;
        if (y < minY) minY = y;
        if (y > maxY) maxY = y;
      }
    }
  }
  if (maxX < 0) return null;
  const pad = Math.round(10 * BD.dpr);
  minX = Math.max(0, minX - pad); minY = Math.max(0, minY - pad);
  maxX = Math.min(w - 1, maxX + pad); maxY = Math.min(h - 1, maxY + pad);
  // 画布按 2 倍像素绘制（保证笔迹细腻），导出时缩回 1 倍逻辑尺寸：
  // 与手写时的视觉大小一致，插入题干后不会被放大一倍
  const sw = maxX - minX + 1, sh = maxY - minY + 1;
  const out = document.createElement('canvas');
  out.width = Math.max(1, Math.round(sw / BD.dpr));
  out.height = Math.max(1, Math.round(sh / BD.dpr));
  const octx = out.getContext('2d');
  octx.fillStyle = '#fff';
  octx.fillRect(0, 0, out.width, out.height);
  octx.drawImage(cv, minX, minY, sw, sh, 0, 0, out.width, out.height);
  return out;
}

async function saveBoard() {
  boardCommitText();
  if (!BD.ops.length) { toast('画板还是空的，请先书写或作图'); return; }
  const out = boardTrim();
  if (!out) { toast('画板还是空的，请先书写或作图'); return; }

  const btn = BD.mask.querySelector('#bd-save');
  btn.disabled = true;
  toast('画板图片上传中…');
  try {
    const base64 = out.toDataURL('image/png');
    const d = await api('/api/media/upload', { name: '手写作图.png', ext: 'png', base64 });
    const target = BD_TARGET;
    insertAtCursor(target, `[[img:${d.id}]]`);
    closeBoard();
    toast('画板已插入');
  } catch (err) {
    toast('画板插入失败：' + err.message, 3500);
    btn.disabled = false;
  }
}

/* ---------- 公式：结构化输入 + 实时预览，保存为图片插入题干 / 参考答案 / 选项 ---------- */
/*
 * 语法是 LaTeX 的一个小子集，够考试用：
 *   \frac{}{}  \sqrt{}  \sqrt[n]{}  ^{}  _{}  \left( \right)  \text{}
 *   \sum_{}^{}  \prod_{}^{}  \int_{}^{}  \alpha 等希腊字母  \leq \times \infty 等符号
 *   其余字符原样排版，中文直接输入即可。
 * 排版与客户端 WPF 里的 FormulaEngine.cs 保持同一套度量，两边出图一致。
 */
const FM_SIZE = 22;
const FM_FONT = '"Times New Roman", "Cambria Math", "宋体", serif';

const FM_SYMBOLS = {
  alpha: 'α', beta: 'β', gamma: 'γ', delta: 'δ', epsilon: 'ε', varepsilon: 'ε', zeta: 'ζ',
  eta: 'η', theta: 'θ', vartheta: 'ϑ', iota: 'ι', kappa: 'κ', lambda: 'λ', mu: 'μ', nu: 'ν',
  xi: 'ξ', pi: 'π', rho: 'ρ', sigma: 'σ', tau: 'τ', upsilon: 'υ', phi: 'φ', varphi: 'ϕ',
  chi: 'χ', psi: 'ψ', omega: 'ω', Gamma: 'Γ', Delta: 'Δ', Theta: 'Θ', Lambda: 'Λ', Xi: 'Ξ',
  Pi: 'Π', Sigma: 'Σ', Phi: 'Φ', Psi: 'Ψ', Omega: 'Ω',
  pm: '±', mp: '∓', times: '×', div: '÷', cdot: '·', ast: '∗', leq: '≤', le: '≤', geq: '≥',
  ge: '≥', neq: '≠', ne: '≠', approx: '≈', equiv: '≡', infty: '∞', propto: '∝', therefore: '∴',
  because: '∵', in: '∈', notin: '∉', subset: '⊂', subseteq: '⊆', cup: '∪', cap: '∩',
  emptyset: 'Ø', forall: '∀', exists: '∃', partial: '∂', nabla: '∇', angle: '∠', perp: '⊥',
  parallel: '∥', triangle: '△', square: '□', degree: '°', prime: '′', circ: '∘', cdots: '⋯',
  ldots: '…', dots: '…', rightarrow: '→', Rightarrow: '⇒', leftarrow: '←',
  leftrightarrow: '↔', uparrow: '↑', downarrow: '↓', to: '→', gets: '←', mapsto: '↦',
  sim: '∼', mid: '|', colon: ':'
};

const FM_FUNCS = ['sin', 'cos', 'tan', 'cot', 'sec', 'csc', 'arcsin', 'arccos', 'arctan',
  'log', 'ln', 'lg', 'exp', 'lim', 'max', 'min', 'sup', 'inf', 'det', 'gcd', 'mod'];

/* ---------- 词法 ---------- */
function fmTokenize(src) {
  const out = [];
  let i = 0;
  while (i < src.length) {
    const c = src[i];
    if (c === '\\') {
      let j = i + 1, name = '';
      if (j < src.length && /[A-Za-z]/.test(src[j])) {
        while (j < src.length && /[A-Za-z]/.test(src[j])) name += src[j++];
      } else { name = src[j] || ''; j++; }
      out.push({ t: 'cmd', v: name });
      i = j;
      continue;
    }
    if (c === '{' || c === '}' || c === '^' || c === '_' || c === '[' || c === ']') {
      out.push({ t: c }); i++; continue;
    }
    if (/\s/.test(c)) { out.push({ t: 'sp' }); i++; continue; }
    out.push({ t: 'ch', v: c }); i++;
  }
  return out;
}

/* ---------- 语法 ---------- */
function fmParse(src) {
  const tk = fmTokenize(String(src == null ? '' : src));
  let i = 0;

  function delimOf() {
    const t = tk[i];
    if (!t) return '';
    if (t.t === 'ch') { i++; return t.v; }
    if (t.t === '[') { i++; return '['; }
    if (t.t === ']') { i++; return ']'; }
    if (t.t === '{') { i++; return '{'; }
    if (t.t === '}') { i++; return '}'; }
    if (t.t === 'cmd') {
      i++;
      const m = { lbrace: '{', rbrace: '}', langle: '〈', rangle: '〉', vert: '|', Vert: '‖', '|': '‖' };
      return m[t.v] != null ? m[t.v] : '|';
    }
    i++; return '';
  }

  function rawGroup() {        // \text{...}：原样取出，不解析
    let s = '';
    if (tk[i] && tk[i].t === '{') {
      i++;
      let depth = 1;
      while (i < tk.length) {
        const x = tk[i];
        if (x.t === '{') depth++;
        else if (x.t === '}') { depth--; if (!depth) { i++; break; } }
        if (depth >= 1) {
          s += x.t === 'cmd' ? ('\\' + (x.v || '')) : x.t === 'sp' ? ' ' :
            (x.t === 'ch' ? x.v : (x.t === '^' ? '^' : x.t === '_' ? '_' :
              x.t === '[' ? '[' : x.t === ']' ? ']' : x.t === '{' ? '{' : ''));
        }
        i++;
      }
    }
    return s;
  }

  function parseRow(stops) {
    const items = [];
    while (i < tk.length) {
      const t = tk[i];
      if (stops && stops(t)) break;
      if (t.t === '}' || t.t === ']') break;
      if (t.t === 'sp') {
        i++;
        if (items.length) items.push({ t: 'space', w: 0.18 });
        continue;
      }
      const atom = parseAtom();
      if (!atom) { i++; continue; }
      items.push(parseScripts(atom));
    }
    return { t: 'row', items };
  }

  function parseGroupArg() {
    if (tk[i] && tk[i].t === '{') {
      i++;
      const r = parseRow();
      if (tk[i] && tk[i].t === '}') i++;
      return r;
    }
    const t = tk[i];
    if (!t) return { t: 'row', items: [] };
    if (t.t === 'ch') { i++; return { t: 'row', items: [{ t: 'txt', s: t.v }] }; }
    if (t.t === 'cmd') {
      const n = t.v; i++;
      const m = FM_SYMBOLS[n];
      return { t: 'row', items: [{ t: 'txt', s: m != null ? m : n, upright: true }] };
    }
    return { t: 'row', items: [] };
  }

  function parseScripts(base) {
    let sup = null, sub = null;
    while (i < tk.length && (tk[i].t === '^' || tk[i].t === '_')) {
      const k = tk[i].t; i++;
      const g = parseGroupArg();
      if (k === '^') sup = g; else sub = g;
    }
    if (!sup && !sub) return base;
    if (base.t === 'big') {          // 求和/积分/连乘的上下限放到正上/正下
      if (sup) base.sup = sup;
      if (sub) base.sub = sub;
      return base;
    }
    return { t: 'scr', base: base, sup: sup, sub: sub };
  }

  function parseAtom() {
    const t = tk[i];
    if (!t) return null;
    if (t.t === 'ch') { i++; return { t: 'txt', s: t.v }; }
    if (t.t === '{') {
      i++;
      const r = parseRow();
      if (tk[i] && tk[i].t === '}') i++;
      return r;
    }
    if (t.t === 'cmd') {
      i++;
      const n = t.v;
      if (n === 'frac') {
        const a = parseGroupArg();
        const b = parseGroupArg();
        return { t: 'frac', num: a, den: b };
      }
      if (n === 'sqrt') {
        let idx = null;
        if (tk[i] && tk[i].t === '[') {
          i++;
          idx = parseRow(function (x) { return x.t === ']'; });
          if (tk[i] && tk[i].t === ']') i++;
        }
        const body = parseGroupArg();
        return { t: 'sqrt', idx: idx, body: body };
      }
      if (n === 'text') return { t: 'txt', s: rawGroup(), upright: true };
      if (n === 'left') {
        const l = delimOf();
        const body = parseRow(function (x) { return x.t === 'cmd' && x.v === 'right'; });
        let r = '';
        if (tk[i] && tk[i].t === 'cmd' && tk[i].v === 'right') { i++; r = delimOf(); }
        return { t: 'delim', l: l, r: r, body: body };
      }
      if (n === 'sum' || n === 'prod' || n === 'int' || n === 'oint') {
        const g = { sum: '∑', prod: '∏', int: '∫', oint: '∮' }[n];
        return { t: 'big', op: g };
      }
      if (n === ' ' || n === ',' || n === ';' || n === ':') return { t: 'space', w: n === ' ' ? 0.22 : 0.16 };
      if (n === 'quad') return { t: 'space', w: 1.0 };
      if (n === 'qquad') return { t: 'space', w: 2.0 };
      if (n === '!') return { t: 'space', w: -0.12 };
      const m = FM_SYMBOLS[n];
      if (m != null) return { t: 'txt', s: m, upright: true };
      if (FM_FUNCS.indexOf(n) >= 0) return { t: 'txt', s: n, upright: true };
      return { t: 'txt', s: n, upright: true };   // 未知命令按字面显示，不中断编辑
    }
    i++;
    return null;
  }

  const ast = parseRow();
  return ast;
}

/* ---------- 度量与绘制 ---------- */
let FM_MCTX = null;
function fmCtx() {
  if (!FM_MCTX) {
    const c = document.createElement('canvas');
    c.width = 8; c.height = 8;
    FM_MCTX = c.getContext('2d');
  }
  return FM_MCTX;
}
function fmIsCjk(s) { return /[\u2e80-\u9fff\uf900-\ufaff\uff00-\uffef]/.test(s); }

/* 运算符两侧自动留白：关系符宽一点，二元运算符窄一点，正负号只留很小 */
const FM_REL_CH = '=<>≤≥≠≈≡⇒→←↔∴∵∈∉⊂⊆∝';
const FM_BIN_CH = '+-±∓×÷·∪∩';
function fmCharClass(ch) {
  if (!ch) return '';
  if (FM_REL_CH.indexOf(ch) >= 0) return 'rel';
  if (FM_BIN_CH.indexOf(ch) >= 0) return 'bin';
  if (/[\u4e00-\u9fff]/.test(ch)) return 'cjk';
  if (/[A-Za-z0-9]/.test(ch)) return 'lat';
  if ('([{'.indexOf(ch) >= 0) return 'open';
  return '';
}
/** 同一行里相邻两个元素之间要不要留白 */
function fmGapOf(items, k, size) {
  const cur = items[k], prev = items[k - 1];
  if (!prev) return 0;
  const a = prev.t === 'txt' ? (prev.s || '').slice(-1) : '';
  const b = cur.t === 'txt' ? (cur.s || '').charAt(0) : '';
  const ca = fmCharClass(a), cb = fmCharClass(b);
  if (!a && !b) return 0.10 * size;
  if (ca === 'rel' || cb === 'rel') return 0.24 * size;
  if (ca === 'bin' || cb === 'bin') {
    if (ca === 'bin' && (a === '-' || a === '+')) {     // 正负号：行首、运算符或左括号之后
      const p2 = items[k - 2];
      const c2 = p2 && p2.t === 'txt' ? fmCharClass((p2.s || '').slice(-1)) : '';
      if (!p2 || c2 === 'bin' || c2 === 'rel' || c2 === 'open') return 0.04 * size;
    }
    return 0.20 * size;
  }
  if ((ca === 'cjk' && cb === 'lat') || (ca === 'lat' && cb === 'cjk')) return 0.14 * size;
  if (prev.t !== 'txt' && (cb === 'lat' || cb === '')) return 0.10 * size;
  return 0;
}

function fmItalicOf(node) {
  if (node.upright) return false;
  return /^[A-Za-z]$/.test(node.s || '');
}
function fmTextWidth(s, size, italic) {
  if (!s) return 0;
  const ctx = fmCtx();
  ctx.font = (italic ? 'italic ' : 'normal ') + size + 'px ' + FM_FONT;
  return ctx.measureText(s).width;
}
function fmTextAsc(s, size) { return (fmIsCjk(s) ? 0.88 : 0.72) * size; }
function fmTextDesc(s, size) { return (fmIsCjk(s) ? 0.14 : 0.22) * size; }

function fmMeasure(node, size) {
  let m;
  switch (node.t) {
    case 'row': {
      let w = 0, asc = 0, desc = 0;
      node.items.forEach(function (it, k) {
        const p = fmMeasure(it, size);
        const pad = fmGapOf(node.items, k, size);
        it.padL = pad;
        w += pad + p.w;
        if (p.asc > asc) asc = p.asc;
        if (p.desc > desc) desc = p.desc;
      });
      m = { w: w, asc: asc, desc: desc };
      break;
    }
    case 'space': m = { w: node.w * size, asc: 0, desc: 0 }; break;
    case 'txt': {
      const s = node.s || '';
      m = {
        w: fmTextWidth(s, size, fmItalicOf(node)),
        asc: fmTextAsc(s, size),
        desc: fmTextDesc(s, size)
      };
      break;
    }
    case 'frac': {
      const s2 = Math.max(9, size * 0.9);
      const a = fmMeasure(node.num, s2);
      const b = fmMeasure(node.den, s2);
      const axis = 0.28 * size, gap = 0.16 * size, bar = Math.max(1, 0.045 * size);
      m = {
        w: Math.max(a.w, b.w) + 0.24 * size,
        asc: axis + gap + bar / 2 + a.asc + a.desc,
        desc: b.asc + b.desc + gap + bar / 2 - axis
      };
      break;
    }
    case 'sqrt': {
      const s2 = size * 0.98;
      const b = fmMeasure(node.body, s2);
      const signW = 0.52 * size;
      let w = signW + b.w + 0.10 * size;
      let asc = b.asc + 0.16 * size;
      let desc = b.desc + 0.06 * size;
      if (node.idx) {
        const im = fmMeasure(node.idx, Math.max(9, size * 0.62));
        w += im.w;
      }
      m = { w: w, asc: asc, desc: desc };
      break;
    }
    case 'scr': {
      const b = fmMeasure(node.base, size);
      const s2 = Math.max(9, size * 0.7);
      const up = node.sup ? fmMeasure(node.sup, s2) : null;
      const dn = node.sub ? fmMeasure(node.sub, s2) : null;
      const supOff = 0.40 * size, subOff = 0.14 * size;
      let w = b.w + 0.03 * size + Math.max(up ? up.w : 0, dn ? dn.w : 0);
      let asc = b.asc, desc = b.desc;
      if (up) asc = Math.max(asc, supOff + up.asc);
      if (dn) desc = Math.max(desc, subOff + dn.desc);
      m = { w: w, asc: asc, desc: desc };
      break;
    }
    case 'big': {
      const gs = 1.55 * size;
      const gw = fmTextWidth(node.op, gs, false);
      let w = gw;
      let asc = 0.70 * gs - 0.28 * size;
      let desc = 0.25 * gs + 0.28 * size;
      const s2 = Math.max(9, size * 0.66);
      if (node.sup) { const u = fmMeasure(node.sup, s2); w = Math.max(w, u.w); asc += 0.10 * size + u.asc + u.desc; }
      if (node.sub) { const d = fmMeasure(node.sub, s2); w = Math.max(w, d.w); desc += 0.10 * size + d.asc + d.desc; }
      m = { w: w, asc: asc, desc: desc };
      break;
    }
    case 'delim': {
      const b = fmMeasure(node.body, size);
      const sw = 0.22 * size, pad = 0.06 * size;
      m = {
        w: b.w + 2 * (sw + pad),
        asc: Math.max(b.asc, 0.78 * size),
        desc: Math.max(b.desc, 0.26 * size)
      };
      break;
    }
    default:
      m = { w: 0, asc: 0, desc: 0 };
  }
  m.size = size;
  node.m = m;
  return m;
}

function fmBracket(ctx, ch, x, top, bot, w, size) {
  const lw = Math.max(1, 0.055 * size);
  ctx.lineWidth = lw;
  ctx.lineCap = 'round';
  ctx.lineJoin = 'round';
  const mid = (top + bot) / 2;
  if (ch === '(' || ch === ')' || ch === '{' || ch === '}' || ch === '〈' || ch === '〉') {
    const sign = (ch === ')' || ch === '}' || ch === '〉') ? -1 : 1;
    const spine = x + w * (sign > 0 ? 0.72 : 0.28);
    const bulge = x + w * (sign > 0 ? 0.12 : 0.88);
    ctx.beginPath();
    ctx.moveTo(spine, top);
    ctx.quadraticCurveTo(bulge, mid, spine, bot);
    ctx.stroke();
    return;
  }
  if (ch === '[' || ch === ']') {
    const sign = ch === ']' ? -1 : 1;
    const spine = x + w * (sign > 0 ? 0.20 : 0.80);
    const tip = x + w * (sign > 0 ? 0.68 : 0.32);
    ctx.beginPath();
    ctx.moveTo(tip, top);
    ctx.lineTo(spine, top);
    ctx.lineTo(spine, bot);
    ctx.lineTo(tip, bot);
    ctx.stroke();
    return;
  }
  if (ch === '‖') {
    ctx.beginPath();
    ctx.moveTo(x + w * 0.32, top); ctx.lineTo(x + w * 0.32, bot);
    ctx.moveTo(x + w * 0.68, top); ctx.lineTo(x + w * 0.68, bot);
    ctx.stroke();
    return;
  }
  // 竖线与其余符号
  ctx.beginPath();
  ctx.moveTo(x + w * 0.5, top);
  ctx.lineTo(x + w * 0.5, bot);
  ctx.stroke();
}

function fmPaint(node, ctx, x, y, size) {
  const m = node.m || fmMeasure(node, size);
  switch (node.t) {
    case 'row': {
      let cx = x;
      node.items.forEach(function (it) {
        cx += it.padL || 0;
        fmPaint(it, ctx, cx, y, size);
        cx += it.m.w;
      });
      return;
    }
    case 'space': return;
    case 'txt': {
      const s = node.s || '';
      if (!s) return;
      ctx.save();
      ctx.font = (fmItalicOf(node) ? 'italic ' : 'normal ') + size + 'px ' + FM_FONT;
      ctx.textAlign = 'left';
      ctx.textBaseline = 'alphabetic';
      ctx.fillText(s, x, y);
      ctx.restore();
      return;
    }
    case 'frac': {
      const s2 = Math.max(9, size * 0.9);
      const axis = 0.28 * size, gap = 0.16 * size, bar = Math.max(1, 0.045 * size);
      const barY = y - axis;
      const barW = Math.max(node.num.m.w, node.den.m.w) + 0.24 * size;
      ctx.fillRect(x + (m.w - barW) / 2, barY - bar / 2, barW, bar);
      fmPaint(node.num, ctx, x + (m.w - node.num.m.w) / 2, barY - bar / 2 - gap - node.num.m.desc, s2);
      fmPaint(node.den, ctx, x + (m.w - node.den.m.w) / 2, barY + bar / 2 + gap + node.den.m.asc, s2);
      return;
    }
    case 'sqrt': {
      const s2 = size * 0.98;
      const b = node.body.m;
      const signW = 0.52 * size;
      const idxW = node.idx ? node.idx.m.w : 0;
      const top = y - (b.asc + 0.16 * size);
      const bx = x + idxW;
      ctx.save();
      ctx.lineWidth = Math.max(1, 0.05 * size);
      ctx.lineCap = 'round';
      ctx.lineJoin = 'round';
      ctx.beginPath();
      ctx.moveTo(bx, y - Math.max(0.16 * size, b.asc * 0.34));
      ctx.lineTo(bx + 0.22 * signW, y - Math.max(0.10 * size, b.asc * 0.18));
      ctx.lineTo(bx + 0.52 * signW, y + 0.10 * size);
      ctx.lineTo(bx + signW, top);
      ctx.lineTo(bx + signW + b.w + 0.10 * size, top);
      ctx.stroke();
      ctx.restore();
      if (node.idx) {
        fmPaint(node.idx, ctx, x, top + 0.02 * size + node.idx.m.asc * 0.55, Math.max(9, size * 0.62));
      }
      fmPaint(node.body, ctx, bx + signW + 0.04 * size, y, s2);
      return;
    }
    case 'scr': {
      const s2 = Math.max(9, size * 0.7);
      fmPaint(node.base, ctx, x, y, size);
      const sx = x + node.base.m.w + 0.02 * size;
      if (node.sup) fmPaint(node.sup, ctx, sx, y - 0.40 * size, s2);
      if (node.sub) fmPaint(node.sub, ctx, sx, y + 0.14 * size, s2);
      return;
    }
    case 'big': {
      const gs = 1.55 * size;
      const baseY = y + 0.28 * size;
      ctx.save();
      ctx.font = 'normal ' + gs + 'px ' + FM_FONT;
      ctx.textAlign = 'left';
      ctx.textBaseline = 'alphabetic';
      const gw = ctx.measureText(node.op).width;
      ctx.fillText(node.op, x + (m.w - gw) / 2, baseY);
      ctx.restore();
      const s2 = Math.max(9, size * 0.66);
      if (node.sup) {
        fmPaint(node.sup, ctx, x + (m.w - node.sup.m.w) / 2,
          baseY - 0.70 * gs - 0.10 * size - node.sup.m.desc, s2);
      }
      if (node.sub) {
        fmPaint(node.sub, ctx, x + (m.w - node.sub.m.w) / 2,
          baseY + 0.25 * gs + 0.10 * size + node.sub.m.asc, s2);
      }
      return;
    }
    case 'delim': {
      const b = node.body.m;
      const sw = 0.22 * size, pad = 0.06 * size;
      const top = y - b.asc, bot = y + b.desc;
      if (node.l) fmBracket(ctx, node.l, x, top, bot, sw, size);
      if (node.r) fmBracket(ctx, node.r, x + m.w - sw, top, bot, sw, size);
      fmPaint(node.body, ctx, x + sw + pad, y, size);
      return;
    }
    default: return;
  }
}

/** 把公式渲染成画布；size 为逻辑字号，scale 为像素倍率（2 = 导出清晰） */
function fmRenderCanvas(src, size, scale) {
  size = size || FM_SIZE;
  scale = scale || 2;
  const ast = fmParse(src);
  const m = fmMeasure(ast, size);
  const padX = Math.round(size * 0.26), padY = Math.round(size * 0.16);
  const w = Math.max(1, Math.ceil(m.w + padX * 2));
  const h = Math.max(1, Math.ceil(m.asc + m.desc + padY * 2));
  const cv = document.createElement('canvas');
  cv.width = Math.max(1, Math.round(w * scale));
  cv.height = Math.max(1, Math.round(h * scale));
  const ctx = cv.getContext('2d');
  ctx.scale(scale, scale);
  ctx.fillStyle = '#ffffff';
  ctx.fillRect(0, 0, w, h);
  ctx.fillStyle = '#111111';
  ctx.strokeStyle = '#111111';
  ctx.textBaseline = 'alphabetic';
  fmPaint(ast, ctx, padX, padY + m.asc, size);
  return { canvas: cv, w: w, h: h, empty: !String(src == null ? '' : src).trim() };
}

// 测试用：直接拿公式的 PNG dataURL
window.fmRenderDataUrl = function (src, size) {
  return fmRenderCanvas(src, size || FM_SIZE, 2).canvas.toDataURL('image/png');
};

/* ---------- 公式窗口 ---------- */
const FM_PAL = {
  tpl: [
    { k: '分式', v: '\\frac{}{}' },
    { k: '根式', v: '\\sqrt{}' },
    { k: 'n 次根', v: '\\sqrt[3]{}' },
    { k: '上标', v: '^{}' },
    { k: '下标', v: '_{}' },
    { k: '角标', v: '_{}^{}' },
    { k: '求和', v: '\\sum_{i=1}^{n} ' },
    { k: '连乘', v: '\\prod_{i=1}^{n} ' },
    { k: '积分', v: '\\int_{a}^{b} ' },
    { k: '圆括号', v: '\\left( \\right)' },
    { k: '方括号', v: '\\left[ \\right]' },
    { k: '绝对值', v: '\\left| \\right|' },
    { k: '分段说明', v: '\\text{}' },
    { k: '约等', v: '\\approx ' },
    { k: '不等', v: '\\neq ' },
    { k: '小于等于', v: '\\leq ' },
    { k: '大于等于', v: '\\geq ' },
    { k: '无穷', v: '\\infty ' },
    { k: '正负', v: '\\pm ' },
    { k: '乘号', v: '\\times ' }
  ],
  sym: [
    { k: 'α', v: '\\alpha ' }, { k: 'β', v: '\\beta ' }, { k: 'γ', v: '\\gamma ' },
    { k: 'δ', v: '\\delta ' }, { k: 'ε', v: '\\varepsilon ' }, { k: 'θ', v: '\\theta ' },
    { k: 'λ', v: '\\lambda ' }, { k: 'μ', v: '\\mu ' }, { k: 'π', v: '\\pi ' },
    { k: 'ρ', v: '\\rho ' }, { k: 'σ', v: '\\sigma ' }, { k: 'φ', v: '\\varphi ' },
    { k: 'ω', v: '\\omega ' }, { k: 'Δ', v: '\\Delta ' }, { k: 'Σ', v: '\\Sigma ' },
    { k: 'Ω', v: '\\Omega ' }, { k: '±', v: '\\pm ' }, { k: '×', v: '\\times ' },
    { k: '÷', v: '\\div ' }, { k: '·', v: '\\cdot ' }, { k: '≤', v: '\\leq ' },
    { k: '≥', v: '\\geq ' }, { k: '≠', v: '\\neq ' }, { k: '≈', v: '\\approx ' },
    { k: '≡', v: '\\equiv ' }, { k: '∞', v: '\\infty ' }, { k: '∝', v: '\\propto ' },
    { k: '∈', v: '\\in ' }, { k: '∉', v: '\\notin ' }, { k: '⊂', v: '\\subset ' },
    { k: '∪', v: '\\cup ' }, { k: '∩', v: '\\cap ' }, { k: '∀', v: '\\forall ' },
    { k: '∃', v: '\\exists ' }, { k: '∂', v: '\\partial ' }, { k: '∇', v: '\\nabla ' },
    { k: '→', v: '\\rightarrow ' }, { k: '⇒', v: '\\Rightarrow ' }, { k: '↔', v: '\\leftrightarrow ' },
    { k: '∴', v: '\\therefore ' }, { k: '∵', v: '\\because ' }, { k: '∠', v: '\\angle ' },
    { k: '⊥', v: '\\perp ' }, { k: '∥', v: '\\parallel ' }, { k: '△', v: '\\triangle ' },
    { k: '°', v: '\\degree ' }, { k: '′', v: '\\prime ' }, { k: '···', v: '\\cdots ' }
  ],
  fn: FM_FUNCS.map(function (f) { return { k: f, v: '\\' + f + ' ' }; })
};

let FMW = null, FM_TARGET = null, FM_TAB = 'tpl', FM_TIMER = null;

function openFormula(sel) {
  const target = typeof sel === 'string' ? $(sel) : sel;
  if (!target) { toast('找不到公式要插入的位置'); return; }
  if (!FMW) buildFormula();
  FM_TARGET = target;
  if (document.activeElement !== target && target.setSelectionRange) {
    try { target.setSelectionRange(target.value.length, target.value.length); } catch (e) { }
  }
  FM_TAB = 'tpl';
  FMW.mask.classList.remove('hidden');
  renderFormulaPalette();
  const src = FMW.src;
  src.value = '';
  src.focus();
  formulaPreview();
}

function closeFormula() {
  if (!FMW) return;
  FMW.mask.classList.add('hidden');
  FM_TARGET = null;
}

function buildFormula() {
  const mask = document.createElement('div');
  mask.className = 'bd-mask hidden';
  mask.innerHTML = `
    <div class="bd-win fm-win" role="dialog" aria-label="公式">
      <div class="bd-head">
        <span class="bd-title">公式</span>
        <span class="bd-tip">点模板或符号插入，也可以在输入框直接写：\\frac{}{}、x^2、\\sqrt{}、\\alpha；Esc 关闭</span>
        <button type="button" class="bd-x" id="fm-x" title="关闭">×</button>
      </div>
      <div class="fm-body">
        <div class="fm-left">
          <div class="fm-tabs" id="fm-tabs">
            <button type="button" data-tab="tpl" class="on">模板</button>
            <button type="button" data-tab="sym">符号</button>
            <button type="button" data-tab="fn">函数</button>
          </div>
          <div class="fm-palette" id="fm-pal"></div>
        </div>
        <div class="fm-right">
          <textarea id="fm-src" class="fm-src" spellcheck="false" wrap="off"
            placeholder="例如：x=\\frac{-b\\pm\\sqrt{b^2-4ac}}{2a}"></textarea>
          <div class="fm-prev-box">
            <div class="fm-prev-label">预览</div>
            <div class="fm-prev-stage"><canvas id="fm-prev" class="fm-prev"></canvas></div>
          </div>
          <div class="fm-msg hint" id="fm-msg">插入后按图片保存，题干、参考答案、选项、考生作答和导出都按原样显示。</div>
        </div>
      </div>
      <div class="bd-foot">
        <button type="button" class="btn primary" id="fm-ok">插入</button>
        <button type="button" class="btn" id="fm-cancel">取消</button>
        <span class="bd-grow"></span>
        <span class="hint">常用写法：分式 \\frac{a}{b}，平方 x^{2}，根号 \\sqrt{3}，求和 \\sum_{i=1}^{n}</span>
      </div>
    </div>`;
  document.body.appendChild(mask);

  FMW = {
    mask: mask,
    src: mask.querySelector('#fm-src'),
    prev: mask.querySelector('#fm-prev'),
    msg: mask.querySelector('#fm-msg'),
    pal: mask.querySelector('#fm-pal')
  };

  mask.querySelector('#fm-x').onclick = closeFormula;
  mask.querySelector('#fm-cancel').onclick = closeFormula;
  mask.querySelector('#fm-ok').onclick = saveFormula;
  mask.querySelectorAll('#fm-tabs button').forEach(function (b) {
    b.onclick = function () {
      FM_TAB = b.dataset.tab;
      mask.querySelectorAll('#fm-tabs button').forEach(function (x) {
        x.classList.toggle('on', x === b);
      });
      renderFormulaPalette();
      FMW.src.focus();
    };
  });
  FMW.src.addEventListener('input', function () {
    if (FM_TIMER) clearTimeout(FM_TIMER);
    FM_TIMER = setTimeout(formulaPreview, 120);
  });
  mask.addEventListener('keydown', function (e) {
    if (e.key === 'Escape') { e.stopPropagation(); closeFormula(); }
    else if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') { e.preventDefault(); saveFormula(); }
  });
  mask.addEventListener('mousedown', function (e) {
    if (e.target === mask) closeFormula();
  });
}

function renderFormulaPalette() {
  if (!FMW) return;
  const list = FM_PAL[FM_TAB] || [];
  const isSym = FM_TAB !== 'fn';
  FMW.pal.innerHTML = list.map(function (it, i) {
    const cls = 'fm-chip' + (FM_TAB === 'sym' ? ' sym' : '');
    const title = it.v.replace(/"/g, '&quot;');
    return `<button type="button" class="${cls}" data-i="${i}" title="${title}">${esc(it.k)}</button>`;
  }).join('');
  FMW.pal.querySelectorAll('.fm-chip').forEach(function (b) {
    b.onclick = function () {
      const it = list[Number(b.dataset.i)];
      if (it) formulaInsert(it.v);
    };
  });
  if (!list.length) FMW.pal.innerHTML = '<span class="hint">没有可用的条目</span>';
}

function formulaInsert(v) {
  const ta = FMW.src;
  const s = ta.selectionStart == null ? ta.value.length : ta.selectionStart;
  const e = ta.selectionEnd == null ? s : ta.selectionEnd;
  ta.value = ta.value.slice(0, s) + v + ta.value.slice(e);
  let caret = s + v.length;
  const i1 = v.indexOf('{}');
  if (i1 >= 0) caret = s + i1 + 1;
  ta.selectionStart = ta.selectionEnd = caret;
  ta.focus();
  formulaPreview();
}

function formulaPreview() {
  if (!FMW) return;
  const src = FMW.src.value;
  const cv = FMW.prev;
  if (!src.trim()) {
    cv.width = 2; cv.height = 2;
    const c0 = cv.getContext('2d');
    c0.fillStyle = '#fff'; c0.fillRect(0, 0, 2, 2);
    FMW.msg.textContent = '还没有输入公式。点左侧模板或直接键入，例如 \\frac{1}{2}。';
    FMW.msg.className = 'fm-msg hint';
    return;
  }
  let r;
  try { r = fmRenderCanvas(src, FM_SIZE, 2); }
  catch (err) {
    FMW.msg.textContent = '公式写法有误：' + err.message;
    FMW.msg.className = 'fm-msg bad';
    return;
  }
  cv.width = r.canvas.width;
  cv.height = r.canvas.height;
  cv.getContext('2d').drawImage(r.canvas, 0, 0);
  const px = Math.round(r.w), py = Math.round(r.h);
  if (r.w > 3600) {
    FMW.msg.textContent = '公式太宽（' + px + ' 像素），建议拆成两行或缩短。';
    FMW.msg.className = 'fm-msg warn';
  } else {
    FMW.msg.textContent = '预览尺寸 ' + px + '×' + py + ' 像素；插入后按图片保存，导出与打印都按原样显示。';
    FMW.msg.className = 'fm-msg hint';
  }
}

async function saveFormula() {
  if (!FMW) return;
  const src = FMW.src.value.trim();
  if (!src) { toast('请先输入公式'); return; }
  const btn = FMW.mask.querySelector('#fm-ok');
  btn.disabled = true;
  toast('公式图片上传中…');
  try {
    const r = fmRenderCanvas(src, FM_SIZE, 2);
    if (r.w > 6000) throw new Error('公式太宽，请拆行');
    // 2 倍超采样后缩回 1 倍：网页显示按原尺寸（与画板一致），文字更锐利
    const out = document.createElement('canvas');
    out.width = r.w;
    out.height = r.h;
    const octx = out.getContext('2d');
    octx.fillStyle = '#ffffff';
    octx.fillRect(0, 0, r.w, r.h);
    octx.imageSmoothingEnabled = true;
    octx.imageSmoothingQuality = 'high';
    octx.drawImage(r.canvas, 0, 0, r.w, r.h);
    const base64 = out.toDataURL('image/png');
    const d = await api('/api/media/upload', { name: '公式.png', ext: 'png', base64: base64 });
    insertAtCursor(FM_TARGET, `[[img:${d.id}]]`);
    closeFormula();
    toast('公式已插入');
  } catch (err) {
    toast('公式插入失败：' + err.message, 3500);
  } finally {
    btn.disabled = false;
  }
}

/* ---------- 题库：目录树 + 题目列表 ---------- */
let Q_TYPE = '';
let Q_FOLDER = -2;        // -2=全部，-1=根目录，>0=指定文件夹
let Q_SORT = 'default';
let Q_KEYWORD = '';
let Q_TRASH = false;
let Q_SELECTED = new Set();
let Q_MAP = {};
let FOLDERS = [];

function folderPathOf(id, list = FOLDERS) {
  const parts = [];
  let cur = Number(id), guard = 0;
  while (cur > 0 && guard++ < 30) {
    const f = list.find(x => x.id === cur);
    if (!f) break;
    parts.unshift(f.name);
    cur = f.parentId ? Number(f.parentId) : 0;
  }
  return parts.join(' / ') || '根目录';
}

async function loadFolders() {
  try {
    const d = await api('/api/folder/list', undefined, 'GET');
    FOLDERS = d.list || [];
    FOLDER_TOTAL = d.total || 0;
    FOLDER_ROOT_COUNT = d.rootCount || 0;
  } catch (e) { FOLDERS = []; }
  renderFolderTree();
}
let FOLDER_TOTAL = 0, FOLDER_ROOT_COUNT = 0;

let FOLDER_OPEN = {};

function renderFolderTree() {
  const childrenOf = pid => FOLDERS.filter(f => (f.parentId ? Number(f.parentId) : 0) === pid);
  const node = (f, depth) => {
    const kids = childrenOf(f.id);
    const open = FOLDER_OPEN[f.id] !== false;
    const row = `<div class="tree-row ${String(Q_FOLDER) === String(f.id) ? 'active' : ''}" style="padding-left:${10 + depth * 16}px" onclick="pickFolder(${f.id})">
        <span class="tree-caret" onclick="event.stopPropagation();toggleFolder(${f.id})">${kids.length ? (open ? '▾' : '▸') : '·'}</span>
        <span class="tree-name" title="${esc(folderPathOf(f.id))}">${esc(f.name)}</span>
        <span class="tree-count">${f.count || 0}</span>
        <span class="tree-acts">
          <button onclick="event.stopPropagation();renameFolder(${f.id})">改名</button>
          <button class="danger" onclick="event.stopPropagation();deleteFolder(${f.id})">删除</button>
        </span></div>`;
    return row + (open ? kids.map(k => node(k, depth + 1)).join('') : '');
  };
  const top = `<div class="tree-row ${String(Q_FOLDER) === '-2' ? 'active' : ''}" style="padding-left:10px" onclick="pickFolder(-2)">
      <span class="tree-caret">≡</span><span class="tree-name">全部题目</span><span class="tree-count">${FOLDER_TOTAL}</span></div>
    <div class="tree-row ${String(Q_FOLDER) === '-1' ? 'active' : ''}" style="padding-left:10px" onclick="pickFolder(-1)">
      <span class="tree-caret">·</span><span class="tree-name">根目录（未分类）</span><span class="tree-count">${FOLDER_ROOT_COUNT}</span></div>`;
  $('#folder-tree').innerHTML = top + childrenOf(0).map(f => node(f, 0)).join('');
}

function toggleFolder(id) {
  FOLDER_OPEN[id] = FOLDER_OPEN[id] === false;
  renderFolderTree();
}

function sortFolders(list) {
  const out = [];
  const walk = pid => {
    list.filter(f => (f.parentId ? Number(f.parentId) : 0) === pid)
      .forEach(f => { out.push(f); walk(f.id); });
  };
  walk(0);
  return out;
}

function pickFolder(v) { Q_FOLDER = v; Q_SELECTED.clear(); renderFolderTree(); loadQuestions(); }
let Q_FOLDER_BACK = -2;
/** 回收站只有一个：进入时看全部已删除题目和文件夹，返回时回到原来的目录 */
function toggleQTrash() {
  if (!Q_TRASH) { Q_FOLDER_BACK = Q_FOLDER; Q_FOLDER = -2; }
  else { Q_FOLDER = Q_FOLDER_BACK; }
  Q_TRASH = !Q_TRASH; Q_SELECTED.clear(); loadQuestions();
}

/** 正常题库 / 回收站两套工具栏：恢复、彻底删除只在回收站出现 */
function syncQuestionToolbar() {
  const trash = Q_TRASH;
  const normal = $('#bulk-q-normal'), restore = $('#bulk-q-trash');
  if (normal) normal.classList.toggle('hidden', trash);
  if (restore) restore.classList.toggle('hidden', !trash);
  const box = $('#trash-folders');
  if (box) box.classList.toggle('hidden', !trash);
  const panel = $('#q-folder-panel');
  if (panel) panel.classList.toggle('hidden', trash);
  const layout = $('#page-questions .stu-layout');
  if (layout) layout.classList.toggle('trash-mode', trash);
  const chip = $('#chip-q-trash');
  if (chip) {
    chip.textContent = trash ? '返回题库' : '回收站';
    chip.classList.toggle('active', trash);
  }
  ['#btn-import-q', '#btn-template', '#btn-new-q'].forEach(sel => {
    const el = $(sel); if (el) el.classList.toggle('hidden', trash);
  });
  syncQuestionActionState();
}

let Q_TOTAL = 0;

const QTYPE_ORDER = ['single', 'multi', 'fill', 'judge', 'term', 'short', 'essay', 'solution', 'calc'];

/** 题库列表只展示题干开头，图片占位压缩成 [图片] */
function stemPreview(text, max = 70) {
  const plain = String(text == null ? '' : text)
    .replace(/\[\[img:\d+\]\]/g, ' [图片] ')
    .replace(/<[^>]*>/g, ' ')
    .replace(/\s+/g, ' ')
    .trim();
  if (!plain) return '（无题干文字）';
  return plain.length > max ? plain.slice(0, max) + '…' : plain;
}

function qTypeRank(q) {
  const i = QTYPE_ORDER.indexOf(q.QType);
  return i < 0 ? QTYPE_ORDER.length : i;
}

function sortQuestions(list) {
  const out = (list || []).slice();
  const use = q => Number(q.UseCount || 0);
  if (Q_SORT === 'type_asc' || Q_SORT === 'type_desc') {
    const dir = Q_SORT === 'type_desc' ? -1 : 1;
    out.sort((a, b) => dir * (qTypeRank(a) - qTypeRank(b)) || use(b) - use(a) || b.Id - a.Id);
  } else if (Q_SORT === 'use_desc' || Q_SORT === 'use_asc') {
    const dir = Q_SORT === 'use_desc' ? -1 : 1;
    out.sort((a, b) => dir * (use(a) - use(b)) || qTypeRank(a) - qTypeRank(b) || b.Id - a.Id);
  }
  return out;
}

function setQuestionSort(v) { Q_SORT = v; loadQuestions(); }

function doQuestionSearch() {
  Q_KEYWORD = ($('#q-keyword')?.value || '').trim();
  Q_SELECTED.clear();
  loadQuestions();
}

async function loadQuestions(type = Q_TYPE) {
  Q_TYPE = type;
  syncQuestionToolbar();
  const qs = [`folderId=${Q_FOLDER}`, `deleted=${Q_TRASH ? 1 : 0}`];
  if (Q_TYPE) qs.push('type=' + encodeURIComponent(Q_TYPE));
  if (Q_KEYWORD) qs.push('keyword=' + encodeURIComponent(Q_KEYWORD));
  const d = await api('/api/q/list?' + qs.join('&'), undefined, 'GET');
  Q_TOTAL = d.total || 0;
  $('#q-title').textContent = Q_TRASH ? '回收站'
    : (Q_FOLDER === -2 ? '全部题目' : (Q_FOLDER === -1 ? '根目录题目' : folderPathOf(Q_FOLDER)));
  $('#q-count').textContent = `共 ${Q_TOTAL} 题`;
  if (Q_TRASH) loadTrashFolders();
  $('#q-selected').textContent = '未选择题目';
  Q_SELECTED.clear();
  const allChk = $('#q-all'); if (allChk) allChk.checked = false;

  Q_MAP = {};
  const rows = sortQuestions(d.list || []).map(q => {
    Q_MAP[q.Id] = q;
    const ops = q.Status === 'deleted'
      ? `<button class="btn mini" onclick="restoreQuestions([${q.Id}])">恢复</button>
         <button class="btn mini danger" onclick="purgeQuestions([${q.Id}])">彻底删除</button>`
      : `<button class="btn mini" onclick="editQuestion(${q.Id})">编辑</button>
         <button class="btn mini danger" onclick="deleteQuestions([${q.Id}])">删除</button>`;
    const preview = stemPreview(q.Stem);
    return `<tr>
      <td><input type="checkbox" class="q-chk" data-id="${q.Id}"></td>
      <td>${q.Id}</td>
      <td><span class="tag">${esc(q.DisplayName || QTYPE_NAMES[q.QType] || q.QType)}</span></td>
      <td>${esc(q.FolderName || '未分类')}</td>
      <td class="wrap q-stem-cell" title="${esc(stemPreview(q.Stem, 200))}">${esc(preview)}</td>
      <td>${q.UseCount || 0}</td>
      <td style="width:150px">${ops}</td></tr>`;
  }).join('');

  $('#q-list').innerHTML = rows
    ? `<table><thead><tr><th style="width:34px"></th><th>编号</th><th>题型</th><th>文件夹</th><th>题干摘要</th><th>使用次数</th><th style="width:150px"></th></tr></thead><tbody>${rows}</tbody></table>`
    : (Q_TRASH ? '<div class="empty">回收站里没有题目</div>' : '<div class="empty">暂无题目</div>');

  $('#q-list').querySelectorAll('.q-chk').forEach(chk => {
    chk.onchange = () => {
      const id = Number(chk.dataset.id);
      if (chk.checked) Q_SELECTED.add(id); else Q_SELECTED.delete(id);
      $('#q-selected').textContent = Q_SELECTED.size ? `已选 ${Q_SELECTED.size} 题` : '未选择题目';
      syncQuestionActionState();
    };
  });
  syncQuestionActionState();
}

async function refreshQuestionPage() {
  await loadFolders();
  await loadQuestions();
}

function answerText(q) {
  const a = q.answer || {};
  if (a.keys) return a.keys.join('、');
  if (a.blanks) return a.blanks.map(b => Array.isArray(b) ? b.join('###') : b).join('；');
  if (a.reference) return a.reference;
  return '';
}

function selectedQIds(fallback) {
  const ids = Array.from(Q_SELECTED);
  if (ids.length) return ids;
  if (!fallback) return [];
  // 行内按钮传的是 [id]，批量传的是 [id1,id2]，统一摊平成 id 数组
  return (Array.isArray(fallback) ? fallback : [fallback]).map(Number).filter(Boolean);
}

async function deleteQuestions(one) {
  const ids = selectedQIds(one);
  if (!ids.length) { toast('请先勾选题目'); return; }
  if (!confirm(`将 ${ids.length} 道题移入回收站？`)) return;
  await api('/api/q/delete', { ids });
  toast('已移入回收站'); Q_SELECTED.clear(); await refreshQuestionPage();
}

async function restoreQuestions(one) {
  const ids = selectedQIds(one);
  if (!ids.length) { toast('请先勾选题目'); return; }
  await api('/api/q/restore', { ids });
  toast('已恢复'); Q_SELECTED.clear(); await refreshQuestionPage();
}

async function purgeQuestions(one) {
  const ids = selectedQIds(one);
  if (!ids.length) { toast('请先勾选题目'); return; }
  if (!confirm(`彻底删除 ${ids.length} 道题？删除后无法恢复。`)) return;
  try {
    await api('/api/q/purge', { ids });
    toast('已彻底删除'); Q_SELECTED.clear(); await refreshQuestionPage();
  } catch (e) { toast(e.message, 4000); }
}

function folderOptionsHtml(selected) {
  const list = sortFolders(FOLDERS);
  return `<option value="0"${selected ? '' : ' selected'}>根目录</option>` +
    list.map(f => `<option value="${f.id}"${Number(selected) === f.id ? ' selected' : ''}>${esc(folderPathOf(f.id))}</option>`).join('');
}

let MOVETARGET = 0;

function moveQuestions() {
  const ids = selectedQIds();
  if (!ids.length) { toast('请先勾选题目'); return; }
  MOVETARGET = Q_FOLDER > 0 ? Q_FOLDER : 0;
  showModal('移动题目', `<div class="hint">共 ${ids.length} 道题，选择目标文件夹。</div>
    <div class="move-tree" id="move-tree"></div>
    <div class="btn-row"><button class="btn primary" onclick="doMoveQuestions()">确定移动</button></div>`);
  renderMoveTree();
}

function renderMoveTree() {
  const childrenOf = pid => FOLDERS.filter(f => (f.parentId ? Number(f.parentId) : 0) === pid);
  const node = (f, depth) => {
    const kids = childrenOf(f.id);
    const open = FOLDER_OPEN[f.id] !== false;
    const row = `<div class="tree-row ${MOVETARGET === f.id ? 'active' : ''}" style="padding-left:${10 + depth * 16}px" onclick="pickMoveTarget(${f.id})">
        <span class="tree-caret" onclick="event.stopPropagation();toggleFolder(${f.id});renderMoveTree()">${kids.length ? (open ? '▾' : '▸') : '·'}</span>
        <span class="tree-name">${esc(f.name)}</span><span class="tree-count">${f.count || 0} 题</span></div>`;
    return row + (open ? kids.map(k => node(k, depth + 1)).join('') : '');
  };
  const root = `<div class="tree-row ${MOVETARGET === 0 ? 'active' : ''}" style="padding-left:10px" onclick="pickMoveTarget(0)">
      <span class="tree-caret">·</span><span class="tree-name">根目录（不放入任何文件夹）</span></div>`;
  const el = $('#move-tree');
  if (el) el.innerHTML = root + childrenOf(0).map(f => node(f, 0)).join('');
}

function pickMoveTarget(id) { MOVETARGET = id; renderMoveTree(); }

async function doMoveQuestions() {
  const ids = Array.from(Q_SELECTED);
  await api('/api/q/move', { ids, folderId: MOVETARGET });
  closeModal(); toast('已移动'); Q_SELECTED.clear(); await refreshQuestionPage();
}

/* ---------- 文件夹操作 ---------- */
function newFolderForm(parentId) {
  const pid = parentId || (Q_FOLDER > 0 ? Q_FOLDER : 0);
  showModal('新建文件夹', `<div class="field"><label>文件夹名称</label><input id="fld-name" placeholder="如 第一章 选择题"></div>
    <div class="field" style="margin-top:12px"><label>上级文件夹</label>
      <select id="fld-parent">${folderOptionsHtml(pid)}</select></div>
    <div class="btn-row"><button class="btn primary" onclick="saveFolder()">创建</button></div>`);
}
async function saveFolder() {
  const name = $('#fld-name').value.trim();
  if (!name) { toast('文件夹名称不能为空'); return; }
  try {
    await api('/api/folder/create', { name, parentId: Number($('#fld-parent').value || 0) });
    closeModal(); toast('文件夹已创建'); await refreshQuestionPage();
  } catch (e) { toast(e.message); }
}
function renameFolder(id) {
  const f = FOLDERS.find(x => x.id === id);
  showModal('重命名文件夹', `<div class="field"><label>新名称</label><input id="fld-name" value="${esc(f ? f.name : '')}"></div>
    <div class="btn-row"><button class="btn primary" onclick="saveRenameFolder(${id})">保存</button></div>`);
}
async function saveRenameFolder(id) {
  const name = $('#fld-name').value.trim();
  if (!name) { toast('名称不能为空'); return; }
  try {
    await api('/api/folder/rename', { id, name });
    closeModal(); toast('目录已重命名');
    await refreshQuestionPage();   // 目录名、面包屑、列表里的文件夹列同步刷新
  }
  catch (e) { toast(e.message); }
}
async function deleteFolder(id) {
  if (!confirm('把该文件夹移入回收站？文件夹需为空。')) return;
  try {
    await api('/api/folder/delete', { id });
    if (String(Q_FOLDER) === String(id)) Q_FOLDER = -2;
    toast('文件夹已移入回收站'); await refreshQuestionPage();
  } catch (e) { toast(e.message); }
}

/* ---------- 回收站：文件夹 ---------- */
async function loadTrashFolders() {
  const box = $('#trash-folder-list');
  if (!box) return;
  try {
    const d = await api('/api/folder/list?deleted=1', undefined, 'GET');
    const list = d.list || [];
    $('#q-count').textContent = `共 ${Q_TOTAL} 题 · ${list.length} 个文件夹`;
    if (!list.length) { box.innerHTML = '<div class="hint">回收站里没有文件夹</div>'; return; }
    box.innerHTML = list.map(f => {
      const path = String(f.path || f.name || '').split('/').filter(Boolean).join(' / ');
      return `<div class="trash-folder-row">
        <span class="path">📁 ${esc(path)}</span>
        <span class="hint">${esc(f.deletedAt || '')}</span>
        <button class="btn mini" onclick="restoreFolder(${f.id})">恢复</button>
        <button class="btn mini danger" onclick="purgeFolder(${f.id})">彻底删除</button>
      </div>`;
    }).join('');
  } catch (e) {
    box.innerHTML = `<div class="hint">文件夹回收站读取失败：${esc(e.message)}</div>`;
  }
}

async function restoreFolder(id) {
  try {
    await api('/api/folder/restore', { id });
    toast('文件夹已恢复');
    await refreshQuestionPage();
  } catch (e) { toast(e.message, 3500); }
}

async function purgeFolder(id) {
  if (!confirm('彻底删除该文件夹？不可恢复，需先清空子文件夹和题目。')) return;
  try {
    await api('/api/folder/purge', { id });
    toast('文件夹已彻底删除');
    await refreshQuestionPage();
  } catch (e) { toast(e.message, 4000); }
}

/* ---------- 题目编辑 ---------- */
function editQuestion(id) {
  const q = Q_MAP[id];
  if (!q) return;
  openQuestionForm(q);
}


/* ---------- 班级与考生名册 ---------- */
let CLASS_DATA = { active: [], archived: [], deleted: [], unassignedActive: 0, unassignedDeleted: 0 };
let CUR_CLASS = 'all';
let STU_TRASH = false;
let STU_SELECTED = new Set();
let STU_KEYWORD = '';
let IMPORT_CLASS_ID = 0;

function classIdOf(v) { return v === 'all' ? -2 : (v === 'unassigned' ? -1 : Number(v)); }
function classNameOf(id) {
  if (!id) return '未分班';
  const all = [...CLASS_DATA.active, ...CLASS_DATA.archived, ...CLASS_DATA.deleted];
  const c = all.find(x => x.Id === id);
  return c ? c.Name : '未分班';
}

async function loadClassPanel() {
  const d = await api('/api/class/list', undefined, 'GET');
  CLASS_DATA = {
    active: d.active || [], archived: d.archived || [], deleted: d.deleted || [],
    unassignedActive: d.unassignedActive || 0, unassignedDeleted: d.unassignedDeleted || 0
  };
  renderClassPanel();
}

function renderClassPanel() {
  const totalActive = CLASS_DATA.active.reduce((n, c) => n + (c.ActiveCount || 0), 0) + CLASS_DATA.unassignedActive;
  const item = (cls, kind) => {
    const badge = kind === 'archived' ? '<span class="badge warn">已停用</span>'
      : kind === 'deleted' ? '<span class="badge danger">已删除</span>' : '';
    const acts = kind === 'active'
      ? `<button class="mini-link" onclick="event.stopPropagation();renameClass(${cls.Id})">改名</button>
         <button class="mini-link" onclick="event.stopPropagation();archiveClass(${cls.Id})">停用</button>
         <button class="mini-link danger" onclick="event.stopPropagation();deleteClass(${cls.Id})">删除</button>`
      : kind === 'archived'
        ? `<button class="mini-link" onclick="event.stopPropagation();restoreClass(${cls.Id})">恢复</button>
           <button class="mini-link danger" onclick="event.stopPropagation();deleteClass(${cls.Id})">删除</button>`
        : `<button class="mini-link" onclick="event.stopPropagation();restoreClass(${cls.Id})">恢复</button>
           <button class="mini-link danger" onclick="event.stopPropagation();purgeClass(${cls.Id})">彻底清空</button>`;
    return `<div class="class-item ${String(CUR_CLASS) === String(cls.Id) ? 'active' : ''}" onclick="pickClass('${cls.Id}')">
      <div class="ci-top"><span class="ci-name">${esc(cls.Name)}</span>${badge}<span class="ci-num">${cls.ActiveCount || 0} 人</span></div>
      <div class="ci-acts">${acts}</div></div>`;
  };
  $('#class-list').innerHTML =
    `<div class="class-item ${CUR_CLASS === 'all' ? 'active' : ''}" onclick="pickClass('all')">
       <div class="ci-top"><span class="ci-name">全部考生</span><span class="ci-num">${totalActive} 人</span></div></div>
     <div class="class-item ${CUR_CLASS === 'unassigned' ? 'active' : ''}" onclick="pickClass('unassigned')">
       <div class="ci-top"><span class="ci-name">未分班</span><span class="ci-num">${CLASS_DATA.unassignedActive} 人</span></div></div>`
    + CLASS_DATA.active.map(c => item(c, 'active')).join('')
    + CLASS_DATA.archived.map(c => item(c, 'archived')).join('')
    + CLASS_DATA.deleted.map(c => item(c, 'deleted')).join('');
}

function pickClass(v) { CUR_CLASS = v; STU_SELECTED.clear(); renderClassPanel(); loadStudents(); }

function doStudentSearch() {
  STU_KEYWORD = ($('#stu-keyword')?.value || '').trim();
  STU_SELECTED.clear();
  loadStudents();
}

/** 在册 / 回收站两套工具栏：恢复、彻底删除只在回收站出现 */
function syncStudentToolbar() {
  const trash = STU_TRASH;
  const restore = $('#bulk-stu-trash');
  if (restore) restore.classList.toggle('hidden', !trash);
  ['#btn-new-stu', '#btn-import-stu', '#btn-del-sel', '#btn-stu-template', '#btn-transfer'].forEach(sel => {
    const el = $(sel); if (el) el.classList.toggle('hidden', trash);
  });
  const toggle = $('#btn-stu-trash');
  if (toggle) toggle.textContent = trash ? '返回在册' : '回收站';
  syncStudentActionState();
}

async function loadStudents() {
  syncStudentToolbar();
  const d = await api(`/api/student/list?classId=${classIdOf(CUR_CLASS)}&deleted=${STU_TRASH ? 1 : 0}&keyword=${encodeURIComponent(STU_KEYWORD)}`, undefined, 'GET');
  const title = CUR_CLASS === 'all' ? '全部考生' : (CUR_CLASS === 'unassigned' ? '未分班考生' : classNameOf(Number(CUR_CLASS)));
  $('#stu-title').textContent = title + (STU_TRASH ? '（回收站）' : '');
  $('#stu-count').textContent = `共 ${d.total} 人`;
  $('#stu-selected').textContent = '未选择考生';

  const rows = (d.list || []).map(s => `<tr>
    <td><input type="checkbox" class="stu-chk" data-id="${s.Id}"></td>
    <td>${esc(s.Code)}</td><td>${esc(s.Name)}</td><td>${esc(s.Major || '—')}</td>
    <td>${esc(s.SysClass || s.ClassName || '未分班')}</td>
    <td>${esc(s.Pwd)}</td>
    <td>${s.Status === 'deleted' ? '<span class="badge danger">已删除</span>' : '<span class="badge ok">在册</span>'}</td>
    <td>${s.Status === 'deleted'
      ? `<button class="btn mini" onclick="restoreStudent([${s.Id}])">恢复</button>
         <button class="btn mini danger" onclick="purgeStudent([${s.Id}])">彻底删除</button>`
      : `<button class="btn mini" onclick="editStudent(${s.Id})">编辑</button>
         <button class="btn mini danger" onclick="delStudent([${s.Id}])">删除</button>`}</td></tr>`).join('');

  $('#stu-list').innerHTML = rows
    ? `<table><thead><tr><th style="width:34px"></th><th>学号</th><th>姓名</th><th>专业</th><th>班级</th><th>密码</th><th>状态</th><th style="width:150px"></th></tr></thead><tbody>${rows}</tbody></table>`
    : (STU_TRASH ? '<div class="empty">回收站里没有考生</div>'
      : (STU_KEYWORD ? '<div class="empty">没有匹配的考生</div>' : '<div class="empty">暂无考生</div>'));

  STU_SELECTED.clear();
  $('#stu-all').checked = false;
  $('#stu-list').querySelectorAll('.stu-chk').forEach(chk => {
    chk.onchange = () => {
      const id = Number(chk.dataset.id);
      if (chk.checked) STU_SELECTED.add(id); else STU_SELECTED.delete(id);
      $('#stu-selected').textContent = STU_SELECTED.size ? `已选 ${STU_SELECTED.size} 人` : '未选择考生';
      syncStudentActionState();
    };
  });
  syncStudentActionState();
}

async function refreshStudentPage() {
  await loadClassPanel();
  await loadStudents();
}

/* ---------- 班级操作 ---------- */
function newClassForm() {
  showModal('新建班级', `<div class="field"><label>班级名称</label><input id="cls-name" placeholder="如 高一(2)班"></div>
    <div class="field" style="margin-top:12px"><label>备注（选填）</label><input id="cls-note" placeholder="如 2026 级计算机专业"></div>
    <div style="text-align:right;margin-top:16px"><button class="btn" onclick="closeModal()">取消</button>
    <button class="btn primary" onclick="saveNewClass()">创建</button></div>`);
}
async function saveNewClass() {
  const name = ($('#cls-name').value || '').trim();
  if (!name) { toast('班级名称不能为空'); return; }
  try {
    await api('/api/class/create', { name, note: $('#cls-note').value.trim() });
    closeModal(); toast('班级已创建'); await refreshStudentPage();
  } catch (e) { toast(e.message, 3000); }
}
function renameClass(id) {
  const c = [...CLASS_DATA.active, ...CLASS_DATA.archived].find(x => x.Id === id);
  showModal('修改班级', `<div class="field"><label>班级名称</label><input id="cls-name" value="${esc(c ? c.Name : '')}"></div>
    <div class="field" style="margin-top:12px"><label>备注</label><input id="cls-note" value="${esc(c && c.Note ? c.Note : '')}"></div>
    <div style="text-align:right;margin-top:16px"><button class="btn" onclick="closeModal()">取消</button>
    <button class="btn primary" onclick="saveRename(${id})">保存</button></div>`);
}
async function saveRename(id) {
  try {
    await api('/api/class/update', { id, name: $('#cls-name').value.trim(), note: $('#cls-note').value.trim() });
    closeModal(); toast('已保存'); await refreshStudentPage();
  } catch (e) { toast(e.message, 3000); }
}
async function archiveClass(id) {
  if (!confirm('停用该班级？可在停用区恢复。')) return;
  try { await api('/api/class/archive', { id }); toast('已停用'); await refreshStudentPage(); }
  catch (e) { toast(e.message, 3000); }
}
async function restoreClass(id) {
  try { await api('/api/class/restore', { id }); toast('已恢复'); await refreshStudentPage(); }
  catch (e) { toast(e.message, 3000); }
}
async function deleteClass(id) {
  if (!confirm('删除该班级？班内考生一并进回收站，可恢复。')) return;
  try { await api('/api/class/delete', { id }); toast('已删除，可在回收站恢复'); await refreshStudentPage(); }
  catch (e) { toast(e.message, 3000); }
}
async function purgeClass(id) {
  if (!confirm('彻底清空该班级？班级、考生和成绩将删除，不可恢复。')) return;
  if (!confirm('再次确认：彻底清空「' + classNameOf(id) + '」？')) return;
  try { await api('/api/class/purge', { id }); toast('已彻底清空'); await refreshStudentPage(); }
  catch (e) { toast(e.message, 3000); }
}

/* ---------- 考生操作 ---------- */
async function delStudent(ids) {
  if (!confirm(`确定把选中的 ${ids.length} 名考生移入回收站？(可恢复)`)) return;
  try {
    const d = await api('/api/student/delete', { ids });
    toast('已删除 ' + d.deleted + ' 人' + (d.blocked ? `，${d.blocked} 人因正在进行考试被跳过` : ''));
    await refreshStudentPage();
  } catch (e) { toast(e.message, 3000); }
}
async function restoreStudent(ids) {
  try { const d = await api('/api/student/restore', { ids }); toast('已恢复 ' + d.restored + ' 人'); await refreshStudentPage(); }
  catch (e) { toast(e.message, 3000); }
}
async function purgeStudent(ids) {
  if (!confirm(`彻底删除选中的 ${ids.length} 名考生？成绩将一并删除，不可恢复。`)) return;
  if (!confirm('再次确认彻底删除？')) return;
  try { await api('/api/student/purge', { ids }); toast('已彻底删除'); await refreshStudentPage(); }
  catch (e) { toast(e.message, 3000); }
}

function classOptions(selected) {
  const list = CLASS_DATA.active.concat(CLASS_DATA.archived);
  return `<option value="0"${!selected ? ' selected' : ''}>未分班</option>` +
    list.map(c => `<option value="${c.Id}"${selected === c.Id ? ' selected' : ''}>${esc(c.Name)}${c.Status === 'archived' ? '（已停用）' : ''}</option>`).join('');
}

function newStudentForm() {
  const defaultClass = CUR_CLASS !== 'all' && CUR_CLASS !== 'unassigned' ? Number(CUR_CLASS) : 0;
  showModal('添加考生', `
    <div class="form-grid" style="grid-template-columns:1fr 1fr">
      <div class="field"><label>学号</label><input id="ns-code" placeholder="必填"></div>
      <div class="field"><label>姓名</label><input id="ns-name" placeholder="必填"></div>
      <div class="field"><label>专业</label><input id="ns-major" placeholder="选填"></div>
      <div class="field"><label>班级</label><select id="ns-class">${classOptions(defaultClass)}</select></div>
      <div class="field" style="grid-column:1/-1"><label>登录密码</label><input id="ns-pwd" placeholder="留空则使用学号作为密码"></div>
    </div>
    <div style="text-align:right;margin-top:16px"><button class="btn" onclick="closeModal()">取消</button>
    <button class="btn primary" onclick="createStudent()">添加</button></div>`);
  setTimeout(() => { const el = $('#ns-code'); if (el) el.focus(); }, 50);
}

async function createStudent() {
  const code = ($('#ns-code').value || '').trim();
  const name = ($('#ns-name').value || '').trim();
  if (!code) { toast('学号不能为空'); return; }
  if (!name) { toast('姓名不能为空'); return; }
  try {
    await api('/api/student/create', {
      code, name,
      major: ($('#ns-major').value || '').trim(),
      classId: Number($('#ns-class').value),
      pwd: ($('#ns-pwd').value || '').trim()
    });
    closeModal(); toast('已添加考生');
    await refreshStudentPage();
  } catch (e) { toast(e.message, 3000); }
}

async function editStudent(id) {
  const d = await api(`/api/student/list?classId=${classIdOf(CUR_CLASS)}&deleted=${STU_TRASH ? 1 : 0}`, undefined, 'GET');
  const s = (d.list || []).find(x => x.Id === id);
  if (!s) { toast('未找到该考生'); return; }
  showModal('修改考生信息', `
    <div class="form-grid" style="grid-template-columns:1fr 1fr">
      <div class="field"><label>学号</label><input id="st-code" value="${esc(s.Code)}"></div>
      <div class="field"><label>姓名</label><input id="st-name" value="${esc(s.Name)}"></div>
      <div class="field"><label>专业</label><input id="st-major" value="${esc(s.Major || '')}"></div>
      <div class="field"><label>班级</label><select id="st-class">${classOptions(s.ClassId)}</select></div>
      <div class="field" style="grid-column:1/-1"><label>登录密码</label><input id="st-pwd" value="${esc(s.Pwd)}"></div>
    </div>
    <div style="text-align:right;margin-top:16px"><button class="btn" onclick="closeModal()">取消</button>
    <button class="btn primary" onclick="saveStudent(${id})">保存</button></div>`);
}
async function saveStudent(id) {
  try {
    await api('/api/student/update', {
      id, code: $('#st-code').value.trim(), name: $('#st-name').value.trim(),
      major: $('#st-major').value.trim(),
      classId: Number($('#st-class').value), pwd: $('#st-pwd').value.trim()
    });
    closeModal(); toast('已保存'); await refreshStudentPage();
  } catch (e) { toast(e.message, 3000); }
}

function transferForm() {
  if (!STU_SELECTED.size) { toast('请先勾选要转移的考生'); return; }
  showModal('转移到班级', `<div class="field"><label>目标班级（已选 ${STU_SELECTED.size} 人）</label>
    <select id="tr-class">${classOptions(0)}</select></div>
    <div style="text-align:right;margin-top:16px"><button class="btn" onclick="closeModal()">取消</button>
    <button class="btn primary" onclick="doTransfer()">确定转移</button></div>`);
}
async function doTransfer() {
  try {
    const d = await api('/api/student/transfer', { ids: [...STU_SELECTED], classId: Number($('#tr-class').value) });
    closeModal(); toast('已转移 ' + d.moved + ' 人'); await refreshStudentPage();
  } catch (e) { toast(e.message, 3000); }
}

/* ---------- 考生导入 ---------- */
function importStudentForm() {
  showModal('导入考生', `<div class="hint" style="margin-bottom:10px">模板列：序号 / 学号 / 姓名 / 专业 / 班级 / 密码。Excel 中的“班级”会直接作为考生所在班级，不存在时自动创建；未填班级的考生归入“未分班”。</div>
    <div style="text-align:right;margin-top:16px"><button class="btn" onclick="closeModal()">取消</button>
    <button class="btn primary" onclick="pickImportFile()">选择 Excel 文件</button></div>`);
}
function pickImportFile() {
  IMPORT_CLASS_ID = 0;
  closeModal();
  $('#stu-file').value = '';
  $('#stu-file').click();
}

async function downloadStudentTemplate() {
  try {
    const res = await fetch('/api/student/template', { headers: { 'X-Token': TOKEN } });
    if (!res.ok) throw new Error('模板下载失败');
    const blob = await res.blob();
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = '考生信息导入格式.xlsx';
    a.click();
    setTimeout(() => URL.revokeObjectURL(a.href), 2000);
  } catch (e) { toast(e.message); }
}

async function doImportStudents(e) {
  const file = e.target.files && e.target.files[0];
  if (!file) return;
  if (!/\.(xlsx|xls)$/i.test(file.name)) { toast('请选择 .xlsx 考生信息模板', 3000); return; }
  toast('正在导入…', 4000);
  try {
    const base64 = await readFileBase64(file);
    const d = await api('/api/student/importfile', { filename: file.name, base64, classId: IMPORT_CLASS_ID });
    const rows = (d.rows || []).map(r => `<tr><td>${r.row}</td><td>${esc(r.code)}</td><td>${esc(r.name)}</td>
      <td>${esc(r.className || '未分班')}</td>
      <td>${r.status === 'added' ? '<span class="badge ok">新增</span>' : (r.status === 'updated' ? '<span class="badge ok">已更新</span>' : '<span class="badge danger">失败</span>')}</td>
      <td class="wrap">${esc(r.msg || '')}</td></tr>`).join('');
    showModal('考生导入结果', `<div class="import-sum">
      <div class="stat"><div class="k">数据行</div><div class="v">${d.total}</div></div>
      <div class="stat"><div class="k">新增</div><div class="v">${d.added}</div></div>
      <div class="stat"><div class="k">更新</div><div class="v">${d.updated}</div></div>
      <div class="stat"><div class="k">新建班级</div><div class="v">${d.classesCreated || 0}</div></div>
      <div class="stat"><div class="k">失败</div><div class="v">${d.failed}</div></div>
    </div>` + (rows ? `<table><thead><tr><th>行号</th><th>学号</th><th>姓名</th><th>班级</th><th>结果</th><th>说明</th></tr></thead><tbody>${rows}</tbody></table>` : ''));
    await refreshStudentPage();
  } catch (err) { toast(err.message, 3500); }
}

/* ---------- 题库批量导入 ---------- */
async function downloadTemplate() {
  try {
    const res = await fetch('/api/q/template', { headers: { 'X-Token': TOKEN } });
    if (!res.ok) throw new Error('模板下载失败');
    const blob = await res.blob();
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = 'importQuestionTemplateNew.xls';
    a.click();
    setTimeout(() => URL.revokeObjectURL(a.href), 2000);
  } catch (e) { toast(e.message); }
}

function readFileBase64(file) {
  return new Promise((res, rej) => {
    const r = new FileReader();
    r.onload = () => res(String(r.result).split(',')[1] || '');
    r.onerror = () => rej(new Error('读取文件失败'));
    r.readAsDataURL(file);
  });
}

async function doImportQuestions(e) {
  const file = e.target.files && e.target.files[0];
  if (!file) return;
  const name = file.name;
  if (!/\.(xls|xlsx)$/i.test(name)) { toast('请选择 .xls / .xlsx 格式的题库模板', 3200); return; }
  toast('正在导入…', 4000);
  try {
    const base64 = await readFileBase64(file);
    const d = await api('/api/q/import', { filename: name, base64 });
    const rows = d.rows || [];
    const head = `<div class="import-sum">
      <div class="stat"><div class="k">识别到题目</div><div class="v">${d.total}</div></div>
      <div class="stat"><div class="k">成功导入</div><div class="v">${d.imported}</div></div>
      <div class="stat"><div class="k">跳过</div><div class="v">${d.skipped}</div></div>
      <div class="stat"><div class="k">失败</div><div class="v">${d.failed}</div></div>
    </div>
    <div class="hint" style="margin:10px 0 4px">模板仅含文字；配图请在题目编辑中插入。</div>`;
    const body = rows.map(r => `<tr><td>${r.row}</td><td>${esc(r.type || '—')}</td>
      <td>${r.status === 'imported' ? '<span class="badge ok">已导入</span>' : (r.status === 'skipped' ? '<span class="badge warn">跳过</span>' : '<span class="badge danger">失败</span>')}</td>
      <td class="wrap">${esc(r.msg || r.mapped || '')}</td></tr>`).join('');
    showModal('导入结果', head + (rows.length ? `<table><thead><tr><th>行号</th><th>题目类型</th><th>结果</th><th>说明</th></tr></thead><tbody>${body}</tbody></table>` : '<div class="empty">没有可导入的数据行</div>'));
    await refreshQuestionPage();
  } catch (err) { toast(err.message, 3500); }
}

function newQuestionForm() { openQuestionForm(null); }

function openQuestionForm(q) {
  const editing = !!q;
  const type = q ? q.QType : 'single';
  const typeOpts = Object.entries(QTYPE_NAMES).filter(([v]) => v !== 'subjective')
    .map(([v, n]) => `<option value="${v}"${v === type ? ' selected' : ''}>${n}</option>`).join('');
  const fid = q && q.FolderId ? q.FolderId : (Q_FOLDER > 0 ? Q_FOLDER : 0);
  NQ_CHIPS = { know: splitChips(q ? q.Knowledge : ''), tags: splitChips(q ? q.Tags : '') };
  showModal(editing ? `编辑题目 #${q.Id}` : '新增题目', `
    <div class="qe" id="qe-root">
      <select id="nq-type" class="qe-type" title="题型" onchange="renderAnswerArea()">${typeOpts}</select>
      <div class="qe-editor">
        <div class="qe-toolbar">${qeToolbarHtml()}</div>
        <textarea id="nq-stem" class="qe-stem" placeholder="请输入题干；用 ______ 表示需要学生填写的横线">${esc(q ? q.Stem : '')}</textarea>
      </div>
      <div id="nq-answer-area"></div>
      <textarea id="nq-analysis" class="qe-line" rows="1" placeholder="解析（可选，评阅与回看时展示）">${esc(q ? (q.Analysis || '') : '')}</textarea>
      <div class="qe-field">
        <label class="qe-lb">难度 <span class="qe-i" title="难度系数：1 最易，0 最难">i</span></label>
        <select id="nq-diff" class="qe-diff">${diffOptionsHtml(q)}</select>
      </div>
      <div class="qe-field"><label class="qe-lb">知识点</label>
        <div class="qe-chipbox" data-kind="know">${chipsHtml('know')}</div></div>
      <div class="qe-field"><label class="qe-lb">标签</label>
        <div class="qe-chipbox" data-kind="tags">${chipsHtml('tags')}</div></div>
      <div class="qe-foot">
        <div class="qe-mini"><label>所属文件夹</label><select id="nq-folder">${folderOptionsHtml(fid)}</select></div>
        <div class="qe-mini"><label>卷面显示名称</label><input id="nq-display" value="${esc(q ? q.DisplayName : '')}" placeholder="默认按题型"></div>
        <div class="qe-save"><button class="btn primary" onclick="saveQuestion(${editing ? q.Id : 0})">${editing ? '保存修改' : '保存题目'}</button></div>
      </div>
      <input type="file" id="img-file" accept="image/*" style="display:none" onchange="onImgFilePicked(event)">
    </div>
  `, true);
  const box = $('#modal .modal');
  if (box) box.style.width = 'min(1180px,96vw)';
  const mbody = $('#modal-body');
  if (mbody) mbody.style.maxHeight = '84vh';
  setupRichField($('#nq-stem'), null);
  renderAnswerArea(q);
}

/* ---------- 题目编辑：富编辑器工具条 ---------- */

const QE_SYMBOLS = ['Ω', 'α', 'β', 'γ', 'δ', 'θ', 'λ', 'μ', 'π', 'ρ', 'σ', 'φ', 'ω', 'Δ', 'Σ', '√',
  '≤', '≥', '≠', '≈', '∞', '±', '×', '÷', '°', '‰', '∫', '∑', '∈', '∪', '∩', '⊥'];
const QE_SUP = { '0': '⁰', '1': '¹', '2': '²', '3': '³', '4': '⁴', '5': '⁵', '6': '⁶', '7': '⁷', '8': '⁸', '9': '⁹', '+': '⁺', '-': '⁻', '=': '⁼', '(': '⁽', ')': '⁾', 'n': 'ⁿ', 'i': 'ⁱ' };
const QE_SUB = { '0': '₀', '1': '₁', '2': '₂', '3': '₃', '4': '₄', '5': '₅', '6': '₆', '7': '₇', '8': '₈', '9': '₉', '+': '₊', '-': '₋', '=': '₌', '(': '₍', ')': '₎', 'a': 'ₐ', 'e': 'ₑ', 'o': 'ₒ', 'x': 'ₓ', 'i': 'ᵢ', 'n': 'ₙ' };

function qeToolbarHtml() {
  const syms = QE_SYMBOLS.map(s => `<button type="button" title="插入 ${s}" onclick="qeInsert('${s}')">${s}</button>`).join('');
  return `<button type="button" class="qt" title="上标，如 n²" onclick="qeMark('sup')">x²</button>
    <button type="button" class="qt" title="下标，如 O₂" onclick="qeMark('sub')">x₂</button>
    <span class="qt-sep"></span>
    <div class="qt-wrap"><button type="button" class="qt" onclick="event.stopPropagation();qeToggleSymbols(this)">Ω 符号 ▾</button>
      <div class="qt-pop">${syms}</div></div>
    <span class="qt-sep"></span>
    <button type="button" class="qt" title="插入一条填空横线" onclick="qeInsert('______')">＿ 填空位</button>
    <button type="button" class="qt" title="插入图片（也可直接粘贴截图）" onclick="pickImageFor('#nq-stem')">图片</button>
    <button type="button" class="qt" title="打开画板手写作图，保存后插入为图片" onclick="openBoard('#nq-stem')">画板</button>
    <button type="button" class="qt" title="插入数学公式：分式、根式、上下标、求和积分等" onclick="openFormula('#nq-stem')">公式</button>
    <span class="qt-sep"></span>
    <button type="button" class="qt" title="放大 / 还原编辑区" onclick="qeBig(this)">⤢ 放大</button>
    <button type="button" class="qt" title="清空题干" onclick="qeClearStem()">⌫ 清空</button>`;
}

function qeToggleSymbols(btn) {
  const pop = btn.parentElement.querySelector('.qt-pop');
  const open = pop.classList.contains('show');
  document.querySelectorAll('.qt-pop.show').forEach(p => p.classList.remove('show'));
  if (!open) pop.classList.add('show');
}
document.addEventListener('click', () => document.querySelectorAll('.qt-pop.show').forEach(p => p.classList.remove('show')));

function insertInto(el, text) {
  if (!el) return;
  const s = el.selectionStart == null ? el.value.length : el.selectionStart;
  const e = el.selectionEnd == null ? s : el.selectionEnd;
  el.value = el.value.slice(0, s) + text + el.value.slice(e);
  el.focus();
  el.selectionStart = el.selectionEnd = s + text.length;
}

function qeInsert(text) {
  document.querySelectorAll('.qt-pop.show').forEach(p => p.classList.remove('show'));
  insertInto($('#nq-stem'), text);
}

function qeInsertRef(text) {
  insertInto($('#nq-ref'), text);
}

function pickJudge(v) {
  const inp = $('#nq-judge');
  if (inp) inp.value = v;
  $$('#nq-judge-list .opt-row').forEach(r => r.classList.toggle('on', r.dataset.key === v));
}

function qeMark(kind) {
  const ta = $('#nq-stem');
  if (!ta) return;
  const s = ta.selectionStart, e = ta.selectionEnd;
  if (s == null || s === e) { toast('先选中要转换的文字'); return; }
  const map = kind === 'sup' ? QE_SUP : QE_SUB;
  const src = ta.value.slice(s, e);
  let out = '', lost = 0;
  for (let i = 0; i < src.length; i++) {
    const ch = src[i], low = ch.toLowerCase(), rep = map[low];
    if (rep) out += rep;
    else { out += ch; if (!/\s/.test(ch)) lost++; }
  }
  ta.value = ta.value.slice(0, s) + out + ta.value.slice(e);
  ta.focus();
  ta.selectionStart = ta.selectionEnd = s + out.length;
  if (lost) toast('部分字符没有对应的' + (kind === 'sup' ? '上标' : '下标') + '写法，已原样保留', 3000);
}

function qeBig(btn) {
  const root = $('#qe-root');
  if (!root) return;
  const on = root.classList.toggle('big');
  btn.textContent = on ? '⤡ 还原' : '⤢ 放大';
}

function qeClearStem() {
  const ta = $('#nq-stem');
  if (!ta || !ta.value.trim()) return;
  if (!confirm('清空题干内容？')) return;
  ta.value = '';
  ta.focus();
}

/* ---------- 题目编辑：知识点 / 标签 芯片 ---------- */

let NQ_CHIPS = { know: [], tags: [] };

function splitChips(s) {
  return String(s == null ? '' : s).split(/[、,，;；]+/).map(x => x.trim()).filter(Boolean);
}

function chipsHtml(kind) {
  const addTxt = kind === 'know' ? '＋ 关联知识点' : '＋ 关联标签';
  const chips = NQ_CHIPS[kind].map((v, i) =>
    `<span class="qe-chip">${esc(v)}<i title="移除" onclick="qeChipDel('${kind}',${i})">×</i></span>`).join('');
  return chips + `<button type="button" class="qe-add" onclick="qeChipAdd('${kind}',this)">${addTxt}</button>`;
}

function chipsRender(kind) {
  const box = document.querySelector(`.qe-chipbox[data-kind="${kind}"]`);
  if (box) box.innerHTML = chipsHtml(kind);
}

function qeChipDel(kind, i) {
  NQ_CHIPS[kind].splice(i, 1);
  chipsRender(kind);
}

function qeChipAdd(kind, btn) {
  if (document.getElementById('qe-chip-input')) return;
  const inp = document.createElement('input');
  inp.id = 'qe-chip-input';
  inp.className = 'qe-chip-input';
  inp.placeholder = kind === 'know' ? '输入知识点后回车' : '输入标签后回车';
  btn.replaceWith(inp);
  inp.focus();
  let done = false;
  const commit = () => {
    if (done) return;
    done = true;
    const v = inp.value.trim();
    if (v && NQ_CHIPS[kind].indexOf(v) < 0) NQ_CHIPS[kind].push(v);
    chipsRender(kind);
  };
  inp.addEventListener('keydown', ev => {
    if (ev.key === 'Enter') { ev.preventDefault(); commit(); }
    else if (ev.key === 'Escape') { done = true; chipsRender(kind); }
  });
  inp.addEventListener('blur', commit);
}

function diffOptionsHtml(q) {
  const cur = (q && q.Difficulty) ? String(q.Difficulty) : '中等';
  const preset = [['简单', '0.9（易）'], ['中等', '0.6（中）'], ['困难', '0.3（难）']];
  const list = preset.map(([v, label]) => `<option value="${v}"${cur === v ? ' selected' : ''}>${label}</option>`);
  if (cur && !preset.some(([v]) => v === cur)) list.push(`<option value="${esc(cur)}" selected>${esc(cur)}</option>`);
  return list.join('');
}

let NQ_KEYS = [];

const OPT_LETTERS = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ'.split('');

function optionRowHtml(key, text, on) {
  return `<div class="opt-row${on ? ' on' : ''}" data-key="${key}" onclick="toggleOptKey('${key}')">
    <span class="opt-badge">${key}</span>
    <span class="opt-tick">✓</span>
    <textarea class="opt-text" data-key="${key}" rows="2" style="resize:none" onclick="event.stopPropagation()" placeholder="选项内容，可粘贴截图">${esc(text || '')}</textarea>
    <button type="button" class="opt-act" title="插入图片" onclick="event.stopPropagation();pickImageFor(this.closest('.opt-row').querySelector('.opt-text'))">图</button>
    <button type="button" class="opt-act" title="插入公式" onclick="event.stopPropagation();openFormula(this.closest('.opt-row').querySelector('.opt-text'))">∑</button>
    <button type="button" class="opt-del" title="删除该选项" onclick="event.stopPropagation();removeOptionRow(this)">×</button>
  </div>`;
}

function optionRows(prefill) {
  const opts = prefill || [];
  const n = Math.max(4, opts.length);
  return OPT_LETTERS.slice(0, n).map((k, i) => {
    const on = NQ_KEYS.indexOf(k) >= 0;
    return optionRowHtml(k, opts[i] ? opts[i].text : '', on);
  }).join('');
}

function addOptionRow() {
  const box = $('#nq-opt-list');
  if (!box) return;
  const n = box.children.length;
  if (n >= 26) { toast('选项已到上限 26 个'); return; }
  const tmp = document.createElement('div');
  tmp.innerHTML = optionRowHtml(OPT_LETTERS[n], '', false);
  box.appendChild(tmp.firstElementChild);
  const ta = box.lastElementChild.querySelector('.opt-text');
  setupRichField(ta);
  ta.focus();
  refreshOptPicks();
}

function removeOptionRow(btn) {
  const box = $('#nq-opt-list');
  if (!box || box.children.length <= 2) { toast('至少保留两个选项'); return; }
  const row = btn.closest('.opt-row');
  if (row) row.remove();
  reletterOptions();
}

/** 删除选项后重排字母，并同步正确答案标记 */
function reletterOptions() {
  const rows = $$('#nq-opt-list .opt-row');
  const sel = [];
  rows.forEach((r, i) => { if (NQ_KEYS.indexOf(r.dataset.key) >= 0) sel.push(i); });
  rows.forEach((r, i) => {
    const k = OPT_LETTERS[i];
    r.dataset.key = k;
    r.setAttribute('onclick', `toggleOptKey('${k}')`);
    const badge = r.querySelector('.opt-badge');
    if (badge) badge.textContent = k;
    const ta = r.querySelector('.opt-text');
    if (ta) ta.dataset.key = k;
  });
  NQ_KEYS = sel.map(i => OPT_LETTERS[i]);
  refreshOptPicks();
}

function toggleOptKey(key) {
  const type = $('#nq-type').value;
  if (type === 'single') {
    NQ_KEYS = (NQ_KEYS.length === 1 && NQ_KEYS[0] === key) ? [] : [key];
  } else {
    const i = NQ_KEYS.indexOf(key);
    if (i >= 0) NQ_KEYS.splice(i, 1); else NQ_KEYS.push(key);
  }
  refreshOptPicks();
}

function refreshOptPicks() {
  $$('.opt-row').forEach(row => {
    const key = row.dataset.key;
    const on = NQ_KEYS.indexOf(key) >= 0;
    row.classList.toggle('on', on);
  });
  const hint = $('#nq-keys-hint');
  if (hint) {
    hint.textContent = NQ_KEYS.length
      ? ('已标记正确答案：' + NQ_KEYS.join('、'))
      : '点选选项行左侧标记正确答案（单选一个，多选可多个）';
  }
}

/* ---------- 填空答案行 ---------- */

function blankRowHtml(text, caseOn) {
  return `<div class="bf-row blank-row">
    <span class="bf-no blk-no">第 1 空</span>
    <input class="blk-text" value="${esc(text || '')}" placeholder="标准答案；同一空多个可接受答案用 ### 分隔">
    <button type="button" class="bf-aa${caseOn ? ' on' : ''}" title="忽略大小写（英文答案）" onclick="toggleBlankCase(this)">Aa</button>
    <button type="button" class="bf-del" title="删除该空" onclick="removeBlankRow(this)">×</button>
  </div>`;
}

function toggleBlankCase(btn) {
  btn.classList.toggle('on');
}

function renumberBlanks() {
  $$('#nq-blank-rows .blank-row .blk-no').forEach((el, i) => { el.textContent = '第 ' + (i + 1) + ' 空'; });
}

function addBlankRow(text, caseOn) {
  const box = $('#nq-blank-rows');
  if (!box) return;
  const tmp = document.createElement('div');
  tmp.innerHTML = blankRowHtml(text, caseOn);
  box.appendChild(tmp.firstElementChild);
  renumberBlanks();
}

function removeBlankRow(btn) {
  const box = $('#nq-blank-rows');
  if (!box || box.children.length <= 1) { toast('至少保留一个空'); return; }
  const row = btn.closest('.blank-row');
  if (row) row.remove();
  renumberBlanks();
}

function renderAnswerArea(q) {
  const t = $('#nq-type').value;
  const a = (q && q.answer) || {};
  const area = $('#nq-answer-area');
  const ta = 'width:100%;margin-top:8px;border:1px solid var(--line);border-radius:8px;padding:10px;font-size:13px';
  if (t === 'single' || t === 'multi') {
    const opts = (q && q.options) || [];
    NQ_KEYS = (a.keys || []).map(k => String(k).toUpperCase());
    area.innerHTML = `<div class="bf-list" id="nq-opt-list">${optionRows(opts)}</div>
      <button type="button" class="bf-add" onclick="addOptionRow()">＋ 添加选项</button>
      <div class="bf-sub" id="nq-keys-hint" style="margin-left:0"></div>`;
    area.querySelectorAll('.opt-text').forEach(el => setupRichField(el));
    refreshOptPicks();
  } else if (t === 'judge') {
    const k = (a.keys && a.keys[0]) || 'T';
    area.innerHTML = `<div class="bf-list" id="nq-judge-list">
        <div class="opt-row${k === 'T' ? ' on' : ''}" data-key="T" onclick="pickJudge('T')">
          <span class="opt-badge">T</span><span class="opt-tick">✓</span><span class="opt-label">正确</span></div>
        <div class="opt-row${k === 'F' ? ' on' : ''}" data-key="F" onclick="pickJudge('F')">
          <span class="opt-badge">F</span><span class="opt-tick">✓</span><span class="opt-label">错误</span></div>
      </div>
      <input type="hidden" id="nq-judge" value="${k}">
      <div class="bf-sub">点选正确的判断结果</div>`;
  } else if (t === 'fill') {
    const blanks = a.blanks || [];
    const cases = a.ignoreCase || [];
    const legacyCase = !!q && !a.ignoreCase; // 旧题没有该字段，判分时按忽略大小写，这里保持一致
    const rowsHtml = (blanks.length ? blanks : ['']).map((b, i) =>
      blankRowHtml(Array.isArray(b) ? b.join('###') : String(b || ''), legacyCase ? true : !!cases[i])).join('');
    area.innerHTML = `<div class="bf-list" id="nq-blank-rows">${rowsHtml}</div>
      <button type="button" class="bf-add" onclick="addBlankRow('')">＋ 添加更多</button>
      <div class="bf-check">
        <label class="bf-chk"><input type="checkbox" id="nq-manual"${a.manual ? ' checked' : ''}> 将本题设为主观题</label>
        <div class="bf-sub">设为主观题后需教师手动批阅，该题不再自动判分</div>
      </div>
      <div class="bf-check">
        <label class="bf-chk"><input type="checkbox" id="nq-ignore-order"${a.ignoreOrder ? ' checked' : ''}> 学生作答每空答案顺序打乱也判正确</label>
        <div class="bf-sub">如：题目答案是“第 1 空：1，第 2 空：2”，学生作答是“第 1 空：2，第 2 空：1”也判正确</div>
        <div class="bf-note">1. 一个空有多种答案时请用 ### 隔开，如：答案一###答案二<br>2. 若试题答案是数字，可设置范围，两个数字之间用 ~，如：1~9，学生填写 1 到 9 之间的数字都算正确（包括 1 和 9）</div>
      </div>`;
    renumberBlanks();
  } else {
    area.innerHTML = `<div class="qe-editor" style="margin-top:22px">
        <div class="qe-toolbar">
          <button type="button" class="qt" title="插入图片（也可直接粘贴截图）" onclick="pickImageFor('#nq-ref')">图片</button>
          <button type="button" class="qt" title="打开画板手写作图，保存后插入为图片" onclick="openBoard('#nq-ref')">画板</button>
          <button type="button" class="qt" title="插入数学公式：分式、根式、上下标、求和积分等" onclick="openFormula('#nq-ref')">公式</button>
          <button type="button" class="qt" title="插入答题横线" onclick="qeInsertRef('______')">＿ 答题横线</button>
          <span class="qt-sep"></span>
          <span class="qt" style="cursor:default;color:#9aa1ab">本题由教师人工评分</span>
        </div>
        <textarea id="nq-ref" class="qe-stem" style="min-height:150px" placeholder="参考答案（可留空）">${esc(a.reference || '')}</textarea>
      </div>
      <div class="bf-sub">参考答案在评卷页展示给教师，学生作答时不可见</div>`;
    setupRichField($('#nq-ref'), null);
  }
}

async function saveQuestion(id) {
  const t = $('#nq-type').value;
  const body = {
    id: id || 0,
    type: t,
    stem: $('#nq-stem').value.trim(),
    display: $('#nq-display').value.trim() || undefined,
    folderId: Number($('#nq-folder').value || 0),
    difficulty: $('#nq-diff').value,
    knowledge: NQ_CHIPS.know.join('、'),
    tags: NQ_CHIPS.tags.join('、'),
    analysis: $('#nq-analysis').value.trim()
  };
  if (!body.stem) { toast('题干不能为空'); return; }
  if (t === 'single' || t === 'multi') {
    body.options = $$('.opt-text').map(i => ({ key: i.dataset.key, text: i.value.trim() })).filter(o => o.text);
    body.keys = NQ_KEYS.slice();
    if (t === 'single' && body.keys.length !== 1) { toast('单选题必须点亮且只点亮一个正确选项'); return; }
    if (t === 'multi' && !body.keys.length) { toast('请点亮正确选项（可多选）'); return; }
  } else if (t === 'judge') {
    body.options = [{ key: 'T', text: '正确' }, { key: 'F', text: '错误' }];
    body.keys = [$('#nq-judge').value];
  } else if (t === 'fill') {
    const rows = $$('#nq-blank-rows .blank-row');
    const blanks = [], cases = [];
    let bad = false;
    rows.forEach(r => {
      const txt = r.querySelector('.blk-text').value.trim();
      const alts = txt.split('###').map(s => s.trim()).filter(Boolean);
      if (!alts.length) bad = true;
      blanks.push(alts.length > 1 ? alts : (alts[0] || ''));
      const aa = r.querySelector('.bf-aa');
      cases.push(!aa || aa.classList.contains('on'));
    });
    if (!rows.length || bad) { toast('每个空都要填写答案。'); return; }
    body.blanks = blanks;
    body.ignoreCase = cases;
    body.ignoreOrder = $('#nq-ignore-order').checked;
    body.manual = $('#nq-manual').checked;
  } else {
    body.reference = $('#nq-ref').value.trim();
    body.options = [];
  }
  try {
    await api(id ? '/api/q/update' : '/api/q/create', body);
    closeModal(); toast(id ? '题目已更新' : '题目已保存');
    await refreshQuestionPage();   // 保存后立即回读，列表/目录树马上反映修改
  } catch (e) { toast('保存失败：' + e.message, 3500); }
}

async function refreshComposeExportGate() {
  const hint = $('#compose-review-hint');
  try {
    await ensureExam();
    if (!EXAM.sessionId) {
      COMPOSE_EXPORT_STATE = { ready: false, submitted: 0, reviewed: 0, reason: '尚未初始化考试' };
    } else {
      const d = await api('/api/review/list?sessionId=' + EXAM.sessionId, undefined, 'GET');
      const list = d.list || [];
      const submitted = list.filter(s => !!s.Submitted);
      const reviewed = submitted.filter(s => !!s.Reviewed);
      COMPOSE_EXPORT_STATE = {
        ready: submitted.length > 0 && reviewed.length === submitted.length,
        submitted: submitted.length,
        reviewed: reviewed.length,
        list,
        reason: submitted.length === 0
          ? '暂无已交卷答卷'
          : (reviewed.length < submitted.length ? `还有 ${submitted.length - reviewed.length} 份交卷答卷未评阅` : '全部交卷答卷已评阅')
      };
    }
  } catch (e) {
    COMPOSE_EXPORT_STATE = { ready: false, submitted: 0, reviewed: 0, reason: '读取评阅状态失败：' + e.message };
  }
  syncComposeActionState();
  if (hint) {
    hint.textContent = COMPOSE_EXPORT_STATE.ready
      ? `全部 ${COMPOSE_EXPORT_STATE.submitted} 份交卷答卷已评阅，可导出`
      : COMPOSE_EXPORT_STATE.reason + '，暂不能导出';
    hint.style.color = COMPOSE_EXPORT_STATE.ready ? '#0a7a4a' : '#9a5b00';
  }
  return COMPOSE_EXPORT_STATE;
}

async function loadSinglePaper() {
  try {
    await ensureExam();
    await refreshComposeExportGate();
    if (!EXAM.paperId) { $('#single-paper').innerHTML = '<div class="empty">尚未组卷，点击右上角“组卷”开始。</div>'; return; }
    PE_PAPER = EXAM.paperId;
    const d = await api('/api/paper/detail?id=' + EXAM.paperId, undefined, 'GET');
    PE_DETAIL = d;
    const p = d.paper || {};
    const secs = d.sections || [];
    const itemCount = (d.items || []).length;
    const actual = secs.reduce((n, s) => n + (s.items || []).reduce((m, it) => m + Number(it.Score || 0), 0), 0);
    const secHtml = secs.map(s => `<div style="display:flex;justify-content:space-between;gap:12px;padding:7px 0;border-bottom:1px solid #f0f1f3">
      <span><b>${esc(s.Name || '未命名大题')}</b></span>
      <span class="hint">${(s.items || []).length} 题 · 设定 ${peScore(s.Score)} 分 · 实际 ${(s.items || []).reduce((m, it) => m + Number(it.Score || 0), 0)} 分</span></div>`).join('');
    $('#single-paper').innerHTML = `<div style="display:grid;grid-template-columns:120px 1fr;gap:10px 18px;align-items:baseline;padding:4px 2px 12px">
      <span class="hint">试卷标题</span><span><b style="font-size:16px">${esc(p.Name || EXAM.paperName)}</b></span>
      <span class="hint">卷面总分</span><span>${p.TotalScore || 0} 分（题目合计 ${actual} 分）</span>
      <span class="hint">状态</span><span>${p.Status === 'published' ? '<span class="badge ok">已发布</span>' : '<span class="badge warn">草稿</span>'}　${itemCount} 道题</span>
    </div>${secHtml || '<div class="empty">该试卷暂无大题</div>'}`;
  } catch (e) {
    $('#single-paper').innerHTML = '<div class="empty">读取试卷失败：' + esc(e.message) + '</div>';
    syncComposeActionState();
  }
}

/* ---------- 组卷入口 ---------- */
let PC_ROWS = [];
let PC_DRAG_INDEX = -1;

async function startCompose() {
  try {
    await ensureExam();
    if (EXAM.paperId) {
      toast('已有试卷，直接打开试卷结构');
      await editPaper(EXAM.paperId);
      return;
    }
    PC_ROWS = [{ type: 'single', count: '', score: '' }];
    showModal('组卷', `
      <div class="form-grid">
        <div class="field"><label>试卷名称</label><input id="pc-name" value="期末考试卷"></div>
      </div>
      <div class="hint" style="margin:10px 0 2px">先设置题型、大题总分和小题数量；进入大题选题后，小题数量会按已选题目数自动更新。</div>
      <div id="pc-rows"></div>
      <div class="btn-row">
        <button class="btn mini" onclick="addComposeSection()">添加题型</button>
        <span class="hint">每种题型只能设一个大题；拖动左侧 ⋮⋮ 可调整大题顺序</span>
      </div>
      <div class="btn-row">
        <button class="btn primary" onclick="submitCompose()">创建并进入组卷</button>
        <button class="btn" onclick="closeModal()">取消</button>
      </div>`, true);
    renderComposeRows();
  } catch (e) { toast('打开组卷失败：' + e.message, 3500); }
}

function readComposeRows() {
  PC_ROWS = Array.from(document.querySelectorAll('#pc-rows .pc-row')).map(row => ({
    type: row.querySelector('.pc-type')?.value || '',
    score: row.querySelector('.pc-score')?.value || '',
    count: row.querySelector('.pc-count')?.value || ''
  }));
}

function renderComposeRows() {
  const box = $('#pc-rows');
  if (!box) return;
  box.innerHTML = PC_ROWS.map((r, i) => {
    // 已添加过的题型不再出现在其他大题的题型下拉里
    const usedByOthers = new Set(PC_ROWS.filter((x, j) => j !== i).map(x => x.type));
    const opts = QTYPE_ORDER.filter(t => t === r.type || !usedByOthers.has(t))
      .map(t => `<option value="${esc(t)}"${t === r.type ? ' selected' : ''}>${esc(QTYPE_NAMES[t] || t)}</option>`).join('');
    return `<div class="pc-row" data-index="${i}" ondrop="pcDrop(event,${i})" ondragover="pcDragOver(event)" ondragleave="pcDragLeave(event)">
      <span class="pc-drag" draggable="true" ondragstart="pcDragStart(event,${i})" ondragend="pcDragEnd(event)" title="拖拽调整大题顺序">⋮⋮</span>
      <select class="pc-type" data-index="${i}" data-last="${esc(QTYPE_NAMES[r.type] || r.type)}" onchange="pcTypeChanged(this)">${opts}</select>
      <input class="pc-score" type="number" min="0.01" step="0.01" value="${esc(r.score)}" placeholder="大题总分">
      <input class="pc-count" type="number" min="1" max="999" step="1" value="${esc(r.count || '')}" placeholder="小题数量" title="小题数量">
      <button class="btn mini danger" onclick="removeComposeSection(${i})">删</button>
    </div>`;
  }).join('') || '<div class="empty">还没有大题，请添加题型</div>';
}

function pcTypeChanged(el) {
  const idx = Number(el.dataset.index);
  const newType = el.value;
  readComposeRows();
  const row = PC_ROWS[idx];
  if (!row) return;
  row.type = newType;
  renderComposeRows();
}

function pcDragStart(e, index) {
  PC_DRAG_INDEX = index;
  if (e.dataTransfer) {
    e.dataTransfer.effectAllowed = 'move';
    e.dataTransfer.setData('text/plain', String(index));
  }
}

function pcDragOver(e) {
  e.preventDefault();
  if (e.dataTransfer) e.dataTransfer.dropEffect = 'move';
  const row = e.currentTarget;
  if (row && row.classList) row.classList.add('drag-over');
}

function pcDragLeave(e) {
  const row = e.currentTarget;
  if (row && row.classList) row.classList.remove('drag-over');
}

function pcDragEnd() {
  PC_DRAG_INDEX = -1;
  $$('#pc-rows .pc-row.drag-over').forEach(x => x.classList.remove('drag-over'));
}

function pcDrop(e, toIndex) {
  e.preventDefault();
  $$('#pc-rows .pc-row.drag-over').forEach(x => x.classList.remove('drag-over'));
  const fromIndex = PC_DRAG_INDEX;
  PC_DRAG_INDEX = -1;
  if (fromIndex < 0 || fromIndex === toIndex) return;
  readComposeRows();
  const moved = PC_ROWS.splice(fromIndex, 1)[0];
  if (!moved) return;
  PC_ROWS.splice(toIndex, 0, moved);
  renderComposeRows();
}


function addComposeSection() {
  readComposeRows();
  const used = new Set(PC_ROWS.map(r => r.type));
  const type = QTYPE_ORDER.find(t => !used.has(t));
  if (!type) { toast('所有题型都已添加'); return; }
  PC_ROWS.push({ type, count: '', score: '' });
  renderComposeRows();
}

function removeComposeSection(index) {
  readComposeRows();
  PC_ROWS.splice(index, 1);
  renderComposeRows();
}

async function submitCompose() {
  readComposeRows();
  const name = ($('#pc-name')?.value || '').trim();
  if (!name) { toast('试卷名称不能为空'); return; }
  if (!PC_ROWS.length) { toast('请至少设置一个大题'); return; }
  const used = new Set();
  const sections = [];
  for (const r of PC_ROWS) {
    const score = Number(r.score);
    const count = Number(r.count);
    if (!r.type) { toast('请选择题型'); return; }
    if (used.has(r.type)) { toast('同一题型只能设置一个大题'); return; }
    used.add(r.type);
    if (!Number.isFinite(score) || score <= 0) { toast('大题总分必须大于 0'); return; }
    if (!Number.isInteger(count) || count <= 0 || count > 999) { toast('小题数量需为 1~999'); return; }
    sections.push({ type: r.type, name: QTYPE_NAMES[r.type], score, count });
  }
  try {
    const d = await api('/api/paper/create', { name, sections });
    toast('试卷已创建，请进入大题选题');
    EXAM_PROMISE = null;
    await loadOverview();
    closeModal();
    await editPaper(d.paperId);
  } catch (e) { toast('创建试卷失败：' + e.message, 3500); }
}

/* ---------- 导出资料包 ---------- */
async function exportPackage() {
  const btn = $('#btn-export-package');
  const fmtEl = $('#package-format');
  const fmt = fmtEl ? fmtEl.value : 'docx';
  const fmtLabel = fmt === 'pdf' ? 'PDF' : 'Word';
  const oldText = btn.textContent;
  try {
    await ensureExam();
    if (!EXAM.paperId || !EXAM.sessionId) { toast('尚未初始化试卷和考试'); return; }
    const gate = await refreshComposeExportGate();
    if (!gate.ready) { toast(gate.reason + '，暂不能导出资料包', 4000); return; }
    btn.disabled = true;
    btn.textContent = '生成中…';
    toast(fmt === 'pdf' ? '正在生成 PDF 资料包，可能需要几十秒' : '正在生成 Word 资料包', 5000);
    const url = `/api/paper/export/package?id=${EXAM.paperId}&sessionId=${EXAM.sessionId}&format=${fmt}&token=${encodeURIComponent(TOKEN)}`;
    const res = await fetch(url);
    if (!res.ok) throw new Error('资料包生成失败');
    const blob = await res.blob();
    const objUrl = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = objUrl;
    a.download = (EXAM.paperName || '考试资料') + '_' + fmtLabel + '_资料包.zip';
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(objUrl), 2000);
  } catch (e) { toast(e.message || '资料包生成失败', 4000); }
  finally {
    btn.disabled = !COMPOSE_EXPORT_STATE.ready;
    btn.textContent = oldText;
  }
}

/* ---------- 导出考生答卷 ---------- */
let PE_EXPORT_PAPER = 0;
async function openPaperExportDialog(paperId) {
  try {
    await ensureExam();
    const gate = await refreshComposeExportGate();
    if (!gate.ready) { toast(gate.reason + '，暂不能导出答卷', 4000); return; }
    PE_EXPORT_PAPER = Number(paperId || EXAM.paperId || 0);
    if (!PE_EXPORT_PAPER || !EXAM.sessionId) { toast('尚未初始化本次考试'); return; }
    showModal('导出考生答卷', `
      <div class="form-grid">
        <div class="field"><label>考生</label><select id="ep-student"><option value="">加载中…</option></select></div>
      </div>
      <div class="hint" style="margin:8px 0 2px">仅列出已交卷且已评阅完成的考生，未评阅答卷不能导出。</div>
      <div class="btn-row"><button class="btn primary" id="btn-ep-export">导出答卷</button><span class="hint" id="ep-hint"></span></div>`, false);
    $('#btn-ep-export').onclick = exportSelectedPaper;
    await loadExportStudents();
  } catch (e) { toast('读取考生失败：' + e.message, 3500); }
}

async function loadExportStudents() {
  const sel = $('#ep-student'), hint = $('#ep-hint');
  if (!sel) return;
  const sid = EXAM.sessionId;
  sel.innerHTML = '<option value="">加载中…</option>';
  try {
    const d = await api('/api/review/list?sessionId=' + sid, undefined, 'GET');
    const list = (d.list || []).filter(s => !!s.Submitted && !!s.Reviewed);
    sel.innerHTML = list.length ? list.map(s => `<option value="${esc(s.Code)}">${esc(s.Code)} ${esc(s.Name)}${s.TotalScore != null ? ' · ' + fmtScore(s.TotalScore) + ' 分' : ''}</option>`).join('')
      : '<option value="">暂无已评阅考生</option>';
    hint.textContent = list.length ? `共 ${list.length} 名已评阅考生` : '暂无已评阅考生';
  } catch (e) {
    sel.innerHTML = '<option value="">加载失败</option>';
    hint.textContent = '加载失败：' + e.message;
  }
}

async function exportSelectedPaper() {
  const code = $('#ep-student').value;
  if (!code) { toast('请先选择考生'); return; }
  const gate = await refreshComposeExportGate();
  if (!gate.ready) { toast(gate.reason + '，暂不能导出答卷', 4000); return; }
  window.open(`/api/paper/export?id=${PE_EXPORT_PAPER}&sessionId=${EXAM.sessionId}&code=${encodeURIComponent(code)}&token=${encodeURIComponent(TOKEN)}`, '_blank');
}

/* ---------- 试卷结构与大题 ---------- */
let PE_PAPER = 0;
let PE_DETAIL = null;
let PE_VIEW = 'structure';
let PE_SECTION = 0;
let PE_DRAG_SECTION = 0;
let PE_PICK_LIST = [];
let PE_PICK_SELECTED = new Set();
let PE_PICK_KEYWORD = '';

async function editPaper(id) {
  try {
    PE_PAPER = Number(id || EXAM.paperId || CUR_PAPER || 0);
    if (!PE_PAPER) { toast('尚未初始化试卷'); return; }
    const d = await api('/api/paper/detail?id=' + PE_PAPER, undefined, 'GET');
    PE_DETAIL = d;
    PE_VIEW = 'structure';
    PE_SECTION = 0;
    showModal('试卷结构 · ' + esc(d.paper.Name || ''), `
      <div class="pe-meta">
        <label class="pe-title-label">试卷名称
          <input id="pe-title" value="${esc(d.paper.Name || '')}">
        </label>
        <button class="btn mini" onclick="savePaperMeta()">保存名称</button>
        <span class="hint">试卷总分 ${d.paper.TotalScore || 0} 分，由各大题总分合计</span>
      </div>
      <div id="pe-body"></div>`, true);
    renderPaperEditor();
  } catch (e) { toast('读取试卷失败：' + e.message, 3500); }
}

function paperStemPreview(s) {
  return esc(String(s || '').replace(/\[\[img:\d+\]\]/g, '[图片]').slice(0, 78));
}

function peSection() {
  return (PE_DETAIL && PE_DETAIL.sections || []).find(s => Number(s.Id) === Number(PE_SECTION));
}

function peScore(v) {
  const n = Number(v);
  return Number.isFinite(n) ? Math.round(n * 100) / 100 : 0;
}

function peSectionLabel(s, scoreOverride, countOverride) {
  const typeName = QTYPE_NAMES[s.QType] || s.QType || s.Name || '大题';
  const total = scoreOverride === undefined ? peScore(s.Score) : peScore(scoreOverride);
  const configuredCount = countOverride === undefined
    ? (Number(s.ItemCount) || Number(s.count) || 0)
    : Number(countOverride);
  const items = s.items || [];
  // 已经选题后以实际题数为准，未选题时使用大题设置里的小题数量。
  const count = items.length > 0 ? items.length : configuredCount;
  let uniform = true;
  let each = count > 0 ? total / count : 0;
  if (items.length > 0) {
    const scores = items.map(it => peScore(it.Score));
    each = scores[0];
    uniform = Math.max(...scores) - Math.min(...scores) <= 0.011;
  }
  let desc = `共${fmtScore2(total)}分`;
  if (count > 0) {
    desc = uniform
      ? `共有${count}道小题每题${fmtScore2(each)}分，共${fmtScore2(total)}分`
      : `共有${count}道小题，共${fmtScore2(total)}分`;
  }
  return `${typeName}  ${desc}`;
}

function updatePaperSectionLabel(sectionId) {
  const s = (PE_DETAIL && PE_DETAIL.sections || []).find(x => Number(x.Id) === Number(sectionId));
  const labelEl = document.querySelector(`.pe-sec-name[data-id="${sectionId}"]`);
  if (!s || !labelEl) return;
  const scoreEl = document.querySelector(`.pe-sec-score[data-id="${sectionId}"]`);
  const countEl = document.querySelector(`.pe-sec-count[data-id="${sectionId}"]`);
  labelEl.value = peSectionLabel(s, scoreEl ? scoreEl.value : undefined, countEl ? countEl.value : undefined);
  const score = scoreEl ? peScore(scoreEl.value) : peScore(s.Score);
  labelEl.classList.toggle('pe-bad', Math.abs(peScore(s.actual) - score) >= 0.01);
}

function renderPaperEditor() {
  const body = $('#pe-body');
  if (!body || !PE_DETAIL) return;
  const meta = document.querySelector('#modal .pe-meta');
  if (meta) meta.classList.remove('hidden');
  PE_VIEW = 'structure';
  PE_SECTION = 0;
  const secs = PE_DETAIL.sections || [];
  const used = new Set(secs.map(s => s.QType));
  const canAdd = QTYPE_ORDER.some(t => !used.has(t));
  const isDraft = !PE_DETAIL.paper || PE_DETAIL.paper.Status !== 'published';
  const total = secs.reduce((n, s) => n + peScore(s.Score), 0);
  const itemCount = secs.reduce((n, s) => n + peScore(s.count), 0);
  const secHtml = secs.map((s, si) => {
    const score = peScore(s.Score);
    const actual = peScore(s.actual);
    const diff = Math.abs(actual - score) >= 0.01;
    return `<div class="pe-section" data-section-id="${s.Id}" ondrop="peSecDrop(event,${s.Id})" ondragover="peSecDragOver(event)" ondragleave="peSecDragLeave(event)">
      <div class="pe-head">
        <span class="pe-drag" draggable="true" ondragstart="peSecDragStart(event,${s.Id})" ondragend="peSecDragEnd(event)" title="拖拽调整大题顺序">⋮⋮</span>
        <span class="pe-seq">${si + 1}</span>
        <input class="pe-sec-name ${diff ? 'pe-bad' : ''}" data-id="${s.Id}" value="${esc(peSectionLabel(s))}" readonly title="答题题型与小题设置">
        <label class="pe-score-label">总分
          <input class="pe-sec-score" data-id="${s.Id}" type="number" min="0.01" step="0.01" value="${score}" oninput="updatePaperSectionLabel(${s.Id})">
        </label>
        <label class="pe-score-label">小题数量
          <input class="pe-sec-count" data-id="${s.Id}" type="number" min="1" max="999" step="1" value="${Number(s.ItemCount) || Number(s.count) || 1}" oninput="updatePaperSectionLabel(${s.Id})">
        </label>
        <button class="btn mini" onclick="savePaperSectionMeta(${s.Id})">保存</button>
        <span class="pe-ops">
          <button class="btn mini primary" onclick="openPaperSection(${s.Id})">编辑题目</button>
          <button class="btn mini" onclick="movePaperSection(${s.Id},-1)" ${si === 0 ? 'disabled' : ''}>↑</button>
          <button class="btn mini" onclick="movePaperSection(${s.Id},1)" ${si === secs.length - 1 ? 'disabled' : ''}>↓</button>
          <button class="btn mini danger" onclick="deletePaperSection(${s.Id})">删除</button>
        </span>
      </div>
    </div>`;
  }).join('');
  body.innerHTML = `
    <div class="pe-toolbar">
      <span class="hint">${secs.length} 个大题 · ${itemCount} 题 · 大题总分合计 ${total} 分；拖动左侧 ⋮⋮ 可调整顺序</span>
      <button class="btn mini" id="btn-pe-add" onclick="showAddSection()" ${canAdd ? '' : 'disabled'}>新增大题</button>
      <button class="btn mini" onclick="validateCurrentPaper()">校验试卷</button>
    </div>
    <div id="pe-add-section"></div>
    ${secHtml || '<div class="empty">还没有大题，先新增大题</div>'}
    <div id="pe-checks" class="pe-checks"></div>
    <div class="pe-footer">
      <button class="btn primary" onclick="finishPaperEdit(${isDraft ? 'true' : 'false'})">${isDraft ? '完成组卷' : '完成并校验'}</button>
      <span class="hint">各大题题量按已选小题数量统计，单题分值默认平均分配。</span>
    </div>`;
}

function showAddSection() {
  const used = new Set((PE_DETAIL.sections || []).map(s => s.QType));
  const opts = QTYPE_ORDER.filter(t => !used.has(t))
    .map(t => `<option value="${esc(t)}">${esc(QTYPE_NAMES[t] || t)}</option>`).join('');
  if (!opts) { toast('所有题型都已是大题'); return; }
  $('#pe-add-section').innerHTML = `<div class="pe-add-box">
    <select id="pe-new-type">${opts}</select>
    <input id="pe-new-score" type="number" min="0.01" step="0.01" placeholder="大题总分">
    <label class="pe-score-label">小题数量
      <input id="pe-new-count" type="number" min="1" max="999" step="1" value="1">
    </label>
    <button class="btn mini primary" onclick="createPaperSection()">添加</button>
    <button class="btn mini" onclick="closeAddSection()">取消</button>
  </div>`;
}

function closeAddSection() {
  const box = $('#pe-add-section');
  if (box) box.innerHTML = '';
}

async function createPaperSection() {
  const type = $('#pe-new-type')?.value;
  const name = QTYPE_NAMES[type] || type;
  const score = peScore($('#pe-new-score')?.value);
  const count = Number($('#pe-new-count')?.value);
  if (!type) { toast('请选择题型'); return; }
  if (score <= 0) { toast('大题总分必须大于 0'); return; }
  if (!Number.isInteger(count) || count <= 0 || count > 999) { toast('小题数量需为 1~999'); return; }
  try {
    await api('/api/paper/section/create', { paperId: PE_PAPER, type, name, score, count });
    toast('大题已添加');
    closeAddSection();
    await refreshPaperEditor();
  } catch (e) { toast(e.message, 3500); }
}

async function savePaperSectionMeta(sectionId) {
  const s = (PE_DETAIL.sections || []).find(x => Number(x.Id) === Number(sectionId));
  if (!s) return;
  const name = QTYPE_NAMES[s.QType] || s.QType;
  const score = peScore(document.querySelector(`.pe-sec-score[data-id="${sectionId}"]`)?.value);
  const count = Number(document.querySelector(`.pe-sec-count[data-id="${sectionId}"]`)?.value);
  if (score <= 0) { toast('大题总分必须大于 0'); return; }
  if (!Number.isInteger(count) || count <= 0 || count > 999) { toast('小题数量需为 1~999'); return; }
  try {
    await api('/api/paper/section/meta', { paperId: PE_PAPER, sectionId, name, score, count });
    toast('大题已保存');
    await refreshPaperEditor();
  } catch (e) { toast(e.message, 3500); }
}

async function deletePaperSection(sectionId) {
  const s = (PE_DETAIL.sections || []).find(x => Number(x.Id) === Number(sectionId));
  if (!s) return;
  if (!confirm(`删除大题“${s.Name}”及其中 ${s.count || 0} 道题？`)) return;
  try {
    await api('/api/paper/section/delete', { paperId: PE_PAPER, sectionId });
    toast('大题已删除');
    await refreshPaperEditor();
  } catch (e) { toast(e.message, 3500); }
}

async function movePaperSection(sectionId, dir) {
  try {
    await api('/api/paper/section/move', { paperId: PE_PAPER, sectionId, dir });
    await refreshPaperEditor();
  } catch (e) { toast(e.message, 3500); }
}

function capturePaperSectionMeta() {
  for (const s of (PE_DETAIL.sections || [])) {
    const scoreEl = document.querySelector(`.pe-sec-score[data-id="${s.Id}"]`);
    const countEl = document.querySelector(`.pe-sec-count[data-id="${s.Id}"]`);
    if (scoreEl) {
      const sc = peScore(scoreEl.value);
      if (sc > 0) s.Score = sc;
    }
    if (countEl) {
      const cnt = Number(countEl.value);
      if (Number.isInteger(cnt) && cnt > 0) s.ItemCount = cnt;
    }
  }
}

function peSecDragStart(e, sectionId) {
  PE_DRAG_SECTION = sectionId;
  if (e.dataTransfer) {
    e.dataTransfer.effectAllowed = 'move';
    e.dataTransfer.setData('text/plain', String(sectionId));
  }
}

function peSecDragOver(e) {
  e.preventDefault();
  if (e.dataTransfer) e.dataTransfer.dropEffect = 'move';
  const sec = e.currentTarget;
  if (sec && sec.classList) sec.classList.add('drag-over');
}

function peSecDragLeave(e) {
  const sec = e.currentTarget;
  if (!sec) return;
  if (e.relatedTarget && sec.contains(e.relatedTarget)) return;
  if (sec.classList) sec.classList.remove('drag-over');
}

function peSecDragEnd() {
  PE_DRAG_SECTION = 0;
  $$('.pe-section.drag-over').forEach(x => x.classList.remove('drag-over'));
}

async function peSecDrop(e, targetId) {
  e.preventDefault();
  $$('.pe-section.drag-over').forEach(x => x.classList.remove('drag-over'));
  const fromId = PE_DRAG_SECTION;
  PE_DRAG_SECTION = 0;
  if (!fromId || fromId === targetId || !PE_DETAIL) return;

  const secs = PE_DETAIL.sections || [];
  const from = secs.findIndex(s => Number(s.Id) === Number(fromId));
  const to = secs.findIndex(s => Number(s.Id) === Number(targetId));
  if (from < 0 || to < 0) return;

  capturePaperSectionMeta();
  const moved = secs.splice(from, 1)[0];
  secs.splice(to, 0, moved);
  PE_DETAIL.sections = secs;
  renderPaperEditor();

  try {
    await api('/api/paper/section/reorder', { paperId: PE_PAPER, sectionIds: secs.map(s => Number(s.Id)) });
    toast('大题顺序已调整');
  } catch (err) {
    toast(err.message, 3500);
    try { await refreshPaperEditor(); } catch (_) { }
  }
}

function openPaperSection(sectionId) {
  PE_VIEW = 'section';
  PE_SECTION = sectionId;
  PE_PICK_LIST = [];
  PE_PICK_SELECTED.clear();
  PE_PICK_KEYWORD = '';
  renderPaperSection();
}

function backToPaperStructure() {
  PE_VIEW = 'structure';
  PE_SECTION = 0;
  const mt = $('#modal-title');
  if (mt) mt.textContent = '试卷结构 · ' + (PE_DETAIL.paper.Name || '');
  renderPaperEditor();
}

function renderPaperSection() {
  const body = $('#pe-body');
  const s = peSection();
  if (!body || !s) { backToPaperStructure(); return; }
  PE_VIEW = 'section';
  PE_SECTION = s.Id;
  const mt = $('#modal-title');
  if (mt) mt.textContent = '试卷结构 · ' + (QTYPE_NAMES[s.QType] || s.Name || '大题');
  const items = s.items || [];
  const actual = items.reduce((n, it) => n + peScore(it.Score), 0);
  const diff = Math.abs(actual - peScore(s.Score)) >= 0.01;
  const isDraft = !PE_DETAIL.paper || PE_DETAIL.paper.Status !== 'published';
  const meta = document.querySelector('#modal .pe-meta');
  if (meta) meta.classList.add('hidden');
  body.innerHTML = `
    <div class="pe-sec-edit-head">
      <div class="pe-sec-edit-title">
        <b>${esc(QTYPE_NAMES[s.QType] || s.Name)}</b>
        <span class="hint ${diff ? 'pe-bad' : ''}">总分 ${peScore(s.Score)} 分 · ${items.length} 题 · 实际 ${actual} 分${diff ? `（差 ${(actual - peScore(s.Score)).toFixed(2)}）` : ''}</span>
      </div>
      <button class="btn mini primary" onclick="openQuestionPicker()">从题库选题</button>
    </div>
    <div class="pe-sec-edit-tools">
      <span class="hint" id="pe-selected-hint">已选 0 题</span>
      <button class="btn mini danger" id="pe-batch-del" onclick="deleteSelectedPaperItems()" disabled>批量删除</button>
    </div>
    <div id="pe-pick-panel" class="pe-pick-panel hidden">
      <div class="pe-pick-head">
        <input id="pe-pick-keyword" placeholder="搜索题干" value="${esc(PE_PICK_KEYWORD)}">
        <button class="btn mini" onclick="loadPaperPicker()">搜索</button>
        <label class="pe-check-label"><input type="checkbox" id="pe-pick-all" onchange="togglePaperPickAll(this)"> 全选</label>
        <button class="btn mini primary" id="pe-add-selected" onclick="addSelectedPaperQuestions()" disabled>添加到大题</button>
      </div>
      <div id="pe-pick-list" class="pe-pick-list"></div>
    </div>
    <div class="pe-items" id="pe-item-list">${items.length ? items.map((it, ii) => `<div class="pe-item">
      <input type="checkbox" class="pe-item-check" data-id="${it.QuestionId}" onchange="updatePaperSelection()">
      <span class="pe-no">${ii + 1}</span>
      <span class="pe-stem">${paperStemPreview(it.Stem)}</span>
      <label class="pe-score-label">分值
        <input class="pe-item-score" data-id="${it.QuestionId}" type="number" min="0.01" step="0.01" value="${peScore(it.Score)}" onchange="savePaperItemScore(${it.QuestionId},this.value)">
      </label>
      <span class="pe-ops">
        <button class="btn mini" onclick="movePaperItem(${it.QuestionId},-1)" ${ii === 0 ? 'disabled' : ''}>↑</button>
        <button class="btn mini" onclick="movePaperItem(${it.QuestionId},1)" ${ii === items.length - 1 ? 'disabled' : ''}>↓</button>
        <button class="btn mini danger" onclick="deletePaperItem(${it.QuestionId})">删除</button>
      </span>
    </div>`).join('') : '<div class="empty">该大题还没有题目，从题库选题或返回结构调整</div>'}</div>
    <div id="pe-checks" class="pe-checks"></div>
    <div class="pe-footer">
      <button class="btn" onclick="backToPaperStructure()">返回试卷结构</button>
      <span class="pe-footer-actions">
        <button class="btn" onclick="balancePaperSection()">平均分配</button>
        <button class="btn" onclick="validateCurrentPaper()">校验试卷</button>
        <button class="btn primary" onclick="finishPaperEdit(${isDraft ? 'true' : 'false'})">${isDraft ? '完成组卷' : '完成并校验'}</button>
      </span>
    </div>`;
  updatePaperSelection();
  if (PE_PICK_LIST.length) renderPaperPicker();
}

async function refreshPaperEditor() {
  if (!PE_PAPER) return;
  try {
    const d = await api('/api/paper/detail?id=' + PE_PAPER, undefined, 'GET');
    PE_DETAIL = d;
    if (PE_VIEW === 'section' && peSection()) renderPaperSection();
    else renderPaperEditor();
    if (PAGE === 'compose') await loadSinglePaper();
  } catch (e) { toast('刷新试卷失败：' + e.message, 3500); }
}

async function savePaperMeta() {
  if (!PE_PAPER) return;
  const name = $('#pe-title').value.trim();
  if (!name) { toast('试卷名称不能为空'); return; }
  try {
    const d = await api('/api/paper/meta', { paperId: PE_PAPER, name });
    if (PE_DETAIL && PE_DETAIL.paper) PE_DETAIL.paper.Name = d.name;
    const mt = $('#modal-title');
    if (mt) mt.textContent = '试卷结构 · ' + d.name;
    EXAM.paperName = d.name;
    if (PAGE === 'compose') await loadSinglePaper();
    toast('试卷名称已保存');
  } catch (e) { toast(e.message, 3500); }
}

async function savePaperItemScore(questionId, value) {
  const score = peScore(value);
  if (score <= 0) { toast('题目分值必须大于 0'); renderPaperSection(); return; }
  try {
    await api('/api/paper/item/score', { paperId: PE_PAPER, questionId, score });
    await refreshPaperEditor();
  } catch (e) { toast(e.message, 3500); renderPaperSection(); }
}

async function deletePaperItem(questionId) {
  if (!confirm('从本大题删除这道题？')) return;
  try {
    await api('/api/paper/item/delete', { paperId: PE_PAPER, questionIds: [questionId] });
    toast('题目已删除');
    await refreshPaperEditor();
  } catch (e) { toast(e.message, 3500); }
}

function updatePaperSelection() {
  const n = document.querySelectorAll('.pe-item-check:checked').length;
  const el = $('#pe-selected-hint');
  if (el) el.textContent = '已选 ' + n + ' 题';
  setActionDisabled('#pe-batch-del', n === 0);
}
function syncPaperPickActions() {
  setActionDisabled('#pe-add-selected', PE_PICK_SELECTED.size === 0);
  const selectable = document.querySelectorAll('.pe-pick-check:not(:disabled)').length;
  setActionDisabled('#pe-pick-all', selectable === 0);
}

async function deleteSelectedPaperItems() {
  const ids = Array.from(document.querySelectorAll('.pe-item-check:checked')).map(x => Number(x.dataset.id));
  if (!ids.length) { toast('请先勾选要删除的题目'); return; }
  if (!confirm(`删除已选的 ${ids.length} 道题？`)) return;
  try {
    const d = await api('/api/paper/item/delete', { paperId: PE_PAPER, questionIds: ids });
    toast('已删除 ' + (d.deleted || 0) + ' 道题');
    await refreshPaperEditor();
  } catch (e) { toast(e.message, 3500); }
}

async function balancePaperSection() {
  if (!PE_SECTION) return;
  try {
    await api('/api/paper/section/balance', { paperId: PE_PAPER, sectionId: PE_SECTION });
    toast('已按大题总分平均分配');
    await refreshPaperEditor();
  } catch (e) { toast(e.message, 3500); }
}

function openQuestionPicker() {
  const panel = $('#pe-pick-panel');
  if (!panel) return;
  panel.classList.remove('hidden');
  loadPaperPicker();
}

async function loadPaperPicker() {
  const s = peSection();
  if (!s) return;
  PE_PICK_KEYWORD = ($('#pe-pick-keyword')?.value || '').trim();
  let url = `/api/q/list?folderId=-2&deleted=0&type=${encodeURIComponent(s.QType)}`;
  if (PE_PICK_KEYWORD) url += '&keyword=' + encodeURIComponent(PE_PICK_KEYWORD);
  try {
    const d = await api(url, undefined, 'GET');
    PE_PICK_LIST = d.list || [];
    renderPaperPicker();
  } catch (e) { toast('读取题库失败：' + e.message, 3500); }
}

function renderPaperPicker() {
  const box = $('#pe-pick-list');
  if (!box) return;
  const s = peSection();
  if (!s) return;
  const selected = new Set((s.items || []).map(x => Number(x.QuestionId)));
  box.innerHTML = PE_PICK_LIST.length ? PE_PICK_LIST.map(q => {
    const used = selected.has(Number(q.Id));
    const checked = PE_PICK_SELECTED.has(Number(q.Id));
    return `<div class="pe-pick-item ${used ? 'used' : ''}">
      <input type="checkbox" class="pe-pick-check" data-id="${q.Id}" ${used ? 'disabled' : ''} ${checked ? 'checked' : ''} onchange="paperPickChanged(this)">
      <span class="pe-no">${q.Id}</span>
      <span class="pe-stem">${paperStemPreview(q.Stem)}</span>
      <span class="hint">${used ? '已在本大题' : (QTYPE_NAMES[q.QType] || q.QType)}</span>
    </div>`;
  }).join('') : '<div class="empty">没有可选题的题目</div>';
  const all = $('#pe-pick-all');
  if (all) all.checked = false;
  syncPaperPickActions();
}

function paperPickChanged(el) {
  const id = Number(el.dataset.id);
  if (el.checked) PE_PICK_SELECTED.add(id); else PE_PICK_SELECTED.delete(id);
  syncPaperPickActions();
}

function togglePaperPickAll(el) {
  document.querySelectorAll('.pe-pick-check:not(:disabled)').forEach(x => {
    x.checked = el.checked;
    paperPickChanged(x);
  });
  syncPaperPickActions();
}

async function addSelectedPaperQuestions() {
  if (!PE_SECTION) return;
  const ids = Array.from(PE_PICK_SELECTED);
  if (!ids.length) { toast('请先勾选题目'); return; }
  try {
    const d = await api('/api/paper/item/add', { paperId: PE_PAPER, sectionId: PE_SECTION, questionIds: ids });
    toast('已添加 ' + (d.added || 0) + ' 题' + (d.skipped ? `，跳过 ${d.skipped} 题` : ''));
    PE_PICK_SELECTED.clear();
    PE_PICK_LIST = [];
    PE_PICK_KEYWORD = '';
    await refreshPaperEditor();
  } catch (e) { toast(e.message, 3500); }
}

async function validateCurrentPaper(closeOnPass = false) {
  try {
    const d = await api('/api/paper/validate?id=' + PE_PAPER, undefined, 'GET');
    renderPaperChecks(d.checks || []);
    if (d.pass) {
      toast('校验通过');
      if (closeOnPass) {
        closeModal();
        if (PAGE === 'compose') await loadSinglePaper();
      }
    } else {
      toast('校验未通过，请按提示修改', 3500);
    }
    return d;
  } catch (e) { toast(e.message, 3500); return null; }
}

async function finishPaperEdit(publish) {
  if (PE_VIEW === 'structure') {
    try {
      const title = $('#pe-title');
      if (!title) return;
      const name = title.value.trim();
      if (!name) { toast('试卷名称不能为空'); return; }
      if (name !== (PE_DETAIL.paper.Name || '')) {
        await api('/api/paper/meta', { paperId: PE_PAPER, name });
        PE_DETAIL.paper.Name = name;
      }
      for (const s of (PE_DETAIL.sections || [])) {
        const scoreEl = document.querySelector(`.pe-sec-score[data-id="${s.Id}"]`);
        const countEl = document.querySelector(`.pe-sec-count[data-id="${s.Id}"]`);
        if (!scoreEl || !countEl) continue;
        const secName = QTYPE_NAMES[s.QType] || s.QType;
        const secScore = peScore(scoreEl.value);
        const secCount = Number(countEl.value);
        if (secScore <= 0) { toast(`“${secName}”的大题总分必须大于 0`); return; }
        if (!Number.isInteger(secCount) || secCount <= 0 || secCount > 999) { toast(`“${secName}”的小题数量需为 1~999`); return; }
        const oldCount = Number(s.ItemCount) || Number(s.count) || 0;
        if (secName !== s.Name || secScore !== peScore(s.Score) || secCount !== oldCount) {
          await api('/api/paper/section/meta', { paperId: PE_PAPER, sectionId: s.Id, name: secName, score: secScore, count: secCount });
          s.Name = secName;
          s.Score = secScore;
          s.ItemCount = secCount;
        }
      }
      await refreshPaperEditor();
    } catch (e) { toast(e.message, 3500); return; }
  }

  const check = await validateCurrentPaper(false);
  if (!check || !check.pass) return;
  if (!publish) {
    closeModal();
    if (PAGE === 'compose') await loadSinglePaper();
    toast('校验通过');
    return;
  }

  try {
    const d = await api('/api/session/list', undefined, 'GET');
    const existing = (d.list || []).some(s => Number(s.PaperId) === Number(PE_PAPER));
    if (!existing) {
      const paperName = PE_DETAIL.paper.Name || '本次考试';
      await openParticipantPicker('create', 0, async (ids) => {
        const pub = await api('/api/paper/publish', { id: PE_PAPER });
        if (!pub.pass) throw new Error(pub.msg || '校验未通过，不能发布');
        await api('/api/session/create', {
          paperId: PE_PAPER,
          name: paperName + '考试',
          mode: 'manual',
          studentIds: ids
        });
        EXAM_PROMISE = null;
        await loadOverview();
        toast(`组卷完成，试卷已发布，已选择 ${ids.length} 名学生`, 3500);
        go('sessions');
      });
      return;
    }

    const pub = await api('/api/paper/publish', { id: PE_PAPER });
    if (!pub.pass) {
      renderPaperChecks(pub.checks || []);
      toast(pub.msg || '校验未通过，不能发布', 3500);
      return;
    }
    EXAM_PROMISE = null;
    await loadOverview();
    closeModal();
    toast('试卷已发布', 3500);
    go('sessions');
  } catch (e) { toast('完成组卷失败：' + e.message, 3500); }
}

function renderPaperChecks(checks) {
  const box = $('#pe-checks');
  if (!box) return;
  box.innerHTML = checks.map(c => `<div class="pe-check ${c.pass ? 'ok' : 'warn'}">
    <span class="pe-check-badge">${c.pass ? '通过' : '未通过'}</span>
    <b>${esc(c.name || '')}</b><span class="hint">${esc(c.msg || '')}</span>
  </div>`).join('');
}

async function movePaperItem(questionId, dir) {
  try {
    await api('/api/paper/item/move', { paperId: PE_PAPER, questionId, dir });
    await refreshPaperEditor();
  } catch (e) { toast(e.message, 3500); }
}

/* ---------- 参考学生选择 ---------- */
let PART_MODE = 'create';
let PART_SESSION = 0;
let PART_LIST = [];
let PART_SELECTED = new Set();
let PART_KEYWORD = '';
let PART_ON_CONFIRM = null;

async function openParticipantPicker(mode, sessionId, onConfirm) {
  PART_MODE = mode;
  PART_SESSION = Number(sessionId || 0);
  PART_LIST = [];
  PART_SELECTED = new Set();
  PART_KEYWORD = '';
  PART_ON_CONFIRM = onConfirm;
  const isCreate = mode === 'create';
  showModal(isCreate ? '选择参考学生' : '添加学生到本次考试', `
    <div class="hint" id="part-hint">${isCreate
      ? '只有选中的学生可以登录本次考试。创建后还可以在考试页继续添加。'
      : '只显示尚未在本次考试名单中的学生；添加后本次考试开始/结束时间不变。'}</div>
    <div class="pe-pick-head">
      <input id="part-keyword" placeholder="搜索学号、姓名或班级" oninput="partFilter(this.value)">
      <button type="button" class="btn mini" id="btn-part-all" onclick="togglePartAll()">全选 / 取消</button>
      <span class="hint" id="part-count">已选 0 人</span>
    </div>
    <div id="part-list" class="pe-pick-list" style="max-height:52vh"></div>
    <div class="btn-row">
      <button type="button" class="btn primary" id="btn-part-confirm" onclick="confirmParticipantPicker()" disabled>${isCreate ? '确认并创建考试' : '加入本次考试'}</button>
      <button type="button" class="btn" onclick="closeModal()">取消</button>
    </div>`, true);
  await loadParticipantCandidates();
}

async function loadParticipantCandidates() {
  const box = $('#part-list'), hint = $('#part-hint');
  if (!box) return;
  box.innerHTML = '<div class="empty">加载中…</div>';
  try {
    let list = (await api('/api/student/list?deleted=0', undefined, 'GET')).list || [];
    if (PART_MODE === 'add') {
      const mon = await api('/api/session/monitor?sessionId=' + PART_SESSION, undefined, 'GET');
      const existing = new Set((mon.list || []).map(x => String(x.Code)));
      list = list.filter(s => !existing.has(String(s.Code)));
    }
    PART_LIST = list;
    renderParticipantList();
    if (hint) hint.textContent = PART_MODE === 'create'
      ? `共 ${PART_LIST.length} 名在册学生，请选择本次考试参考学生；可搜索或点“全选 / 取消”。`
      : `共有 ${PART_LIST.length} 名可添加学生；添加后考试时间不变。`;
  } catch (e) {
    box.innerHTML = '<div class="empty">读取学生失败：' + esc(e.message) + '</div>';
  }
}

function renderParticipantList() {
  const box = $('#part-list');
  if (!box) return;
  const kw = PART_KEYWORD.trim().toLowerCase();
  const list = PART_LIST.filter(s => {
    if (!kw) return true;
    return [s.Code, s.Name, s.SysClass, s.ClassName].some(x => String(x || '').toLowerCase().includes(kw));
  });
  box.innerHTML = list.length ? list.map(s => `<div class="pe-pick-item">
    <input type="checkbox" class="part-check" data-id="${Number(s.Id)}" ${PART_SELECTED.has(Number(s.Id)) ? 'checked' : ''} onchange="partChanged(this)">
    <span class="pe-no">${esc(s.Code)}</span>
    <span class="pe-stem">${esc(s.Name)}<span class="hint">　${esc(s.SysClass || s.ClassName || '未分班')}</span></span>
  </div>`).join('') : '<div class="empty">没有符合条件的学生</div>';
  updatePartCount();
}

function partChanged(el) {
  const id = Number(el.dataset.id);
  if (!Number.isFinite(id)) return;
  if (el.checked) PART_SELECTED.add(id); else PART_SELECTED.delete(id);
  updatePartCount();
}

function partFilter(value) {
  PART_KEYWORD = value || '';
  renderParticipantList();
}

function togglePartAll() {
  const kw = PART_KEYWORD.trim().toLowerCase();
  const visible = PART_LIST.filter(s => {
    if (!kw) return true;
    return [s.Code, s.Name, s.SysClass, s.ClassName].some(x => String(x || '').toLowerCase().includes(kw));
  });
  if (!visible.length) return;
  const all = visible.every(s => PART_SELECTED.has(Number(s.Id)));
  visible.forEach(s => {
    const id = Number(s.Id);
    if (all) PART_SELECTED.delete(id); else PART_SELECTED.add(id);
  });
  renderParticipantList();
}

function updatePartCount() {
  const el = $('#part-count');
  if (el) el.textContent = '已选 ' + PART_SELECTED.size + ' 人';
  setActionDisabled('#btn-part-confirm', PART_SELECTED.size === 0);
  setActionDisabled('#btn-part-all', PART_LIST.length === 0);
}

async function confirmParticipantPicker() {
  const ids = Array.from(PART_SELECTED).map(Number).filter(Number.isFinite);
  if (!ids.length) { toast('请至少选择一名学生'); return; }
  if (typeof PART_ON_CONFIRM !== 'function') return;
  try {
    await PART_ON_CONFIRM(ids);
    closeModal();
  } catch (e) { toast((e.message || '操作失败'), 3500); }
}

async function openAddStudents(sessionId) {
  const id = Number(sessionId || EXAM.sessionId || 0);
  if (!id) { toast('尚未初始化考试'); return; }
  await ensureExam();
  await openParticipantPicker('add', id, async (ids) => {
    const d = await api('/api/session/addstudents', { sessionId: id, studentIds: ids });
    toast(`已添加 ${d.added} 人` + (d.skipped ? `，跳过 ${d.skipped} 人` : '') + '；考试时间不变', 3500);
    await loadExamPanel();
  });
}

/* ---------- 考试 ---------- */
function dtLocal(v) {
  const s = String(v == null ? '' : v).trim();
  return s ? s.replace(' ', 'T').slice(0, 16) : '';
}
function pad2(n) { return n < 10 ? '0' + n : String(n); }
function fmtRemain(sec) {
  sec = Number(sec);
  if (sec < 0) return '不限时';
  const m = Math.floor(sec / 60), s = sec % 60;
  return pad2(m) + ':' + pad2(s);
}
function sessionTimeHtml(s) {
  if (['prep', 'scheduled'].includes(s.Status)) {
    return `<div class="exam-time-edit">
      <input class="exam-time" id="exam-start" type="datetime-local" value="${esc(dtLocal(s.StartAt))}">
      <span class="hint">→</span>
      <input class="exam-time" id="exam-end" type="datetime-local" value="${esc(dtLocal(s.EndAt))}">
      <button class="btn mini" onclick="saveExamSchedule(${s.Id})">保存时间</button>
      <span class="hint">保存后到开始时间自动开考</span>
    </div>`;
  }
  if (s.Status === 'paused') {
    return `<span>${esc(s.StartAt || '未开始')}　→　已暂停，剩余 <b>${fmtRemain(Number(s.PausedRemainingSec))}</b>，继续后计时</span>`;
  }
  const extra = Number(s.ExtraMinutes) > 0 ? `　<span class="hint">已延时 ${Number(s.ExtraMinutes)} 分钟</span>` : '';
  return `<span>${esc(s.StartAt || '未开始')}　→　${esc(s.EndAt || '不限时')}${extra}</span>`;
}
function examActions(s) {
  let h = '';
  if (['prep', 'scheduled'].includes(s.Status)) h += `<button class="btn mini primary" onclick="startSession(${s.Id})">开始考试</button> `;
  if (s.Status === 'running') h += `<button class="btn mini" onclick="pauseSession(${s.Id})">暂停考试</button> `;
  if (s.Status === 'paused') h += `<button class="btn mini primary" onclick="resumeSession(${s.Id})">继续考试</button> `;
  if (['running', 'paused'].includes(s.Status)) {
    h += `<button class="btn mini" onclick="openExtendExam(${s.Id})">延时</button> `;
    h += `<button class="btn mini danger" onclick="finishSession(${s.Id})">结束考试</button> `;
  }
  if (['prep', 'scheduled', 'running', 'paused'].includes(s.Status)) h += `<button class="btn mini" onclick="openAddStudents(${s.Id})">添加学生</button> `;
  h += `<button class="btn mini" onclick="monitor(${s.Id},'${esc(s.Name)}')">监考</button> `;
  if (['finished', 'archived', 'cleared'].includes(s.Status)) h += `<button class="btn mini" onclick="restartSession(${s.Id})">重新准备</button> `;
  return h;
}

async function loadExamPanel() {
  try {
    await ensureExam();
    const d = await api('/api/session/list', undefined, 'GET');
    const s = (d.list || [])[0];
    if (!s) {
      $('#exam-panel').innerHTML = '<div class="empty">尚未初始化考试</div>';
      const emptyBar = $('#exam-cheat-bar');
      if (emptyBar) emptyBar.classList.add('hidden');
      MONITOR_ID = 0;
      MONITOR_NAME = '';
      MONITOR_STATUS = '';
      stopMonitorPolling();
      syncExamActionState();
      return;
    }
    EXAM.sessionId = Number(s.Id);
    EXAM.sessionName = s.Name || '';
    EXAM.sessionStatus = s.Status || '';
    EXAM.students = Number(s.Students || 0);
    EXAM.submitted = Number(s.Submitted || 0);
    CUR_SESSION = EXAM.sessionId;
    if (!MONITOR_SWITCH_BUSY) {
      const cheatVal = s.CheatMonitorEnabled;
      MONITOR_CHEAT_ON = !(cheatVal === false || Number(cheatVal) === 0);
    }
    const examCheatBar = $('#exam-cheat-bar');
    if (examCheatBar) examCheatBar.classList.remove('hidden');
    syncExamActionState();
    $('#exam-panel').innerHTML = `<div style="display:grid;grid-template-columns:120px 1fr;gap:10px 18px;align-items:baseline;padding:4px 2px 14px">
      <span class="hint">本次考试</span><span><b style="font-size:16px">${esc(s.Name)}</b>　${statusBadge(s.Status)}</span>
      <span class="hint">试卷</span><span>${esc(s.PaperName)}</span>
      <span class="hint">考试码</span><span style="font-family:Consolas,monospace">${esc(s.Code || '未生成')}</span>
      <span class="hint">时间</span><span>${sessionTimeHtml(s)}</span>
      <span class="hint">人数</span><span>${s.Students} 人，已交卷 ${s.Submitted} 人${Number(s.Absent) ? `，缺考 <b>${s.Absent}</b> 人` : ''}</span>
      ${s.ExamArchiveAt ? `<span class="hint">考试完成</span><span>${esc(s.ExamArchiveAt)}　<span class="badge ok">已保存</span></span>` : ''}
      ${s.ReviewArchiveAt ? `<span class="hint">评阅完成</span><span>${esc(s.ReviewArchiveAt)}　<span class="badge ok">已保存</span></span>` : ''}
    </div>
    <div class="btn-row" style="border-top:1px solid #f0f1f3;padding-top:12px">${examActions(s)}</div>`;
    renderCheatMonitorSwitch();
    syncExamActionState();
    if (window.__examRefresh) { clearTimeout(window.__examRefresh); window.__examRefresh = null; }
    startExamNoticePolling(s.Id);
    if (s.Status === 'scheduled') {
      window.__examRefresh = setTimeout(() => { if (PAGE === 'sessions') loadExamPanel(); }, 8000);
    } else if (s.Status === 'running' || s.Status === 'paused' || s.Status === 'finished') {
      window.__examRefresh = setTimeout(() => { if (PAGE === 'sessions') loadExamPanel(); }, 6000);
    }
  } catch (e) { $('#exam-panel').innerHTML = '<div class="empty">读取考试失败：' + esc(e.message) + '</div>'; syncExamActionState(); }
}

async function saveExamSchedule(id) {
  id = Number(id || EXAM.sessionId || 0);
  const start = $('#exam-start') ? $('#exam-start').value : '';
  const end = $('#exam-end') ? $('#exam-end').value : '';
  if (!start || !end) { toast('请同时填写开始时间和结束时间'); return; }
  try {
    const d = await api('/api/session/schedule', { sessionId: id, startAt: start, endAt: end });
    toast(d.msg || '考试时间已保存', 3500);
    await loadExamPanel();
  } catch (e) { toast(e.message); }
}

async function pauseSession(id) {
  id = Number(id || EXAM.sessionId || 0);
  if (!confirm('暂停本次考试？所有考生将锁定作答，计时暂停。')) return;
  try { await api('/api/session/pause', { sessionId: id }); toast('考试已暂停'); await loadExamPanel(); } catch (e) { toast(e.message); }
}

async function resumeSession(id) {
  id = Number(id || EXAM.sessionId || 0);
  try { await api('/api/session/resume', { sessionId: id }); toast('考试已继续'); await loadExamPanel(); } catch (e) { toast(e.message); }
}

function openExtendExam(id) {
  const paused = ['paused'].includes(EXAM.sessionStatus);
  showModal('延长考试时间', `
    <div class="form-grid">
      <div class="field"><label>延长分钟</label><input id="ext-min" type="number" min="1" max="600" value="10"></div>
    </div>
    <div class="hint" style="margin-top:10px">${paused ? '暂停期间延长，继续后按新的剩余时间计时。' : '延长后结束时间顺延，考试端会自动刷新倒计时。'}</div>
    <div class="btn-row" style="justify-content:flex-end;margin-top:14px">
      <button class="btn" onclick="closeModal()">取消</button>
      <button class="btn primary" onclick="doExtendExam(${id})">确定延时</button>
    </div>`);
}

async function doExtendExam(id) {
  const el = $('#ext-min');
  const minutes = Number(el ? el.value : 0);
  if (!minutes || minutes < 1 || minutes > 600) { toast('请输入 1～600 之间的分钟数'); return; }
  try {
    const d = await api('/api/session/extend', { sessionId: id, minutes });
    closeModal();
    toast(d.msg || ('已延长 ' + minutes + ' 分钟'), 3500);
    await loadExamPanel();
  } catch (e) { toast(e.message); }
}

async function genCode(id) {
  try {
    id = Number(id || EXAM.sessionId || 0);
    if (!id) { toast('尚未初始化考试'); return; }
    const d = await api('/api/session/code', { sessionId: id });
    showModal('本次考试码', `
      <div class="code-big">${esc(d.code)}</div>
      <div class="code-meta">服务器 ${esc(d.ip)}:${d.port}<br>
      15 位考试码，重置考试后自动更换；考试端输入后连接。</div>
      <div class="hint" style="margin-top:14px;text-align:center">旧版 12 位码在本次升级后仍可识别；更换服务器地址后需重新生成。</div>`);
    loadExamPanel();
  } catch (e) { toast(e.message); }
}
async function startSession(id) {
  id = Number(id || EXAM.sessionId || 0);
  if (!id) { toast('尚未初始化考试'); return; }
  if (!confirm('开始本次考试？所有考生将同步进入答题。')) return;
  try { await api('/api/session/start', { sessionId: id }); toast('考试已开始'); loadExamPanel(); } catch (e) { toast(e.message); }
}
async function finishSession(id) {
  id = Number(id || EXAM.sessionId || 0);
  if (!id) { toast('尚未初始化考试'); return; }
  if (!confirm('结束并强制收卷？以服务端最后收到的作答为准。')) return;
  try { await api('/api/session/finish', { sessionId: id }); toast('已收卷，将自动判分'); loadExamPanel(); } catch (e) { toast(e.message); }
}
async function restartSession(id) {
  id = Number(id || EXAM.sessionId || 0);
  if (!id) { toast('尚未初始化考试'); return; }
  if (!confirm('清空本次考试作答、评分和快照，保留试卷和考生？')) return;
  try {
    await api('/api/session/restart', { sessionId: id });
    toast('已重新准备，可以开始考试');
    await loadExamPanel();
  } catch (e) { toast('重新准备失败：' + e.message); }
}
async function loadMonitorPage() {
  try {
    const d = await api('/api/overview', undefined, 'GET');
    applyExam(d);
    const s = d.currentSession || {};
    const sid = Number(s.Id || 0);
    if (MONITOR_ID !== sid) {
      MONITOR_LAST_ALERT = 0;
      resetMonitorMessages();
    }
    MONITOR_ID = sid;
    MONITOR_NAME = s.Name || '';
    MONITOR_STATUS = s.Status || '';
    renderMonitorMessageButton();
    $('#mon-title').textContent = sid ? MONITOR_NAME : '尚未初始化考试';
    syncExamActionState();
    if (!sid) {
      MONITOR_DATA = [];
      MONITOR_ALERTS = [];
      renderMonitorMessageButton();
      renderMonitorTable();
      stopMonitorPolling();
      return;
    }
    if (PAGE !== 'monitor') return;
    await loadMonitor();
    startMonitorPolling();
  } catch (e) {
    toast('读取监考数据失败：' + e.message, 3500);
  }
}

/* 考试页的“监考”按钮：切到左侧独立监考页 */
function monitor(id, name) {
  id = Number(id || 0);
  if (!id) return;
  if (MONITOR_ID !== id) {
    MONITOR_LAST_ALERT = 0;
    resetMonitorMessages();
  }
  MONITOR_ID = id;
  MONITOR_NAME = name || '';
  CUR_SESSION = id;
  go('monitor');
}

function startMonitorPolling() {
  stopMonitorPolling();
  MONITOR_TIMER = setInterval(() => { loadMonitor(true); }, 5000);
}

function stopMonitorPolling() {
  if (MONITOR_TIMER) { clearInterval(MONITOR_TIMER); MONITOR_TIMER = null; }
}

function hideMonitorAlert() {
  if (MONITOR_ALERT_TIMER) { clearTimeout(MONITOR_ALERT_TIMER); MONITOR_ALERT_TIMER = null; }
  const el = $('#monitor-alert');
  if (el) el.classList.add('hidden');
}

function resetMonitorMessages() {
  MONITOR_ALERTS = [];
  MONITOR_BEHAVIOR_CACHE = {};
  MONITOR_BEHAVIOR_STUDENT = 0;
  MONITOR_BEHAVIOR_STUDENT_NAME = '';
  hideMonitorAlert();
  renderMonitorMessageButton();
}

function updateMonitorAlerts(alerts) {
  MONITOR_ALERTS = (alerts || []).slice().sort((a, b) => Number(b.Id || 0) - Number(a.Id || 0));
  renderMonitorMessageButton();
}

function renderMonitorMessageButton() {
  const btn = $('#btn-monitor-msg');
  const badge = $('#monitor-msg-count');
  if (!btn || !badge) return;
  const n = MONITOR_ALERTS.length;
  btn.disabled = !MONITOR_ID;
  badge.classList.toggle('hidden', n === 0);
  badge.textContent = n > 99 ? '99+' : String(n);
  btn.title = n > 0 ? ('有 ' + n + ' 条未读作弊或异常信息') : '暂无未读作弊或异常信息';
}

function openMonitorMessages() {
  if (!MONITOR_ID) return;
  const list = MONITOR_ALERTS || [];
  const body = list.length
    ? `<div class="monitor-msg-summary">未读作弊或异常信息 ${list.length} 条</div>
       <div class="monitor-msg-list">${list.map(a => `
         <div class="monitor-msg-item">
           <div class="monitor-msg-head"><b>${esc(a.Name || '')}（${esc(a.Code || '')}）</b><span>${esc(a.Ts || '')}</span></div>
           <div class="monitor-msg-type">${esc(a.BType || '')}</div>
           ${a.Detail ? `<div class="monitor-msg-detail">${esc(a.Detail)}</div>` : ''}
         </div>`).join('')}</div>
       <div class="monitor-msg-actions"><button class="btn primary" onclick="ackAllMonitorAlerts()">一键已阅</button></div>`
    : `<div class="empty">暂无未读作弊或异常信息</div>
       <div class="monitor-msg-actions"><button class="btn" disabled>一键已阅</button></div>`;
  showModal('系统消息', body, true);
}

async function ackAllMonitorAlerts() {
  if (!MONITOR_ID || MONITOR_MSG_BUSY) return;
  MONITOR_MSG_BUSY = true;
  try {
    await api('/api/session/alert/ack-all', { sessionId: MONITOR_ID });
    updateMonitorAlerts([]);
    hideMonitorAlert();
    closeModal();
    toast('系统消息已全部标记为已阅', 2600);
  } catch (e) {
    toast('标记已阅失败：' + e.message, 3500);
  } finally {
    MONITOR_MSG_BUSY = false;
  }
}

function paintCheatSwitch(btn, text, bar, desc) {
  if (btn) {
    btn.classList.toggle('on', MONITOR_CHEAT_ON);
    btn.setAttribute('aria-pressed', MONITOR_CHEAT_ON ? 'true' : 'false');
    btn.disabled = MONITOR_SWITCH_BUSY;
    btn.title = MONITOR_CHEAT_ON
      ? '已开启：检测浏览器、文档、USB、远程控制、通讯软件、虚拟机和人工智能客户端'
      : '已关闭：不启动上述环境检测，也不自动锁定答题';
  }
  if (bar) bar.classList.toggle('off', !MONITOR_CHEAT_ON);
  if (desc) desc.textContent = MONITOR_CHEAT_ON
    ? '浏览器、文档、USB、远程控制、通讯软件、虚拟机、人工智能客户端检测'
    : '本次考试环境检测已停止，不会因上述行为自动锁定';
  if (text) {
    text.textContent = MONITOR_SWITCH_BUSY ? '处理中' : (MONITOR_CHEAT_ON ? '已开启' : '已关闭');
    text.className = 'monitor-switch-text' + (MONITOR_SWITCH_BUSY ? ' busy' : (MONITOR_CHEAT_ON ? ' on' : ' off'));
  }
}

function renderCheatMonitorSwitch() {
  paintCheatSwitch($('#btn-cheat-monitor'), $('#cheat-monitor-text'), $('#monitor-cheat-bar'), $('#cheat-monitor-desc'));
  paintCheatSwitch($('#btn-exam-cheat-monitor'), $('#exam-cheat-monitor-text'), $('#exam-cheat-bar'), $('#exam-cheat-monitor-desc'));
}

async function toggleCheatMonitor(sessionId) {
  const targetId = Number(sessionId || MONITOR_ID || EXAM.sessionId || 0);
  if (!targetId) { toast('请先打开考试'); return; }
  if (MONITOR_SWITCH_BUSY) return;
  const next = !MONITOR_CHEAT_ON;
  if (!next && !confirm('关闭本次考试作弊监控？\n关闭后考试端不再检测浏览器、文档、USB、远程控制、通讯软件、虚拟机和人工智能客户端，也不会因此自动锁定答题。\n中途退出和登录别人账号仍会按“异常作弊选项”记录。')) return;
  MONITOR_SWITCH_BUSY = true;
  renderCheatMonitorSwitch();
  try {
    const d = await api('/api/session/cheat-monitor', { sessionId: targetId, enabled: next });
    MONITOR_CHEAT_ON = d.cheatMonitor !== false;
    toast(d.msg || (MONITOR_CHEAT_ON ? '作弊监控已开启' : '作弊监控已关闭'), 3500);
  } catch (e) {
    toast('切换作弊监控失败：' + e.message);
  } finally {
    MONITOR_SWITCH_BUSY = false;
    renderCheatMonitorSwitch();
  }
}

function startExamNoticePolling(sessionId) {
  stopExamNoticePolling();
  if (!sessionId) return;
  loadExamNotices(sessionId);
  EXAM_NOTICE_TIMER = setInterval(() => { loadExamNotices(sessionId); }, 5000);
}

function stopExamNoticePolling() {
  if (EXAM_NOTICE_TIMER) { clearInterval(EXAM_NOTICE_TIMER); EXAM_NOTICE_TIMER = null; }
}

async function loadExamNotices(sessionId) {
  if (!sessionId) return;
  try {
    const d = await api('/api/session/notices?sessionId=' + sessionId, undefined, 'GET');
    await processSessionNotices(d.list || []);
  } catch (e) { }
}

async function processSessionNotices(notices) {
  if (!notices || !notices.length) return;
  for (const n of notices) {
    const id = Number(n.Id || 0);
    if (!id) continue;
    toast(n.Message || n.Kind || '系统提示', 6000);
    try { await api('/api/session/notice/ack', { id }); } catch (e) { }
  }
}

async function loadMonitor(silent) {
  if (!MONITOR_ID) return;
  try {
    const d = await api('/api/session/monitor?sessionId=' + MONITOR_ID, undefined, 'GET');
    updateMonitorAlerts(d.alerts || []);
    renderMonitor(d);
    processMonitorAlerts(d.alerts || []);
    processSessionNotices(d.notices || []);
  } catch (e) {
    if (!silent) toast(e.message);
  }
}

function renderMonitor(d) {
  if (!MONITOR_SWITCH_BUSY) {
    MONITOR_CHEAT_ON = d && d.cheatMonitor === false ? false : true;
    renderCheatMonitorSwitch();
  }
  const s = (d && d.session) || {};
  MONITOR_STATUS = String(s.Status || '');
  MONITOR_SESSION = s;
  MONITOR_DATA = (d && d.list) || [];
  renderMonitorHold();
  renderMonitorTable();
}

function onMonitorSearch(value) {
  MONITOR_SEARCH = String(value || '');
  renderMonitorTable();
}

function monitorStudentKind(s) {
  if (Number(s.CheatCount || 0) > 0) return 'cheat';
  if (Number(s.AnomalyCount || 0) > 0) return 'anomaly';
  if (!Number(s.Submitted || 0) && !s.LastSeen) return 'unlogged';
  return 'normal';
}

function monitorAttentionAt(s) {
  const cheat = String(s.FirstCheatAt || '');
  const anomaly = String(s.FirstAnomalyAt || '');
  if (cheat && anomaly) return cheat < anomaly ? cheat : anomaly;
  if (cheat) return cheat;
  if (anomaly) return anomaly;
  if (monitorStudentKind(s) === 'unlogged') return String(s.JoinedAt || '0000');
  return '9999';
}

function monitorCodeCompare(a, b) {
  return String(a.Code || '').localeCompare(String(b.Code || ''), 'zh-CN', { numeric: true, sensitivity: 'base' });
}

function sortMonitorRows(list) {
  const flagged = [];
  const normal = [];
  const rank = { cheat: 0, anomaly: 1, unlogged: 2, normal: 3 };
  for (const s of list || []) (monitorStudentKind(s) === 'normal' ? normal : flagged).push(s);
  flagged.sort((a, b) => {
    const ta = monitorAttentionAt(a), tb = monitorAttentionAt(b);
    if (ta !== tb) return ta < tb ? -1 : 1;
    const ra = rank[monitorStudentKind(a)], rb = rank[monitorStudentKind(b)];
    return ra - rb || monitorCodeCompare(a, b);
  });
  normal.sort(monitorCodeCompare);
  return flagged.concat(normal);
}

function renderMonitorTable() {
  const all = MONITOR_DATA || [];
  const q = String(MONITOR_SEARCH || '').trim().toLowerCase();
  const filtered = q ? all.filter(s =>
    String(s.Code || '').toLowerCase().includes(q) ||
    String(s.Name || '').toLowerCase().includes(q)
  ) : all;
  const list = sortMonitorRows(filtered);
  const canToggle = MONITOR_STATUS === 'running' || MONITOR_STATUS === 'paused';
  const rows = list.map(s => {
    const id = Number(s.StudentId || 0);
    const locked = Number(s.Locked) > 0;
    const busy = MONITOR_LOCK_BUSY.has(id);
    const kind = monitorStudentKind(s);
    const rowCls = 'mon-' + kind;
    const canDetail = kind !== 'normal' && id;
    const codeHtml = canDetail
      ? `<a class="mon-link" href="#" title="查看该生异常情况" onclick="openStudentBehaviors(${id});return false;">${esc(s.Code)}</a>`
      : esc(s.Code);
    const nameHtml = canDetail
      ? `<a class="mon-link" href="#" title="查看该生异常情况" onclick="openStudentBehaviors(${id});return false;">${esc(s.Name)}</a>`
      : esc(s.Name);
    let state = Number(s.Absent) ? '<span class="badge bad">缺考</span>'
      : (s.Submitted ? '<span class="badge ok">已交卷</span>'
      : (s.LastSeen ? '<span class="badge warn">作答中</span>' : '<span class="badge">未登录</span>'));
    if (Number(s.Lost || 0)) state = '<span class="badge bad">已判失联</span>';
    else if (isOfflineRow(s)) state = '<span class="badge bad">失联 ' + fmtGap(s.OfflineSec) + '</span>';
    if (locked) {
      const manual = String(s.LockReason || '') === '监考教师停考';
      state += ' <span class="badge bad">' + (manual ? '已停考' : '已锁定') + '</span>';
    }
    let op = '';
    if (canToggle && id && isJudgeableOffline(s)) {
      op += `<button class="btn mini" onclick="judgeLost(${id},'submit')" title="按交卷处理：用服务端已收到的作答判分归档">按交卷</button>
             <button class="btn mini danger" onclick="judgeLost(${id},'lost')" title="按失联处理：标记失联，按已收作答判分">按失联</button> `;
    }
    if (canToggle && id) {
      const label = busy ? '处理中' : (locked ? '继续' : '停考');
      const cls = locked ? 'primary' : 'danger';
      const title = locked ? '解除锁定，恢复该生答题' : '锁定该生客户端，暂停答题';
      op += `<button class="btn mini ${cls}" ${busy ? 'disabled' : ''} title="${title}" onclick="setStudentLock(${id},${locked ? 0 : 1})">${label}</button>`;
    }
    if (!op) op = '<span class="hint">—</span>';
    return `<tr class="${rowCls}">
      <td>${codeHtml}</td><td>${nameHtml}</td><td>${esc(s.Major || '')}</td><td>${esc(s.ClassName || '')}</td>
      <td>${state}</td>
      <td>${s.Answered}</td><td>${s.Violations}</td><td>${fmtScore(s.TotalScore)}</td>
      <td class="hint">${esc(s.LastSeen || '—')}</td><td>${op}</td></tr>`;
  }).join('');
  const countEl = $('#monitor-count');
  if (countEl) countEl.textContent = all.length ? (q ? `显示 ${list.length}/${all.length} 人` : `共 ${all.length} 人`) : '';
  const empty = q ? '没有匹配的学号或姓名' : '暂无参加考试的学生';
  $('#monitor-list').innerHTML = `<table><thead><tr><th>学号</th><th>姓名</th><th>专业</th><th>班级</th><th>状态</th><th>已答题数</th><th>违规记录</th><th>得分</th><th>最后心跳</th><th>操作</th></tr></thead><tbody>${rows || `<tr><td colspan="10" class="empty">${empty}</td></tr>`}</tbody></table>`;
}

// ==================== 断联挂起与失联判决 ====================

function monitorUnsubmitted() {
  return (MONITOR_DATA || []).filter(s => !Number(s.Submitted || 0) && !Number(s.Absent || 0));
}

/* 已失联：未交卷、未缺考，且（已被教师判为失联，或超过 60 秒没有心跳） */
function isOfflineRow(s) {
  return !Number(s.Submitted || 0) && !Number(s.Absent || 0)
    && (Number(s.Lost || 0) > 0 || Number(s.OfflineSec || 0) > 60);
}

/* 还等着教师判决的失联考生：已失联但尚未判决 */
function isJudgeableOffline(s) {
  return isOfflineRow(s) && !Number(s.Lost || 0);
}

function fmtGap(sec) {
  sec = Number(sec || 0);
  if (sec <= 0) return '—';
  if (sec < 60) return sec + ' 秒';
  const m = Math.floor(sec / 60);
  if (m < 60) return m + ' 分钟';
  return Math.floor(m / 60) + ' 小时 ' + (m % 60) + ' 分';
}

function renderMonitorHold() {
  const el = $('#monitor-hold');
  if (!el) return;
  const s = MONITOR_SESSION || {};
  const pending = Number(s.EndPending || 0) > 0;
  const unsub = monitorUnsubmitted();
  const offline = unsub.filter(isOfflineRow);
  const judgeable = unsub.filter(isJudgeableOffline);
  // 全部未交卷者都已失联、且还有人等着判决时，才给统一处理的入口
  const allOffline = unsub.length > 0 && offline.length === unsub.length && judgeable.length > 0;

  const sig = (pending ? 1 : 0) + '|' + unsub.length + '|' + offline.length + '|' + judgeable.length + '|' + String(s.EndHoldReason || '');
  if (el.dataset.sig === sig) return; // 只在不改变内容时保留输入框里已填的数字
  el.dataset.sig = sig;

  let html = '';
  if (pending) {
    html += `<div class="mh-row"><b class="mh-title">服务端中断，原结束时间已作废</b>
      <span class="hint">${esc(s.EndHoldReason || '')}${s.EndHoldSince ? '，恢复于 ' + esc(s.EndHoldSince) : ''}</span></div>
      <div class="mh-row hint">在你确定新的结束时间之前，所有客户端保持可作答，不会自动收卷。</div>
      <div class="mh-row">
        <label>再延长 <input id="mh-minutes" class="w80" type="number" min="1" max="600" value="30"> 分钟</label>
        <button class="btn primary" onclick="holdExtend()">确定延长</button>
        <label>或指定结束时刻 <input id="mh-endat" type="datetime-local" class="w220"></label>
        <button class="btn primary" onclick="holdEndAt()">确定时刻</button>
        <button class="btn" onclick="holdFinish()">按已收到的作答直接收卷</button>
      </div>`;
  }
  if (offline.length) {
    html += `<div class="mh-row"><b class="mh-title">未交卷 ${unsub.length} 人，其中 ${offline.length} 人已失联</b>
      <span class="hint">超过 60 秒没有心跳且未交卷即判为失联。请先确认是大面积断网还是个别关机。</span></div>`;
    if (allOffline) {
      html += `<div class="mh-row hint">全部未交卷的客户端都已失联，可以统一处理：</div>
        <div class="mh-row">
          <button class="btn" onclick="judgeAllLost('submit')">全部按交卷处理</button>
          <button class="btn danger" onclick="judgeAllLost('lost')">全部按失联处理</button>
        </div>`;
    }
  }
  if (!html) { el.classList.add('hidden'); el.innerHTML = ''; return; }
  el.classList.remove('hidden');
  el.innerHTML = html;
}

async function holdExtend() {
  const el = $('#mh-minutes');
  const min = Number((el && el.value) || 0);
  if (!(min >= 1 && min <= 600)) { toast('请输入 1～600 分钟'); return; }
  if (!confirm(`确定把本场考试再延长 ${min} 分钟？\n确定后断联挂起解除，所有客户端恢复计时。`)) return;
  try {
    await api('/api/session/extend', { sessionId: MONITOR_ID, minutes: min });
    toast('已延长 ' + min + ' 分钟');
    await loadMonitor();
  } catch (e) { toast(e.message); }
}

async function holdEndAt() {
  const el = $('#mh-endat');
  const v = String((el && el.value) || '').trim();
  if (!v) { toast('请选择结束时刻'); return; }
  const at = v.replace('T', ' ');
  if (!confirm(`确定把结束时间定为 ${at}？\n确定后断联挂起解除，所有客户端按新时间计时。`)) return;
  try {
    await api('/api/session/endat', { sessionId: MONITOR_ID, endAt: at + (at.length === 16 ? ':00' : '') });
    toast('已设置结束时间');
    await loadMonitor();
  } catch (e) { toast(e.message); }
}

async function holdFinish() {
  if (!confirm('立即收卷？\n将按服务端已收到的作答判分并归档，未作答部分按未答处理。')) return;
  try {
    await api('/api/session/finish', { sessionId: MONITOR_ID });
    toast('已收卷');
    await loadMonitor();
  } catch (e) { toast(e.message); }
}

function lostEvidenceText(s) {
  return `学号 ${s.Code}　${s.Name}\n最后在线：${s.LastSeen || '从未上线'}\n已答：${s.Answered} 题`;
}

async function judgeLost(studentId, action) {
  const s = (MONITOR_DATA || []).find(x => Number(x.StudentId) === Number(studentId));
  if (!s) return;
  const label = action === 'submit' ? '按交卷处理' : '按失联处理';
  const tail = action === 'submit'
    ? '将用服务端已收到的作答判分并归档，同时下发清除指令。'
    : '将标记为失联，按已收到的作答判分，违规记录不追加，本机证据保留。';
  if (!confirm(`对 ${s.Name} 执行「${label}」？\n\n${lostEvidenceText(s)}\n\n${tail}`)) return;
  try {
    await api('/api/session/lost', { sessionId: MONITOR_ID, studentId, action });
    toast('已' + label);
    await loadMonitor();
  } catch (e) { toast(e.message); }
}

async function judgeAllLost(action) {
  const rows = monitorUnsubmitted().filter(isJudgeableOffline);
  if (!rows.length) return;
  const label = action === 'submit' ? '按交卷处理' : '按失联处理';
  const detail = rows.slice(0, 8).map(r => `${r.Code} ${r.Name}（已答 ${r.Answered} 题，最后在线 ${r.LastSeen || '—'}）`).join('\n');
  if (!confirm(`对全部 ${rows.length} 名失联考生执行「${label}」？\n\n${detail}${rows.length > 8 ? '\n…' : ''}\n\n${action === 'submit' ? '全部按已收到的作答判分归档。' : '全部标记失联，按已收到的作答判分，不追加违规。'}`)) return;
  try {
    const res = await api('/api/session/lost', { sessionId: MONITOR_ID, action, studentIds: rows.map(r => Number(r.StudentId)) });
    toast((res && res.msg) || '已处理');
    await loadMonitor();
  } catch (e) { toast(e.message); }
}

async function openStudentBehaviors(studentId) {  studentId = Number(studentId || 0);
  if (!MONITOR_ID || !studentId) return;
  MONITOR_BEHAVIOR_STUDENT = studentId;
  MONITOR_BEHAVIOR_CACHE = {};
  showModal('异常情况', '<div class="empty">正在读取异常情况…</div>', true);
  try {
    const d = await api(`/api/session/student-behaviors?sessionId=${MONITOR_ID}&studentId=${studentId}`, undefined, 'GET');
    const student = d.student || {};
    const list = d.list || [];
    MONITOR_BEHAVIOR_STUDENT_NAME = `${student.Code || ''} ${student.Name || ''}`.trim();
    for (const b of list) MONITOR_BEHAVIOR_CACHE[Number(b.Id || 0)] = b;
    const title = `异常情况 · ${MONITOR_BEHAVIOR_STUDENT_NAME}`.trim();
    if (!list.length) {
      showModal(title, '<div class="empty">该生暂无作弊或异常记录</div>', true);
      return;
    }
    const body = `<div class="mon-behavior-summary">共 ${list.length} 条作弊或异常记录，点击任意一条查看具体情况和屏幕截图。</div>
      <div class="mon-behavior-list">${list.map(b => `
        <div class="mon-behavior-row" role="button" tabindex="0"
             onclick="openBehaviorDetail(${Number(b.Id || 0)})"
             onkeydown="if(event.key==='Enter'||event.key===' '){event.preventDefault();openBehaviorDetail(${Number(b.Id || 0)});}">
          <div class="mon-behavior-row-head">
            <span class="mon-behavior-type">${esc(b.BType || '')}</span>
            <span class="mon-behavior-time">${esc(b.Ts || '')}</span>
          </div>
          <div class="mon-behavior-detail">${esc(b.Detail || '（无详细说明）')}</div>
          <div class="mon-behavior-foot">截图 ${(b.Shots || []).length} 张　·　点击查看具体情况</div>
        </div>`).join('')}</div>`;
    showModal(title, body, true);
  } catch (e) {
    showModal('异常情况', `<div class="empty">读取异常情况失败：${esc(e.message)}</div>`, true);
  }
}

function behaviorShotUrl(id, seq) {
  let url = `/api/behavior/shot?id=${Number(id || 0)}`;
  if (Number(seq) > 0) url += `&seq=${Number(seq)}`;
  if (TOKEN) url += `&token=${encodeURIComponent(TOKEN)}`;
  return url;
}

function openBehaviorDetail(behaviorId) {
  const b = MONITOR_BEHAVIOR_CACHE[Number(behaviorId || 0)];
  if (!b) return;
  const shots = b.Shots || [];
  const shotHtml = shots.length
    ? `<div class="mon-shot-grid">${shots.map(sh => {
        const seq = Number(sh.Seq || 0);
        const url = behaviorShotUrl(b.Id, seq);
        return `<a class="mon-shot" href="${esc(url)}" target="_blank" rel="noopener" title="打开原图">
          <img src="${esc(url)}" alt="截图${seq > 0 ? seq : ''}" loading="lazy">
          <span>截图${seq > 0 ? seq : ''}</span>
        </a>`;
      }).join('')}</div>`
    : '<div class="empty">该条异常没有留存截图</div>';
  const body = `<div class="mon-detail-meta">
      <div><span class="mon-behavior-type">${esc(b.BType || '')}</span></div>
      <div class="mon-behavior-time">${esc(b.Ts || '')}</div>
    </div>
    <div class="mon-detail-block"><b>具体情况</b><div>${esc(b.Detail || '（无详细说明）')}</div></div>
    <div class="mon-detail-block"><b>屏幕截图</b>${shotHtml}</div>
    <div class="mon-behavior-actions">
      <button class="btn" onclick="openStudentBehaviors(MONITOR_BEHAVIOR_STUDENT)">返回异常列表</button>
    </div>`;
  showModal(`异常详情 · ${MONITOR_BEHAVIOR_STUDENT_NAME}`.trim(), body, true);
}

async function setStudentLock(studentId, locked) {
  studentId = Number(studentId || 0);
  if (!MONITOR_ID || !studentId || MONITOR_LOCK_BUSY.has(studentId)) return;
  const row = (MONITOR_DATA || []).find(s => Number(s.StudentId || 0) === studentId);
  const who = row ? `${row.Code || ''} ${row.Name || ''}`.trim() : '该考生';
  if (locked && !confirm(`确定对 ${who} 停考？\n停考后该生客户端会立即锁定，必须由你点击“继续”才能恢复答题。`)) return;
  MONITOR_LOCK_BUSY.add(studentId);
  renderMonitorTable();
  try {
    const d = await api('/api/session/student-lock', { sessionId: MONITOR_ID, studentId, locked: locked ? 1 : 0 });
    toast(d.msg || (locked ? '已停考并锁定客户端' : '已恢复该生答题'), 3000);
    await loadMonitor(true);
  } catch (e) {
    toast((locked ? '停考失败：' : '继续失败：') + e.message);
  } finally {
    MONITOR_LOCK_BUSY.delete(studentId);
    renderMonitorTable();
  }
}

async function processMonitorAlerts(alerts) {
  if (!alerts || !alerts.length) return;
  let newest = null;
  for (const a of alerts) {
    const id = Number(a.Id || 0);
    if (id > MONITOR_LAST_ALERT) {
      if (!newest || id > Number(newest.Id || 0)) newest = a;
    }
  }
  if (newest) {
    MONITOR_LAST_ALERT = Math.max(MONITOR_LAST_ALERT, Number(newest.Id || 0));
    showMonitorAlert(newest);
    playMonitorBeep();
    toast('监考异常：' + (newest.Name || '') + ' ' + (newest.BType || ''));
  }
  // 未读信息保留在服务端，点击“一键已阅”后才清除；刷新页面仍可查看。
}

function showMonitorAlert(a) {
  const el = $('#monitor-alert');
  if (!el) return;
  el.classList.remove('hidden');
  el.innerHTML = `<b>检测到异常：${esc(a.Name || '')}（${esc(a.Code || '')}）</b>
    <span class="time">${esc(a.Ts || '')}</span><br>
    异常类型：${esc(a.BType || '')}${a.Detail ? '　' + esc(a.Detail) : ''}<br>
    已记录到系统消息，可在上方“系统消息”中查看全部未读内容。`;
  if (MONITOR_ALERT_TIMER) clearTimeout(MONITOR_ALERT_TIMER);
  MONITOR_ALERT_TIMER = setTimeout(hideMonitorAlert, 60000);
}

function playMonitorBeep() {
  try {
    const Ctx = window.AudioContext || window.webkitAudioContext;
    if (!Ctx) return;
    const ctx = new Ctx();
    const osc = ctx.createOscillator();
    const gain = ctx.createGain();
    osc.type = 'sine';
    osc.frequency.setValueAtTime(880, ctx.currentTime);
    gain.gain.setValueAtTime(0.0001, ctx.currentTime);
    gain.gain.exponentialRampToValueAtTime(0.35, ctx.currentTime + 0.08);
    gain.gain.exponentialRampToValueAtTime(0.0001, ctx.currentTime + 0.65);
    osc.connect(gain); gain.connect(ctx.destination);
    osc.start(); osc.stop(ctx.currentTime + 0.7);
    if (ctx.state === 'suspended') ctx.resume();
    setTimeout(() => { try { ctx.close(); } catch (e) { } }, 900);
  } catch (e) { }
}

/* ---------- 阅卷 ---------- */
async function loadReview() {
  try {
    await ensureExam();
    const sid = Number(EXAM.sessionId || 0);
    if (!sid) { toast('尚未初始化考试'); return; }
    CUR_SESSION = sid;
    RV_SHEET = null;
    CUR_STUDENT = '';
    const d = await api('/api/review/list?sessionId=' + sid, undefined, 'GET');
    CUR_SESSION_PAPER = Number(d.paperId || 0);
    RV_REVIEWER_TEXT = (d.reviewer && d.reviewer.text) || 'xxx';
    RV_REVIEWER_MEDIA = Number((d.reviewer && d.reviewer.mediaId) || 0);
    RV_GRADING = {
      autoGradeObjective: !d.grading || d.grading.autoGradeObjective !== false,
      multiPartialScore: !!(d.grading && d.grading.multiPartialScore)
    };
    renderGradingPanel();
    renderReviewerPanel();
    renderReviewStudents(d.list);
    $('#rv-sheet').innerHTML = '<div class="empty">选择左侧考生查看答卷</div>';
  } catch (e) { toast('读取阅卷数据失败：' + e.message, 3500); }
}
function renderReviewStudents(list, alreadySorted) {
  RV_STUDENTS = (list || []).slice();
  if (!alreadySorted) RV_STUDENTS = sortReviewStudents(RV_STUDENTS);
  $('#rv-students').innerHTML = RV_STUDENTS.map(s =>
    `<div class="stu" data-code="${esc(s.Code)}" onclick="openSheet('${esc(s.Code)}',this)">
       <div class="stu-name">${esc(s.Code)} ${esc(s.Name)}</div>
       <div class="stu-meta"><span class="hint">${fmtScore(s.TotalScore)}</span>${Number(s.Absent) ? '<span class="badge bad">缺考</span>' : (s.Reviewed ? '<span class="badge ok">已评阅</span>' : (s.Submitted ? '<span class="badge warn">待评阅</span>' : '<span class="badge">未交卷</span>'))}${Number(s.Lost) ? '<span class="badge bad" title="该生未正常交卷（断联/失联后被判决），成绩仅供参考">未正常交卷·仅供参考</span>' : ''}</div></div>`).join('') || '<div class="empty">无考生</div>';
  $$('.stu').forEach(x => { if (x.dataset.code === CUR_STUDENT) x.classList.add('active'); });
  renderReviewSummary();
}
function sortReviewStudents(list) {
  return (list || []).slice().sort((a, b) => {
    const ar = a.Reviewed ? 1 : 0, br = b.Reviewed ? 1 : 0;
    if (ar !== br) return ar - br;
    if (ar === 1) {
      const at = String(a.ReviewAt || ''), bt = String(b.ReviewAt || '');
      if (at !== bt) return at < bt ? -1 : 1;
    }
    return String(a.Code || '').localeCompare(String(b.Code || ''));
  });
}
function renderReviewSummary() {
  const box = $('#rv-summary');
  if (!box) return;
  const submitted = RV_STUDENTS.filter(s => s.Submitted).length;
  const reviewed = RV_STUDENTS.filter(s => s.Submitted && s.Reviewed).length;
  const pending = Math.max(0, submitted - reviewed);
  const pendingHtml = submitted === 0
    ? '<span>暂无已交卷答卷</span>'
    : (pending > 0
      ? `<span class="rv-pending">还有 <b>${pending}</b> 份试卷未评阅</span>`
      : '<span class="rv-done">全部已交卷试卷均已评阅</span>');
  box.innerHTML = `<span>已交卷 <b>${submitted}</b> 份</span><span>已评阅 <b>${reviewed}</b> 份</span>${pendingHtml}`;
}
function updateLiveTotal() {
  const d = RV_SHEET;
  if (!d) return;
  const total = (d.items || []).reduce((sum, it) => {
    if (!it.answered) return sum;
    const input = $('#sc-' + it.questionId);
    if (!input || input.disabled) return sum;
    const raw = (input.value || '').trim();
    if (!raw) return sum;
    let v = Number(raw);
    if (!Number.isFinite(v)) return sum;
    v = roundScore1(v);
    if (v < 0) v = 0;
    const max = Number(input.max);
    if (Number.isFinite(max) && v > max) v = roundScore1(max);
    return sum + v;
  }, 0);
  d._liveTotal = total;
  renderLiveTotal(total, d.fullScore || 0);
}
function renderLiveTotal(total, full) {
  const el = $('#rv-live-total');
  if (!el) return;
  el.innerHTML = `当前总分：<b class="rv-score-value">${fmtScore(total)}</b>/${fmtScore(full)}`;
  const low = Number(full) > 0 && Number(total) < Number(full) * 0.6;
  const scoreEl = el.querySelector('.rv-score-value');
  if (scoreEl) scoreEl.classList.toggle('rv-total-low', low);
}
function updateReviewStudentRow(code, total, reviewed) {
  const row = RV_STUDENTS.find(s => s.Code === code);
  if (!row) return;
  const wasReviewed = !!row.Reviewed;
  row.TotalScore = total;
  row.Reviewed = reviewed ? 1 : 0;
  if (wasReviewed !== !!row.Reviewed) {
    renderReviewStudents(RV_STUDENTS);
    return;
  }
  const el = $$('.stu').find(x => x.dataset.code === code);
  if (!el) return;
  const status = Number(row.Absent) ? '<span class="badge bad">缺考</span>' : (row.Reviewed ? '<span class="badge ok">已评阅</span>' : (row.Submitted ? '<span class="badge warn">待评阅</span>' : '<span class="badge">未交卷</span>'));
  el.innerHTML = `<div class="stu-name">${esc(row.Code)} ${esc(row.Name)}</div><div class="stu-meta"><span class="hint">${fmtScore(row.TotalScore)}</span>${status}</div>`;
  if (CUR_STUDENT === code) el.classList.add('active');
  renderReviewSummary();
}
function renderGradingPanel() {
  const box = $('#rv-grading');
  if (!box) return;
  box.innerHTML = `<div style="padding:10px 12px;border:1px solid #e5e7eb;border-radius:8px;background:#fafafa">
    <div style="display:flex;align-items:baseline;gap:10px;flex-wrap:wrap;margin-bottom:8px">
      <b>评卷设置</b><span class="hint">本次考试统一使用，保存后立即重算已交卷考生</span>
    </div>
    <div style="display:flex;align-items:center;gap:18px;flex-wrap:wrap">
      <label style="display:flex;align-items:center;gap:6px">
        <input id="rv-auto-grade" type="checkbox" ${RV_GRADING.autoGradeObjective ? 'checked' : ''}>
        自动评卷
      </label>
      <span class="hint">选中时，选择题、填空题、判断题自动判题</span>
      <label style="display:flex;align-items:center;gap:6px">
        <input id="rv-multi-partial" type="checkbox" ${RV_GRADING.multiPartialScore ? 'checked' : ''}>
        多选部分得分
      </label>
      <span class="hint">选中时漏选按比例得分；不选须全部选对</span>
      <button class="btn mini primary" onclick="saveGradingSettings()">保存并应用</button>
      <span class="hint">小题得分保留一位小数，四舍五入</span>
    </div>
  </div>`;
}
async function saveGradingSettings() {
  if (!CUR_SESSION) { toast('本次考试尚未加载'); return; }
  const auto = $('#rv-auto-grade').checked;
  const multi = $('#rv-multi-partial').checked;
  if (!auto && RV_GRADING.autoGradeObjective) {
    if (!confirm('关闭自动评卷会清除尚未人工改判的客观题自动分数，是否继续？')) return;
  }
  try {
    const d = await api('/api/review/settings', { sessionId: CUR_SESSION, autoGradeObjective: auto, multiPartialScore: multi });
    RV_GRADING = { autoGradeObjective: !!d.autoGradeObjective, multiPartialScore: !!d.multiPartialScore };
    renderGradingPanel();
    const rl = await api('/api/review/list?sessionId=' + CUR_SESSION, undefined, 'GET');
    renderReviewStudents(rl.list);
    if (CUR_STUDENT) await openSheet(CUR_STUDENT, $$('.stu').find(x => x.dataset.code === CUR_STUDENT));
    toast('评卷设置已保存，已重算 ' + (d.rescored || 0) + ' 名考生');
  } catch (e) { toast('保存失败：' + e.message, 3500); }
}
function renderReviewerPanel() {
  const box = $('#rv-reviewer');
  if (!box) return;
  box.innerHTML = `<div style="padding:10px 12px;border:1px solid #e5e7eb;border-radius:8px;background:#fafafa">
    <div style="display:flex;align-items:baseline;gap:10px;flex-wrap:wrap;margin-bottom:8px">
      <b>本次考试评卷人</b>
      <span class="hint">本次考试统一使用，可随时修改</span>
    </div>
    <div style="display:flex;align-items:center;gap:12px;flex-wrap:wrap">
      <label style="display:flex;align-items:center;gap:6px">评阅人姓名
        <input id="rv-reviewer-text" style="width:180px;padding:6px 8px;border:1px solid #d0d5dd;border-radius:6px" value="${esc(RV_REVIEWER_TEXT)}">
      </label>
      <label style="display:flex;align-items:center;gap:6px">或上传无背景图片
        <input id="rv-reviewer-file" type="file" accept="image/png,image/webp,image/gif" onchange="uploadReviewerFile(this)">
      </label>
      <button class="btn mini primary" onclick="saveSessionReviewer()">保存评卷人</button>
      <button class="btn mini" onclick="clearReviewerImage()">清除图片</button>
      <span class="rv-preview-wrap hidden" id="rv-reviewer-preview-wrap"><span class="hint">预览：</span><span id="rv-reviewer-preview"></span></span>
    </div>
  </div>`;
  hideReviewerPreview();
}

function renderReviewerPreview() {
  const p = $('#rv-reviewer-preview');
  if (!p) return;
  if (RV_REVIEWER_MEDIA > 0) {
    p.innerHTML = `<span style="display:inline-flex;align-items:center;justify-content:center;min-width:90px;height:40px;padding:2px 8px;border:1px solid #d0d5dd;border-radius:4px;background-color:#fff;background-image:linear-gradient(45deg,#eef1f5 25%,transparent 25%),linear-gradient(-45deg,#eef1f5 25%,transparent 25%),linear-gradient(45deg,transparent 75%,#eef1f5 75%),linear-gradient(-45deg,transparent 75%,#eef1f5 75%);background-size:10px 10px;background-position:0 0,0 5px,5px -5px,-5px 0"><img src="${mediaUrl(RV_REVIEWER_MEDIA)}" style="max-height:34px;max-width:200px;object-fit:contain" alt="评卷人图片"></span>`;
  } else {
    p.innerHTML = `<span style="display:inline-flex;align-items:center;min-width:90px;height:28px;padding:0 8px;border:1px dashed #d0d5dd;border-radius:4px;background:#fff">${esc(RV_REVIEWER_TEXT || 'xxx')}</span>`;
  }
}

function hideReviewerPreview() {
  if (RV_REVIEWER_PREVIEW_TIMER) { clearTimeout(RV_REVIEWER_PREVIEW_TIMER); RV_REVIEWER_PREVIEW_TIMER = null; }
  const wrap = $('#rv-reviewer-preview-wrap');
  const p = $('#rv-reviewer-preview');
  if (p) p.innerHTML = '';
  if (wrap) wrap.classList.add('hidden');
}

function showReviewerPreviewBriefly() {
  const wrap = $('#rv-reviewer-preview-wrap');
  const p = $('#rv-reviewer-preview');
  if (!wrap || !p) return;
  renderReviewerPreview();
  wrap.classList.remove('hidden');
  if (RV_REVIEWER_PREVIEW_TIMER) clearTimeout(RV_REVIEWER_PREVIEW_TIMER);
  RV_REVIEWER_PREVIEW_TIMER = setTimeout(() => {
    p.innerHTML = '';
    wrap.classList.add('hidden');
    RV_REVIEWER_PREVIEW_TIMER = null;
  }, 5000);
}

function clearReviewerImage() {
  RV_REVIEWER_MEDIA = 0;
  const f = $('#rv-reviewer-file');
  if (f) f.value = '';
  hideReviewerPreview();
}

function readFileBase64(file) {
  return new Promise((resolve, reject) => {
    const r = new FileReader();
    r.onload = () => resolve(String(r.result || ''));
    r.onerror = reject;
    r.readAsDataURL(file);
  });
}

async function uploadReviewerFile(input) {
  const f = input.files && input.files[0];
  if (!f) return;
  if (!/^image\//.test(f.type || '')) { toast('请选择图片文件'); input.value = ''; return; }
  if (f.size > 10 * 1024 * 1024) { toast('评卷人图片不能超过 10MB'); input.value = ''; return; }
  try {
    const base64 = await readFileBase64(f);
    const d = await api('/api/media/upload', { name: f.name, base64 });
    RV_REVIEWER_MEDIA = Number(d.id || 0);
    toast('图片已上传，保存后预览');
  } catch (e) {
    input.value = '';
    toast('图片上传失败：' + e.message, 3500);
  }
}

async function saveSessionReviewer() {
  if (!CUR_SESSION) { toast('本次考试尚未加载'); return; }
  const text = ($('#rv-reviewer-text').value || '').trim() || 'xxx';
  try {
    const d = await api('/api/session/reviewer', { sessionId: CUR_SESSION, text, mediaId: RV_REVIEWER_MEDIA });
    RV_REVIEWER_TEXT = d.text || 'xxx';
    RV_REVIEWER_MEDIA = Number(d.mediaId || 0);
    showReviewerPreviewBriefly();
    toast('评卷人已保存，本次考试导出统一使用');
  } catch (e) { toast('保存失败：' + e.message, 3500); }
}

function scoreSliderHtml(it) {
  if (!MANUAL_TYPES.includes(it.type)) return '';
  const full = fmtScore(it.fullScore);
  const scored = it.score != null;
  const display = scored ? (fmtScore(it.score) + ' 分') : (it.answered ? '未评分' : '0 分（未作答）');
  const value = scored ? fmtScore(it.score) : '0';
  return `<div class="q-score-slider">
    <span class="tip">拖动评分</span>
    <div class="labels"><span>0</span>
      <input type="range" min="0" max="${full}" step="0.1" value="${value}" id="rg-${it.questionId}" ${it.answered ? '' : 'disabled'} oninput="syncScoreFromRange(${it.questionId}); updateLiveTotal()" onchange="autoSaveScore(${it.questionId})">
      <span>${full}</span>
    </div>
    <span class="val" id="rgv-${it.questionId}">${display}</span>
    <span class="hint">满分 ${full} 分，步进 0.1</span>
  </div>`;
}

async function openSheet(code, el) {
  CUR_STUDENT = code;
  $$('.stu').forEach(x => x.classList.remove('active'));
  if (el) el.classList.add('active');
  const d = await api(`/api/review/sheet?sessionId=${CUR_SESSION}&code=${encodeURIComponent(code)}`, undefined, 'GET');
  const optsMap = it => (it.options || []).reduce((m, o) => (m[o.key] = o.text, m), {});
  const fmt = (ans, it) => {
    if (!ans) return '（未作答）';
    if (ans.keys && ans.keys.length) return ans.keys.map(k => k + '. ' + richHtml(optsMap(it)[k] || '')).join('　');
    if (ans.blanks) return ans.blanks.map(b => richHtml(b)).join(' ｜ ');
    if (ans.text || (ans.images && ans.images.length)) {
      return renderAnswerHtml(it) || '（未作答）';
    }
    return '（未作答）';
  };
  const fmtStd = it => {
    const s = it.standard || {};
    if (s.keys && s.keys.length) return s.keys.map(k => k + '. ' + richHtml(optsMap(it)[k] || '')).join('　');
    if (s.blanks) return s.blanks.map(b => Array.isArray(b) ? b.map(x => richHtml(x)).join('###') : richHtml(b)).join('；');
    if (s.reference) return richHtml(s.reference);
    return '—';
  };
  const cards = (d.items || []).map(it => `
    <div class="q-card" id="qc-${it.questionId}">
      <div class="q-head"><span><b>第 ${it.seq} 题</b> <span class="tag">${esc(it.display || it.type)}</span></span>
        <span class="hint">满分 ${fmtScore(it.fullScore)}　自动判分 ${fmtScore(it.autoScore)}</span></div>
      <div class="q-stem">${richHtml(it.stem)}</div>
      ${(it.options || []).map(o => `<div class="q-opt">${esc(o.key)}. ${richHtml(o.text)}</div>`).join('')}
      <div class="answer-line"><b>考生作答：</b>${fmt(it.answer, it)}</div>
      <div class="std-line"><b>标准答案：</b>${fmtStd(it)}</div>
      <div class="q-score">
        <label class="hint">得分</label>
        <input type="number" step="0.1" min="0" max="${fmtScore(it.fullScore)}" value="${it.score != null ? fmtScore(it.score) : (it.answered ? '' : '0')}" placeholder="${it.answered ? '未评分' : '未作答，0 分'}" id="sc-${it.questionId}" ${it.answered ? '' : 'disabled'} oninput="updateLiveTotal()" onchange="autoSaveScore(${it.questionId})" onkeydown="scoreInputKeydown(event, ${it.questionId})" title="输入后自动保存，按回车跳到下一道未评分题" style="width:90px">
        <span class="hint" id="op-${it.questionId}">${esc(reviewScoreStatus(it))}</span>
      </div>
      ${scoreSliderHtml(it)}
    </div>`).join('');
  RV_SHEET = d;
  const lostRow = (RV_STUDENTS || []).find(x => String(x.Code) === String(d.student.Code));
  const lostNote = lostRow && Number(lostRow.Lost)
    ? `<div class="rv-lost-note">未正常交卷，仅供参考：该生断联（或断电离开）后被教师按交卷/失联处理，本卷按服务端已收到的作答判分，可能少于其实际作答。</div>`
    : '';
  $('#rv-sheet').innerHTML = `<div class="card-head"><h2>${esc(d.student.Name)}（${esc(d.student.Code)}）</h2>
      <div class="btn-row">
        <span class="badge" id="rv-badge"></span>
      </div></div>${lostNote}${cards || '<div class="empty">无题目</div>'}`;
  const submitBar = $('#rv-submit-bar');
  if (submitBar) {
    submitBar.classList.remove('hidden');
    submitBar.innerHTML = `<div class="rv-live-total" id="rv-live-total"></div>
      <span class="hint" id="rv-submit-hint"></span>
      <button class="btn primary" id="btn-submit-review" onclick="submitReview()"></button>`;
  }
  renderReviewState();
}

function reviewScoreStatus(it) {
  if (!it.answered) return '未作答，0 分';
  if (it.score == null) return '未评分';
  if (it.operator === 'auto') return '自动判分';
  return '手工评分';
}

function renderReviewState() {
  const d = RV_SHEET;
  if (!d) return;
  const items = d.items || [];
  const total = items.reduce((sum, it) => sum + (it.score != null ? Number(it.score) : 0), 0);
  const full = items.reduce((sum, it) => sum + Number(it.fullScore || 0), 0);
  d.total = total;
  d.fullScore = full;
  d._liveTotal = total;
  const badge = $('#rv-badge');
  if (badge) {
    badge.textContent = d.reviewed ? '已评阅' : (d.submitted ? '待评阅' : '未交卷');
    badge.className = 'badge ' + (d.reviewed ? 'ok' : (d.submitted ? 'warn' : ''));
  }
  renderLiveTotal(total, full);
  if (CUR_STUDENT) updateReviewStudentRow(CUR_STUDENT, total, d.reviewed);
  renderReviewSummary();
  const btn = $('#btn-submit-review');
  if (btn) {
    btn.textContent = d.reviewed ? '已提交成绩' : (d.submitted ? '提交成绩' : '未交卷');
    btn.disabled = !(d.submitted && !d.reviewed);
  }
  const hint = $('#rv-submit-hint');
  if (hint) {
    hint.textContent = d.submitted
      ? (d.reviewed ? '本卷成绩已提交，如需修改请先改分。' : '全部作答题给分后，点击页面底部按钮提交成绩。')
      : '考生尚未交卷，暂不能提交成绩。';
  }
}
const SCORE_SAVING = new Map();

function scoreInputKeydown(e, qid) {
  if (e.key !== 'Enter' && e.keyCode !== 13) return;
  e.preventDefault();
  autoSaveScore(qid, true);
}

async function autoSaveScore(qid, moveNext) {
  const sheet = RV_SHEET, code = CUR_STUDENT;
  const key = CUR_SESSION + ':' + code + ':' + qid;
  if (SCORE_SAVING.has(key)) {
    const ok = await SCORE_SAVING.get(key);
    if (ok && moveNext && RV_SHEET === sheet && CUR_STUDENT === code) focusNextUnscored(qid);
    return ok;
  }
  const task = saveScoreNow(qid, sheet, code);
  SCORE_SAVING.set(key, task);
  let ok = false;
  try { ok = await task; }
  finally { SCORE_SAVING.delete(key); }
  if (ok && moveNext && RV_SHEET === sheet && CUR_STUDENT === code) focusNextUnscored(qid);
  return ok;
}

async function saveScoreNow(qid, sheet, code) {
  const input = $('#sc-' + qid);
  if (!input || input.disabled) { toast('未作答题目固定为 0 分'); return false; }
  const rawText = (input.value || '').trim();
  if (!rawText) { toast('请先输入本题得分'); input.focus(); return false; }
  const raw = Number(rawText);
  if (!Number.isFinite(raw)) { toast('请输入有效分数'); input.focus(); return false; }

  let score = roundScore1(raw);
  if (score < 0) score = 0;
  const max = Number(input.max);
  if (Number.isFinite(max) && score > max) score = roundScore1(max);
  input.value = fmtScore(score);
  syncScoreVisual(qid, score);

  const it = (sheet && sheet.items || []).find(x => x.questionId === qid);
  if (it && it.score != null && Math.abs(Number(it.score) - score) < 0.05) {
    return true;
  }

  setScoreStatus(qid, '保存中…');
  const sessionId = CUR_SESSION;
  try {
    await api('/api/review/score', {
      sessionId, code, questionId: qid, score, reason: '自动保存'
    });
    if (RV_SHEET !== sheet || CUR_STUDENT !== code) return true;
    if (it) {
      it.score = score;
      it.pending = false;
      it.operator = '手工评分';
    }
    setScoreStatus(qid, '手工评分 · 已保存');
    if (RV_SHEET) RV_SHEET.reviewed = false;
    renderReviewState();
    return true;
  } catch (e) {
    if (RV_SHEET === sheet && CUR_STUDENT === code) {
      setScoreStatus(qid, '保存失败');
      toast('自动保存失败：' + e.message, 4000);
      input.focus();
    }
    return false;
  }
}

function syncScoreVisual(qid, score) {
  const input = $('#sc-' + qid);
  if (input) input.value = fmtScore(score);
  const range = $('#rg-' + qid);
  if (range) range.value = score;
  const tag = $('#rgv-' + qid);
  if (tag) tag.textContent = fmtScore(score) + ' 分';
}

function setScoreStatus(qid, text) {
  const el = $('#op-' + qid);
  if (el) el.textContent = text;
}

function focusNextUnscored(qid) {
  const items = RV_SHEET && RV_SHEET.items || [];
  const idx = items.findIndex(x => x.questionId === qid);
  const after = idx >= 0 ? items.slice(idx + 1) : items;
  const next = after.find(x => x.answered && x.score == null)
    || items.find(x => x.answered && x.score == null);
  if (next) {
    const card = $('#qc-' + next.questionId);
    const input = $('#sc-' + next.questionId);
    if (card) card.scrollIntoView({ behavior: 'smooth', block: 'center' });
    if (input && !input.disabled) {
      input.focus();
      if (input.select) input.select();
    }
    return;
  }
  const submit = $('#btn-submit-review');
  if (submit && !submit.disabled) {
    submit.scrollIntoView({ behavior: 'smooth', block: 'center' });
    submit.focus();
  }
  toast('全部题目已给分，可以提交成绩', 3000);
}
function syncScoreFromRange(qid) {
  const range = $('#rg-' + qid);
  const input = $('#sc-' + qid);
  if (!range || !input || input.disabled) return;
  const v = roundScore1(range.value);
  input.value = fmtScore(v);
  const tag = $('#rgv-' + qid);
  if (tag) tag.textContent = fmtScore(v) + ' 分';
}

function focusReviewQuestion(qid) {
  const card = $('#qc-' + qid);
  const input = $('#sc-' + qid);
  if (card) {
    card.classList.add('q-missing');
    card.scrollIntoView({ behavior: 'smooth', block: 'center' });
  }
  if (input && !input.disabled) {
    input.focus();
    if (input.select) input.select();
  }
}

async function submitReview() {
  if (!CUR_STUDENT || !RV_SHEET) { toast('请先选择考生答卷'); return; }
  if (SCORE_SAVING.size > 0) {
    await Promise.all([...SCORE_SAVING.values()].map(p => p.catch(() => false)));
  }
  const items = RV_SHEET.items || [];
  const missing = [];
  const pendingSaves = [];
  items.forEach(it => {
    if (!it.answered) return;
    const input = $('#sc-' + it.questionId);
    const rawText = input ? (input.value || '').trim() : '';
    if (!rawText) { missing.push(it); return; }
    const n = Number(rawText);
    if (!Number.isFinite(n)) { missing.push(it); return; }
    const score = roundScore1(n);
    if (it.score == null || Math.abs(Number(it.score) - score) >= 0.05) {
      pendingSaves.push({ qid: it.questionId, score });
    }
  });

  if (missing.length > 0) {
    $$('.q-card').forEach(x => x.classList.remove('q-missing'));
    missing.forEach(it => { const c = $('#qc-' + it.questionId); if (c) c.classList.add('q-missing'); });
    const labels = missing.map(it => `第${it.seq}题`).join('、');
    toast(`还有 ${missing.length} 道作答题目未给分：${labels}`, 6000);
    focusReviewQuestion(missing[0].questionId);
    return;
  }

  try {
    for (const p of pendingSaves) {
      await api('/api/review/score', {
        sessionId: CUR_SESSION, code: CUR_STUDENT, questionId: p.qid,
        score: p.score, reason: '提交成绩时保存'
      });
    }
    const d = await api('/api/review/submit', { sessionId: CUR_SESSION, code: CUR_STUDENT });
    const rl = await api('/api/review/list?sessionId=' + CUR_SESSION, undefined, 'GET');
    let list = sortReviewStudents(rl.list || []);
    if (d.reviewed) {
      const idx = list.findIndex(x => x.Code === CUR_STUDENT);
      if (idx >= 0) {
        const row = list.splice(idx, 1)[0];
        row.Reviewed = 1;
        list.push(row);
      }
    }
    renderReviewStudents(list, true);
    await openSheet(CUR_STUDENT, $$('.stu').find(x => x.dataset.code === CUR_STUDENT));
    if (!d.reviewed) {
      toast('仍有题目未给分，不能提交成绩', 5000);
      return;
    }
    toast(d.reviewArchived ? (d.reviewArchiveMsg || '阅卷全部完成，数据保存成功') : '已提交成绩', d.reviewArchived ? 6000 : 3000);
  } catch (e) {
    toast('提交成绩失败：' + e.message, 5000);
    await openSheet(CUR_STUDENT, $$('.stu').find(x => x.dataset.code === CUR_STUDENT));
  }
}

/* ---------- 成绩 ---------- */
let SCORES_DATA = [];
async function loadScores() {
  SCORES_DATA = [];
  syncScoreActionState();
  try {
    await ensureExam();
    const sid = Number(EXAM.sessionId || 0);
    if (!sid) { toast('尚未初始化考试'); syncScoreActionState(); return; }
    CUR_SESSION = sid;
    const d = await api('/api/review/list?sessionId=' + sid, undefined, 'GET');
    CUR_SESSION_PAPER = Number(d.paperId || 0);
    SCORES_DATA = d.list || [];
    renderScoresTable();
    syncScoreActionState();
  } catch (e) { toast('读取成绩失败：' + e.message, 3500); syncScoreActionState(); }
}
function renderScoresTable() {
  const box = $('#score-list');
  if (!box) return;
  const q = String($('#score-search')?.value || '').trim().toLowerCase();
  const rowsData = SCORES_DATA.filter(s => !q
    || String(s.Code || '').toLowerCase().includes(q)
    || String(s.Name || '').toLowerCase().includes(q));
  if (!rowsData.length) {
    box.innerHTML = `<div class="empty">${SCORES_DATA.length ? '未找到匹配的考生' : '暂无数据'}</div>`;
    syncScoreActionState();
    return;
  }
  const rows = rowsData.map(s => {
    const violations = Number(s.Violations || 0);
    const anomaly = violations > 0
      ? `<button type="button" class="badge bad badge-btn" data-behavior-code="${esc(s.Code)}" title="查看异常详情">异常</button>`
      : '<span class="badge ok">正常</span>';
    return `<tr><td>${esc(s.Code)}</td><td>${esc(s.Name)}</td><td>${esc(s.Major || '')}</td><td>${esc(s.ClassName || '')}</td>
      <td>${s.Submitted ? '已交卷' : '未交卷'}</td><td class="strong">${fmtScore(s.TotalScore)}</td>
      <td>${anomaly}</td><td class="hint">${esc(s.SubmitAt || '—')}</td></tr>`;
  }).join('');
  box.innerHTML = `<table><thead><tr><th>学号</th><th>姓名</th><th>专业</th><th>班级</th><th>状态</th><th>总分</th><th>异常情况</th><th>交卷时间</th></tr></thead><tbody>${rows}</tbody></table>`;
  box.querySelectorAll('[data-behavior-code]').forEach(btn => {
    btn.onclick = () => openBehaviorPage(btn.dataset.behaviorCode);
  });
  syncScoreActionState();
}
function openBehaviorPage(code) {
  if (!EXAM.sessionId) { toast('尚未初始化考试'); return; }
  const url = `/api/behavior/page?sessionId=${encodeURIComponent(EXAM.sessionId)}&code=${encodeURIComponent(code)}&token=${encodeURIComponent(TOKEN)}`;
  const win = window.open(url, '_blank');
  if (!win) toast('浏览器阻止了弹出窗口，请允许本站弹出窗口后重试', 5000);
}
function exportScores() {
  if (!EXAM.sessionId) { toast('尚未初始化考试'); return; }
  window.open(`/api/export?sessionId=${EXAM.sessionId}&token=${TOKEN}`, '_blank');
}

const RESET_SCOPES = {
  exam: { title: '重置考试', desc: '清空作答与成绩，考试回到未开始；保留试卷、题库和考生。' },
  paper: { title: '重置试卷', desc: '删除试卷及其关联考试、答卷；保留题库和考生，试卷需要组卷。' },
  students: { title: '重置考生名单', desc: '删除答卷和试卷，清空考生名单及班级；保留题库。' },
  questions: { title: '重置题库', desc: '删除答卷和试卷，清空题库及题目文件夹；保留考生名单。' },
  all: { title: '全部重置', desc: '清空系统全部数据并清除登录密码，不可恢复。' }
};

function renderResetPanel() {
  const box = $('#reset-list');
  if (!box) return;
  box.innerHTML = `<div class="hint" style="margin-bottom:10px">所有重置操作都必须先验证服务器登录密码，验证通过后才会执行。</div>`
    + Object.entries(RESET_SCOPES).map(([scope, info]) => `<div class="reset-row">
    <div class="reset-row-main"><b>${info.title}</b><span class="hint">${info.desc}</span></div>
    <button class="btn ${scope === 'all' ? 'danger' : ''}" data-reset-scope="${scope}">${scope === 'all' ? '全部重置' : '重置'}</button>
  </div>`).join('');
  box.querySelectorAll('[data-reset-scope]').forEach(btn => {
    btn.onclick = () => doResetScope(btn.dataset.resetScope);
  });
}

function askServerPassword(title, desc) {
  return new Promise(resolve => {
    showModal('验证服务器登录密码', `<div class="hint" style="line-height:1.7;margin-bottom:12px">
      <b>${esc(title)}</b><br>${esc(desc)}<br>请输入当前服务器登录密码后继续，密码不正确不会执行重置。
    </div>
    <div class="field"><label>服务器登录密码</label>
      <input id="reset-auth-pwd" type="password" autocomplete="current-password" placeholder="请输入服务器登录密码">
    </div>
    <div id="reset-auth-msg" class="login-msg"></div>
    <div style="text-align:right;margin-top:16px">
      <button type="button" class="btn" id="reset-auth-cancel">取消</button>
      <button type="button" class="btn danger" id="reset-auth-ok">验证并重置</button>
    </div>`);
    const pwd = $('#reset-auth-pwd');
    const closeBtn = $('#modal-close');
    const oldClose = closeBtn.onclick;
    let done = false;
    function finish(value) {
      if (done) return;
      done = true;
      closeBtn.onclick = oldClose;
      closeModal();
      resolve(value);
    }
    closeBtn.onclick = () => finish('');
    $('#reset-auth-cancel').onclick = () => finish('');
    const submit = () => {
      const value = pwd.value.trim();
      if (!value) {
        $('#reset-auth-msg').textContent = '请输入服务器登录密码';
        pwd.focus();
        return;
      }
      finish(value);
    };
    $('#reset-auth-ok').onclick = submit;
    pwd.onkeydown = e => {
      if (e.key === 'Enter') { e.preventDefault(); submit(); }
      else if (e.key === 'Escape') finish('');
    };
    setTimeout(() => pwd.focus(), 0);
  });
}

async function doResetScope(scope) {
  const info = RESET_SCOPES[scope];
  if (!info) return;
  if (scope === 'all') {
    const input = prompt('全部重置将清空所有数据并清除密码。输入“全部重置”确认：');
    if (input !== '全部重置') { toast('已取消重置'); return; }
  } else if (!confirm(`确定${info.title}？此操作不可恢复。`)) {
    return;
  }
  const pwd = await askServerPassword(info.title, info.desc);
  if (!pwd) { toast('已取消重置'); return; }
  try {
    const d = await api('/api/system/reset', { scope, pwd });
    EXAM_PROMISE = null;
    CUR_SESSION = 0; CUR_PAPER = 0; CUR_SESSION_PAPER = 0;
    EXAM = { paperId: 0, sessionId: 0, paperName: '', sessionName: '', paperStatus: '', sessionStatus: '', students: 0, submitted: 0 };
    if (d.needsSetup) {
      TOKEN = '';
      showLogin();
      checkAuthState();
      alert('已全部重置，请重新设置密码。');
      return;
    }
    await loadOverview();
    toast(info.title + '完成');
  } catch (e) { toast(e.message, 3500); }
}

/* ---------- 初始化 ---------- */
function openArchiveCenter() {
  if (!TOKEN || PAGE !== 'overview') return;
  const url = '/archives.html?token=' + encodeURIComponent(TOKEN);
  const win = window.open(url, '_blank');
  if (!win) location.href = url;
}

function init() {
  initSidebar();
  renderResetPanel();
  go('overview');
  $$('.nav-item').forEach(n => n.onclick = () => go(n.dataset.page));
  $('#btn-archive-center').onclick = openArchiveCenter;
  $('#lg-btn').onclick = doLogin;
  $('#lg-pwd').onkeydown = e => { if (e.key === 'Enter') doLogin(); };
  $('#btn-new-q').onclick = newQuestionForm;
  $('#btn-new-folder').onclick = () => newFolderForm();
  $('#q-all').onchange = e => {
    const on = e.target.checked;
    Q_SELECTED.clear();
    $('#q-list').querySelectorAll('.q-chk').forEach(chk => { chk.checked = on; if (on) Q_SELECTED.add(Number(chk.dataset.id)); });
    $('#q-selected').textContent = on ? `已选 ${Q_SELECTED.size} 题` : '未选择题目';
    syncQuestionActionState();
  };
  $('#btn-q-move').onclick = moveQuestions;
  $('#btn-q-del').onclick = () => deleteQuestions();
  $('#btn-q-restore').onclick = () => restoreQuestions();
  $('#btn-q-purge').onclick = () => purgeQuestions();
  $('#chip-q-trash').onclick = toggleQTrash;
  $('#btn-import-q').onclick = () => { $('#q-file').value = ''; $('#q-file').click(); };
  $('#q-file').onchange = doImportQuestions;
  $('#btn-template').onclick = downloadTemplate;
  $('#btn-q-search').onclick = doQuestionSearch;
  $('#q-keyword').onkeydown = e => { if (e.key === 'Enter') doQuestionSearch(); };
  $('#btn-import-stu').onclick = importStudentForm;
  $('#btn-new-stu').onclick = newStudentForm;
  $('#btn-stu-search').onclick = doStudentSearch;
  $('#stu-keyword').onkeydown = e => { if (e.key === 'Enter') doStudentSearch(); };
  $('#stu-file').onchange = doImportStudents;
  $('#btn-stu-template').onclick = downloadStudentTemplate;
  $('#btn-new-class').onclick = newClassForm;
  $('#stu-all').onchange = e => {
    const on = e.target.checked;
    STU_SELECTED.clear();
    $('#stu-list').querySelectorAll('.stu-chk').forEach(chk => { chk.checked = on; if (on) STU_SELECTED.add(Number(chk.dataset.id)); });
    $('#stu-selected').textContent = on ? `已选 ${STU_SELECTED.size} 人` : '未选择考生';
    syncStudentActionState();
  };
  $('#btn-transfer').onclick = transferForm;
  $('#btn-del-sel').onclick = () => STU_SELECTED.size ? delStudent([...STU_SELECTED]) : toast('请先勾选考生');
  $('#btn-restore-sel').onclick = () => STU_SELECTED.size ? restoreStudent([...STU_SELECTED]) : toast('请先勾选考生');
  $('#btn-purge-sel').onclick = () => STU_SELECTED.size ? purgeStudent([...STU_SELECTED]) : toast('请先勾选考生');
  $('#btn-stu-trash').onclick = () => { STU_TRASH = !STU_TRASH; loadStudents(); };
  $('#q-filters').onclick = e => {
    const b = e.target.closest('.chip'); if (!b) return;
    $('#q-filters').querySelectorAll('.chip').forEach(c => c.classList.remove('active'));
    b.classList.add('active');
    loadQuestions(b.dataset.type);
  };
  $('#btn-compose-paper').onclick = startCompose;
  $('#btn-edit-paper').onclick = () => editPaper(EXAM.paperId || CUR_PAPER);
  $('#btn-export-package').onclick = exportPackage;
  $('#btn-export-paper').onclick = () => openPaperExportDialog();
  $('#btn-refresh-exam').onclick = loadExamPanel;
  $('#btn-gen-code').onclick = () => genCode(EXAM.sessionId);
  $('#btn-refresh-mon').onclick = () => loadMonitorPage();
  const monitorSearch = $('#monitor-search');
  if (monitorSearch) monitorSearch.addEventListener('input', e => onMonitorSearch(e.target.value));
  $('#btn-score-search').onclick = renderScoresTable;
  const scoreSearch = $('#score-search');
  if (scoreSearch) {
    scoreSearch.addEventListener('keydown', e => {
      if (e.key === 'Enter') { e.preventDefault(); renderScoresTable(); }
    });
  }
  $('#btn-export').onclick = exportScores;
  $('#btn-net-refresh').onclick = loadNetwork;
  $('#btn-net-save').onclick = saveNetwork;
  $('#btn-cheat-refresh').onclick = loadCheatOptionsPage;
  $('#btn-cheat-all').onclick = () => setCheatOptionAll(true);
  $('#btn-cheat-none').onclick = () => setCheatOptionAll(false);
  $('#btn-cheat-save').onclick = saveCheatOptions;
  $('#modal-close').onclick = closeModal;
  syncPageActionStates();
}

function bindLogin() {
  $('#lg-btn').onclick = doLogin;
  $('#lg-pwd').onkeydown = e => { if (e.key === 'Enter') doLogin(); };
  $('#lg-setup-btn').onclick = setupPassword;
  $('#lg-new-pwd2').onkeydown = e => { if (e.key === 'Enter') setupPassword(); };
  ['#lg-pwd', '#lg-new-pwd', '#lg-new-pwd2'].forEach(sel => {
    const el = $(sel);
    if (el) el.addEventListener('input', syncLoginActionState);
  });
  $('#modal-close').onclick = closeModal;
  syncLoginActionState();
}

window.addEventListener('DOMContentLoaded', () => {
  bindLogin();
  localStorage.removeItem('exam_token');
  TOKEN = '';
  showLogin();
  checkAuthState();
});

