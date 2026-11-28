'use strict';
const $ = s => document.querySelector(s);
const host = window.chrome && window.chrome.webview;
const use = n => `<svg><use href="#i-${n}"/></svg>`;
const esc = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));

let S = null;            // trạng thái mới nhất do app gửi sang
let modalOpen = false, dragging = false, pendingRender = false, editing = false;
let whatsnew = null, toastTimer = 0, lastLayout = '';

function send(cmd, data) {
  const m = Object.assign({ cmd }, data || {});
  if (host) host.postMessage(m); else if (window.mockHost) window.mockHost(m);
}

function recv(d) {
  switch (d.type) {
    case 'state': S = d; render(); break;
    case 'status': $('#status').textContent = d.text; setView(d.view); break;
    case 'theme': document.documentElement.dataset.theme = d.theme; break;
    case 'dropPreview': ghost(d.x, d.title); break;
    case 'dragHide': { const el = $(`#tabs .tab[data-id="${d.id}"]`); if (el) { el.classList.add('torn'); moveInk(); } break; }
    case 'dragEnd': ghost(null); document.querySelectorAll('#tabs .torn').forEach(e => e.classList.remove('torn')); moveInk(); break;
    case 'toast': toast(d.text); break;
    case 'window': document.body.classList.toggle('max', !!d.maximized); break;
    case 'focusAddr': editAddr(); break;
    case 'focusSearch': $('#q').focus(); $('#q').select(); break;
    case 'renameMark': openRename(d.index, d.name); break;
  }
}
window.recv = recv;
if (host) host.addEventListener('message', e => recv(e.data));

// ---------------------------------------------------------------- vẽ giao diện

function render() {
  if (!S) return;
  if (dragging) { pendingRender = true; return; }
  document.body.classList.toggle('max', !!S.maximized);
  if (S.theme) document.documentElement.dataset.theme = S.theme;
  renderTabs();
  $('#back').disabled = !S.canBack;
  $('#fwd').disabled = !S.canForward;
  if (!editing) renderCrumbs();
  $('#star').classList.toggle('on', !!S.bookmarked);
  renderMarks();
  renderUpdate();
  $('#status').textContent = S.status || '';
  if (modalOpen && $('#modal').dataset.kind === 'settings') openSettings();
  reportLayout();
}

function renderTabs() {
  const box = $('#tabs'), add = $('#newtab');
  const have = new Map([...box.querySelectorAll('.tab')].map(el => [+el.dataset.id, el]));
  for (const t of S.tabs) {
    let el = have.get(t.id);
    if (!el) {
      el = document.createElement('div');
      el.className = 'tab'; el.dataset.id = t.id; el.setAttribute('role', 'tab');
      el.innerHTML = `${use('folder')}<span></span><button class="x" title="Đóng tab (Ctrl+W)" aria-label="Đóng tab">${use('x')}</button>`;
    }
    have.delete(t.id);
    el.querySelector('span').textContent = t.title;
    el.title = t.title;
    el.classList.toggle('on', t.id === S.active);
    box.insertBefore(el, add);
  }
  for (const el of have.values()) el.remove();
  moveInk();
}

function moveInk() {
  const on = $('#tabs .tab.on'), ink = $('#ink');
  if (!on) return;
  ink.style.left = (on.offsetLeft + 12) + 'px';
  ink.style.width = Math.max(0, on.offsetWidth - 24) + 'px';
}

function renderCrumbs() {
  const a = $('#addr');
  a.classList.remove('edit');
  a.innerHTML = S.crumbs.map((c, i) => `<b data-i="${i}">${esc(c.name)}</b>`).join(use('chev'));
  a.scrollLeft = a.scrollWidth;
}

function renderMarks() {
  const box = $('#marks');
  if (!S.bookmarks.length) {
    box.innerHTML = `<span class="hint">${use('star')}Bấm ngôi sao bên cạnh ô địa chỉ để ghim thư mục đang mở vào đây</span>`;
    return;
  }
  box.innerHTML = S.bookmarks.map((b, i) =>
    `<div class="mark" role="button" data-i="${i}" title="${esc(b.path)}&#10;Bấm: mở · Chuột giữa: mở tab mới · Chuột phải: thêm lựa chọn">${use('folder')}<span>${esc(b.name)}</span></div>`).join('');
}

