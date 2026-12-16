'use strict';
const $ = id => document.getElementById(id);
const view = $('view'), canvas = $('screen'), cursorIcon = $('cursor');
const context = canvas.getContext('2d', { alpha: false });
const CLOSED_BY_NEW_CONNECTION = 4001;

let socket = null;
let leaving = false;                   // 使用者自己按了斷線
let cursor = { x: 0, y: 0 };           // 遠端像素座標
let lastLocalMove = 0;                 // 最後一次由本機移動游標的時間
let zoom = 1, scale = 1, offsetX = 0, offsetY = 0;
let focus = { x: 0, y: 0 };            // 放大時畫面中央對準的遠端座標
let direct = localStorage.getItem('touchMode') !== 'pad';   // 觸控模式:true=點哪到哪 false=觸控板

const send = message => { if (socket?.readyState === 1) socket.send(JSON.stringify(message)); };

// ---------- 登入與連線 ----------

async function start() {
  let response;
  try { response = await fetch('/session'); }
  catch {
    notice('連線中斷,重新連線中…', true);
    setTimeout(start, 1500);
    return;
  }
  if (response.ok) connect(); else showLogin('');
}

function showLogin(message) {
  $('remote').hidden = true;
  $('login').hidden = false;
  $('loginMessage').textContent = message;
  $('password').focus();
}

$('loginForm').addEventListener('submit', async event => {
  event.preventDefault();
  $('loginMessage').textContent = '';
  try {
    const response = await fetch('/login', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ password: $('password').value }),
    });
    if (response.ok) { $('password').value = ''; $('password').blur(); connect(); }
    else $('loginMessage').textContent = response.status === 429 ? '錯誤次數過多,請 5 分鐘後再試。' : '密碼錯誤。';
  } catch { $('loginMessage').textContent = '無法連線到電腦。'; }
});

function connect() {
  leaving = false;
  $('login').hidden = true;
  $('remote').hidden = false;
  notice('連線中…', true);
  const current = socket = new WebSocket(`wss://${location.host}/ws`);
  current.binaryType = 'arraybuffer';
  let drawing = Promise.resolve();     // 依序繪製,避免後到的畫面先畫
  current.onopen = () => notice('');
  current.onmessage = event => {
    if (typeof event.data === 'string') receive(JSON.parse(event.data));
    else drawing = drawing.then(() => draw(event.data)).catch(console.error).then(() => {
      if (current === socket) send({ t: 'ack' });
    });
  };
  current.onclose = event => {
    if (leaving) return;
    if (event.code === CLOSED_BY_NEW_CONNECTION) showLogin('已由另一個裝置接手操作。重新整理可取回控制。');
    else setTimeout(start, 500);
  };
}

async function draw(data) {
  const header = new DataView(data);
  const width = header.getInt32(0, true), height = header.getInt32(4, true), top = header.getInt32(8, true);
  const image = await createImageBitmap(new Blob([new Uint8Array(data, 12)], { type: 'image/jpeg' }));
  if (canvas.width !== width || canvas.height !== height) {
    canvas.width = width;
    canvas.height = height;
    layout();
  }
  context.drawImage(image, 0, top);
  image.close();
}

function receive(message) {
  switch (message.t) {
    case 'cursor':
      if (Date.now() - lastLocalMove > 300) { cursor = { x: message.x, y: message.y }; layout(); }
      break;
    case 'screen':
      notice(message.ok ? '' : '目前無法取得畫面,電腦可能已鎖定或正顯示 UAC 視窗。', true);
      break;
    case 'open':
      notice(message.ok ? '已在電腦開啟 ' + message.s : message.s ? '電腦無法開啟瀏覽器' : '這不是有效的網址');
      if (message.ok) $('link').value = '';
      break;
    case 'clipset':
      notice(message.ok ? '已放到遠端剪貼簿' : '遠端剪貼簿被占用,請再試一次');
      break;
    case 'clipget':
      if (message.ok && message.s) $('text').value = message.s;
      notice(!message.ok ? '遠端剪貼簿被占用,請再試一次' : message.s ? '已取得遠端剪貼簿' : '遠端剪貼簿沒有文字');
      break;
  }
}

