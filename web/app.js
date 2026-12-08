(() => {
  'use strict';
  const wv = window.chrome.webview;
  const post = (type, d = {}) => wv.postMessage({ type, ...d });
  // the macOS host (mac/) sets this in its bridge shim: POSIX paths, ⌘ as the app's modifier, native window buttons
  const MAC = window.goblinPlatform === 'mac', SEP = MAC ? '/' : '\\';
  // the key that holds Goblin's shortcuts: Ctrl on Windows (with Shift where the shell wants Ctrl), ⌘ on macOS
  const mod = e => MAC ? e.metaKey && !e.ctrlKey && !e.altKey : e.ctrlKey && !e.altKey && !e.metaKey;
  const $ = s => document.querySelector(s);
  const esc = s => String(s ?? '').replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  const cp = n => String.fromCodePoint(n);
  const ICON = { cc: cp(0xF06C4), pwsh: cp(0xEBC7), ps: cp(0xF0A0A), cmd: cp(0xEBC4), wsl: cp(0xEBC6), ubuntu: cp(0xEBC9), bash: cp(0xEBCA), zsh: cp(0xEBCA), fish: cp(0xF023A) };
  const iconOf = s => s.Kind === 'wsl' && /ubuntu/i.test(s.Label) ? ICON.ubuntu : ICON[s.Kind] || cp(0xEA85);
  // bundled symbols are Nerd Fonts v3; installed Hack NF / any NF v2 covers the legacy codepoints (U+F500-FD46)
  const BASE_FONT = "'JBM', 'Sym', 'Hack NF', 'Hack Nerd Font', 'Symbols Nerd Font', Consolas, Menlo, monospace";
  // background, foreground, cursor, selection, then the 16 ANSI colours
  const KEYS16 = ['black', 'red', 'green', 'yellow', 'blue', 'magenta', 'cyan', 'white', 'brightBlack', 'brightRed', 'brightGreen', 'brightYellow', 'brightBlue', 'brightMagenta', 'brightCyan', 'brightWhite'];
  const RAW = {
    'DECK': ['#090e10', '#e2e9e4', '#63f7a6', 'rgba(99,247,166,.28)', '#0e1517 #ff6b6b #63f7a6 #f2c879 #7aa8ff #c59cff #5fe0d0 #c9d4ce #56685f #ff9090 #9dffc8 #ffe0a3 #a6c6ff #dcc2ff #9cf0e6 #f4f8f5'],
    'DECK AMBER': ['#0d0a07', '#efe4cf', '#ffb547', 'rgba(255,181,71,.26)', '#17120c #ff6b5b #b8d67a #ffb547 #8fb0e8 #d79ad8 #7fd4c4 #d6cbb4 #6b5f4b #ff9384 #d2eb9c #ffd28a #b4ccf5 #ebc0ec #a8eadf #fbf5e8'],
    'DECK COBALT': ['#070b14', '#dfe6f2', '#7aa8ff', 'rgba(122,168,255,.28)', '#0d1320 #ff6b81 #63f7a6 #f2c879 #7aa8ff #c59cff #5fd8f0 #c5cee0 #4d5b78 #ff94a5 #9dffc8 #ffe0a3 #a9c6ff #dcc2ff #9ae9f8 #f3f6fb'],
    'DECK OXIDE': ['#0f0909', '#ecdfdc', '#ff7a6b', 'rgba(255,122,107,.26)', '#1a1010 #ff6b6b #8fd694 #f2c879 #7aa8ff #e39ac2 #6fd3c8 #d4c6c3 #6e5856 #ff9a9a #b5ecb9 #ffe0a3 #a6c6ff #f2c0dc #a2ebe2 #faf3f1'],
    'Tango Dark': ['#000000', '#d3d7cf', '#ffffff', '', '#000000 #cc0000 #4e9a06 #c4a000 #3465a4 #75507b #06989a #d3d7cf #555753 #ef2929 #8ae234 #fce94f #729fcf #ad7fa8 #34e2e2 #eeeeec'],
    'Campbell': ['#0c0c0c', '#cccccc', '#ffffff', '', '#0c0c0c #c50f1f #13a10e #c19c00 #0037da #881798 #3a96dd #cccccc #767676 #e74856 #16c60c #f9f1a5 #3b78ff #b4009e #61d6d6 #f2f2f2'],
    'One Half Dark': ['#282c34', '#dcdfe4', '#ffffff', '', '#282c34 #e06c75 #98c379 #e5c07b #61afef #c678dd #56b6c2 #dcdfe4 #5a6374 #e06c75 #98c379 #e5c07b #61afef #c678dd #56b6c2 #dcdfe4'],
    'Solarized Dark': ['#002b36', '#839496', '#ffffff', '', '#002b36 #dc322f #859900 #b58900 #268bd2 #d33682 #2aa198 #eee8d5 #073642 #cb4b16 #586e75 #657b83 #839496 #6c71c4 #93a1a1 #fdf6e3'],
    'Dracula': ['#282a36', '#f8f8f2', '#f8f8f2', '', '#21222c #ff5555 #50fa7b #f1fa8c #bd93f9 #ff79c6 #8be9fd #f8f8f2 #6272a4 #ff6e6e #69ff94 #ffffa5 #d6acff #ff92df #a4ffff #ffffff'],
  };
  const hexA = (h, a) => { const n = parseInt(h.slice(1), 16); return `rgba(${n >> 16},${n >> 8 & 255},${n & 255},${a})`; };
  const SCHEMES = {};
  function addScheme(name, bg, fg, cursor, sel, colors) {
    const th = { background: bg, foreground: fg, cursor, cursorAccent: bg, selectionBackground: sel || hexA(fg, .26), selectionInactiveBackground: hexA(fg, .16) };
    colors.forEach((c, i) => th[KEYS16[i]] = c);
    SCHEMES[name] = th;
  }
  for (const [n, [bg, fg, cur, sel, cs]] of Object.entries(RAW)) addScheme(n, bg, fg, cur, sel, cs.split(' '));
  const ACCENTS = ['#63f7a6', '#f2c879', '#ff9e5e', '#ff6b81', '#c59cff', '#7aa8ff', '#5fe0d0', '#e2e9e4'];
  // appearance, as saved by the host (state.json); the settings drawer edits it live
  const cfg = { opacity: 1, backdrop: 'clear', font: null, cursor: 'bar', blink: true, scrollback: 10000, scheme: 'DECK', accent: null, ui: 'DECK', uiAccent: null, usage: true, tokens: true, agents: true, rail: false, railOpen: true, profiles: {}, presets: [] };
  const fontChain = () => cfg.font ? `'${cfg.font.replace(/'/g, '')}', ${BASE_FONT}` : BASE_FONT;
  const glass = () => cfg.opacity < 0.995;
  // a plate's legends cut its frame's top line (a gap in the ::before mask) rather than sitting on
  // a background block: under glass a block stacks on the surface and shows as a darker box.
  // The right gap is measured from the right edge, as the legend is placed, so it holds when
  // the plate resizes; a hidden legend measures 0 and closes its gap.
  function cutFrame(p) {
    if (!p?.classList.contains('plate')) return;
    const w = p.clientWidth;
    for (const [sel, a, b] of [['legend', '--g1a', '--g1b'], ['legend-r', '--g2a', '--g2b']]) {
      const l = [...p.children].find(c => c.classList.contains(sel)), lw = l?.offsetWidth || 0;
      if (!lw) { p.style.removeProperty(a); p.style.removeProperty(b); continue; }
      if (sel === 'legend') { p.style.setProperty(a, l.offsetLeft + 'px'); p.style.setProperty(b, l.offsetLeft + lw + 'px'); }
      else { const r = w - l.offsetLeft - lw; p.style.setProperty(a, `calc(100% - ${r + lw}px)`); p.style.setProperty(b, `calc(100% - ${r}px)`); }
    }
  }
  const legendRO = new ResizeObserver(es => { for (const e of es) cutFrame(e.target.parentElement); });
  const watchLegends = el => el.querySelectorAll('.legend, .legend-r').forEach(l => legendRO.observe(l));
  // a look id is a shell id, or 'p:<id>' for a tab launched from a NAV profile: the profile's own
  // scheme/accent first, then its shell's, then the default
  const presetBy = id => typeof id === 'string' && id.startsWith('p:') ? cfg.presets.find(p => p.id === id.slice(2)) : null;
  const schemeName = id => { const pr = presetBy(id); if (SCHEMES[pr?.scheme]) return pr.scheme; const p = cfg.profiles[pr ? pr.shell : id]?.scheme; return SCHEMES[p] ? p : SCHEMES[cfg.scheme] ? cfg.scheme : 'DECK'; };
  const accentOf = id => { const pr = presetBy(id); return pr?.accent || cfg.profiles[pr ? pr.shell : id]?.accent || cfg.accent || ''; };
  const presetOf = t => t?.prof ? cfg.presets.find(p => p.id === t.prof) : null;
  const lookId = t => presetOf(t) ? 'p:' + t.prof : t.shell.Id;
  // the tab's icon: its profile's emoji, else the shell glyph
  const glyph = (t, cls = '') => { const e = presetOf(t)?.emoji; return e ? `<i class="emo ${cls}">${esc(e)}</i>` : `<i class="g ${cls}">${iconOf(t.shell)}</i>`; };
  // see-through: cells on the default background draw nothing and #view's tinted surface shows
  function themeFor(t) { const s = SCHEMES[schemeName(lookId(t))]; return glass() ? { ...s, background: 'rgba(0,0,0,0)' } : s; }
  // the UI theme: a fixed scheme, or FOLLOW (the active tab's scheme; NAV uses the default one).
  // DECK keeps the hand-tuned tokens in deck.css; any other scheme derives them (:root.ui).
  const sat = h => { if (!/^#[0-9a-f]{6}$/i.test(h || '')) return 0; const n = parseInt(h.slice(1), 16), c = [n >> 16, n >> 8 & 255, n & 255]; return (Math.max(...c) - Math.min(...c)) / 255; };
  const uiFollowId = () => tabs.has(active) ? lookId(tabs.get(active)) : '';
  function uiLook() {
    const follow = cfg.ui === 'FOLLOW', id = uiFollowId();
    const name = follow ? schemeName(id) : SCHEMES[cfg.ui] ? cfg.ui : 'DECK';
    return { name, acc: cfg.uiAccent || (follow ? accentOf(id) : '') };
  }

  const tabs = new Map();
  let order = [], active = 'nav', seq = 0;
  let webgl = true, shells = [], home = '', fontSize = 14, baseSize = 14, lineHeight = 1.12, recent = [], ccSet = new Set();
  let places = { recent: [], cc: [], roots: [] }, dirCache = { path: null, ok: false, items: [] };
  let progressState = -1, quitArmed = 0, booted = false, pendingLaunch = null, history = [], lastTab = null;
  let restoring = null, restoreActive = null, sizing = false;
  const early = new Map();
  // the page tells the host how much output xterm has actually written (flow control)
  function ack(t, n) {
    t.ackN = (t.ackN || 0) + n;
    if (!t.ackTimer) t.ackTimer = setTimeout(() => { t.ackTimer = 0; if (tabs.has(t.id)) post('ack', { id: t.id, n: t.ackN }); t.ackN = 0; }, 16);
  }
  function markReady(t) { if (!t.attn) { t.attn = true; t.readyAt = now(); } }
  // READY (went quiet while unseen) or a Claude session waiting on the user (a permission or a question)
  // always a boolean: classList.toggle(name, undefined) flips the class instead of clearing it
  const wants = t => !!((t.attn && !t.live) || t.waiting);
  // a tab worth a second press before closing: streaming, or a Claude session still running
  const precious = t => t.live || (t.shell.Kind === 'cc' && t.status === 'running');
  const cleanTitle = s => (s || '').replace(/^[^\p{L}\p{N}]+/u, '').trim();
  const where = t => t.here || t.cwd;
  const now = () => performance.now();
  const visible = t => active === t.id && document.hasFocus();
  const leaf = p => { const s = p.replace(/[\\/]+$/, ''); if (s.toLowerCase() === home.toLowerCase()) return '~'; const i = Math.max(s.lastIndexOf('\\'), s.lastIndexOf('/')); return i >= 0 && i < s.length - 1 ? s.slice(i + 1) : s; };
  const parentOf = p => { const s = p.replace(/[\\/]+$/, ''); const i = s.lastIndexOf(SEP); return i > 0 ? s.slice(0, i) : MAC && i === 0 && s.length > 1 ? '/' : ''; };
  const mb = b => b >= 1 << 30 ? (b / (1 << 30)).toFixed(1) + '<small>GB</small>' : Math.round(b / (1 << 20)) + '<small>MB</small>';
  const mbText = b => b >= 1 << 30 ? (b / (1 << 30)).toFixed(1) + ' GB' : Math.round(b / (1 << 20)) + ' MB';
  const tokSum = k => k.inp + k.outp + k.cw + k.cr;
  const tok = n => n >= 1e9 ? (n / 1e9).toFixed(1) + '<small>B</small>' : n >= 1e6 ? (n / 1e6).toFixed(1) + '<small>M</small>' : n >= 1e3 ? Math.round(n / 1e3) + '<small>K</small>' : String(n);
  const tokText = n => tok(n).replace(/<\/?small>/g, '');
  const tokDetail = k => `IN ${tokText(k.inp)}   OUT ${tokText(k.outp)}   CACHE WRITE ${tokText(k.cw)}   CACHE READ ${tokText(k.cr)}   CONTEXT ${tokText(k.ctx)}   ${k.msgs} RESPONSES`;
  const pct = v => v < .1 ? (v * 100).toFixed(1) + '%' : Math.round(v * 100) + '%';
  const dur = ms => { const s = Math.floor(ms / 1000), h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, x = s % 60; return h ? `${h}:${String(m).padStart(2, '0')}:${String(x).padStart(2, '0')}` : `${m}:${String(x).padStart(2, '0')}`; };
  const ago = ms => { const s = ms / 1000; return s < 60 ? Math.floor(s) + 's' : s < 3600 ? Math.floor(s / 60) + 'm' : s < 86400 ? Math.floor(s / 3600) + 'h' : Math.floor(s / 86400) + 'd'; };
  let toastTimer;
  const toast = msg => { const b = $('#toast'); b.textContent = msg; b.hidden = false; clearTimeout(toastTimer); toastTimer = setTimeout(() => b.hidden = true, 5000); };

  // ------------------------------------------------------------------ host messages
  wv.addEventListener('message', ev => {
    const d = ev.data;
    if (typeof d === 'string') {
      if (d.charCodeAt(0) !== 1) return;
      const j = d.indexOf('\u0001', 1), id = d.slice(1, j), t = tabs.get(id);
      const data = d.slice(j + 1), len = data.length;
      // a rebuilt page gets each tab's replay before boot() has made the terminals
      if (!t) { if (restoring?.has(id)) early.set(id, (early.get(id) || '') + data); return; }
      t.term.write(data, () => ack(t, len)); t.tickBytes += len; t.lastOut = now();
      return;
    }
    const t = tabs.get(d.id);
    switch (d.type) {
      case 'init':
        shells = d.shells; home = d.home; webgl = d.webgl !== false; cfg.font = d.font || null; fontSize = baseSize = d.fontSize || 14; if (d.lineHeight >= 0.8 && d.lineHeight <= 2) lineHeight = d.lineHeight; recent = d.recent || []; history = d.history || [];
        if (d.look) {
          for (const [n, th] of Object.entries(d.look.schemes || {})) if (th?.background && th?.foreground) addScheme(n, th.background, th.foreground, th.cursor || th.foreground, th.selectionBackground, KEYS16.map(k => th[k] || SCHEMES.DECK[k]));
          const { schemes, ...rest } = d.look; Object.assign(cfg, rest, { profiles: d.look.profiles || {} });
        }
        applyLook(); setRail();
        L.shell = shells.some(s => s.Id === d.lastShell) ? d.lastShell : shells[0]?.Id;
        if (d.tabs?.length) { restoring = new Map(d.tabs.map(x => [x.id, x])); restoreActive = d.active; }
        setMax(d.max); boot(); break;
      case 'sizing': sizing = d.on; if (!sizing) { fitNow(); for (const x of tabs.values()) if (x.sizeDue) sizeNow(x); } break;
      case 'places': places = d; ccSet = new Set(d.cc.map(x => x.p.toLowerCase())); if (!$('#launch').hidden) { if (L.pristine && !L.preset && timed()[0]) { $('#dir').value = timed()[0].p; $('#dir').select(); } renderPlaces(); } break;
      case 'dirs': dirCache = d; if (!$('#launch').hidden) renderPlaces(); break;
      case 'started': if (t) { t.status = 'running'; t.pid = d.pid; t.branch = d.branch; t.cmd = d.cmd; t.started = Date.now(); t.code = null; paint(t); } break;
      case 'exit': if (t) { t.status = 'exited'; t.code = d.code; t.live = false; if (!visible(t)) markReady(t); paint(t); } break;
      case 'history': history = d.history || []; if (!$('#launch').hidden) renderHistory(); break;
      case 'usage': usage(d); break;
      case 'fonts': fontList = d.list || []; renderFonts(); break;
      case 'error': toast(d.msg); if (t && t.status === 'starting') removeTab(t.id); break;
      case 'stats': stats(d); break;
      case 'win': setMax(d.max); document.body.classList.toggle('fs', !!d.fs); break;
      case 'launch': if (booted) doLaunch(d); else pendingLaunch = d; break;
      case 'quit-request': quit(); break;
      // macOS: clipboard text the host read for a paste, and menu commands
      case 'paste': if (t && d.text && t.status === 'running') t.term.paste(d.text); break;
      case 'cmd':
        if (d.name === 'settings') S.hidden ? openSettings() : closeSettings();
        else if (d.name === 'launch') openLaunch();
        else if (d.name === 'nav') active === 'nav' ? jump() : select('nav');
        break;
    }
  });

  // ------------------------------------------------------------------ tabs
  function spawn(shellId, cwd, extra, prof) {
    const shell = shells.find(s => s.Id === shellId);
    if (!shell) return toast('no shell ' + shellId);
    const t = newTab('t' + (++seq), shell, cwd, extra, prof);
    post('spawn', { id: t.id, shell: shellId, cwd, extra: t.extra, prof: t.prof, cols: t.term.cols, rows: t.term.rows });
    return t;
  }

  function newTab(id, shell, cwd, extra, prof) {
    const t = { id, shell, cwd, extra: extra || '', prof: prof || null, status: 'starting', label: leaf(cwd), title: '', code: null, pid: 0, branch: '',
      tickBytes: 0, secBytes: 0, hist: 0, perSec: new Array(60).fill(0), lastOut: 0, lastIn: 0, live: false, liveSince: 0, attn: false, armUntil: 0, stats: null };
    t.el = document.createElement('div'); t.el.className = 'term'; $('#terms').append(t.el);
    tabs.set(id, t); order.push(id);
    makeTabEl(t); relabel();
    select(id);
    makeTerm(t);
    return t;
  }

  // the page was rebuilt (renderer or WebView2 died): the shells kept running in the host, so
  // remake each tab, write its replayed output, and nudge the size so full-screen apps repaint
  function restore(r) {
    const shell = shells.find(s => s.Id === r.shell);
    if (!shell) { post('close', { id: r.id }); return; }
    seq = Math.max(seq, +r.id.slice(1) || 0);
    const t = newTab(r.id, shell, r.cwd, r.extra, r.prof);
    Object.assign(t, { status: r.running ? 'running' : 'exited', code: r.code ?? null, pid: r.pid, branch: r.branch || '', started: Date.now() });
    if (r.here) { t.here = r.here; relabel(); }
    const data = early.get(r.id); early.delete(r.id);
    if (data) t.term.write(data, () => ack(t, data.length));
    if (t.status === 'running') { const { cols, rows } = t.term; post('resize', { id: t.id, cols: Math.max(20, cols - 1), rows }); post('resize', { id: t.id, cols, rows }); }
    paint(t);
  }

  // PTY size follows xterm, but not on every step of a drag-resize: each ConPTY resize makes
  // full-screen apps repaint everything. While sizing, send it once the drag pauses or ends.
  function sendSize(t) {
    clearTimeout(t.sizeTimer);
    if (sizing) { t.sizeDue = true; t.sizeTimer = setTimeout(() => sizeNow(t), 300); return; }
    sizeNow(t);
  }
  function sizeNow(t) {
    clearTimeout(t.sizeTimer); t.sizeDue = false;
    if (t.status === 'running' && tabs.has(t.id)) post('resize', { id: t.id, cols: t.term.cols, rows: t.term.rows });
  }

  function makeTerm(t) {
    const term = new Terminal({
      fontFamily: fontChain(), fontSize, lineHeight, cursorBlink: cfg.blink, cursorStyle: cfg.cursor, cursorWidth: 2, scrollback: cfg.scrollback,
      allowProposedApi: true, theme: themeFor(t), allowTransparency: glass(), minimumContrastRatio: 1, drawBoldTextInBrightColors: false, customGlyphs: true,
      fontWeight: 400, fontWeightBold: 700, smoothScrollDuration: 0, rescaleOverlappingGlyphs: true,
      macOptionIsMeta: MAC, macOptionClickForcesSelection: MAC,
    });
    t.term = term; t.fit = new FitAddon.FitAddon();
    term.loadAddon(t.fit);
    term.loadAddon(new Unicode11Addon.Unicode11Addon()); term.unicode.activeVersion = '11';
    term.loadAddon(new WebLinksAddon.WebLinksAddon((e, uri) => { if (MAC ? e.metaKey : e.ctrlKey) post('open', { url: uri }); }));
    term.open(t.el);
    if (active === t.id) attachGL(t);
    t.fit.fit();
    // passive cwd tracking: OSC 7 (file://host/path) and OSC 9;9 ("path", oh-my-posh / Windows Terminal)
    term.parser.registerOscHandler(7, d => {
      const m = /^file:\/\/[^/]*(\/.*)$/.exec(d); if (!m) return false;
      let p = decodeURIComponent(m[1]);
      if (MAC) { if (!p.startsWith('/')) return true; }
      else if (/^\/[a-zA-Z]:/.test(p)) p = p.slice(1).replace(/\//g, '\\');
      else if (/^\/mnt\/[a-z]\//.test(p)) p = p[5].toUpperCase() + ':\\' + p.slice(7).replace(/\//g, '\\');
      else return true;
      setHere(t, p); return true;
    });
    term.parser.registerOscHandler(9, d => {
      if (!d.startsWith('9;')) return false;
      setHere(t, d.slice(2).replace(/^"|"$/g, '')); return true;
    });
    term.onData(data => { if (t.status !== 'running') return; t.lastIn = now(); post('input', { id: t.id, data }); });
    term.onBinary(data => { if (t.status === 'running') post('input', { id: t.id, data }); });
    term.onResize(() => sendSize(t));
    term.onTitleChange(s => { t.title = cleanTitle(s); relabel(); });
    term.onBell(() => { if (!visible(t)) { markReady(t); post('attention'); paint(t); } });
    term.attachCustomKeyEventHandler(e => {
      if (e.type !== 'keydown') return true;
      if (globalKey(e)) { e.preventDefault(); e.stopPropagation(); return false; }
      // ⌘C on macOS never reaches the shell (Ctrl+C does), so it copies with or without a selection
      const c = MAC ? mod(e) : e.ctrlKey && !e.altKey, k = e.key.length === 1 ? e.key.toLowerCase() : e.key;
      if (c && k === 'c' && (MAC || e.shiftKey || term.hasSelection())) { copy(t); e.preventDefault(); return false; }
      if (c && k === 'v') { paste(t); e.preventDefault(); return false; }
      if (MAC && c && k === 'k') { term.clear(); e.preventDefault(); return false; }
      if (MAC && c && k === 'a') { term.selectAll(); e.preventDefault(); return false; }
      if (t.status === 'exited') { if (k === 'Enter') restart(t); e.preventDefault(); return false; }
      return true;
    });
    // the right button is Goblin's (copy / paste), never the app's: ConPTY passes mouse tracking
    // through, and apps like Claude Code paste on a right-click report, which doubled every paste
    for (const ev of ['mousedown', 'mouseup', 'mousemove'])
      t.el.addEventListener(ev, e => { if (e.button === 2 || (e.buttons & 2)) e.stopPropagation(); }, true);
    t.el.addEventListener('contextmenu', e => { e.preventDefault(); term.hasSelection() ? copy(t) : paste(t); });
  }

  function setHere(t, p) {
    p = p.trim(); if (!p || p === t.here) return;
    t.here = p; post('cwd', { id: t.id, cwd: p }); relabel();
    if (active === t.id) foot();
  }

  // WebGL only on the visible tab: hidden tabs are display:none (xterm pauses them) and
  // hold no GL context, so there is no per-tab GPU cost and no Chromium context cap.
  // The renderer sets the cell width (WebGL 8 px, DOM 8.4 px at 14 px), so every attach or loss
  // must be followed by a fit, or cols stop matching the drawn grid.
  function attachGL(t) {
    if (!webgl || t.gl || !t.term) return;
    try {
      const gl = new WebglAddon.WebglAddon();
      gl.onContextLoss(() => {
        gl.dispose(); if (t.gl === gl) t.gl = null;
        if (active === t.id) fitAll();
        setTimeout(() => { if (active === t.id && !t.gl) { attachGL(t); fitAll(); } }, 2000);
      });
      t.term.loadAddon(gl); t.gl = gl;
    } catch { t.gl = null; }
  }
  function detachGL(t) { if (t?.gl) { try { t.gl.dispose(); } catch { } t.gl = null; } }

  // Claude tabs take their title (what the session is about); others follow the folder they
  // are in; duplicates get a number so two tabs never read the same.
  function relabel() {
    const names = new Map();
    for (const id of order) {
      const t = tabs.get(id);
      let n = presetOf(t)?.name || (t.shell.Kind === 'cc' && t.title && t.title !== 'Claude Code' ? t.title : leaf(where(t)));
      const k = n.toLowerCase(), c = (names.get(k) || 0) + 1; names.set(k, c);
      if (c > 1) n += ' ' + c;
      if (n !== t.label) { t.label = n; t.tabEl.querySelector('.nm').textContent = n; }
      t.tabEl.title = where(t) + (t.title ? '\n' + t.title : '');
    }
    chrome();
  }

  // macOS: the host does the clipboard (WebKit asks the user before every page clipboard read)
  function copy(t) { const s = t.term.getSelection(); if (s) MAC ? post('clip', { text: s }) : navigator.clipboard.writeText(s).catch(() => { }); t.term.clearSelection(); }
  async function paste(t) {
    if (MAC) { if (t.status === 'running') post('paste', { id: t.id }); return; }
    try { const s = await navigator.clipboard.readText(); if (s && t.status === 'running') t.term.paste(s); } catch { }
  }

  function makeTabEl(t) {
    const b = document.createElement('button');
    b.className = 'tab'; b.dataset.id = t.id; b.title = t.cwd;
    b.innerHTML = `${glyph(t, 'ic')}<span class="nm">${esc(t.label)}</span><b class="ag"></b><i class="st"></i><span class="x g">${cp(0xEA76)}</span>`;
    tint(b, lookId(t));
    b.onclick = e => { if (e.target.closest('.x')) closeTab(t.id); else select(t.id); };
    b.onauxclick = e => { if (e.button === 1) { e.preventDefault(); closeTab(t.id); } };
    b.onmousedown = e => { if (e.button === 1) e.preventDefault(); };
    t.tabEl = b; $('#tab-list').append(b);
  }

  function paint(t) {
    const b = t.tabEl; if (!b) return;
    b.classList.toggle('on', active === t.id);
    b.classList.toggle('live', t.live);
    b.classList.toggle('attn', wants(t));
    b.classList.toggle('dead', t.status === 'exited');
    b.classList.toggle('arm', t.armUntil > now());
    if (active === t.id) { foot(); exitbar(); }
    if (active === 'nav') nav();
    rail();
    summary();
  }

  function summary() {
    let live = 0; for (const t of tabs.values()) if (t.live) live++;
    $('#nav-tab .count').textContent = live || '';
    let attn = 0; for (const t of tabs.values()) if (wants(t)) attn++;
    const st = live ? 1 : attn ? 2 : 0;
    if (st !== progressState) { progressState = st; post('progress', { state: st }); }
  }

  function select(id) {
    if (id !== 'nav' && !tabs.has(id)) id = 'nav';
    const prev = tabs.get(active);
    if (prev && prev.id !== id) { detachGL(prev); lastTab = prev.id; }
    active = id; post('active', { id });
    document.body.classList.toggle('at-nav', id === 'nav');
    $('#nav-tab').classList.toggle('on', id === 'nav');
    for (const t of tabs.values()) { t.el.classList.toggle('on', t.id === id); }
    const t = tabs.get(id);
    if (t) {
      t.attn = false;
      if (t.term) { attachGL(t); try { t.fit.fit(); } catch { } }
      t.tabEl.scrollIntoView({ block: 'nearest', inline: 'nearest' });
      requestAnimationFrame(() => { if (active === id && $('#launch').hidden) t.term?.focus(); });
    }
    else { buildCards(); nav(); }
    for (const x of tabs.values()) paint(x);
    summary(); foot(); exitbar(); chrome();
  }

  function cycle(dir) {
    const ids = ['nav', ...order], i = ids.indexOf(active);
    select(ids[(i + dir + ids.length) % ids.length]);
  }

  function closeTab(id, force) {
    const t = tabs.get(id); if (!t) return;
    if (precious(t) && !force && t.armUntil < now()) {
      t.armUntil = now() + 2200; paint(t); setTimeout(() => paint(t), 2300); return;
    }
    post('close', { id }); removeTab(id);
  }

  function removeTab(id) {
    const t = tabs.get(id); if (!t) return;
    const i = order.indexOf(id);
    t.term?.dispose(); t.el.remove(); t.tabEl?.remove(); t.card?.remove(); t.railEl?.remove();
    tabs.delete(id); order = order.filter(x => x !== id);
    if (lastTab === id) lastTab = null;
    relabel();
    if (active === id) { active = 'nav'; select(order[Math.min(i, order.length - 1)] || 'nav'); } else { buildCards(); summary(); }
  }

  function restart(t) {
    if (!t) return;
    t.term.reset(); t.status = 'starting'; t.code = null; t.live = false; t.attn = false; t.perSec.fill(0);
    paint(t); post('restart', { id: t.id, cols: t.term.cols, rows: t.term.rows });
  }

  const dup = t => t && spawn(t.shell.Id, where(t), t.extra.replace(/--(continue|resume)\b/g, '').trim(), t.prof);

  // only the visible tab is sized; hidden ones resize (and their TUI redraws) when shown.
  // During a drag-resize, refit at most every 90 ms: each fit reallocates the WebGL canvas.
  let fitFrame, fitTimer = 0;
  function fitNow() { const t = tabs.get(active); if (t?.term) try { t.fit.fit(); } catch { } }
  function fitAll() {
    if (sizing) { if (!fitTimer) fitTimer = setTimeout(() => { fitTimer = 0; fitNow(); }, 90); return; }
    cancelAnimationFrame(fitFrame);
    fitFrame = requestAnimationFrame(fitNow);
  }
  new ResizeObserver(() => { fitAll(); if (active === 'nav') layoutCards(); }).observe($('#view'));

  function zoom(d) {
    fontSize = d === 0 ? baseSize : Math.max(8, Math.min(32, fontSize + d));
    for (const t of tabs.values()) t.term.options.fontSize = fontSize;
    fitAll(); post('font', { size: fontSize }); renderValues();
  }

  // ------------------------------------------------------------------ activity
  // Passive: a tab is LIVE while output keeps streaming without the user typing.
  setInterval(() => {
    const n = now();
    for (const t of tabs.values()) {
      const out = t.tickBytes > 0 && n - t.lastIn > 700;
      t.secBytes += t.tickBytes; t.tickBytes = 0;
      t.hist = ((t.hist << 1) | (out ? 1 : 0)) & 0xf;
      const bits = (t.hist & 1) + (t.hist >> 1 & 1) + (t.hist >> 2 & 1) + (t.hist >> 3 & 1);
      if (!t.live && bits >= 3 && t.status === 'running') { t.live = true; t.liveSince = n; t.attn = false; paint(t); }
      else if (t.live && (n - t.lastOut > 1500 || t.status !== 'running')) {
        t.live = false;
        if (n - t.liveSince > 3000 && !visible(t)) { markReady(t); post('attention'); }
        paint(t);
      }
    }
  }, 250);
  setInterval(() => { for (const t of tabs.values()) { t.perSec.push(t.secBytes); t.perSec.shift(); t.secBytes = 0; } }, 1000);
  window.addEventListener('focus', () => { const t = tabs.get(active); if (t?.attn) { t.attn = false; paint(t); } });

  // ------------------------------------------------------------------ footer + exit bar
  function foot() {
    const t = tabs.get(active); if (!t) return;
    $('#f-path').textContent = where(t);
    $('#f-branch').textContent = t.branch || '';
    const s = t.stats, k = agentCounts(t), rc = t.status === 'running' ? s?.rc : null, rcb = $('#f-rc');
    rcb.hidden = !rc; rcb.classList.toggle('on', !!rc?.on);
    setTitle(rcb, rc?.on ? 'Remote Control on' + (rc.url ? '\n' + rc.url + '\nclick: open it' : '') : 'Remote Control off (/rc)');
    $('#f-branch').classList.toggle('wt', !!t.wt); $('#f-branch').title = t.wt ? 'worktree of ' + t.wt : '';
    $('#f-stats').textContent = [t.shell.Label, t.pid ? 'PID ' + t.pid : '', s ? pct(s.cpu) : '', s ? mbText(s.mem) : '', s ? s.procs + ' PROC' : '', s?.tok ? tokText(tokSum(s.tok)) + ' TOK' : '', k.n ? `${k.run}/${k.n} AGENTS` : '', shellCount(t) ? shellCount(t) + ' BG' : ''].filter(Boolean).join('   ');
  }
  function exitbar() {
    const t = tabs.get(active), bar = $('#exitbar');
    bar.hidden = !t || t.status !== 'exited';
    if (!bar.hidden) { $('#exit-code').textContent = 'EXIT ' + t.code; bar.classList.toggle('bad', t.code !== 0); }
  }
  $('#f-rc').onclick = () => { const u = tabs.get(active)?.stats?.rc; if (u?.on && u.url) post('open', { url: u.url }); };
  $('#exitbar').onclick = e => {
    const a = e.target.closest('[data-act]')?.dataset.act, t = tabs.get(active);
    if (a === 'restart') restart(t); if (a === 'close') closeTab(active, true);
  };

  // ------------------------------------------------------------------ NAV
  function buildCards() {
    const box = $('#cards');
    for (const t of tabs.values()) if (!t.card) t.card = makeCard(t);
    box.replaceChildren(...order.map(id => tabs.get(id).card));
    layoutCards();
  }
  function layoutCards() {
    const box = $('#cards'), n = order.length; if (!n) return;
    const w = box.clientWidth || 1200, h = box.clientHeight || 700;
    let best = 1, bestScore = -1;
    for (let cols = 1; cols <= Math.min(n, 5); cols++) {
      const rows = Math.ceil(n / cols), cw = w / cols, ch = h / rows;
      if (cw < 340 && cols > 1) break;
      const score = Math.min(cw / 1.6, ch) * (n / (cols * rows)); // favour wide-ish cards, few empty cells
      if (score > bestScore) { bestScore = score; best = cols; }
    }
    box.style.gridTemplateColumns = `repeat(${best}, minmax(0, 1fr))`;
    box.style.gridTemplateRows = `repeat(${Math.ceil(n / best)}, minmax(0, 1fr))`;
  }
  function makeCard(t) {
    const c = document.createElement('div');
    c.className = 'card plate'; tint(c, lookId(t));
    c.innerHTML = `<span class="legend"></span><span class="legend-r"></span>
      <div class="top"><div class="head">${glyph(t)}<h2>${esc(t.label)}</h2><span class="path"><bdi>${esc(parentOf(t.cwd))}</bdi></span><span class="br"></span></div><div class="title"></div></div>
      <pre></pre>
      <div class="agents" hidden><div class="ah"><b>AGENTS</b><span class="sum"></span><span class="ss"></span></div><div class="rows"></div></div>
      <div class="stats"><div><label>CPU</label><b class="cpu">0%</b></div><div><label>MEM</label><b class="mem">0</b></div><div><label>PROC</label><b class="procs">0</b></div><div><label>UP</label><b class="up">0:00</b></div><div class="tk" hidden><label>TOK</label><b class="tok"></b></div>
        <svg viewBox="0 0 59 20" preserveAspectRatio="none"><path class="area"/><path class="line"/></svg></div>
      <div class="keys">
        <button class="key" data-act="open"><i class="g">${cp(0xEA85)}</i>OPEN</button>
        <button class="key" data-act="restart"><i class="g">${cp(0xEAD2)}</i>RESTART</button>
        <button class="key" data-act="dup"><i class="g">${cp(0xEBCC)}</i>DUP</button>
        <button class="key" data-act="folder"><i class="g">${cp(0xEAF7)}</i>FOLDER</button>
        <button class="key danger" data-act="close"><i class="g">${cp(0xEA76)}</i>CLOSE</button>
      </div>`;
    c.onclick = e => {
      const wt = e.target.closest('.ag[data-wt]')?.dataset.wt;
      if (wt) return openLaunch({ dir: wt });
      const a = e.target.closest('[data-act]')?.dataset.act;
      if (!a || a === 'open') return select(t.id);
      if (a === 'restart') { restart(t); select(t.id); }
      if (a === 'dup') dup(t);
      if (a === 'folder') post('explorer', { path: where(t) });
      if (a === 'close') { closeTab(t.id); nav(); }
    };
    watchLegends(c);
    return c;
  }
  function tail(t, n) {
    const b = t.term.buffer.active; let end = b.length - 1;
    while (end > 0 && !(b.getLine(end)?.translateToString(true).trim())) end--;
    const out = [];
    for (let i = Math.max(0, end - n + 1); i <= end; i++) out.push(b.getLine(i)?.translateToString(true) ?? '');
    return out.join('\n');
  }
  // READY first (oldest first), then LIVE, then the rest in tab order, EXIT last
  const rank = t => wants(t) ? 0 : t.live ? 1 : t.status === 'exited' ? 3 : 2;
  function navOrder() {
    return [...order].sort((a, b) => {
      const x = tabs.get(a), y = tabs.get(b), d = rank(x) - rank(y);
      return d || (rank(x) === 0 ? x.readyAt - y.readyAt : order.indexOf(a) - order.indexOf(b));
    });
  }
  function oldestReady() { return navOrder().map(id => tabs.get(id)).find(t => wants(t)); }
  // a tab's state word and its colour class, shared by NAV cards and the rail
  const stateOf = (t, n) => t.armUntil > n ? ['CLOSE?', 'bad'] : t.status === 'exited' ? ['EXIT ' + t.code, t.code ? 'bad' : 'dead'] : t.status === 'starting' ? ['START', ''] : t.waiting ? ['NEEDS YOU', 'live'] :
    t.live ? ['LIVE ' + dur(n - t.liveSince), 'live'] : t.attn ? ['READY', 'live'] : [t.lastOut ? 'QUIET ' + ago(n - t.lastOut) : 'QUIET', ''];
  function nav() {
    if (active !== 'nav') return;
    const n = now(), box = $('#cards'), want = navOrder();
    if (want.some((id, i) => box.children[i] !== tabs.get(id).card)) box.replaceChildren(...want.map(id => tabs.get(id).card));
    order.forEach((id, i) => {
      const t = tabs.get(id), c = t.card; if (!c) return;
      c.classList.toggle('live', t.live); c.classList.toggle('attn', wants(t));
      c.querySelector('.legend').textContent = `${String(i + 1).padStart(2, '0')} · ${t.shell.Short}`;
      const r = c.querySelector('.legend-r');
      c.querySelector('.title').textContent = t.title && t.title !== 'Claude Code' ? t.title : '';
      c.querySelector('h2').textContent = leaf(where(t));
      c.querySelector('.path bdi').textContent = parentOf(where(t));
      const [txt, cls] = stateOf(t, n);
      r.textContent = txt; r.className = 'legend-r ' + cls;
      const br = c.querySelector('.br');
      br.textContent = t.branch || ''; br.classList.toggle('wt', !!t.wt); br.title = t.wt ? 'worktree of ' + t.wt : '';
      const pre = c.querySelector('pre');
      agentRows(t, c, pre);
      const lines = Math.max(2, Math.floor((pre.clientHeight - 16) / 15.5));
      pre.textContent = tail(t, lines);
      if (t.title) pre.title = t.title;
      const s = t.stats;
      if (s) {
        c.querySelector('.cpu').textContent = pct(s.cpu);
        c.querySelector('.mem').innerHTML = mb(s.mem);
        c.querySelector('.procs').textContent = s.procs;
        c.querySelector('.up').textContent = t.status === 'running' ? dur(s.up) : '';
        const k = c.querySelector('.tk'); k.hidden = !s.tok;
        if (s.tok) { c.querySelector('.tok').innerHTML = tok(tokSum(s.tok)); k.title = tokDetail(s.tok); }
      }
      const max = Math.max(2048, ...t.perSec), pts = t.perSec.map((v, x) => `${x},${(20 - v / max * 18).toFixed(1)}`);
      c.querySelector('.line').setAttribute('d', 'M' + pts.join('L'));
      c.querySelector('.area').setAttribute('d', 'M0,20L' + pts.join('L') + 'L59,20Z');
    });
  }
  setInterval(() => { nav(); rail(); }, 500);

  // ------------------------------------------------------------------ rail
  // NAV as a left rail beside the terminal (settings > INTERFACE > NAV): a small card per tab with
  // its state, folder, activity and running agents; folded, a column of tab tiles. Cards give up
  // detail until they all fit the rail's height: it never scrolls.
  const R = $('#rail'), RL = $('#rail-list');
  let railFrame = 0;
  function setRail() {
    document.body.classList.toggle('rail', cfg.rail);
    document.body.classList.toggle('fold', cfg.rail && !cfg.railOpen);
    R.hidden = !cfg.rail;
    $('[data-r="fold"] .g').textContent = cp(cfg.railOpen ? 0xEAB5 : 0xEAB6);
    $('[data-r="fold"]').title = (cfg.railOpen ? 'Fold' : 'Unfold') + ' the rail (Ctrl+Shift+B)';
    chrome(); railNow();
  }
  function rail() { if (cfg.rail && !railFrame) railFrame = requestAnimationFrame(railNow); }
  // how much each card shows, most first: [agent rows, level]
  const PLANS = [[5, ''], [2, ''], [0, ''], [0, 'tight'], [0, 'tiny']];
  function railNow() {
    cancelAnimationFrame(railFrame); railFrame = 0;
    if (!cfg.rail) return;
    for (const t of tabs.values()) if (!t.railEl) t.railEl = makeRailEl(t);
    // insert / move only what changed, so cards already shown don't replay their entrance
    order.forEach((id, i) => { const e = tabs.get(id).railEl; if (RL.children[i] !== e) RL.insertBefore(e, RL.children[i] || null); });
    while (RL.children.length > order.length) RL.lastElementChild.remove();
    $('[data-r="nav"]').classList.toggle('on', active === 'nav');
    const live = [...tabs.values()].filter(t => t.live).length, run = [...tabs.values()].reduce((a, t) => a + agentCounts(t).run, 0);
    const bg = [...tabs.values()].reduce((a, t) => a + shellCount(t), 0);
    setText($('#rail .rs'), [live && live + ' LIVE', run && run + (run > 1 ? ' AGENTS' : ' AGENT'), bg && bg + ' BG'].filter(Boolean).join(' · '));
    const n = now(), wall = Date.now();
    order.forEach((id, i) => paintRail(tabs.get(id), i, n));
    if (!cfg.railOpen) { RL.classList.remove('tight', 'tiny'); return; }
    for (const [maxAg, lvl] of PLANS) {
      RL.classList.toggle('tight', lvl === 'tight'); RL.classList.toggle('tiny', lvl === 'tiny');
      for (const id of order) railAgents(tabs.get(id), lvl ? 0 : maxAg, wall);
      if (RL.scrollHeight <= RL.clientHeight + 1) break;
    }
  }
  function paintRail(t, i, n) {
    const e = t.railEl, [txt, cls] = stateOf(t, n), k = agentCounts(t);
    e.classList.toggle('on', active === t.id); e.classList.toggle('live', t.live); e.classList.toggle('attn', wants(t)); e.classList.toggle('dead', t.status === 'exited');
    e.classList.toggle('arm', t.armUntil > n);
    setText(e.querySelector('.ac'), k.run ? String(k.run) : '');
    setTitle(e, t.label + '\n' + where(t) + (t.branch ? '\n' + t.branch + (t.wt ? ' (worktree of ' + t.wt + ')' : '') : '') + (k.n ? `\n${k.run}/${k.n} agents running` : ''));
    if (!cfg.railOpen) return;
    setText(e.querySelector('.legend'), `${String(i + 1).padStart(2, '0')} · ${t.shell.Short}`);
    const lr = e.querySelector('.legend-r'); setText(lr, txt); if (lr.className !== 'legend-r ' + cls) lr.className = 'legend-r ' + cls;
    setText(e.querySelector('.nm'), t.label);
    setText(e.querySelector('.wh'), leaf(where(t)));
    const br = e.querySelector('.br'); setText(br, t.branch || ''); br.classList.toggle('wt', !!t.wt);
    const ti = t.shell.Kind === 'cc' && t.title && t.title !== 'Claude Code' && t.title !== t.label ? t.title : '';
    setText(e.querySelector('.ti'), ti);
    const s = t.stats;
    setText(e.querySelector('.nums'), t.status === 'exited' ? '' : s ? `${pct(s.cpu)}  ${mbText(s.mem)}` : '');
    const max = Math.max(2048, ...t.perSec), pts = t.perSec.map((v, x) => `${x},${(16 - v / max * 14).toFixed(1)}`);
    e.querySelector('.line').setAttribute('d', 'M' + pts.join('L'));
    e.querySelector('.area').setAttribute('d', 'M0,16L' + pts.join('L') + 'L59,16Z');
  }
  // a card's running agents, parents before children, at most `max` rows
  function railAgents(t, max, wall) {
    const list = itemsOf(t, ccOf(t)).filter(a => agentState(t, a, wall) !== 'done');
    const tree = agentTree(list), box = t.railEl.querySelector('.ra'), els = t.railAg ||= new Map();
    const shown = tree.slice(0, max).map(([a, d]) => {
      let r = els.get(a.id);
      if (!r) { r = document.createElement('div'); r.innerHTML = '<i class="dot"></i><span class="ds"></span><span class="tm"></span>'; els.set(a.id, r); }
      const s = agentState(t, a, wall), cl = 'ag ' + s + (d ? ' kid' : '') + (a.sh ? ' sh' : '');
      if (r.className !== cl) r.className = cl;
      r.style.setProperty('--d', d);
      setText(r.children[1], a.desc || a.type || a.id);
      setText(r.children[2], s === 'quiet' ? 'QUIET' : dur(wall - a.start));
      if (a.wt) r.dataset.wt = a.wt; else delete r.dataset.wt;
      setTitle(r, a.sh ? [a.desc, a.cmd, a.tool].filter(Boolean).join('\n')
        : [a.desc, [a.type, a.model].filter(Boolean).join(' · '), a.wt && 'worktree ' + a.wt, a.tool, a.wt && 'click: open a tab here'].filter(Boolean).join('\n'));
      return r;
    });
    const more = tree.length - shown.length, m = t.railMore ||= Object.assign(document.createElement('div'), { className: 'more' });
    if (more > 0 && max > 0) { setText(m, '+' + more); shown.push(m); }
    if (shown.length !== box.children.length || shown.some((r, i) => box.children[i] !== r)) box.replaceChildren(...shown);
    if (els.size > 64) { const keep = new Set(list.map(a => a.id)); for (const x of els.keys()) if (!keep.has(x)) els.delete(x); }
  }
  function makeRailEl(t) {
    const e = document.createElement('div');
    e.className = 're plate in'; tint(e, lookId(t));
    e.innerHTML = `<span class="legend"></span><span class="legend-r"></span>
      <div class="r1">${glyph(t, 'ic')}<b class="nm"></b><b class="ac"></b><i class="st"></i><span class="x g" title="Close">${cp(0xEA76)}</span></div>
      <div class="r2"><span class="wh"></span><span class="br"></span></div>
      <div class="ti"></div>
      <div class="sp"><svg viewBox="0 0 59 16" preserveAspectRatio="none"><path class="area"/><path class="line"/></svg><span class="nums"></span></div>
      <div class="ra"></div>`;
    e.addEventListener('animationend', ev => { if (ev.animationName === 'rail-in') e.classList.remove('in'); });
    e.onclick = ev => {
      if (ev.target.closest('.x')) return closeTab(t.id);
      const wt = ev.target.closest('.ag[data-wt]')?.dataset.wt;
      if (wt) return openLaunch({ dir: wt });
      select(t.id);
    };
    e.onauxclick = ev => { if (ev.button === 1) { ev.preventDefault(); closeTab(t.id); } };
    watchLegends(e);
    return e;
  }
  R.querySelector('.rh').onclick = e => {
    const r = e.target.closest('[data-r]')?.dataset.r;
    if (r === 'nav') select('nav'); else if (r === 'fold') foldRail(); else if (r === 'new') openLaunch();
  };
  // the rail's width animates; meanwhile terminals refit like a window drag (throttled) and the
  // shells get one resize at the end instead of one per frame
  let foldTimer = 0;
  function foldRail() {
    if (!cfg.rail) return false;
    cfg.railOpen = !cfg.railOpen;
    sizing = true; clearTimeout(foldTimer);
    foldTimer = setTimeout(() => { sizing = false; fitNow(); for (const x of tabs.values()) if (x.sizeDue) sizeNow(x); }, 280);
    setRail(); RL.classList.remove('swap'); void RL.offsetWidth; RL.classList.add('swap');
    save(); return true;
  }

  // ------------------------------------------------------------------ agents
  // A Claude tab's subagents as Claude Code records them: a tree by parent agent, each with its
  // git worktree, latest tool call and tokens. Running ones first, then finished ones.
  const QUIET_MS = 180000; // a running agent that has written nothing this long reads QUIET
  const STATUS = { busy: 'BUSY', idle: 'IDLE', shell: 'BG SHELL', waiting: 'NEEDS YOU' };
  const ccOf = t => cfg.agents && t.stats?.cc || null;
  const shortModel = m => (m || '').replace(/^claude-/, '').replace(/-\d[\d.-]*$/, '').toUpperCase();
  function agentState(t, a, wall) {
    if (a.done) return 'done';
    if (t.status !== 'running') return 'gone';
    if (a.sh) return 'run'; // a shell can sit silent for hours (a server, a watcher)
    return wall - a.last > QUIET_MS ? 'quiet' : 'run';
  }
  // background shells and monitors, shaped like agents so they sit in the same tree (under the
  // agent that started them, if one did)
  const shellItems = cc => (cc?.sh || []).map(x => ({ id: 'sh:' + x.id, parent: x.parent, desc: x.desc || x.cmd, type: (x.kind || '').toUpperCase(),
    done: x.done, start: x.start, last: x.end || x.at || x.start, sh: true, tool: x.line || x.cmd, status: x.status, cmd: x.cmd }));
  const shellEnd = a => a.status === 'completed' ? 'DONE' : (a.status || 'ENDED').toUpperCase();
  const itemsOf = (t, cc) => [...(cc?.list || []), ...shellItems(cc)];
  function shellCount(t) { if (!ccOf(t) || t.status !== 'running') return 0; return (ccOf(t).sh || []).filter(x => !x.done).length; }
  function agentCounts(t) {
    const c = ccOf(t), w = Date.now(); let run = 0;
    if (c) for (const a of c.list) if (agentState(t, a, w) === 'run') run++;
    return { run, n: c?.n || 0 };
  }
  // parents before their children; a branch with anything unfinished in it goes first, otherwise
  // siblings keep the host's order (running oldest first, then finished latest first)
  function agentTree(list) {
    const ids = new Set(list.map(a => a.id)), kids = new Map(), out = [], open = new Map();
    for (const a of list) { const p = a.parent && ids.has(a.parent) ? a.parent : ''; if (!kids.has(p)) kids.set(p, []); kids.get(p).push(a); }
    const isOpen = a => { if (!open.has(a.id)) { open.set(a.id, false); open.set(a.id, !a.done || (kids.get(a.id) || []).some(isOpen)); } return open.get(a.id); };
    for (const k of kids.values()) k.sort((x, y) => isOpen(y) - isOpen(x));
    const walk = (p, d) => { for (const a of kids.get(p) || []) { out.push([a, d]); walk(a.id, d + 1); } };
    walk('', 0);
    return out;
  }
  const setText = (el, v) => { if (el.textContent !== v) el.textContent = v; };
  const setTitle = (el, v) => { if (el.title !== v) el.title = v; };
  function agentRows(t, c, pre) {
    const box = c.querySelector('.agents'), cc = ccOf(t), list = itemsOf(t, cc);
    box.hidden = !list.length;
    if (!list.length) return;
    const wall = Date.now(), rows = box.querySelector('.rows'), els = t.agEls ||= new Map();
    let run = 0, quiet = 0, open = 0;
    for (const a of list) { if (a.sh) continue; const s = agentState(t, a, wall); if (s === 'run') run++; else if (s === 'quiet') quiet++; if (s !== 'done') open++; }
    const done = cc.n - open, shr = shellCount(t);
    box.querySelector('.ah b').textContent = cc.n ? 'AGENTS' : 'SHELLS';
    setText(box.querySelector('.sum'), [run && run + ' RUNNING', quiet && quiet + ' QUIET', done && done + ' DONE', shr && shr + (shr > 1 ? ' SHELLS' : ' SHELL')].filter(Boolean).join(' · '));
    setText(box.querySelector('.ss'), t.status === 'running' && cc.st ? [cc.name, STATUS[cc.st] || cc.st.toUpperCase()].filter(Boolean).join(' · ') : '');
    // the agents take up to about half of the preview's space; the rest stays terminal output
    const fit = Math.max(1, Math.floor((pre.clientHeight + rows.clientHeight) * 0.5 / 17));
    const tree = agentTree(list), shown = tree.length > fit ? tree.slice(0, fit - 1) : tree;
    const hidden = cc.n + (cc.shn || 0) - shown.length;
    const want = shown.map(([a, d]) => {
      let r = els.get(a.id);
      if (!r) {
        r = document.createElement('div');
        r.innerHTML = '<i class="dot"></i><span class="ds"></span><span class="ty"></span><span class="wb"></span><span class="tl"></span><span class="tk"></span><span class="tm"></span>';
        els.set(a.id, r);
      }
      const s = agentState(t, a, wall), f = r.children;
      const cls = 'ag ' + s + (d ? ' kid' : '') + (a.sh ? ' sh' : '');
      if (r.className !== cls) r.className = cls;
      r.style.setProperty('--d', d);
      setText(f[1], a.desc || a.type || a.id);
      setText(f[2], [a.type, shortModel(a.model)].filter(Boolean).join(' · '));
      setText(f[3], a.wb || (a.wt ? leaf(a.wt) : ''));
      setText(f[4], s === 'run' ? a.tool || '' : s === 'done' ? (a.sh ? shellEnd(a) : 'DONE') : s === 'quiet' ? 'QUIET ' + ago(wall - a.last) : 'STOPPED');
      setText(f[5], a.tok ? tokText(a.tok) : '');
      setText(f[6], s === 'done' || s === 'gone' ? ago(wall - a.last) : dur(wall - a.start));
      if (a.wt) r.dataset.wt = a.wt; else delete r.dataset.wt;
      setTitle(r, a.sh ? [a.desc, a.cmd, a.done ? shellEnd(a) : a.tool].filter(Boolean).join('\n')
        : [a.desc, [a.type, a.model].filter(Boolean).join(' · '), a.wt && 'worktree ' + a.wt + (a.wb ? ' (' + a.wb + ')' : ''), a.tool, a.wt && 'click: open a tab here'].filter(Boolean).join('\n'));
      return r;
    });
    if (hidden > 0) {
      const m = t.agMore ||= Object.assign(document.createElement('div'), { className: 'ag more' });
      setText(m, '+' + hidden + ' MORE'); want.push(m);
    }
    if (want.length !== rows.children.length || want.some((r, i) => rows.children[i] !== r)) rows.replaceChildren(...want);
    if (els.size > 96) { const keep = new Set(list.map(a => a.id)); for (const id of els.keys()) if (!keep.has(id)) els.delete(id); }
  }

  function stats(d) {
    // s.here: the macOS host reads each shell's folder itself (zsh/bash there don't send OSC 7)
    for (const [id, s] of Object.entries(d.tabs || {})) { const t = tabs.get(id); if (t) { t.stats = s; if (s.branch !== undefined) t.branch = s.branch || ''; if (s.here) setHere(t, s.here); t.wt = s.wt || null; } }
    // running subagents roll up to the tab chip and the NAV readout
    let agRun = 0, agAny = false;
    for (const t of tabs.values()) {
      const k = agentCounts(t), el = t.tabEl?.querySelector('.ag'); agRun += k.run; agAny ||= k.n > 0;
      if (el) { setText(el, k.run ? String(k.run) : ''); setTitle(el, k.run ? k.run + (k.run > 1 ? ' agents' : ' agent') + ' running' : ''); }
      // Claude Code says the session waits on the user: flag it until that changes, even once seen
      const w = t.status === 'running' && ccOf(t)?.st === 'waiting';
      if (w !== !!t.waiting) { t.waiting = w; if (w) { t.readyAt = now(); if (!visible(t)) post('attention'); } paint(t); }
    }
    $('#ro-ag').hidden = !agAny; $('#r-ag').textContent = agRun;
    $('#r-tabs').textContent = tabs.size;
    $('#r-live').textContent = [...tabs.values()].filter(t => t.live).length;
    $('#r-cpu').textContent = pct(d.cpu); $('#m-cpu').style.width = (d.cpu * 100).toFixed(1) + '%';
    $('#r-ram').innerHTML = (d.memUsed / (1 << 30)).toFixed(1) + `<small>/ ${Math.round(d.memTotal / (1 << 30))} GB</small>`;
    $('#m-ram').style.width = (d.memUsed / d.memTotal * 100).toFixed(1) + '%';
    $('#r-app').innerHTML = mb(d.app);
    const toks = [...tabs.values()].map(t => t.stats?.tok).filter(Boolean);
    $('#ro-tok').hidden = !toks.length;
    if (toks.length) $('#r-tok').innerHTML = tok(toks.reduce((a, k) => a + tokSum(k), 0));
    const dt = new Date(); $('#r-clock').textContent = `${String(dt.getHours()).padStart(2, '0')}:${String(dt.getMinutes()).padStart(2, '0')}`;
    foot();
  }

  // Claude plan usage, as Claude Code last cached it (~/.claude.json): 5H / WK / per-model weeks
  let usageData = null;
  function usage(d) { usageData = d; renderUsage(); }
  function renderUsage() {
    const box = $('#ro-cc'), d = usageData;
    if (!cfg.usage || !d || !d.windows?.length) { box.hidden = true; return; }
    const names = { five_hour: '5H', seven_day: 'WK', seven_day_opus: 'OPUS', seven_day_sonnet: 'SONNET' };
    const stale = Date.now() - d.fetched > 6 * 3600e3;
    box.hidden = false; box.classList.toggle('stale', stale);
    box.title = 'as of ' + (d.fetched ? ago(Date.now() - d.fetched) + ' ago' : '?');
    box.innerHTML = '<label>CLAUDE</label>' + d.windows.map(w => {
      const left = w.resets ? Date.parse(w.resets) - Date.now() : 0;
      const resets = left > 0 ? (left > 86400e3 ? Math.floor(left / 86400e3) + 'd ' + Math.floor(left % 86400e3 / 3600e3) + 'h' : Math.floor(left / 3600e3) + 'h ' + Math.floor(left % 3600e3 / 60e3) + 'm') : '';
      return `<span class="win${w.pct >= 95 ? ' hot' : ''}"><em>${names[w.key] || w.key}</em><b>${Math.round(w.pct)}<small>%</small></b><i class="meter"><s style="width:${Math.min(100, w.pct)}%"></s></i>${resets ? `<small class="rs">${resets}</small>` : ''}</span>`;
    }).join('');
  }
  setInterval(renderUsage, 60000);

  $('#readouts').onclick = e => {
    const a = e.target.closest('[data-act]')?.dataset.act;
    if (a === 'new') openLaunch();
    if (a === 'sweep') for (const t of [...tabs.values()]) if (t.status === 'exited') closeTab(t.id, true);
  };

  // ------------------------------------------------------------------ launcher
  const L = { shell: null, flag: '', list: [], sel: 0, pristine: true };
  function openLaunch(preset = {}) {
    if (preset.shell && shells.some(s => s.Id === preset.shell)) L.shell = preset.shell;
    $('#launch').hidden = false;
    const dir = $('#dir');
    L.preset = !!preset.dir;
    dir.value = preset.dir || timed()[0]?.p || home;
    $('#args').value = ''; L.flag = ''; L.pristine = true; L.edit = null;
    post('places'); post('reopen');
    renderShells(); renderHistory(); renderPresets(); renderProf(); onDir();
    dir.focus(); dir.select();
  }
  function closeLaunch() {
    $('#launch').hidden = true;
    tabs.get(active)?.term.focus();
  }
  function renderShells() {
    const box = $('#shells');
    box.innerHTML = shells.map((s, i) => `<button class="key${s.Id === L.shell ? ' on' : ''}" data-shell="${esc(s.Id)}"><span class="n">${i + 1}</span><i class="g">${iconOf(s)}</i>${esc(s.Label)}</button>`).join('');
    $('#ccopts').hidden = L.shell !== 'cc';
    for (const b of document.querySelectorAll('#ccopts .tog')) b.classList.toggle('on', b.dataset.flag === L.flag);
  }
  // recently closed tabs: one click reopens shell + folder + args
  function renderHistory() {
    const box = $('#hist');
    const items = history.map((h, i) => ({ h, i, s: shells.find(s => s.Id === h.Shell) })).filter(x => x.s).slice(0, 6);
    box.hidden = !items.length || !!L.edit;
    box.innerHTML = `<i class="g mark">${cp(0xEA82)}</i>` + items.map(({ h, i, s }) =>
      `<button class="key" data-h="${i}" title="${esc(h.Cwd + (h.Extra ? '  ' + h.Extra : ''))}">${glyph({ shell: s, prof: h.Prof })}${esc(leaf(h.Cwd))}<small>${h.T ? ago(Date.now() - h.T) : ''}</small></button>`).join('');
  }
  $('#hist').onclick = e => {
    const b = e.target.closest('[data-h]'); if (!b) return;
    const h = history[+b.dataset.h]; if (!h) return;
    $('#launch').hidden = true;
    spawn(h.Shell, h.Cwd, h.Extra || '', h.Prof && cfg.presets.some(p => p.id === h.Prof) ? h.Prof : null);
  };
  $('#shells').onclick = e => { const b = e.target.closest('[data-shell]'); if (b) { L.shell = b.dataset.shell; renderShells(); if (L.edit) renderProf(); $('#dir').focus(); } };
  $('#ccopts').onclick = e => { const b = e.target.closest('[data-flag]'); if (b) { L.flag = L.flag === b.dataset.flag ? '' : b.dataset.flag; renderShells(); $('#dir').focus(); } };
  $('#launch').onmousedown = e => { if (e.target.id === 'launch' && tabs.size && !L.edit) closeLaunch(); };
  $('#go').onclick = () => L.edit ? saveProf() : launch();

  const pathish = q => MAC ? /^~|\//.test(q) : /^[a-zA-Z]:|^\\\\|^~|[\\/]/.test(q);
  function expand(q) { if (!MAC) q = q.replace(/\//g, '\\'); if (q.startsWith('~')) q = home + q.slice(1); return q; }
  function onDir() { L.sel = 0; renderPlaces(); }
  function score(path, q) {
    const p = path.toLowerCase(), lf = leaf(path).toLowerCase();
    if (lf.startsWith(q)) return 300 - lf.length;
    if (lf.includes(q)) return 200 - lf.length;
    if (p.includes(q)) return 100 - p.length / 10;
    let i = 0; for (const ch of p) { if (ch === q[i]) i++; if (i === q.length) return 10 - p.length / 50; }
    return -1;
  }
  // every folder with a last-used time (Goblin launches + Claude Code transcripts), newest first
  function timed() {
    const m = new Map();
    for (const x of [...recent, ...places.recent, ...places.cc]) {
      if (!x?.p) continue;
      const k = x.p.toLowerCase(), o = m.get(k);
      if (!o || (x.t || 0) > o.t) m.set(k, { p: x.p, t: x.t || 0 });
    }
    return [...m.values()].sort((a, b) => b.t - a.t);
  }
  function renderPlaces() {
    const raw = $('#dir').value.trim();
    let list = [];
    if (raw && pathish(raw) && !L.pristine) {
      const q = expand(raw), cut = q.lastIndexOf(SEP) + 1, parent = q.slice(0, cut), frag = q.slice(cut).toLowerCase();
      if (dirCache.path !== parent) { dirCache = { path: parent, ok: false, items: [] }; post('dirs', { path: parent }); }
      if (!frag && dirCache.ok) list.push(MAC ? (parent === '/' ? parent : parent.replace(/\/$/, '')) : /^[a-zA-Z]:\\$/.test(parent) ? parent : parent.replace(/\\$/, ''));
      list.push(...dirCache.items.filter(n => n.toLowerCase().startsWith(frag)).map(n => parent + n));
      list.push(...dirCache.items.filter(n => frag && !n.toLowerCase().startsWith(frag) && n.toLowerCase().includes(frag)).map(n => parent + n));
    } else {
      const seen = new Set(), all = [];
      const add = p => { const k = p.toLowerCase(); if (!seen.has(k)) { seen.add(k); all.push(p); } };
      if (L.pristine && L.preset && raw) add(expand(raw));
      timed().forEach(x => add(x.p)); places.roots.forEach(add);
      if (!raw || L.pristine) list = all.slice(0, 200);
      else { const q = raw.toLowerCase(); list = all.map(p => [p, score(p, q)]).filter(x => x[1] >= 0).sort((a, b) => b[1] - a[1]).slice(0, 100).map(x => x[0]); }
    }
    const ccT = new Map(timed().filter(x => x.t).map(x => [x.p.toLowerCase(), x.t]));
    L.list = list; L.sel = Math.min(L.sel, Math.max(0, list.length - 1));
    $('#places').innerHTML = list.map((p, i) => {
      const t = ccT.get(p.toLowerCase());
      return `<li data-i="${i}" class="${i === L.sel ? 'sel' : ''}"><b>${esc(leaf(p))}</b><span>${esc(parentOf(p))}</span><em>${ccSet.has(p.toLowerCase()) ? 'CC' : ''}</em><time>${t ? ago(Date.now() - t) : ''}</time></li>`;
    }).join('');
    $('#places .sel')?.scrollIntoView({ block: 'nearest' });
  }
  $('#places').onmousemove = e => { const li = e.target.closest('li'); if (li && +li.dataset.i !== L.sel) { L.sel = +li.dataset.i; for (const x of $('#places').children) x.classList.toggle('sel', x === li); } };
  $('#places').onclick = e => {
    const li = e.target.closest('li'); if (!li) return;
    L.sel = +li.dataset.i;
    if (!L.edit) return launch();
    $('#dir').value = L.list[L.sel]; L.pristine = false; L.sel = 0; onDir(); $('#dir').focus();
  };
  $('#dir').oninput = () => { L.pristine = false; onDir(); };
  function launch() {
    const raw = $('#dir').value.trim();
    const path = L.list[L.sel] || (raw ? expand(raw) : home);
    const extra = [L.shell === 'cc' ? L.flag : '', $('#args').value.trim()].filter(Boolean).join(' ');
    $('#launch').hidden = true;
    spawn(L.shell, path, extra);
  }

  // ------------------------------------------------------------------ profiles
  // A profile is a saved launch (shell + folder + args) with an emoji, a name and its own look.
  // The launcher builds it: its shell, folder and args controls are the profile's, plus the
  // emoji/name/look section; the chips at the top launch one in a click.
  const EMOJI = ['👺', '🤖', '🧠', '🚀', '🛠️', '🧪', '🐍', '🦀', '🐳', '📦', '🌐', '🏠', '🎮', '🎨', '📷', '🎧', '⚡', '🔥', '🌙', '☕', '🐧', '💾', '🛰️', '🍄'];
  const shellOf = id => shells.find(s => s.Id === id);
  function renderPresets() {
    const box = $('#presets'), list = cfg.presets;
    box.hidden = !list.length || !!L.edit;
    box.innerHTML = list.map(p => {
      const s = shellOf(p.shell), acc = accentOf('p:' + p.id);
      const icon = p.emoji ? `<i class="emo">${esc(p.emoji)}</i>` : `<i class="g">${s ? iconOf(s) : cp(0xEA85)}</i>`;
      const tip = [s?.Label || p.shell, p.dir, p.args].filter(Boolean).join('   ');
      return `<button class="key chip${s ? '' : ' gone'}" data-pr="${esc(p.id)}" title="${esc(tip)}"${acc ? ` style="--acc:${acc}"` : ''}>${icon}<b>${esc(p.name || leaf(p.dir || home))}</b><span class="ed g" title="Edit">${cp(0xEA73)}</span></button>`;
    }).join('');
  }
  $('#presets').onclick = e => {
    const b = e.target.closest('[data-pr]'); if (!b) return;
    const p = cfg.presets.find(x => x.id === b.dataset.pr); if (!p) return;
    if (e.target.closest('.ed')) return editProf(p);
    if (!shellOf(p.shell)) return toast('no shell ' + p.shell);
    $('#launch').hidden = true;
    spawn(p.shell, p.dir || home, p.args || '', p.id);
  };
  $('#presets').oncontextmenu = e => { const b = e.target.closest('[data-pr]'); if (b) { e.preventDefault(); const p = cfg.presets.find(x => x.id === b.dataset.pr); if (p) editProf(p); } };

  // the profile section of the launcher; L.edit holds what isn't in the launcher's own controls
  function startProf(p) {
    L.edit = { id: p?.id || null, emoji: p?.emoji || '', name: p?.name || '', scheme: p?.scheme || null, accent: p?.accent || null, delArm: 0 };
    $('#p-emoji').value = L.edit.emoji; $('#p-name').value = L.edit.name;
    renderPresets(); renderProf();
    $('#p-name').focus();
  }
  function editProf(p) {
    if (shellOf(p.shell)) L.shell = p.shell;
    let args = p.args || ''; L.flag = '';
    if (p.shell === 'cc') { const m = args.match(/(^|\s)(--continue|--resume)(?=\s|$)/); if (m) { L.flag = m[2]; args = args.replace(m[0], ' ').trim(); } }
    $('#dir').value = p.dir || home; $('#args').value = args;
    L.pristine = true; L.preset = true; L.sel = 0;
    renderShells(); onDir(); startProf(p);
  }
  function endProf() { L.edit = null; renderPresets(); renderProf(); $('#dir').focus(); }
  function renderProf() {
    const on = !!L.edit, E = L.edit;
    $('#prof').hidden = !on; renderHistory();
    $('#launch-legend').textContent = on ? (E.id ? 'EDIT PROFILE' : 'NEW PROFILE') : 'LAUNCH';
    $('#launch-plate').classList.toggle('profiling', on);
    $('#p-new').hidden = on; $('#p-cancel').hidden = !on; $('#p-del').hidden = !on || !E.id;
    $('#go span').textContent = on ? 'SAVE' : 'LAUNCH';
    if (!on) return;
    $('#p-del span').textContent = E.delArm > now() ? 'DELETE?' : 'DELETE';
    $('#p-pal').innerHTML = EMOJI.map(x => `<button class="emo${x === E.emoji ? ' on' : ''}" data-e="${x}">${x}</button>`).join('');
    const tiles = [[null, 'SHELL', schemeName(L.shell)], ...Object.keys(SCHEMES).map(n => [n, n, n])];
    $('#p-look').innerHTML = editor('prof', tiles, SCHEMES[E.scheme] ? E.scheme : null, E.accent);
  }
  $('#p-new').onclick = () => startProf(null);
  $('#p-cancel').onclick = () => endProf();
  $('#p-emoji').oninput = e => { L.edit.emoji = e.target.value.trim(); renderProf(); };
  $('#p-name').oninput = e => { L.edit.name = e.target.value; };
  $('#prof').onclick = e => {
    const b = e.target.closest('button'); if (!b || !L.edit) return;
    if (b.dataset.e !== undefined) { L.edit.emoji = L.edit.emoji === b.dataset.e ? '' : b.dataset.e; $('#p-emoji').value = L.edit.emoji; }
    else if (b.dataset.s !== undefined) L.edit.scheme = b.dataset.s || null;
    else if (b.dataset.a !== undefined) L.edit.accent = b.dataset.a || null;
    else return;
    renderProf();
  };
  $('#p-del').onclick = () => {
    const E = L.edit; if (!E?.id) return;
    if (E.delArm < now()) { E.delArm = now() + 2200; renderProf(); setTimeout(() => L.edit === E && renderProf(), 2300); return; }
    cfg.presets = cfg.presets.filter(p => p.id !== E.id);
    profsChanged(); endProf();
  };
  function saveProf() {
    const E = L.edit; if (!E) return;
    if (!shellOf(L.shell)) return toast('no shell ' + L.shell);
    const raw = $('#dir').value.trim();
    const dir = L.list[L.sel] || (raw ? expand(raw) : home);
    const args = [L.shell === 'cc' ? L.flag : '', $('#args').value.trim()].filter(Boolean).join(' ');
    const p = { id: E.id || 'p' + Date.now().toString(36), name: E.name.trim() || leaf(dir), emoji: E.emoji, shell: L.shell, dir, args, scheme: E.scheme, accent: E.accent };
    const i = cfg.presets.findIndex(x => x.id === p.id);
    if (i >= 0) cfg.presets[i] = p; else cfg.presets.push(p);
    profsChanged(); endProf();
  }
  // tabs launched from a profile follow its edits (and fall back to their shell when it's deleted)
  function profsChanged() {
    save();
    for (const t of tabs.values()) {
      if (!t.prof) continue;
      t.tabEl.querySelector('.ic').outerHTML = glyph(t, 'ic');
      if (t.card) { t.card.remove(); t.card = null; }
    }
    relabel(); applyLook();
    if (active === 'nav') { buildCards(); nav(); }
  }
  $('#launch').onkeydown = e => {
    const k = e.key;
    if (k === 'Escape') { e.preventDefault(); if (L.edit) endProf(); else if (tabs.size) closeLaunch(); else $('#dir').select(); return; }
    if (e.altKey && /^Digit[1-9]$/.test(e.code)) { const s = shells[+e.code.slice(5) - 1]; if (s) { L.shell = s.Id; renderShells(); if (L.edit) renderProf(); } e.preventDefault(); return; }
    if (k === 'ArrowDown' || k === 'ArrowUp') {
      e.preventDefault(); if (!L.list.length) return;
      L.sel = (L.sel + (k === 'ArrowDown' ? 1 : -1) + L.list.length) % L.list.length; renderPlaces(); return;
    }
    if (k === 'Tab' && e.target.id === 'dir' && L.list[L.sel]) { e.preventDefault(); L.pristine = false; $('#dir').value = MAC ? L.list[L.sel].replace(/\/?$/, '/') : L.list[L.sel].replace(/\\?$/, '\\'); onDir(); return; }
    if (k === 'Enter') { e.preventDefault(); L.edit ? saveProf() : launch(); return; }
    if (globalKey(e)) e.preventDefault();
  };

  // ------------------------------------------------------------------ look
  const root = document.documentElement.style;
  function tint(el, id) { const a = accentOf(id); el.classList.toggle('acc', !!a); a ? el.style.setProperty('--acc', a) : el.style.removeProperty('--acc'); }
  function styleTerm(t) {
    if (!t.term) return;
    const o = t.term.options, gl = glass(), flip = o.allowTransparency !== gl;
    Object.assign(o, { allowTransparency: gl, theme: themeFor(t), cursorStyle: cfg.cursor, cursorBlink: cfg.blink, scrollback: cfg.scrollback });
    if (o.fontFamily !== fontChain()) o.fontFamily = fontChain();
    if (o.fontSize !== fontSize) o.fontSize = fontSize;
    if (o.lineHeight !== lineHeight) o.lineHeight = lineHeight;
    // the GL atlas is built for one background mode: remake it when transparency flips
    if (flip && t.gl) { detachGL(t); attachGL(t); }
    tint(t.tabEl, lookId(t)); if (t.card) tint(t.card, lookId(t)); if (t.railEl) tint(t.railEl, lookId(t));
  }
  function applyLook() {
    root.setProperty('--alpha', cfg.opacity);
    root.setProperty('--mono', fontChain());
    document.body.classList.toggle('glass', glass());
    for (const t of tabs.values()) styleTerm(t);
    if (!webgl) for (const t of tabs.values()) detachGL(t); else { const t = tabs.get(active); if (t) attachGL(t); }
    chrome(); fitAll();
  }
  // the view takes the active tab's scheme background; the title bar's own background has a
  // hole where the active tab sits, so the tab and the view below it read as one see-through surface
  let chromeFrame;
  function chrome() {
    cancelAnimationFrame(chromeFrame);
    chromeFrame = requestAnimationFrame(() => {
      const t = tabs.get(active);
      root.setProperty('--view', t ? SCHEMES[schemeName(lookId(t))].background : 'var(--plate)');
      const chip = t ? t.tabEl : $('#nav-tab'), bar = $('#bar').getBoundingClientRect();
      let { left, right } = chip.getBoundingClientRect();
      if (t) { const r = $('#tab-list').getBoundingClientRect(); left = Math.max(left, r.left); right = Math.min(right, r.right); }
      if (cfg.rail) right = left; // the rail replaces the tab strip: no chip, no hole
      root.setProperty('--hx', (left - bar.left) + 'px'); root.setProperty('--hw', Math.max(0, right - left) + 'px');
      paintUI();
    });
  }
  let uiKey = null;
  function paintUI() {
    const { name, acc } = uiLook(), key = name + '|' + acc;
    if (key === uiKey) return;
    uiKey = key;
    const s = SCHEMES[name], deck = name === 'DECK';
    document.documentElement.classList.toggle('ui', !deck);
    if (deck) for (const k of ['--u-base', '--u-ink', '--u-red']) root.removeProperty(k);
    else {
      root.setProperty('--u-base', s.background);
      root.setProperty('--u-ink', `color-mix(in srgb, ${s.foreground} 70%, ${s.brightWhite})`);
      root.setProperty('--u-red', sat(s.brightRed) > sat(s.red) ? s.brightRed : s.red);
    }
    // live colour: the accent, else a colourful cursor, else the scheme's stronger green
    const phos = acc || (deck ? '' : sat(s.cursor) > .3 ? s.cursor : sat(s.brightGreen) >= sat(s.green) ? s.brightGreen : s.green);
    if (phos) { root.setProperty('--phos', phos); root.setProperty('--phos-d', `color-mix(in srgb, ${phos} 55%, var(--plate))`); }
    else { root.removeProperty('--phos'); root.removeProperty('--phos-d'); }
    if (cfg.ui === 'FOLLOW') renderUI();
  }
  $('#tab-list').addEventListener('scroll', chrome);
  new ResizeObserver(chrome).observe($('#bar'));

  // ------------------------------------------------------------------ settings
  let fontList = null, openProf = null, saveTimer;
  const S = $('#settings');
  function save() {
    clearTimeout(saveTimer);
    saveTimer = setTimeout(() => post('settings', { ...cfg, fontSize, lineHeight, webgl }), 200);
  }
  function openSettings() {
    S.hidden = false; $('[data-w="set"]').classList.add('on');
    if (!fontList) post('fonts');
    renderSettings();
    S.querySelector('.close').focus();
  }
  function closeSettings() {
    S.hidden = true; $('#s-fonts').hidden = true;
    $('[data-w="set"]').classList.remove('on');
    tabs.get(active)?.term.focus();
  }
  const seg = (sel, v) => { for (const b of $(sel).children) b.classList.toggle('on', b.dataset.v === String(v)); };
  function renderSettings() { if (!S.hidden) { renderValues(); renderFonts(); renderUI(); renderProfiles(); } }
  function renderValues() {
    $('#s-opacity').value = Math.round(cfg.opacity * 100); $('#o-opacity').textContent = Math.round(cfg.opacity * 100) + '%';
    seg('#s-backdrop', cfg.backdrop); $('#s-backdrop').classList.toggle('idle', !glass());
    const face = $('#s-face span'); face.textContent = cfg.font || 'JetBrains Mono'; face.style.fontFamily = fontChain();
    $('#s-size').value = fontSize; $('#o-size').textContent = fontSize;
    $('#s-line').value = lineHeight; $('#o-line').textContent = lineHeight.toFixed(2);
    seg('#s-cursor', cfg.cursor); $('#s-blink').classList.toggle('on', cfg.blink);
    $('#s-webgl').classList.toggle('on', webgl); $('#s-webgl').textContent = webgl ? 'ON' : 'OFF';
    $('#s-usage').classList.toggle('on', cfg.usage); $('#s-usage').textContent = cfg.usage ? 'ON' : 'OFF';
    $('#s-tokens').classList.toggle('on', cfg.tokens); $('#s-tokens').textContent = cfg.tokens ? 'ON' : 'OFF';
    seg('#s-nav', cfg.rail ? 'rail' : 'tab');
    $('#s-agents').classList.toggle('on', cfg.agents); $('#s-agents').textContent = cfg.agents ? 'ON' : 'OFF';
    seg('#s-scroll', cfg.scrollback);
  }
  function renderFonts() {
    const box = $('#s-fonts'); if (box.hidden) return;
    if (!fontList) { box.innerHTML = '<li class="wait">…</li>'; return; }
    const items = [[null, 'JetBrains Mono'], ...fontList.map(f => [f, f])];
    box.innerHTML = items.map(([v, n]) => `<li data-f="${esc(v ?? '')}" class="${(v || null) === cfg.font ? 'on' : ''}" style="font-family:${esc(v ? `'${v.replace(/'/g, '')}', ` : '')}${esc(BASE_FONT)}">${esc(n)}</li>`).join('');
    box.querySelector('.on')?.scrollIntoView({ block: 'nearest' });
  }
  const strip = name => { const s = SCHEMES[name]; return `<span class="strip" style="background:${s.background}">${KEYS16.slice(1, 7).map(k => `<i style="background:${s[k]}"></i>`).join('')}</span>`; };
  function renderProfiles() {
    const rows = [{ id: '*', label: 'DEFAULT', icon: cp(0xEB51) }, ...shells.map(s => ({ id: s.Id, label: s.Label, icon: iconOf(s) }))];
    $('#s-profiles').innerHTML = rows.map(r => {
      const own = r.id === '*' ? cfg.scheme : cfg.profiles[r.id]?.scheme, name = r.id === '*' ? schemeName('') : schemeName(r.id);
      const acc = r.id === '*' ? cfg.accent : cfg.profiles[r.id]?.accent;
      const row = `<button class="prof${openProf === r.id ? ' open' : ''}" data-p="${esc(r.id)}"${acc ? ` style="--acc:${acc}"` : ''}><i class="g">${r.icon}</i><b>${esc(r.label)}</b>${strip(name)}<em class="${own && SCHEMES[own] ? '' : 'inh'}">${esc(name)}</em></button>`;
      if (openProf !== r.id) return row;
      const tiles = (r.id === '*' ? [] : [[null, 'DEFAULT']]).concat(Object.keys(SCHEMES).map(n => [n, n]));
      const cur = r.id === '*' ? cfg.scheme : cfg.profiles[r.id]?.scheme || null;
      return row + editor(r.id, tiles.map(([v, n]) => [v, n, v ?? schemeName('')]), SCHEMES[cur] ? cur : null, acc);
    }).join('');
  }
  // tiles: [value, label, scheme shown]; the '' swatch means none (profiles) or auto (UI)
  const editor = (id, tiles, cur, acc) => `<div class="edit" data-p="${esc(id)}"><div class="tiles">${tiles.map(([v, n, show]) => {
    const s = SCHEMES[show];
    return `<button class="tile${cur === v ? ' on' : ''}${v && v !== 'FOLLOW' ? '' : ' inh'}" data-s="${esc(v ?? '')}" style="background:${s.background};color:${s.foreground}"><b>${esc(n)}</b>${KEYS16.slice(1, 7).map(k => `<i style="background:${s[k]}"></i>`).join('')}</button>`;
  }).join('')}</div><div class="accents"><label>ACCENT</label>${['', ...ACCENTS].map(a => `<button class="sw${(acc || '') === a ? ' on' : ''}${a ? '' : ' none'}" data-a="${a}"${a ? ` style="background:${a}"` : ''} aria-label="${a || (id === 'ui' ? 'auto' : 'none')}"></button>`).join('')}</div></div>`;
  function renderUI() {
    if (S.hidden) return;
    const { name } = uiLook(), follow = cfg.ui === 'FOLLOW', open = openProf === 'ui', cur = follow ? 'FOLLOW' : name;
    const row = `<button class="prof${open ? ' open' : ''}" data-p="ui"${cfg.uiAccent ? ` style="--acc:${cfg.uiAccent}"` : ''}><i class="g">${cp(0xEB5C)}</i><b>THEME</b>${strip(name)}<em class="${cur === 'DECK' ? 'inh' : ''}">${esc(follow ? 'FOLLOW TAB' : name)}</em></button>`;
    const tiles = [['FOLLOW', 'FOLLOW TAB', schemeName(uiFollowId())], ...Object.keys(SCHEMES).map(n => [n, n, n])];
    $('#s-ui').innerHTML = row + (open ? editor('ui', tiles, cur, cfg.uiAccent) : '');
  }
  function setProfile(id, k, v) {
    if (id === 'ui') { if (k === 'scheme') cfg.ui = v || 'DECK'; else cfg.uiAccent = v || null; }
    else if (id === '*') { cfg[k] = v || (k === 'scheme' ? 'DECK' : null); }
    else { const p = { ...(cfg.profiles[id] || {}), [k]: v || null }; if (!p.scheme && !p.accent) delete cfg.profiles[id]; else cfg.profiles[id] = p; }
    applyLook(); renderUI(); renderProfiles(); if (active === 'nav') nav(); save();
  }
  S.addEventListener('click', e => {
    const b = e.target.closest('button, li'); if (!b) return;
    if (b.dataset.set === 'close') return closeSettings();
    const g = b.parentElement;
    if (g.id === 's-backdrop') { cfg.backdrop = b.dataset.v; if (!glass()) cfg.opacity = .85; }
    else if (g.id === 's-cursor') cfg.cursor = b.dataset.v;
    else if (g.id === 's-nav') { cfg.rail = b.dataset.v === 'rail'; setRail(); }
    else if (g.id === 's-scroll') cfg.scrollback = +b.dataset.v;
    else if (b.id === 's-blink') cfg.blink = !cfg.blink;
    else if (b.id === 's-webgl') webgl = !webgl;
    else if (b.id === 's-usage') { cfg.usage = !cfg.usage; renderUsage(); }
    else if (b.id === 's-tokens') cfg.tokens = !cfg.tokens;
    else if (b.id === 's-agents') cfg.agents = !cfg.agents;
    else if (b.id === 's-face') { $('#s-fonts').hidden = !$('#s-fonts').hidden; return renderFonts(); }
    else if (b.dataset.f !== undefined) { cfg.font = b.dataset.f || null; $('#s-fonts').hidden = true; document.fonts.load(`${fontSize}px ${fontChain()}`).catch(() => { }).finally(() => { applyLook(); renderSettings(); }); save(); return; }
    else if (b.dataset.p !== undefined && b.classList.contains('prof')) { openProf = openProf === b.dataset.p ? null : b.dataset.p; renderUI(); return renderProfiles(); }
    else if (b.dataset.s !== undefined) return setProfile(b.closest('.edit').dataset.p, 'scheme', b.dataset.s);
    else if (b.dataset.a !== undefined) return setProfile(b.closest('.edit').dataset.p, 'accent', b.dataset.a);
    else return;
    applyLook(); renderSettings(); save();
  });
  S.addEventListener('input', e => {
    const id = e.target.id, v = +e.target.value;
    if (id === 's-opacity') cfg.opacity = v / 100;
    else if (id === 's-size') fontSize = baseSize = v;
    else if (id === 's-line') lineHeight = v;
    else return;
    applyLook(); renderValues(); save();
  });
  S.addEventListener('keydown', e => {
    if (e.key === 'Escape') { e.preventDefault(); if (!$('#s-fonts').hidden) { $('#s-fonts').hidden = true; } else closeSettings(); return; }
    e.stopPropagation(); // the document handler would run globalKey a second time
    if (globalKey(e)) e.preventDefault();
  });

  // ------------------------------------------------------------------ keys + chrome
  function globalKey(e) {
    const ctl = e.ctrlKey && !e.altKey && !e.metaKey, c = mod(e), k = e.key.length === 1 ? e.key.toLowerCase() : e.key;
    // Ctrl+Tab and Ctrl+` on both: macOS keeps ⌘Tab and ⌘` for itself
    if (ctl && k === 'Tab') { cycle(e.shiftKey ? -1 : 1); return true; }
    // Ctrl+` : to NAV; from NAV, to the oldest READY tab (else back to the last tab)
    if (ctl && e.code === 'Backquote') { active === 'nav' ? jump() : select('nav'); return true; }
    if (!c) return false;
    // ⌘ isn't the shell's, so on macOS Shift is optional: ⌘T / ⌘D / ⌘W as in any Mac terminal
    const sh = e.shiftKey || MAC;
    if (sh && k === 't') { openLaunch(); return true; }
    if (!e.shiftKey && k === ',') { S.hidden ? openSettings() : closeSettings(); return true; }
    if (sh && k === 'd') { dup(tabs.get(active)); return true; }
    if (sh && k === 'w') { if (!tabs.has(active)) return !MAC; closeTab(active); return true; } // ⌘W on NAV: the window's own
    if (sh && k === 'b') return foldRail(); // only in rail mode, else the key goes to the shell
    if (MAC && e.shiftKey && (e.code === 'BracketLeft' || e.code === 'BracketRight')) { cycle(e.code === 'BracketLeft' ? -1 : 1); return true; }
    if (!e.shiftKey && e.code === 'Digit9') { if (order.length) select(order[order.length - 1]); return true; }
    if (!e.shiftKey && /^Digit[1-8]$/.test(e.code)) { const id = order[+e.code.slice(5) - 1]; if (id) select(id); return true; }
    if (!e.shiftKey && (k === '=' || k === '+')) { zoom(1); return true; }
    if (!e.shiftKey && k === '-') { zoom(-1); return true; }
    if (!e.shiftKey && k === '0') { zoom(0); return true; }
    return false;
  }
  document.addEventListener('keydown', e => {
    if (e.target.closest?.('.xterm') || !$('#launch').hidden) return;
    if (globalKey(e)) { e.preventDefault(); return; }
    if (active === 'nav' && !e.ctrlKey && !e.altKey && !e.metaKey) {
      if (/^[1-9]$/.test(e.key) && order[+e.key - 1]) select(order[+e.key - 1]);
      else if (e.key === 'n' || e.key === 'N') openLaunch();
      else if (e.key === 'Enter') jump();
    }
  });
  function jump() {
    const t = oldestReady() || tabs.get(lastTab) || tabs.get(order[order.length - 1]);
    if (t) select(t.id);
  }

  $('#nav-tab').onclick = () => select('nav');
  $('#tab-list').addEventListener('wheel', e => { e.currentTarget.scrollLeft += e.deltaY || e.deltaX; e.preventDefault(); }, { passive: false });
  $('#add').onclick = () => openLaunch();
  // the rail's header shares the window's top edge with the bar, so its empty space drags too
  const dragZone = e => e.target.id === 'drag' || e.target.id === 'tabs' || e.target.id === 'tab-list' || e.target.matches('#rail .rh, #rail .rs');
  for (const el of [$('#bar'), $('#rail .rh')]) {
    el.addEventListener('mousedown', e => { if (e.button === 0 && dragZone(e) && e.detail === 1) post('drag'); });
    el.addEventListener('dblclick', e => { if (dragZone(e)) post('max'); });
  }
  $('#win').onclick = e => {
    const w = e.target.closest('[data-w]')?.dataset.w;
    if (w === 'quit') quit(); else if (w === 'mic') dictate(); else if (w === 'set') S.hidden ? openSettings() : closeSettings(); else if (w) post(w);
  };
  // keep the terminal's focus when the mic key is pressed: voice typing writes to the focused field
  $('[data-w="mic"]').onmousedown = e => e.preventDefault();
  function dictate() {
    let t = tabs.get(active);
    if (!t) { t = tabs.get(order[order.length - 1]); if (!t) return openLaunch(); select(t.id); }
    t.term.focus();
    setTimeout(() => post('dictate'), 60);
  }
  function setMax(on) { $('[data-w="max"] .g').textContent = cp(on ? 0xEABB : 0xEAB9); }
  function quit() {
    const live = [...tabs.values()].filter(precious).length, key = $('[data-w="quit"]');
    if (!live || quitArmed > now()) return post('quit');
    quitArmed = now() + 3000; key.classList.add('armed'); key.querySelector('.armed-label').textContent = 'KILL ' + live;
    setTimeout(() => { key.classList.remove('armed'); key.querySelector('.armed-label').textContent = ''; }, 3000);
  }

  // ------------------------------------------------------------------ boot
  async function boot() {
    watchLegends(document);
    try { await Promise.all(['400 14px JBM', '700 14px JBM', '14px Sym', '600 12px Barlow', '700 12px Barlow'].map(f => document.fonts.load(f))); } catch { }
    select('nav');
    if (restoring) {
      for (const r of restoring.values()) restore(r);
      restoring = null; early.clear();
      select(tabs.has(restoreActive) ? restoreActive : 'nav');
    }
    booted = true;
    if (pendingLaunch) { doLaunch(pendingLaunch); pendingLaunch = null; } else if (!tabs.size) openLaunch();
  }
  function doLaunch(d) { if (d.shell && d.dir) spawn(d.shell, d.dir, ''); else openLaunch({ shell: d.shell, dir: d.dir }); }
  // test hook (CDP): window.goblin.tabs / .active
  window.goblin = { tabs, get active() { return active; } };
  document.body.classList.add('at-nav');
  if (MAC) { document.body.classList.add('mac'); $('#s-backdrop [data-v="mica"]').textContent = 'VIBRANT'; }
  post('ready');
})();