function setView(v) {
  document.querySelectorAll('#views .vbtn[data-view]').forEach(b => b.classList.toggle('on', b.dataset.view === v));
}

/* Tab đang được kéo từ cửa sổ khác: chen 1 tab "ma" vào đúng chỗ con trỏ */
let ghostEl = null, ghostIndex = -1;
function ghost(x, title) {
  const box = $('#tabs'), add = $('#newtab');
  if (x == null) {
    if (ghostEl) { flip(box, () => ghostEl.remove()); ghostEl = null; }
    ghostIndex = -1; box.classList.remove('ghosting');
    return;
  }
  box.classList.add('ghosting');
  if (!ghostEl) {
    ghostEl = document.createElement('div');
    ghostEl.className = 'tab ghost';
    ghostEl.innerHTML = `${use('folder')}<span></span>`;
  }
  ghostEl.querySelector('span').textContent = title || '';
  const list = [...box.querySelectorAll('.tab:not(.torn):not(.ghost)')];
  const bx = box.getBoundingClientRect().left;
  let i = list.findIndex(el => x < bx + el.offsetLeft + el.offsetWidth / 2);
  if (i < 0) i = list.length;
  if (i !== ghostIndex || !ghostEl.parentNode) {
    ghostIndex = i;
    flip(box, () => box.insertBefore(ghostEl, list[i] || add));
    send('dropIndex', { index: i });
  }
}

function renderUpdate() {
  const u = S.update || { status: 'idle' }, b = $('#upd');
  b.className = 'ibtn upd ' + u.status;
  const tip = {
    checking: 'Đang kiểm tra…', latest: 'Đã là bản mới nhất',
    available: `Có bản mới v${u.version} — bấm để cập nhật`,
    downloading: `Đang tải bản mới… ${u.progress || 0}%`, error: 'Không kiểm tra được, bấm để thử lại'
  }[u.status];
  b.title = 'Kiểm tra cập nhật' + (tip ? ' · ' + tip : '');
  $('#latest').hidden = u.status !== 'latest';
}

/* Báo cho app biết vùng trống để đặt khung file thật của Windows vào */
function reportLayout() {
  const r = $('#view').getBoundingClientRect();
  const m = { top: r.top, left: r.left, right: innerWidth - r.right, bottom: innerHeight - r.bottom };
  const key = JSON.stringify(m);
  if (key !== lastLayout) { lastLayout = key; send('layout', m); }
}
addEventListener('resize', () => { moveInk(); reportLayout(); });

function toast(text) {
  const t = $('#toast');
  t.textContent = text; t.classList.add('show');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.remove('show'), 3200);
}

// ---------------------------------------------------------------- kéo đổi chỗ (tab, bookmark)

function flip(container, mutate) {
  const first = new Map([...container.children].map(el => [el, el.getBoundingClientRect()]));
  mutate();
  for (const el of container.children) {
    if (el.classList.contains('dragging') || el.id === 'ink') continue;
    const a = first.get(el); if (!a) continue;
    const b = el.getBoundingClientRect(), dx = a.left - b.left;
    if (!dx) continue;
    el.style.transition = 'none'; el.style.transform = `translateX(${dx}px)`;
    requestAnimationFrame(() => { el.style.transition = 'transform var(--t-med) var(--ease-out)'; el.style.transform = ''; });
  }
}