let noticeTimer;
function notice(text, keep = false) {
  clearTimeout(noticeTimer);
  $('notice').textContent = text;
  $('notice').hidden = !text;
  if (text && !keep) noticeTimer = setTimeout(() => { $('notice').hidden = true; }, 2000);
}

// ---------- 畫面縮放:觸控板模式放大時跟著游標移動 ----------

function layout() {
  if (!canvas.width) return;
  if (!direct) focus = { ...cursor };  // 點哪到哪時畫面不能跟著游標跑,否則手指下的位置會改變
  const viewWidth = view.clientWidth, viewHeight = view.clientHeight;
  scale = Math.min(viewWidth / canvas.width, viewHeight / canvas.height) * zoom;
  offsetX = place(viewWidth, canvas.width * scale, focus.x * scale);
  offsetY = place(viewHeight, canvas.height * scale, focus.y * scale);
  canvas.style.transform = `translate(${offsetX}px, ${offsetY}px) scale(${scale})`;
  cursorIcon.style.transform = `translate(${offsetX + cursor.x * scale}px, ${offsetY + cursor.y * scale}px)`;
}

function place(viewSize, contentSize, focus) {
  if (contentSize <= viewSize) return (viewSize - contentSize) / 2;
  return Math.min(0, Math.max(viewSize - contentSize, viewSize / 2 - focus));
}

// 螢幕鍵盤彈出時縮小畫面,讓文字框保持可見
function fitViewport() {
  const viewport = window.visualViewport;
  $('remote').style.height = viewport.height + 'px';
  $('remote').style.top = viewport.offsetTop + 'px';
  focus = { ...cursor };
  layout();
}
window.visualViewport.addEventListener('resize', fitViewport);
window.visualViewport.addEventListener('scroll', fitViewport);

// ---------- 滑鼠 ----------

let pendingMove = 0;
function flushMove() {
  if (!pendingMove) return;
  cancelAnimationFrame(pendingMove);
  pendingMove = 0;
  send({ t: 'move', x: (Math.floor(cursor.x) + 0.5) / canvas.width, y: (Math.floor(cursor.y) + 0.5) / canvas.height });
}

function setCursor(x, y) {
  lastLocalMove = Date.now();
  cursor.x = Math.min(canvas.width - 1, Math.max(0, x));
  cursor.y = Math.min(canvas.height - 1, Math.max(0, y));
  if (!pendingMove) pendingMove = requestAnimationFrame(flushMove);
}

const button = (b, d) => { flushMove(); send({ t: 'button', b, d }); };
const click = b => { button(b, true); button(b, false); };

function toRemote(clientX, clientY) {
  const box = view.getBoundingClientRect();
  return { x: (clientX - box.left - offsetX) / scale, y: (clientY - box.top - offsetY) / scale };
}

function moveTo(clientX, clientY) {
  const point = toRemote(clientX, clientY);
  setCursor(point.x, point.y);
}

function moveToMouse(event) {
  cursorIcon.toggleAttribute('hidden', true);    // SVG 元素沒有 hidden 屬性可設
  moveTo(event.clientX, event.clientY);
}

// touchstart 已取消預設行為,觸控不會再產生 mouse 事件
let mouseDown = false;
view.addEventListener('mousedown', event => {
  event.preventDefault();
  document.activeElement?.blur();      // 讓鍵盤回到遠端
  mouseDown = true;
  moveToMouse(event);
  button(event.button, true);
});
// 監聽 window,拖曳到畫面外時仍能移動與放開
window.addEventListener('mousemove', event => {
  if (mouseDown || view.contains(event.target)) moveToMouse(event);
});
window.addEventListener('mouseup', event => {
  if (!mouseDown) return;
  event.preventDefault();
  mouseDown = event.buttons !== 0;
  button(event.button, false);
});
view.addEventListener('contextmenu', event => event.preventDefault());
view.addEventListener('wheel', event => {
  event.preventDefault();
  const unit = event.deltaMode === 1 ? 40 : 1.2;   // 行或像素,換算成 Windows 滾輪單位(一格 120)
  scroll(event.deltaX * unit, -event.deltaY * unit);
}, { passive: false });

