'use strict';
const $ = s => document.querySelector(s);
const host = window.chrome && window.chrome.webview;
const use = n => `<svg><use href="#i-${n}"/></svg>`;
const esc = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));

let S = null, modalOpen = false, whatsnew = null, toastTimer = 0, editing = -1;

function send(cmd, data) {
  const m = Object.assign({ cmd }, data || {});
  if (host) host.postMessage(m); else if (window.mockHost) window.mockHost(m);
}

function recv(d) {
  if (d.type === 'state') { S = d; render(); }
  else if (d.type === 'page') openPage(d.page);
  else if (d.type === 'toast') toast(d.text);
}
window.recv = recv;
if (host) host.addEventListener('message', e => recv(e.data));

function render() {
  document.documentElement.dataset.theme = S.theme;
  document.querySelectorAll('[data-opt]').forEach(c => { c.checked = !!S[c.dataset.opt]; });
  $('#running').innerHTML = S.running
    ? 'Trạng thái: <b>đang chạy</b> — thanh tab đã gắn vào các cửa sổ Explorer.'
    : 'Trạng thái: <b>chưa chạy được</b> — thử bấm "Khởi động lại Explorer".';
  $('#running').classList.toggle('off', !S.running);
  $('#ver').textContent = 'MExplorer v' + S.version;
  renderMarks();
  renderUpdate();
}

function renderMarks() {
  const box = $('#marks');
  if (!S.bookmarks.length) {
    box.innerHTML = '<div class="empty">Chưa có bookmark. Mở một thư mục trong Explorer rồi bấm Ctrl + D để ghim vào thanh bookmark.</div>';
    return;
  }
  box.innerHTML = S.bookmarks.map((b, i) => editing === i
    ? `<div class="mk" data-i="${i}">${use('folder')}<input class="field" id="rn" value="${esc(b.name)}" aria-label="Tên bookmark"><button class="btn primary" data-act="saveName">Lưu</button><button class="btn" data-act="cancel">Huỷ</button></div>`
    : `<div class="mk" data-i="${i}">${use('folder')}<span class="nm" title="${esc(b.name)}">${esc(b.name)}</span><span class="pt" data-act="open" title="Mở trong Explorer">${esc(b.path)}</span>
       <span class="acts">
         <button class="ibtn" data-act="up" title="Lên" aria-label="Lên" ${i === 0 ? 'disabled' : ''}>${use('up')}</button>
         <button class="ibtn" data-act="down" title="Xuống" aria-label="Xuống" ${i === S.bookmarks.length - 1 ? 'disabled' : ''}>${use('down')}</button>
         <button class="ibtn" data-act="rename" title="Đổi tên" aria-label="Đổi tên">${use('pen')}</button>
         <button class="ibtn" data-act="del" title="Xoá" aria-label="Xoá">${use('trash')}</button>
       </span></div>`).join('');
  if (editing >= 0) { const inp = $('#rn'); inp.focus(); inp.select(); inp.addEventListener('keydown', e => { if (e.key === 'Enter') saveName(); if (e.key === 'Escape') { e.stopPropagation(); editing = -1; renderMarks(); } }); }
}

function saveMarks(list) { S.bookmarks = list; send('saveBookmarks', { list }); renderMarks(); }
function saveName() {
  const v = $('#rn').value.trim();
  const list = S.bookmarks.slice();
  if (v) list[editing] = Object.assign({}, list[editing], { name: v });
  editing = -1; saveMarks(list);
}

$('#marks').addEventListener('click', e => {
  const b = e.target.closest('[data-act]'); if (!b) return;
  const i = +b.closest('.mk').dataset.i, list = S.bookmarks.slice();
  switch (b.dataset.act) {
    case 'up': [list[i - 1], list[i]] = [list[i], list[i - 1]]; saveMarks(list); break;
    case 'down': [list[i + 1], list[i]] = [list[i], list[i + 1]]; saveMarks(list); break;
    case 'del': list.splice(i, 1); saveMarks(list); toast('Đã xoá bookmark'); break;
    case 'rename': editing = i; renderMarks(); break;
    case 'saveName': saveName(); break;
    case 'cancel': editing = -1; renderMarks(); break;
    case 'open': send('openPath', { path: S.bookmarks[i].path }); break;
  }
});