function sortable(box, sel, opts) {
  box.addEventListener('pointerdown', e => {
    if (e.button !== 0) return;
    const el = e.target.closest(sel);
    if (!el || e.target.closest('.x')) return;
    if (opts.onDown) opts.onDown(el);
    const items = () => [...box.querySelectorAll(sel)];
    const old = items().indexOf(el);
    const boxLeft = box.getBoundingClientRect().left;
    const grab = e.clientX - el.getBoundingClientRect().left;
    let drag = false;
    const move = ev => {
      if (!drag) {
        if (Math.abs(ev.clientX - e.clientX) < 5) return;
        drag = dragging = true;
        el.classList.add('dragging'); box.classList.add('sorting');
      }
      // Kéo tab ra khỏi thanh tab: tháo thành cửa sổ riêng (cửa sổ mới đi theo chuột)
      if (opts.onTear && (ev.clientY > 92 || ev.clientY < -30 || ev.clientX < -30 || ev.clientX > innerWidth + 30)) {
        up({ type: 'cancel', instant: true });
        opts.onTear(el);
        return;
      }
      const list = items();
      const lo = list[0].offsetLeft, last = list[list.length - 1];
      const hi = last.offsetLeft + last.offsetWidth - el.offsetWidth;
      const want = Math.max(lo - 6, Math.min(hi + 6, ev.clientX - grab - boxLeft + box.scrollLeft));
      const prev = el.previousElementSibling, next = el.nextElementSibling;
      if (prev && prev.matches(sel) && want < prev.offsetLeft + prev.offsetWidth / 2) flip(box, () => box.insertBefore(el, prev));
      else if (next && next.matches(sel) && want + el.offsetWidth > next.offsetLeft + next.offsetWidth / 2) flip(box, () => box.insertBefore(next, el));
      el.style.transform = `translateX(${want - el.offsetLeft}px) scale(1.04)`;
    };
    const key = ev => { if (ev.key === 'Escape' && drag) { ev.stopPropagation(); up({ type: 'cancel' }); } };
    const up = ev => {
      removeEventListener('pointermove', move); removeEventListener('pointerup', up); removeEventListener('pointercancel', up);
      removeEventListener('keydown', key, true);
      if (!drag) { if (ev.type === 'pointerup' && opts.onTap) opts.onTap(el, ev); return; }
      if (ev.type !== 'pointerup') {
        // Huỷ kéo (Esc): trả phần tử về đúng chỗ cũ
        const list = items().filter(x => x !== el);
        flip(box, () => box.insertBefore(el, list[old] || (list.length ? list[list.length - 1].nextSibling : null)));
      }
      el.style.transition = ev.instant ? 'none' : 'transform var(--t-med) var(--ease-out)';
      el.style.transform = '';
      setTimeout(() => {
        el.style.transition = '';
        el.classList.remove('dragging'); box.classList.remove('sorting');
        dragging = false;
        const now = items().indexOf(el);
        if (now !== old) opts.onDrop(el, now, old);
        if (pendingRender || now === old) { pendingRender = false; render(); }
      }, ev.instant ? 0 : 230);
    };
    addEventListener('pointermove', move); addEventListener('pointerup', up); addEventListener('pointercancel', up);
    addEventListener('keydown', key, true);
  });
}

sortable($('#tabs'), '.tab', {
  onDown: el => { if (+el.dataset.id !== S.active) send('activateTab', { id: +el.dataset.id }); },
  onTear: el => send('tearTab', { id: +el.dataset.id }),
  onDrop: (el, index) => {
    const id = +el.dataset.id, t = S.tabs.find(x => x.id === id);
    S.tabs = S.tabs.filter(x => x !== t); S.tabs.splice(index, 0, t);
    send('moveTab', { id, index });
  }
});
sortable($('#marks'), '.mark', {
  onTap: el => { const b = S.bookmarks[+el.dataset.i]; if (b) send('go', { path: b.path }); },
  onDrop: (el, to, from) => {
    const b = S.bookmarks.splice(from, 1)[0]; S.bookmarks.splice(to, 0, b);
    send('moveBookmark', { from, to });
  }
});

// ---------------------------------------------------------------- thao tác