let wheelX = 0, wheelY = 0;
function scroll(dx, dy) {
  wheelX += dx; wheelY += dy;
  const x = Math.trunc(wheelX), y = Math.trunc(wheelY);
  if (!x && !y) return;
  wheelX -= x; wheelY -= y;
  flushMove();
  send({ t: 'wheel', x, y });
}

// ---------- 觸控 ----------
// 點哪到哪:游標直接跳到手指位置,單指或三指移動=按住左鍵拖曳(可繪圖) 雙指輕點=右鍵
// 觸控板:單指移動=游標依手指移動的距離移動。其餘手勢相同:
// 輕點=左鍵 輕點兩下=雙擊 輕點後按住移動=拖曳
// 長按=右鍵 雙指移動=捲動 雙指開合=縮放

const TAP_MOVE = 8, TAP_DELAY = 220, LONG_PRESS = 550;
const SAME_SPOT = 30, EDGE = 20;       // 兩次輕點視為同一處的距離;畫面外仍算點在邊緣的距離
let gesture = null, tapTimer = null, lastTap = null;

const distance = t => Math.hypot(t[0].clientX - t[1].clientX, t[0].clientY - t[1].clientY);
const middle = t => ({               // 所有手指的中心
  x: [...t].reduce((sum, touch) => sum + touch.clientX, 0) / t.length,
  y: [...t].reduce((sum, touch) => sum + touch.clientY, 0) / t.length,
});

view.addEventListener('touchstart', event => {
  event.preventDefault();
  document.activeElement?.blur();
  cursorIcon.toggleAttribute('hidden', false);
  const touches = event.targetTouches; // 不含按在虛擬左右鍵上的手指
  if (touches.length === 1 && padHeld) {
    gesture = { type: 'move', x: touches[0].clientX, y: touches[0].clientY };   // 按住虛擬鍵拖曳
  } else if (touches.length === 1) {
    const { clientX: x, clientY: y } = touches[0];
    let afterTap = tapTimer !== null;
    clearTimeout(tapTimer);
    tapTimer = null;
    if (direct) {
      if (afterTap && Math.hypot(x - lastTap.x, y - lastTap.y) > SAME_SPOT) {
        click(0);                      // 很快點了另一處:先完成前一次點擊
        afterTap = false;
      }
      if (!onScreen(x, y)) { gesture = null; return; }
      if (!afterTap) { moveTo(x, y); layout(); }
    }
    gesture = { type: 'tap', afterTap, startX: x, startY: y, x, y };
    if (!afterTap) gesture.longPress = setTimeout(() => {
      gesture.type = 'done';
      click(2);
    }, LONG_PRESS);
  } else if (touches.length === 2) {
    endGesture();
    gesture = { type: 'two', start: Date.now(), distance: distance(touches), zoom, ...middle(touches) };
    if (direct) { moveTo(gesture.x, gesture.y); layout(); }   // 捲動手指所在的視窗
  } else if (touches.length === 3 && direct) {
    endGesture();
    gesture = { type: 'three', ...middle(touches) };
    moveTo(gesture.x, gesture.y);
    layout();
  }
}, { passive: false });

view.addEventListener('touchmove', event => {
  event.preventDefault();
  if (!gesture) return;
  const touches = event.targetTouches;
  if (touches.length === 3) moveThreeFingers(touches);
  else if (touches.length === 2) moveTwoFingers(touches);
  else if (touches.length === 1) moveOneFinger(touches[0]);
}, { passive: false });

function onScreen(clientX, clientY) {
  const { x, y } = toRemote(clientX, clientY), edge = EDGE / scale;
  return x >= -edge && y >= -edge && x <= canvas.width + edge && y <= canvas.height + edge;
}