function renderUpdate() {
  const u = S.update || { status: 'idle' }, b = $('#upd'), line = $('#updline');
  b.className = 'ibtn upd ' + u.status;
  $('#latest').hidden = u.status !== 'latest';
  const tip = { checking: 'Đang kiểm tra…', latest: 'Đã là bản mới nhất', available: `Có bản mới v${u.version}`, downloading: `Đang tải… ${u.progress || 0}%`, error: 'Không kiểm tra được', dev: 'Bản chạy thử (không tự cập nhật)' }[u.status];
  b.title = 'Kiểm tra cập nhật' + (tip ? ' · ' + tip : '');
  if (u.status === 'available') line.innerHTML = `<b>Có bản mới v${esc(u.version)}</b><button class="btn primary" id="btnApply">Cập nhật ngay</button>`;
  else if (u.status === 'downloading') line.innerHTML = `Đang tải bản mới… <span class="bar"><i style="width:${u.progress || 0}%"></i></span>`;
  else if (u.status === 'latest') line.innerHTML = '<b>Bạn đang dùng bản mới nhất.</b>';
  else if (u.status === 'checking') line.textContent = 'Đang kiểm tra bản cập nhật…';
  else if (u.status === 'error') line.textContent = 'Không kiểm tra được bản cập nhật, thử lại sau.';
  else if (u.status === 'dev') line.textContent = 'Bản chạy thử: chưa cài bằng bộ cài nên không tự cập nhật.';
  else line.textContent = '';
  const ap = $('#btnApply'); if (ap) ap.onclick = () => send('applyUpdate');
}

function toast(text) {
  const t = $('#toast'); t.textContent = text; t.classList.add('show');
  clearTimeout(toastTimer); toastTimer = setTimeout(() => t.classList.remove('show'), 3000);
}

// ---------------------------------------------------------------- hộp thoại
function openModal(html) {
  $('#modal').innerHTML = `<button class="ibtn mx" data-close title="Đóng (Esc)" aria-label="Đóng">${use('x')}</button>` + html;
  $('#backdrop').hidden = false; $('#backdrop').classList.remove('closing'); modalOpen = true;
}
function closeModal() {
  if (!modalOpen) return; modalOpen = false;
  const bd = $('#backdrop'); bd.classList.add('closing');
  setTimeout(() => { bd.classList.remove('closing'); if (!modalOpen) bd.hidden = true; }, 160);
}
$('#backdrop').addEventListener('mousedown', e => { if (e.target === $('#backdrop')) closeModal(); });
$('#modal').addEventListener('click', e => {
  const b = e.target.closest('[data-close],[data-act]'); if (!b) return;
  if (b.hasAttribute('data-close')) return closeModal();
  const a = b.dataset.act;
  if (a === 'update') { closeModal(); send('applyUpdate'); }
  else if (a === 'restart') { closeModal(); send('restartExplorer'); toast('Đang khởi động lại Explorer…'); }
  else if (a === 'quit') { closeModal(); send('quit'); }
});
addEventListener('keydown', e => { if (e.key === 'Escape') closeModal(); });