$('#tabs').addEventListener('click', e => {
  const x = e.target.closest('.x');
  if (x) send('closeTab', { id: +x.closest('.tab').dataset.id });
});
$('#tabs').addEventListener('mousedown', e => { if (e.button === 1) e.preventDefault(); });
$('#tabs').addEventListener('auxclick', e => {
  const t = e.target.closest('.tab');
  if (t && e.button === 1) send('closeTab', { id: +t.dataset.id });
});
$('#tabs').addEventListener('contextmenu', e => {
  e.preventDefault();
  const t = e.target.closest('.tab');
  if (t) send('tabMenu', { id: +t.dataset.id });
});
$('#newtab').onclick = () => send('newTab');

$('#marks').addEventListener('mousedown', e => { if (e.button === 1) e.preventDefault(); });
$('#marks').addEventListener('auxclick', e => {
  const m = e.target.closest('.mark');
  if (m && e.button === 1) send('goNewTab', { path: S.bookmarks[+m.dataset.i].path });
});
$('#marks').addEventListener('contextmenu', e => {
  e.preventDefault();
  const m = e.target.closest('.mark');
  if (m) send('markMenu', { index: +m.dataset.i });
});
$('#marks').addEventListener('wheel', e => { $('#marks').scrollLeft += e.deltaY || e.deltaX; }, { passive: true });

$('#back').onclick = () => send('nav', { action: 'back' });
$('#fwd').onclick = () => send('nav', { action: 'forward' });
$('#upBtn').onclick = () => send('nav', { action: 'up' });
$('#reload').onclick = () => send('nav', { action: 'refresh' });
$('#star').onclick = () => send('toggleBookmark');
$('#folderOpt').onclick = () => send('folderOptions');
$('#upd').onclick = () => send('checkUpdate');
$('#btnSettings').onclick = openSettings;
document.querySelectorAll('#views .vbtn[data-view]').forEach(b => b.onclick = () => { setView(b.dataset.view); send('setView', { view: b.dataset.view }); });
$('#viewMore').onclick = () => send('viewMenu');
document.querySelectorAll('.winbtns button').forEach(b => b.onclick = () => send('win', { action: b.dataset.win }));
$('#rz').addEventListener('pointerdown', e => { if (e.button === 0) send('win', { action: 'resizeTop' }); });

// Ô địa chỉ: bấm tên thư mục để nhảy tới, bấm chỗ trống để gõ đường dẫn
$('#addr').addEventListener('click', e => {
  if (editing) return;
  const b = e.target.closest('b');
  if (b) send('go', { path: S.crumbs[+b.dataset.i].path }); else editAddr();
});
function editAddr() {
  if (editing || !S) return;
  editing = true;
  const a = $('#addr');
  a.classList.add('edit');
  a.innerHTML = '<input type="text" spellcheck="false" autocomplete="off" aria-label="Đường dẫn">';
  const inp = a.firstChild;
  inp.value = S.editable ? S.path : '';
  inp.focus(); inp.select();
  const done = go => {
    if (!editing) return;
    editing = false;
    const v = inp.value.trim();
    renderCrumbs();
    if (go && v) send('go', { path: v });
  };
  inp.addEventListener('keydown', e => {
    if (e.key === 'Enter') { e.preventDefault(); done(true); }
    else if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); done(false); }
  });
  inp.addEventListener('blur', () => done(false));
}

$('#q').addEventListener('keydown', e => {
  if (e.key === 'Enter') { send('search', { text: e.target.value }); }
  else if (e.key === 'Escape') { e.target.value = ''; e.target.blur(); e.stopPropagation(); }
});

addEventListener('keydown', e => {
  if (e.key === 'Escape') { if (modalOpen) closeModal(); return; }
  if (modalOpen || !S) return;
  const c = e.ctrlKey, a = e.altKey, k = e.key.toLowerCase();
  if (c && k === 't') send('newTab');
  else if (c && k === 'w') send('closeTab', { id: S.active });
  else if (c && e.key === 'Tab') send('nextTab', { dir: e.shiftKey ? -1 : 1 });
  else if (c && k === 'd') send('toggleBookmark');
  else if (c && k === 'n') send('newFolder');
  else if ((c && k === 'l') || (a && k === 'd') || e.key === 'F4') editAddr();
  else if ((c && (k === 'e' || k === 'f')) || e.key === 'F3') { $('#q').focus(); $('#q').select(); }
  else if (a && e.key === 'ArrowLeft') send('nav', { action: 'back' });
  else if (a && e.key === 'ArrowRight') send('nav', { action: 'forward' });
  else if (a && e.key === 'ArrowUp') send('nav', { action: 'up' });
  else if (e.key === 'F5') send('nav', { action: 'refresh' });
  else return;
  e.preventDefault();
});
addEventListener('contextmenu', e => { if (!e.target.closest('input')) e.preventDefault(); });