function moveOneFinger(touch) {
  if (gesture.type === 'tap') {
    if (Math.hypot(touch.clientX - gesture.startX, touch.clientY - gesture.startY) < TAP_MOVE) return;
    clearTimeout(gesture.longPress);
    gesture.type = direct || gesture.afterTap ? 'drag' : 'move';
    if (direct) moveTo(gesture.startX, gesture.startY);   // 從手指落下處開始拖曳
    if (gesture.type === 'drag') button(0, true);
  }
  if (gesture.type !== 'move' && gesture.type !== 'drag') return;
  if (direct) moveTo(touch.clientX, touch.clientY);
  else {
    const speed = 1.4 / scale;
    setCursor(cursor.x + (touch.clientX - gesture.x) * speed, cursor.y + (touch.clientY - gesture.y) * speed);
  }
  gesture.x = touch.clientX; gesture.y = touch.clientY;
  layout();
}

function moveTwoFingers(touches) {
  const now = middle(touches);
  if (gesture.type === 'two') {
    if (Math.abs(distance(touches) - gesture.distance) > 24) gesture.type = 'pinch';
    else if (Math.hypot(now.x - gesture.x, now.y - gesture.y) > 10) gesture.type = 'scroll';
  }
  if (gesture.type === 'pinch') {
    const held = toRemote(gesture.x, gesture.y), oldZoom = zoom;
    zoom = Math.min(6, Math.max(1, gesture.zoom * distance(touches) / gesture.distance));
    if (direct) {                      // 兩指之間的內容跟著手指縮放與平移
      const box = view.getBoundingClientRect(), newScale = scale * zoom / oldZoom;
      focus = {
        x: held.x + (view.clientWidth / 2 - (now.x - box.left)) / newScale,
        y: held.y + (view.clientHeight / 2 - (now.y - box.top)) / newScale,
      };
      gesture.x = now.x; gesture.y = now.y;
    }
    layout();
  } else if (gesture.type === 'scroll') {
    scroll((gesture.x - now.x) * 3, (now.y - gesture.y) * 3);
    gesture.x = now.x; gesture.y = now.y;
  }
}

function moveThreeFingers(touches) {
  const now = middle(touches);
  if (gesture.type === 'three') {
    if (Math.hypot(now.x - gesture.x, now.y - gesture.y) < TAP_MOVE) return;
    gesture.type = 'drag';
    button(0, true);
  }
  if (gesture.type !== 'drag') return;
  moveTo(now.x, now.y);
  layout();
}

function endGesture() {
  if (!gesture) return;
  clearTimeout(gesture.longPress);
  if (gesture.type === 'drag') button(0, false);
  gesture = null;
}

view.addEventListener('touchend', event => {
  event.preventDefault();
  if (gesture?.type === 'tap') {
    if (gesture.afterTap) { click(0); click(0); }
    else {
      lastTap = { x: gesture.startX, y: gesture.startY };
      tapTimer = setTimeout(() => { tapTimer = null; click(0); }, TAP_DELAY);
    }
  } else if (direct && gesture?.type === 'two' && Date.now() - gesture.start < LONG_PRESS) click(2);
  endGesture();
}, { passive: false });
view.addEventListener('touchcancel', endGesture);

// 觸控板模式的虛擬左右鍵:可按住,同時用另一指滑動來拖曳
let padHeld = 0;                       // 目前按住的虛擬鍵數量
for (const [id, b] of [['padLeft', 0], ['padRight', 2]]) {
  const pad = $(id);
  let pointer = null;
  pad.addEventListener('touchstart', event => event.preventDefault(), { passive: false });
  pad.addEventListener('contextmenu', event => event.preventDefault());
  pad.addEventListener('pointerdown', event => {
    if (pointer !== null) return;
    pointer = event.pointerId;
    pad.setPointerCapture(pointer);
    pad.classList.add('held');
    padHeld++;
    if (tapTimer !== null) { clearTimeout(tapTimer); tapTimer = null; click(0); }   // 先完成前一次輕點
    if (gesture?.type === 'tap') { clearTimeout(gesture.longPress); gesture.type = 'move'; }
    button(b, true);
  });
  const up = event => {
    if (event.pointerId !== pointer) return;
    pointer = null;
    pad.classList.remove('held');
    padHeld--;
    button(b, false);
  };
  pad.addEventListener('pointerup', up);
  pad.addEventListener('pointercancel', up);
}

