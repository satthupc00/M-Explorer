'use strict';
/* Giả lập phần Windows để xem thử / test giao diện trong trình duyệt (app thật không dùng file này). */
(function () {
  const PC = '::{20D04FE0-3AEA-1069-A2D8-08002B30309D}';
  let nextId = 1;
  const mk = path => ({ id: nextId++, path, hist: [path], hi: 0 });
  const title = p => p === PC ? 'This PC' : /^[A-Z]:\\$/i.test(p) ? `Work (${p.slice(0, 2)})` : p.replace(/\\$/, '').split('\\').pop();
  const st = {
    tabs: [mk('D:\\Spine Projects'), mk('D:\\Concept Art'), mk('C:\\Users\\Mondiro\\Downloads')],
    active: 1,
    bookmarks: ['Spine Projects', 'Cocos 2.1.3', 'Concept Art', 'Animation', '3D Models'].map(n => ({ name: n, path: 'D:\\' + n })),
    update: { status: 'latest', version: '', progress: 0 }, maximized: false, overlay: false,
    theme: new URLSearchParams(location.search).get('theme') || 'dark', winE: false, newWinTab: true, openFolders: true
  };
  window.mockState = st;
  const cur = () => st.tabs.find(t => t.id === st.active);
  function crumbs(p) {
    if (p === PC) return [{ name: 'This PC', path: PC }];
    const parts = p.replace(/\\$/, '').split('\\'), out = [{ name: 'This PC', path: PC }];
    let acc = '';
    parts.forEach((s, i) => { acc = i ? acc + '\\' + s : s + '\\'; out.push({ name: i ? s : title(s + '\\'), path: acc }); });
    return out;
  }
  function push() {
    const t = cur();
    window.recv(JSON.parse(JSON.stringify({
      type: 'state', version: '1.0.0',
      tabs: st.tabs.map(x => ({ id: x.id, title: title(x.path), path: x.path })),
      active: st.active, path: t.path, editable: t.path !== PC,
      canBack: t.hi > 0, canForward: t.hi < t.hist.length - 1,
      crumbs: crumbs(t.path),
      bookmarked: st.bookmarks.some(b => b.path.toLowerCase() === t.path.toLowerCase()),
      bookmarks: st.bookmarks,
      quick: ['Desktop', 'Downloads', 'Documents', 'Pictures', 'Videos', 'Music'].map(n => ({ name: n, path: 'C:\\Users\\Mondiro\\' + n })),
      drives: [{ name: 'This PC', path: PC, pc: true }, { name: 'Windows (C:)', path: 'C:\\' }, { name: 'Work (D:)', path: 'D:\\' }],
      update: st.update, maximized: st.maximized, status: '6 mục',
      theme: st.theme === 'system' ? 'dark' : st.theme, themeSetting: st.theme, winE: st.winE, newWinTab: st.newWinTab, openFolders: st.openFolders
    })));
  }
  function go(t, p) { t.hist.splice(t.hi + 1); t.hist.push(p); t.hi = t.hist.length - 1; t.path = p; }
  window.mockLog = [];
  window.mockHost = m => {
    window.mockLog.push(m);
    const t = cur();
    switch (m.cmd) {
      case 'ready': break;
      case 'layout': case 'folderOptions': case 'newFolder': case 'viewMenu': case 'dropIndex': case 'tabMenu': case 'markMenu': case 'focusView': return;
      case 'overlay': st.overlay = m.on; return;
      case 'newTab': { const n = mk(m.path || PC); st.tabs.push(n); st.active = n.id; break; }
      case 'closeTab': {
        const i = st.tabs.findIndex(x => x.id === m.id); if (i < 0) return;
        if (st.tabs.length === 1) return;
        st.tabs.splice(i, 1);
        if (st.active === m.id) st.active = st.tabs[Math.min(i, st.tabs.length - 1)].id;
        break;
      }
      case 'activateTab': st.active = m.id; break;
      case 'moveTab': { const i = st.tabs.findIndex(x => x.id === m.id); const x = st.tabs.splice(i, 1)[0]; st.tabs.splice(m.index, 0, x); break; }
      case 'nextTab': { const i = st.tabs.indexOf(t); st.active = st.tabs[(i + m.dir + st.tabs.length) % st.tabs.length].id; break; }
      case 'nav':
        if (m.action === 'back' && t.hi > 0) t.path = t.hist[--t.hi];
        else if (m.action === 'forward' && t.hi < t.hist.length - 1) t.path = t.hist[++t.hi];
        else if (m.action === 'up' && t.path !== PC) { const c = crumbs(t.path); go(t, c[c.length - 2].path); }
        break;
      case 'go': go(t, m.path); break;
      case 'goNewTab': { const n = mk(m.path); st.tabs.push(n); st.active = n.id; break; }
      case 'search': window.recv({ type: 'toast', text: 'Tìm: ' + m.text }); return;
      case 'toggleBookmark': {
        const i = st.bookmarks.findIndex(b => b.path.toLowerCase() === t.path.toLowerCase());
        if (i >= 0) st.bookmarks.splice(i, 1); else st.bookmarks.push({ name: title(t.path), path: t.path });
        window.recv({ type: 'toast', text: i >= 0 ? 'Đã bỏ bookmark' : 'Đã thêm bookmark' });
        break;
      }
      case 'moveBookmark': { const b = st.bookmarks.splice(m.from, 1)[0]; st.bookmarks.splice(m.to, 0, b); break; }
      case 'renameBookmark': st.bookmarks[m.index].name = m.name; break;
      case 'win': if (m.action === 'max') st.maximized = !st.maximized; break;
      case 'setView': window.recv({ type: 'status', text: '6 mục', view: m.view }); return;
      case 'setTheme': st.theme = m.value; break;
      case 'setOption': st[m.name] = m.value; break;
      case 'tearTab': { const i = st.tabs.findIndex(x => x.id === m.id); if (st.tabs.length > 1) { st.tabs.splice(i, 1); if (st.active === m.id) st.active = st.tabs[0].id; } break; }
      case 'checkUpdate': window.recv({ type: 'toast', text: 'Bạn đang dùng bản mới nhất' }); break;
    }
    push();
  };
})();