// ---------------------------------------------------------------- hộp thoại

function openModal(html, kind) {
  $('#modal').dataset.kind = kind || '';
  $('#modal').innerHTML = `<button class="ibtn mx" data-close title="Đóng (Esc)" aria-label="Đóng">${use('x')}</button>` + html;
  $('#backdrop').hidden = false; $('#backdrop').classList.remove('closing');
  if (!modalOpen) { modalOpen = true; send('overlay', { on: true }); }
}
function closeModal() {
  if (!modalOpen) return;
  modalOpen = false;
  const bd = $('#backdrop');
  bd.classList.add('closing');
  setTimeout(() => {
    bd.classList.remove('closing');
    if (modalOpen) return;
    bd.hidden = true;
    send('overlay', { on: false });
  }, 160);
}
$('#backdrop').addEventListener('mousedown', e => { if (e.target === $('#backdrop')) closeModal(); });
$('#modal').addEventListener('click', e => {
  const b = e.target.closest('[data-close],[data-act]');
  if (!b) return;
  if (b.hasAttribute('data-close')) return closeModal();
  const act = b.dataset.act;
  if (act === 'whatsnew') openWhatsNew();
  else if (act === 'update') { closeModal(); send('checkUpdate'); }
  else if (act === 'folderOptions') send('folderOptions');
  else if (act === 'keys') openKeys();
  else if (act === 'settings') openSettings();
  else if (act === 'theme') send('setTheme', { value: b.dataset.v });
});
$('#modal').addEventListener('change', e => {
  if (e.target.matches('[data-opt]')) send('setOption', { name: e.target.dataset.opt, value: e.target.checked });
});

function openSettings() {
  const chip = (v, label) => `<button class="chip${S.themeSetting === v ? ' on' : ''}" data-act="theme" data-v="${v}">${label}</button>`;
  const opt = (name, label, desc) => `<label class="opt"><input type="checkbox" data-opt="${name}"${S[name] ? ' checked' : ''}><span>${label}<small>${desc}</small></span></label>`;
  openModal(`
    <h2>Cài đặt</h2>
    <h3>Giao diện</h3>
    <div class="chips">${chip('dark', 'Tối')}${chip('light', 'Sáng')}${chip('system', 'Theo Windows')}</div>
    <h3>Phiên bản</h3>
    <div class="rowb">
      <span>MExplorer v${esc(S.version)}</span>
      <button class="btn" data-act="update">${use('refresh')}Kiểm tra cập nhật</button>
      <button class="btn" data-act="whatsnew">${use('sparkles')}What's new</button>
    </div>
    <h3>Thay Explorer của Windows</h3>
    ${opt('winE', 'Bấm <kbd>Win</kbd> <kbd>E</kbd> mở MExplorer', 'Thay cho cửa sổ Explorer mặc định của Windows.')}
    ${opt('newWinTab', '“Mở trong cửa sổ mới” mở thành tab', 'Chuột phải vào thư mục > Open in new window sẽ mở tab mới trong MExplorer.')}
    ${opt('openFolders', 'Mở thư mục từ app khác bằng MExplorer', 'Desktop, trình duyệt, phần mềm khác… mở thư mục hay ổ đĩa sẽ vào tab MExplorer.')}
    <h3>Khác</h3>
    <div class="rowb">
      <button class="btn" data-act="keys">${use('keyboard')}Phím tắt</button>
      <button class="btn" data-act="folderOptions" title="Cài đặt gốc của Explorer: hiện file ẩn, hiện đuôi file…">${use('sliders')}Folder Options</button>
    </div>`, 'settings');
}

