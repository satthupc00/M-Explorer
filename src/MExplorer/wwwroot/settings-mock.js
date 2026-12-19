'use strict';
/* Giả lập app để xem thử / test trang Cài đặt trong trình duyệt (app thật không dùng file này). */
(function () {
  const st = {
    type: 'state', version: '2.0.0', theme: new URLSearchParams(location.search).get('theme') || 'light',
    autoMerge: true, tabsInTitle: true, startup: true, running: true,
    bookmarks: [['Spine Projects', 'D:\\Spine Projects'], ['Cocos 2.1.3', 'D:\\Cocos 2.1.3'], ['Concept Art', 'E:\\Concept Art'], ['Download', 'C:\\Users\\Mondiro\\Downloads']].map(([name, path]) => ({ name, path })),
    update: { status: 'latest', version: '', progress: 0 }
  };
  window.mockState = st; window.mockLog = [];
  const push = () => window.recv(JSON.parse(JSON.stringify(st)));
  window.mockHost = m => {
    window.mockLog.push(m);
    if (m.cmd === 'setOption') st[m.name] = m.value;
    if (m.cmd === 'saveBookmarks') st.bookmarks = m.list;
    if (m.cmd === 'checkUpdate') { st.update = { status: 'latest' }; window.recv({ type: 'toast', text: 'Bạn đang dùng bản mới nhất' }); }
    push();
  };
})();