function openKeys() {
  openModal(`<h2>Phím tắt</h2><div class="sub">Dùng trong cửa sổ Explorer có thanh tab MExplorer.</div>
    <div class="keys">
      <span><kbd>Ctrl</kbd> <kbd>T</kbd></span><span>Tab mới</span>
      <span><kbd>Ctrl</kbd> <kbd>W</kbd></span><span>Đóng tab (hoặc bấm chuột giữa vào tab)</span>
      <span><kbd>Ctrl</kbd> <kbd>Tab</kbd></span><span>Sang tab kế bên (thêm <kbd>Shift</kbd> để lùi)</span>
      <span><kbd>Ctrl</kbd> <kbd>1</kbd>…<kbd>9</kbd></span><span>Nhảy tới tab số 1…8, <kbd>9</kbd> là tab cuối</span>
      <span><kbd>Ctrl</kbd> <kbd>D</kbd></span><span>Thêm / bỏ bookmark thư mục đang mở</span>
      <span>Bấm bookmark</span><span>Mở ở tab đang xem · chuột giữa hoặc <kbd>Ctrl</kbd> + bấm: mở tab mới</span>
      <span>Kéo tab</span><span>Đổi chỗ · kéo xuống khỏi thanh để tách thành cửa sổ riêng</span>
      <span>Thả tab</span><span>Thả lên thanh tab của cửa sổ khác để gộp</span>
      <span>Chuột phải</span><span>Vào tab / bookmark để có thêm lựa chọn</span>
    </div>`);
}

async function openWhatsNew() {
  if (!whatsnew) { try { whatsnew = await (await fetch('whatsnew.json')).json(); } catch { whatsnew = { version: S ? S.version : '', new: [], improved: [], fixed: [] }; } }
  const w = whatsnew, d = (w.date || '').split('-').reverse().join('/');
  const g = (t, l) => l && l.length ? `<h3>${t}</h3><ul>${l.map(x => `<li>${esc(x)}</li>`).join('')}</ul>` : '';
  const u = S && S.update;
  openModal(`<h2>What's new</h2><div class="sub">v${esc(w.version)}${d ? ' · ' + d : ''}</div>` + g('Mới', w.new) + g('Cải thiện', w.improved) + g('Sửa lỗi', w.fixed) +
    (u && u.status === 'available' ? `<div class="newv rowb">Có bản mới v${esc(u.version)} <button class="btn primary" data-act="update">Cập nhật</button></div>` : ''));
}

function confirmBox(title, text, act, label) {
  openModal(`<h2>${title}</h2><div class="sub">${text}</div><div class="rowb" style="justify-content:flex-end;margin-top:16px"><button class="btn" data-close>Huỷ</button><button class="btn primary" data-act="${act}">${label}</button></div>`);
}

function openPage(p) {
  if (p === 'shortcuts') openKeys();
  else if (p === 'whatsnew') openWhatsNew();
  else if (p === 'update') { closeModal(); send('checkUpdate'); }
}

// ---------------------------------------------------------------- nút
document.querySelectorAll('[data-opt]').forEach(c => c.addEventListener('change', () => send('setOption', { name: c.dataset.opt, value: c.checked })));
$('#upd').onclick = () => S && S.update && S.update.status === 'available' ? send('applyUpdate') : send('checkUpdate');
$('#btnCheck').onclick = () => send('checkUpdate');
$('#btnWhatsNew').onclick = openWhatsNew;
$('#btnKeys').onclick = openKeys;
$('#btnFolderOpt').onclick = () => send('folderOptions');
$('#btnRestart').onclick = () => confirmBox('Khởi động lại Explorer?', 'Mọi cửa sổ Explorer và thanh taskbar sẽ tắt rồi mở lại trong vài giây.', 'restart', 'Khởi động lại');
$('#btnQuit').onclick = () => confirmBox('Tắt MExplorer?', 'Thanh tab và bookmark sẽ được gỡ khỏi các cửa sổ Explorer. Lần mở máy sau MExplorer sẽ tự chạy lại nếu đang bật "Khởi động cùng Windows".', 'quit', 'Tắt');
document.querySelectorAll('.winbtns button').forEach(b => b.onclick = () => send('win', { action: b.dataset.win }));
addEventListener('contextmenu', e => { if (!e.target.closest('input')) e.preventDefault(); });

if (!host) { const s = document.createElement('script'); s.src = 'settings-mock.js'; s.onload = () => send('ready'); document.head.appendChild(s); }
else send('ready');