// ---------- 鍵盤 ----------

window.addEventListener('keydown', event => {
  if ($('remote').hidden || $('dock').contains(document.activeElement)) return;
  event.preventDefault();
  send({ t: 'key', c: event.code, d: true });
});
window.addEventListener('keyup', event => {
  if ($('remote').hidden || $('dock').contains(document.activeElement)) return;
  send({ t: 'key', c: event.code, d: false });
  if (event.key === 'Meta') release();  // macOS 按住 Command 時不會送出其他鍵的放開事件
});
// 離開頁面或切到文字框時放開所有按鍵,避免遠端卡鍵
const release = () => send({ t: 'release' });
window.addEventListener('blur', release);
$('dock').addEventListener('focusin', release);
document.addEventListener('visibilitychange', () => { if (document.hidden) release(); });

// ---------- 工具列 ----------

function togglePanel(name) {
  for (const id of ['Link', 'Text', 'Keys']) {
    const panel = $(id.toLowerCase() + 'Panel');
    panel.hidden = id !== name || !panel.hidden;
    $('show' + id).setAttribute('aria-expanded', String(!panel.hidden));
  }
}
$('showLink').onclick = () => { togglePanel('Link'); if (!$('linkPanel').hidden) $('link').focus(); };
$('showText').onclick = () => { togglePanel('Text'); if (!$('textPanel').hidden) $('text').focus(); };
$('showKeys').onclick = () => togglePanel('Keys');

$('collapse').onclick = () => {
  const collapsed = $('tools').hidden = !$('tools').hidden;
  if (collapsed) togglePanel('');
  $('dock').classList.toggle('collapsed', collapsed);
  $('collapse').setAttribute('aria-expanded', String(!collapsed));
  $('collapse').setAttribute('aria-label', collapsed ? '展開工具列' : '收合工具列');
  $('collapse').blur();
};

$('keysPanel').onclick = event => {
  const keys = event.target.dataset.keys?.split('+');
  if (!keys) return;
  for (const c of keys) send({ t: 'key', c, d: true });
  for (const c of keys.reverse()) send({ t: 'key', c, d: false });
  event.target.blur();
};

$('linkPanel').addEventListener('submit', event => {
  event.preventDefault();
  if ($('link').value.trim()) send({ t: 'open', s: $('link').value });
});

$('sendText').onclick = () => {
  if (!$('text').value) return;
  send({ t: 'text', s: $('text').value });
  $('text').value = '';
};
$('setClipboard').onclick = () => { if ($('text').value) send({ t: 'clipset', s: $('text').value }); };
$('getClipboard').onclick = () => send({ t: 'clipget' });
$('copyText').onclick = async () => {
  try { await navigator.clipboard.writeText($('text').value); }
  catch { $('text').select(); document.execCommand('copy'); }
  notice('已複製到本機');
};

function showTouchMode() {
  $('touchModeName').textContent = direct ? '直接點' : '觸控板';
  $('touchMode').classList.toggle('pad', !direct);
  $('padButtons').hidden = direct || !navigator.maxTouchPoints;
}
$('touchMode').hidden = !navigator.maxTouchPoints;
$('touchMode').onclick = () => {
  direct = !direct;
  localStorage.setItem('touchMode', direct ? 'direct' : 'pad');
  showTouchMode();
  layout();
  $('touchMode').blur();
  notice(direct ? '直接點:點哪裡,滑鼠就在哪裡' : '觸控板:滑動手指來移動滑鼠');
};
showTouchMode();

// iPhone 的 Safari 不支援網頁全螢幕
$('fullscreen').hidden = !document.fullscreenEnabled;
$('fullscreen').onclick = event => {
  event.target.blur();
  if (document.fullscreenElement) document.exitFullscreen(); else document.documentElement.requestFullscreen();
};

$('disconnect').onclick = async () => {
  leaving = true;
  socket.close();
  await fetch('/logout', { method: 'POST' }).catch(() => {});
  showLogin('已斷線。');
};

start();