function openKeys() {
  openModal(`
    <h2>Phím tắt</h2><div class="sub">Dùng được cả khi đang đứng trong khung file.</div>
    <div class="keys">
      <span><kbd>Ctrl</kbd> <kbd>T</kbd></span><span>Tab mới</span>
      <span><kbd>Ctrl</kbd> <kbd>W</kbd></span><span>Đóng tab (hoặc bấm chuột giữa vào tab)</span>
      <span><kbd>Ctrl</kbd> <kbd>Tab</kbd></span><span>Sang tab kế bên</span>
      <span><kbd>Ctrl</kbd> <kbd>D</kbd></span><span>Thêm / bỏ bookmark thư mục đang mở</span>
      <span><kbd>Ctrl</kbd> <kbd>N</kbd></span><span>Tạo thư mục mới</span>
      <span><kbd>Ctrl</kbd> <kbd>L</kbd></span><span>Gõ đường dẫn</span>
      <span><kbd>Ctrl</kbd> <kbd>F</kbd></span><span>Tìm trong thư mục</span>
      <span><kbd>Alt</kbd> <kbd>←</kbd> <kbd>→</kbd> <kbd>↑</kbd></span><span>Lùi / tiến / lên thư mục cha</span>
      <span>Kéo tab</span><span>Đổi chỗ; kéo xuống khỏi thanh tab để tách thành cửa sổ riêng</span>
      <span>Thả tab</span><span>Rê lên thanh tab của cửa sổ khác, tab chen vào chỗ con trỏ, thả ra để gộp</span>
      <span><kbd>Esc</kbd></span><span>Huỷ khi đang kéo tab</span>
    </div>
    <div class="rowb" style="margin-top:16px;justify-content:flex-end"><button class="btn" data-act="settings">Quay lại Cài đặt</button></div>`);
}

async function openWhatsNew() {
  if (!whatsnew) {
    try { whatsnew = await (await fetch('whatsnew.json')).json(); } catch { whatsnew = { version: S ? S.version : '', date: '', new: [], improved: [], fixed: [] }; }
  }
  const w = whatsnew, d = (w.date || '').split('-').reverse().join('/');
  const group = (title, list) => list && list.length ? `<h3>${title}</h3><ul>${list.map(x => `<li>${esc(x)}</li>`).join('')}</ul>` : '';
  const u = S && S.update;
  openModal(`<h2>What's new</h2><div class="sub">v${esc(w.version)}${d ? ' · ' + d : ''}</div>` +
    group('Mới', w.new) + group('Cải thiện', w.improved) + group('Sửa lỗi', w.fixed) +
    (u && u.status === 'available' ? `<div class="newv rowb">Có bản mới v${esc(u.version)} <button class="btn primary" data-act="update">Cập nhật</button></div>` : ''));
}

function openRename(index, name) {
  openModal(`<h2>Đổi tên bookmark</h2><div class="sub">Chỉ đổi tên hiển thị, không đổi tên thư mục thật.</div>
    <input class="field" id="rn" type="text" spellcheck="false" autocomplete="off" aria-label="Tên bookmark">
    <div class="rowb" style="margin-top:14px;justify-content:flex-end">
      <button class="btn" data-close>Huỷ</button><button class="btn primary" id="rnOk">Lưu</button></div>`);
  const inp = $('#rn');
  inp.value = name; inp.focus(); inp.select();
  const ok = () => { const v = inp.value.trim(); if (v) send('renameBookmark', { index, name: v }); closeModal(); };
  $('#rnOk').onclick = ok;
  inp.addEventListener('keydown', e => { if (e.key === 'Enter') ok(); });
}

// ---------------------------------------------------------------- khởi động
if (!host) {
  const s = document.createElement('script');
  s.src = 'mock.js'; s.onload = () => send('ready');
  document.head.appendChild(s);
} else send('ready');
