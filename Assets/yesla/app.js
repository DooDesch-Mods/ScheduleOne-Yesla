// Yesla. The left column is the car: its picture in its own paint, where it is, and the remote controls (Summon,
// Honk, Lock, Sentry). The right side has three tabs. Drive: pick a destination on the map or by search, send it to
// the car, then press the engage key in the driver seat; the map has a full-screen mode, and the profile row picks
// how the car drives. Paint: the game's paints, applied to the car at once. Plate: the text on the licence plate.
// Everything comes from yesla.state, yesla.places and yesla.palette; the mod pushes yesla.changed / yesla.places.

var WORLD = 1250.8;      // the map picture in css px at zoom 1
var ZOOM_MIN = 0.4;
var ZOOM_MAX = 2.5;
var ZOOM_START = 1.2;
var WHEEL_STEP = 0.2;
var VANILLA_METRES = 409.1; // the vanilla map picture's width; the zoom values above are set for it
var REACH = 10;          // how close a tap has to land to a place marker, in screen px
var BLUR_GRACE = 200;    // ms the result list stays after the field loses focus, so a click on a result lands

// What a place on the map is; translated when shown so a language switch reaches it.
function kind(k) {
  switch (k) {
    case 'quest': return t('Quest');
    case 'property': return t('Property');
    case 'customer': return t('Customer');
    case 'dealer': return t('Dealer');
    case 'supplier': return t('Supplier');
    case 'stash': return t('Dead drop');
    case 'vehicle': return t('Your car');
    default: return t('Place');
  }
}
var PROFILES = ['chill', 'standard', 'madmax'];
var PROFILE_NAME = { chill: 'Chill', standard: 'Standard', madmax: 'Mad Max' };
var TABS = ['drive', 'paint', 'plate'];

var $ = function (id) { return document.getElementById(id); };

var appEl = $('app');
var viewportEl = $('viewport');
var worldEl = $('world');
var placesEl = $('places');
var routeEl = $('route');
var resultsEl = $('results');
var tagEl = $('tag');

var state = { image: false, player: null, car: null, dest: null, drive: { state: 'Off', reason: '', key: 'Y', profile: 'standard', parking: 'auto' } };
var places = [];
var palette = [];
var selected = null;     // { type: 'place'|'point', id, label, x, y, meta } - chosen but not sent yet
var query = '';
var searching = false;   // the search field has focus
var tab = 'drive';
var full = false;
var plateDraft = null;   // what the player typed into the plate field, null while untouched
var shownPicture = '';
var viewsKey = '', viewEls = [], shownView = -1;
var sheetsKey = '';

var tx = 0, ty = 0, zoom = ZOOM_START;

// ---- data ------------------------------------------------------------------------------------------------------

function read() {
  var raw = s1.call('yesla.state', '');
  if (!raw) return;
  try { state = JSON.parse(raw); } catch (e) { s1.log('yesla.state did not parse: ' + e); }
}

function readPlaces() {
  var raw = s1.call('yesla.places', '');
  if (!raw) { places = []; return; }
  try { places = JSON.parse(raw); } catch (e) { s1.log('yesla.places did not parse: ' + e); places = []; }
}

function readPalette() {
  var raw = s1.call('yesla.palette', '');
  if (!raw) return;
  try { palette = JSON.parse(raw); } catch (e) { s1.log('yesla.palette did not parse: ' + e); }
}

function later(fn, ms) {
  if (typeof setTimeout === 'function') setTimeout(fn, ms); else fn();
}

// ---- formatting ------------------------------------------------------------------------------------------------

function metres(m) {
  var p = metreParts(m);
  return p[0] + ' ' + p[1];
}
function metreParts(m) {
  if (m >= 1000) return [(m / 1000).toFixed(1), 'km'];
  return [String(Math.round(m / 10) * 10), 'm'];
}

function driveLine() {
  var d = state.drive || {};
  switch (d.state) {
    case 'Ready': return [atWheel() ? t('Tap Start or press {0}.', d.key) : t('Press {0} in the driver seat.', d.key)];
    case 'Driving':
      var parts = [t('Driving')];
      if (state.car) parts.push('·', String(Math.round(state.car.speed)), 'km/h');
      if (state.dest) { var m = metreParts(state.dest.distance); parts.push('·', m[0], m[1], t('left')); }
      return parts;
    case 'Parking': return [t('Parking.')];
    case 'Arrived': return [(d.reason || '').indexOf('parked') >= 0 ? t('Parked.') : t('Arrived.')];
    case 'Aborted': return [stopReason(d.reason || '')];
    default:
      if (!state.dest) return [''];
      var a = metreParts(state.dest.distance);
      return [a[0], a[1], t('away')];
  }
}

function stopReason(r) {
  if (r.indexOf('steering') >= 0 || r.indexOf('throttle') >= 0 || r.indexOf('handbrake') >= 0) return t('You took over.');
  if (r.indexOf('no route') >= 0) return t('No route found.');
  if (r.indexOf('left the') >= 0) return t('You left the car.');
  return t('Stopped.');
}

function cleanPlate(raw) {
  var out = '', chars = 0, gap = false;
  var s = (raw || '').toUpperCase();
  for (var i = 0; i < s.length; i++) {
    var ch = s.charAt(i);
    if (ch === ' ') { gap = out.length > 0; continue; }
    if (!((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))) continue;
    if (chars === 8) break;
    if (gap) { out += ' '; gap = false; }
    out += ch;
    chars++;
  }
  return out;
}

function setClass(el, cls) { if (el.className !== cls) el.className = cls; }
function setText(el, text) { if (el.textContent !== text) el.textContent = text; }

// The local player sits at the wheel of the car the app shows.
function atWheel() { return !!(state.car && state.car.inside && state.car.driver); }

// The destination button: an icon and a label.
function setSend(label, icon) {
  setText($('send-t'), label);
  var img = $('send-i'), src = 'i-' + icon + '.png';
  if (img.getAttribute('src') !== src) img.setAttribute('src', src);
}

// A line of text as pieces, one element per piece. Sideload rebuilds the whole page when a text changes size, but
// rewrites a text in place when it keeps its size; with the numbers in pieces of their own, a speed going from 23
// to 24 km/h touches one small box instead of the page. Layout trims spaces at a piece's edge, even non-breaking
// ones, so the line spaces its pieces with gap.
var PIECES = {};
function setPieces(el, parts) {
  var have = PIECES[el.id];
  if (!have || have.length !== parts.length) {
    el.textContent = '';
    have = [];
    for (var i = 0; i < parts.length; i++) {
      var p = document.createElement('div');
      p.className = 'pc';
      p.textContent = parts[i];
      el.appendChild(p);
      have.push(p);
    }
    PIECES[el.id] = have;
    return;
  }
  for (var k = 0; k < parts.length; k++) setText(have[k], parts[k]);
}

// The status line and its dot share one state: '' (quiet), 'live' or 'warn'.
function setStatus(kind) {
  setClass($('car-line'), kind ? 'status ' + kind : 'status');
  setClass($('car-dot'), kind ? 'sdot ' + kind : 'sdot');
}

// A round control and the label under it: the label greys out with the button.
function setTile(id, disabled, on) {
  var b = $(id);
  b.disabled = disabled;
  setClass(b, disabled ? 'tile off' : on ? 'tile on' : 'tile');
}

// A lid button names the action it does next: Open while it is shut, Close while it stands open.
function setLid(id, disabled, open) {
  var b = $(id);
  b.disabled = disabled;
  setClass(b, (id === 'c-trunk' ? 'lid right' : 'lid') + (disabled ? ' off' : open ? ' on' : ''));
  setText($(id + '-s'), open ? t('Close') : t('Open'));
}

function show(el, on) {
  var c = el.className.replace(' hidden', '');
  setClass(el, on ? c : c + ' hidden');
}

function flash(text) {
  tagEl.textContent = text;
  setClass(tagEl, text ? 'tag on' : 'tag');
}

// A map that a map expansion widened shows more metres in the same picture, so the zoom grows with it and a
// street keeps the size it has on the vanilla map. Zooming out still reaches the whole picture.
function scale() { return state.mapMetres > VANILLA_METRES ? state.mapMetres / VANILLA_METRES : 1; }

// ---- the map ---------------------------------------------------------------------------------------------------

function view() {
  var r = viewportEl.rect ? viewportEl.rect() : null;
  if (r && r.width > 0 && r.height > 0) return { w: r.width, h: r.height };
  return full ? { w: 733.4, h: 400 } : { w: 434, h: 290 };
}

function centreOn(x, y) {
  var v = view();
  tx = v.w / 2 - x * WORLD * zoom;
  ty = v.h / 2 - y * WORLD * zoom;
  apply();
}

function apply() {
  var v = view();
  if (zoom < ZOOM_MIN) zoom = ZOOM_MIN;
  if (zoom > ZOOM_MAX * scale()) zoom = ZOOM_MAX * scale();
  var span = WORLD * zoom;
  tx = Math.min(0, Math.max(v.w - span, tx));
  ty = Math.min(0, Math.max(v.h - span, ty));
  worldEl.style.transform = 'translate(' + tx.toFixed(1) + 'px, ' + ty.toFixed(1) + 'px) scale(' + zoom.toFixed(3) + ')';
}

// Zooms and centres the map so both points show, clear of the search field at the top and the card at the bottom.
var FIT_SIDE = 36, FIT_TOP = 52, FIT_BOTTOM = 64;
function fitTo(a, b) {
  if (!a || !b) return;
  var v = view();
  var w = Math.max(40, v.w - 2 * FIT_SIDE), h = Math.max(40, v.h - FIT_TOP - FIT_BOTTOM);
  var dx = Math.abs(a.x - b.x) * WORLD, dy = Math.abs(a.y - b.y) * WORLD;
  zoom = Math.min(ZOOM_MAX * scale(), w / Math.max(dx, 1), h / Math.max(dy, 1));
  var cx = (a.x + b.x) / 2, cy = (a.y + b.y) / 2;
  tx = v.w / 2 - cx * WORLD * zoom;
  ty = FIT_TOP + h / 2 - cy * WORLD * zoom;
  apply();
}

function zoomAt(next, px, py) {
  if (next < ZOOM_MIN) next = ZOOM_MIN;
  if (next > ZOOM_MAX * scale()) next = ZOOM_MAX * scale();
  if (next === zoom) return;
  var wx = (px - tx) / (WORLD * zoom);
  var wy = (py - ty) / (WORLD * zoom);
  zoom = next;
  tx = px - wx * WORLD * zoom;
  ty = py - wy * WORLD * zoom;
  apply();
}

// One style attribute per marker: two style properties re-parse the declaration block twice.
// Through transform, which Sideload repaints on the one box; left/top would rebuild the page on every move.
function put(el, x, y, w, h, rot) {
  var t = 'translate(' + (x * WORLD - w / 2).toFixed(1) + 'px, ' + (y * WORLD - h / 2).toFixed(1) + 'px)';
  if (rot !== undefined) t += ' rotate(' + Math.round(rot) + 'deg)';
  if (el.style.transform !== t) el.style.transform = t;
}

function renderMarks() {
  setClass($('nomap'), state.image ? 'nomap' : 'nomap on');

  var me = $('m-me');
  show(me, !!state.player && !(state.car && state.car.inside));
  if (state.player) put(me, state.player.x, state.player.y, 22, 22);

  var car = $('m-car');
  show(car, !!state.car);
  if (state.car) put(car, state.car.x, state.car.y, 9, 16, state.car.h);

  var dest = $('m-dest');
  show(dest, !!state.dest);
  if (state.dest) put(dest, state.dest.x, state.dest.y, 16, 16);

  var pend = $('m-pending');
  show(pend, !!selected);
  if (selected) put(pend, selected.x, selected.y, 16, 16);
}

// ---- the route ---------------------------------------------------------------------------------------------------

// The road AI's path from the car to its destination. The pieces are built once per path; while the car drives,
// the pieces it has passed shrink to nothing and the one it is on starts at the car, all through transform.
var routeRev = -1;
var routePieces = [];

function piece(el, ax, ay, bx, by) {
  var x0 = ax * WORLD, y0 = ay * WORLD, x1 = bx * WORLD, y1 = by * WORLD;
  var len = Math.sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
  var deg = Math.atan2(y1 - y0, x1 - x0) * 180 / Math.PI;
  // Sideload maps transform onto the box's RectTransform: scale and rotate turn about transform-origin (the left
  // end), translate moves it, whatever order they are written in. Half a pixel longer at each end, so the joints
  // between pieces have no gaps.
  var ux = len > 0.05 ? (x1 - x0) / len : 0, uy = len > 0.05 ? (y1 - y0) / len : 0;
  var t = 'translate(' + (x0 - ux * 0.5).toFixed(1) + 'px, ' + (y0 - uy * 0.5 - 1.5).toFixed(1) + 'px) rotate(' +
    deg.toFixed(1) + 'deg) scale(' + (len > 0.05 ? len + 1 : 0.01).toFixed(2) + ', 1)';
  if (el.style.transform !== t) el.style.transform = t;
}

function renderRoute() {
  var r = state.route;
  if (!r) {
    if (routePieces.length) { routeEl.replaceChildren(); routePieces = []; }
    routeRev = -1;
    return;
  }
  var pts = r.pts, n = pts.length / 2;
  if (r.rev !== routeRev) {
    routeRev = r.rev;
    routeEl.replaceChildren();
    routePieces = [];
    for (var i = 0; i + 1 < n; i++) {
      var el = document.createElement('div');
      el.className = 'rp';
      routeEl.appendChild(el);
      routePieces.push(el);
    }
  }
  var car = state.car;
  for (var k = 0; k < routePieces.length; k++) {
    var to = k + 1;
    if (to < r.at) piece(routePieces[k], pts[2 * to], pts[2 * to + 1], pts[2 * to], pts[2 * to + 1]);
    else if (to === r.at && car) piece(routePieces[k], car.x, car.y, pts[2 * to], pts[2 * to + 1]);
    else piece(routePieces[k], pts[2 * k], pts[2 * k + 1], pts[2 * to], pts[2 * to + 1]);
  }
}

function renderSpots() {
  placesEl.replaceChildren();
  for (var i = 0; i < places.length; i++) {
    var p = places[i];
    var el = document.createElement('div');
    el.className = 'spot ' + p.kind;
    put(el, p.x, p.y, 6, 6);
    placesEl.appendChild(el);
  }
}

// Where the pointer is inside the map frame. offsetX is measured in the element under the pointer, which is the
// moved and scaled map picture or a marker more often than the frame itself; clientX is the page, the frame the
// rect is in.
function inView(e) {
  var r = viewportEl.rect ? viewportEl.rect() : null;
  if (r && typeof e.clientX === 'number') return { x: e.clientX - r.left, y: e.clientY - r.top };
  if (e.target === viewportEl && typeof e.offsetX === 'number') return { x: e.offsetX, y: e.offsetY };
  return null;
}

function placeAt(px, py) {
  var wx = (px - tx) / (WORLD * zoom);
  var wy = (py - ty) / (WORLD * zoom);
  var reach = REACH / (WORLD * zoom);
  var best = null, bestD = reach * reach;
  for (var i = 0; i < places.length; i++) {
    var dx = places[i].x - wx, dy = places[i].y - wy;
    var d = dx * dx + dy * dy;
    if (d <= bestD) { bestD = d; best = places[i]; }
  }
  return best;
}

// Full screen keeps the point in the middle of the map where it was. el.rect() reports the last render, so the
// new size is only known once the page has been laid out again; until then the centre is held and retried.
var RECENTRE_TRIES = 12;
var RECENTRE_MS = 30;

function setFull(on) {
  if (full === on) return;
  var v = view();
  var cx = (v.w / 2 - tx) / (WORLD * zoom);
  var cy = (v.h / 2 - ty) / (WORLD * zoom);
  full = on;
  setClass(appEl, full ? 'app full' : 'app');
  $('full-i').setAttribute('src', full ? 'i-shrink.png' : 'i-expand.png');
  var tries = 0;
  (function recentre() {
    var now = view();
    if ((now.w === v.w && now.h === v.h) && ++tries < RECENTRE_TRIES) { later(recentre, RECENTRE_MS); return; }
    if (tries >= RECENTRE_TRIES) console.warn('[map] the map kept its old size after the full-screen switch - centred on it anyway');
    centreOn(cx, cy);
  })();
}

// ---- search ----------------------------------------------------------------------------------------------------

function renderResults() {
  var open = tab === 'drive' && (searching || query.length > 0);
  show(resultsEl, open);
  if (!open) return;
  resultsEl.replaceChildren();
  var q = query.toLowerCase();
  var shown = 0;
  for (var i = 0; i < places.length; i++) {
    var p = places[i];
    if (q && p.label.toLowerCase().indexOf(q) < 0) continue;
    resultsEl.appendChild(row(p));
    shown++;
  }
  if (shown === 0) {
    var empty = document.createElement('div');
    empty.className = 'empty';
    empty.textContent = q ? t('No place matches.') : t('No places on the map yet.');
    resultsEl.appendChild(empty);
  }
}

function row(p) {
  var el = document.createElement('div');
  el.className = 'row';
  var sw = document.createElement('div');
  sw.className = 'swatch ' + p.kind;
  el.appendChild(sw);
  var text = document.createElement('div');
  text.className = 'text';
  var n = document.createElement('div');
  n.className = 'rn';
  n.textContent = p.label;
  var m = document.createElement('div');
  m.className = 'rm';
  m.textContent = kind(p.kind) + ' · ' + metres(p.distance);
  text.appendChild(n);
  text.appendChild(m);
  el.appendChild(text);
  el.addEventListener('click', function () {
    closeSearch();
    selectPlace(p);
    centreOn(p.x, p.y);
  });
  return el;
}

function closeSearch() {
  searching = false;
  query = '';
  var field = $('search');
  if (field.value !== '') field.value = '';
  if (field.blur) field.blur();
  renderResults();
}

// ---- the car column --------------------------------------------------------------------------------------------

function summonLine() {
  var m = state.summon || {};
  switch (m.state) {
    case 'Coming':
      var parts = [t('Coming')];
      if (state.car) {
        var d = metreParts(state.car.distance);
        parts.push('·', String(Math.round(state.car.speed)), 'km/h', '·', d[0], d[1], t('away'));
      }
      return parts;
    case 'Going':
      var gp = [t('Going to'), m.reason || t('target')];
      if (state.car) gp.push('·', String(Math.round(state.car.speed)), 'km/h');
      return gp;
    case 'Parking':
      var pp = [t('Parking')];
      if (state.car && !state.car.inside) { var pd = metreParts(state.car.distance); pp.push('·', pd[0], pd[1], t('away')); }
      return pp;
    case 'Arrived': return [t('Your car is here.')];
    case 'Failed': return [m.reason || t('Summon stopped.')];
    default: return null;
  }
}

// The car seen from the player's camera: one stacked photo per side, the nearest one scaled to full size, the rest
// to nothing. Returns whether the set is there to show.
function renderViews(car) {
  var box = $('car-views');
  var names = car && car.views;
  var key = names ? names.join(',') : '';
  if (key !== viewsKey) {
    viewsKey = key;
    box.replaceChildren();
    viewEls = [];
    shownView = -1;
    if (names) {
      for (var i = 0; i < names.length; i++) {
        var img = document.createElement('img');
        img.className = 'pic';
        img.setAttribute('src', 's1://' + names[i]);
        img.style.transform = 'scale(0.001, 0.001)';
        box.appendChild(img);
        viewEls.push(img);
      }
    }
  }
  show(box, viewEls.length > 0);
  if (!viewEls.length) return false;
  var v = car.view >= 0 && car.view < viewEls.length ? car.view : 0;
  if (v !== shownView) {
    // Every view gets its transform, not only the old and the new one, so no second car can stay visible.
    for (var k = 0; k < viewEls.length; k++) viewEls[k].style.transform = k === v ? 'scale(1, 1)' : 'scale(0.001, 0.001)';
    shownView = v;
  }
  return true;
}

function renderCar() {
  var car = state.car;
  var line = $('car-line');
  var pic = $('car-pic');

  if (!car) {
    setText($('car-name'), 'Yesla');
    setPieces(line, [t('No Yesla nearby')]);
    setStatus('');
    show(pic, false);
    renderViews(null);
    setText($('s-top'), '-');
    setText($('s-plate'), '-');
  } else {
    setText($('car-name'), car.name);
    if (car.picture && car.picture !== shownPicture) {
      shownPicture = car.picture;
      pic.setAttribute('src', 's1://' + car.picture);
    }
    var turned = renderViews(car);
    show(pic, !!car.picture && !turned);
    setText($('s-top'), String(Math.round(car.top)));
    setText($('s-plate'), car.plate || '-');

    var driving = state.drive && state.drive.state === 'Driving';
    var summoned = summonLine();
    if (driving) { setPieces(line, [t('Assisted Driving'), '·', String(Math.round(car.speed)), 'km/h']); setStatus('live'); }
    else if (summoned) { setPieces(line, summoned); setStatus(state.summon.state === 'Failed' ? 'warn' : 'live'); }
    else {
      var parts = car.speed > 2 ? [String(Math.round(car.speed)), 'km/h'] : [t('Parked')];
      if (!car.inside) { var dm = metreParts(car.distance); parts.push('·', dm[0], dm[1], t('away')); }
      if (car.locked) parts.push('·', t('Locked'));
      if (car.sentry) parts.push('·', t('Sentry'));
      setPieces(line, parts);
      setStatus('');
    }
  }
  renderTiles();
}

function renderTiles() {
  var car = state.car;
  var mine = !!(car && car.mine);
  var coming = state.summon && (state.summon.state === 'Coming' || state.summon.state === 'Going');

  setTile('c-summon', !mine || car.inside, coming);
  $('c-summon-i').setAttribute('src', coming ? 'i-stop.png' : 'i-summon.png');

  setTile('c-honk', !mine, false);

  var locked = mine && car.locked;
  setTile('c-lock', !mine, locked);
  $('c-lock-i').setAttribute('src', locked ? 'i-lock.png' : 'i-unlock.png');

  setTile('c-sentry', !mine, mine && car.sentry);
  setLid('c-frunk', !mine, mine && car.frunk);
  setLid('c-trunk', !mine, mine && car.trunk);
}

function control(call, arg) {
  var r = s1.call(call, arg || '');
  if (r !== 'ok') { flash(r && r.indexOf('error:') === 0 ? r.substring(6) : t('The car did not answer.')); return false; }
  flash('');
  read();
  renderAll();
  return true;
}

// ---- tabs ------------------------------------------------------------------------------------------------------

function setTab(id) {
  if (tab === id) return;
  tab = id;
  if (id !== 'drive') { setFull(false); searching = false; }
  renderTabs();
}

function renderTabs() {
  for (var i = 0; i < TABS.length; i++) {
    var id = TABS[i];
    setClass($('t-' + id), id === tab ? 'tab on' : 'tab');
    show($('p-' + id), id === tab);
  }
  renderResults();
  if (tab === 'paint') renderPaint();
  if (tab === 'plate') renderPlate();
}

// ---- drive -----------------------------------------------------------------------------------------------------

function renderProfiles() {
  var current = (state.drive && state.drive.profile) || 'standard';
  for (var i = 0; i < PROFILES.length; i++) {
    var id = PROFILES[i];
    var cls = 'sg';
    if (id === current) cls += id === 'madmax' ? ' on mad' : ' on';
    setClass($('p-' + id), cls);
  }
  var parking = (state.drive && state.drive.parking) || 'auto';
  ['auto', 'reverse', 'forward'].forEach(function (mode) {
    setClass($('k-' + mode), parking === mode ? 'sg on' : 'sg');
  });
}

function renderCard() {
  var name = $('card-name'), line = $('card-line');
  var send = $('send'), clear = $('clear');

  if (selected) {
    setText(name, selected.label);
    setClass(name, 'dn');
    setPieces(line, [selected.meta || '']);
    setClass(line, 'dl');
    setSend(t('Send to car'), 'send');
    send.disabled = !(state.car && state.car.mine);
    clear.disabled = false;
    return;
  }
  // With a destination sent, the same button sends the empty car there to park, and stops it on the way. At the
  // wheel it starts and stops Assisted Driving, like the engage key.
  var going = state.summon && state.summon.state === 'Going';
  var st0 = state.drive ? state.drive.state : '';
  if (atWheel()) {
    var active = st0 === 'Driving' || st0 === 'Parking';
    setSend(active ? t('Stop') : t('Start'), active ? 'stop' : 'go');
    send.disabled = !active && !(state.dest && state.car.mine);
  } else {
    setSend(going ? t('Stop') : (state.dest ? t('Go to target') : t('Send to car')), going ? 'stop' : (state.dest ? 'go' : 'send'));
    send.disabled = going ? false : !(state.dest && state.car && state.car.mine && !state.car.inside);
  }
  if (state.dest) {
    setText(name, state.dest.label);
    setClass(name, 'dn');
    setPieces(line, driveLine());
    var st = state.drive ? state.drive.state : '';
    setClass(line, st === 'Driving' || st === 'Parking' || st === 'Arrived' ? 'dl live' : (st === 'Aborted' ? 'dl warn' : 'dl'));
    clear.disabled = false;
    return;
  }
  setText(name, t('Tap the map or search a place'));
  setClass(name, 'dn quiet');
  setPieces(line, ['']);
  clear.disabled = true;
}

function selectPlace(p) {
  selected = { type: 'place', id: p.id, label: p.label, x: p.x, y: p.y, meta: kind(p.kind) + ' · ' + metres(p.distance) };
  flash('');
  renderMarks();
  renderCard();
}

function selectPoint(x, y) {
  selected = { type: 'point', id: '', label: t('Dropped pin'), x: x, y: y, meta: '' };
  flash('');
  renderMarks();
  renderCard();
}

function send() {
  if (!selected) {
    if (atWheel()) { control('yesla.engage'); return; }
    var going = state.summon && state.summon.state === 'Going';
    if (!going && !state.dest) return;
    if (control(going ? 'yesla.summon' : 'yesla.goto') && !going) fitTo(state.car, state.dest);
    return;
  }
  var r = selected.type === 'place'
    ? s1.call('yesla.send.place', selected.id)
    : s1.call('yesla.send.point', selected.x.toFixed(5) + ',' + selected.y.toFixed(5));
  if (r !== 'ok') {
    flash(r && r.indexOf('error:') === 0 ? r.substring(6) : t('The car did not take the destination.'));
    return;
  }
  selected = null;
  read();
  renderAll();
}

function clear() {
  if (selected) { selected = null; renderMarks(); renderCard(); return; }
  if (s1.call('yesla.clear', '') !== 'ok') { flash(t('Could not clear the destination.')); return; }
  read();
  renderAll();
}

// ---- paint -----------------------------------------------------------------------------------------------------

function renderPaint() {
  if (palette.length === 0) readPalette();
  var box = $('swatches');
  var current = state.car ? state.car.paint : '';
  var mine = !!(state.car && state.car.mine);
  var currentName = '-';

  if (box.children.length !== palette.length) {
    box.replaceChildren();
    for (var i = 0; i < palette.length; i++) box.appendChild(swatch(palette[i]));
  }
  for (var j = 0; j < palette.length; j++) {
    var el = box.children[j];
    setClass(el, palette[j].id === current ? 'sw on' : 'sw');
    el.disabled = !mine;
    if (palette[j].id === current) currentName = palette[j].name;
  }
  setText($('paint-name'), state.car ? currentName : t('No Yesla nearby'));
}

function swatch(c) {
  var el = document.createElement('button');
  el.className = 'sw';
  var disc = document.createElement('div');
  disc.className = 'disc';
  disc.setAttribute('style', 'background:' + c.hex);
  el.appendChild(disc);
  el.addEventListener('click', function () {
    if (control('yesla.paint', c.id) && state.car) { state.car.paint = c.id; renderPaint(); }
  });
  return el;
}

// ---- plate -----------------------------------------------------------------------------------------------------

function renderPlate() {
  var car = state.car;
  var mine = !!(car && car.mine);
  var current = car ? (car.plate || '') : '';
  var draft = plateDraft !== null ? cleanPlate(plateDraft) : '';
  setText($('plate-preview'), draft || current || '-');
  $('plate-apply').disabled = !mine || plateDraft === null || draft === '' || draft === current;
  $('plate-reset').disabled = !mine || !car.plateOwn;
  $('plate-in').disabled = !mine;
  var hint = t('Up to 8 letters and digits.');
  if (car && car.plateDefault) hint += ' ' + t('Reset gives back {0}.', car.plateDefault);
  setText($('plate-hint'), hint);
}

function applyPlate() {
  var draft = cleanPlate(plateDraft || '');
  if (!draft) return;
  if (control('yesla.plate', draft)) {
    plateDraft = null;
    var field = $('plate-in');
    field.value = '';
    if (state.car) state.car.plate = draft;
    renderPlate();
  }
}

function resetPlate() {
  if (control('yesla.plate', '')) {
    plateDraft = null;
    $('plate-in').value = '';
    renderPlate();
  }
}

// ---- wiring ----------------------------------------------------------------------------------------------------

// The pictures the map app lays over its background, a map expansion's sheets at their own resolution, so the map
// is as sharp as in the map app. Rebuilt only when the mod publishes them again.
function renderSheets() {
  var list = state.sheets || [];
  var key = state.image + '|' + list.map(function (s) { return s.src + '@' + s.x + ',' + s.y + ',' + s.w + ',' + s.rot; }).join(';');
  if (key === sheetsKey) return;
  sheetsKey = key;
  var box = $('sheets');
  box.replaceChildren();
  for (var i = 0; i < list.length; i++) {
    var s = list[i];
    var w = s.w * WORLD, h = s.h * WORLD;
    var img = document.createElement('img');
    img.className = 'sheet';
    img.setAttribute('src', 's1://' + s.src);
    img.setAttribute('style', 'left: ' + (s.x * WORLD - w / 2).toFixed(1) + 'px; top: ' + (s.y * WORLD - h / 2).toFixed(1) + 'px; width: ' +
      w.toFixed(1) + 'px; height: ' + h.toFixed(1) + 'px; transform: rotate(' + Math.round(s.rot) + 'deg);');
    box.appendChild(img);
  }
  s1.log('map sheets shown: ' + list.length);
}

function renderAll() {
  renderSheets();
  renderRoute();
  renderMarks();
  renderCar();
  renderProfiles();
  renderCard();
  if (tab === 'paint') renderPaint();
  if (tab === 'plate') renderPlate();
}

TABS.forEach(function (id) { $('t-' + id).addEventListener('click', function () { setTab(id); }); });

$('send').addEventListener('click', send);
$('clear').addEventListener('click', clear);
$('c-summon').addEventListener('click', function () {
  var coming = state.summon && (state.summon.state === 'Coming' || state.summon.state === 'Going');
  if (control('yesla.summon') && !coming) fitTo(state.car, state.player);
});
$('c-honk').addEventListener('click', function () { control('yesla.honk'); });
$('c-lock').addEventListener('click', function () { control('yesla.lock'); });
$('c-sentry').addEventListener('click', function () { control('yesla.sentry'); });
$('c-frunk').addEventListener('click', function () { control('yesla.lid', 'frunk'); });
$('c-trunk').addEventListener('click', function () { control('yesla.lid', 'trunk'); });
PROFILES.forEach(function (id) {
  $('p-' + id).addEventListener('click', function () { control('yesla.profile', id); });
});
['auto', 'reverse', 'forward'].forEach(function (mode) {
  $('k-' + mode).addEventListener('click', function () { control('yesla.parking', mode); });
});

$('search').addEventListener('input', function (e) {
  query = (e.value !== undefined ? e.value : $('search').value) || '';
  renderResults();
});
$('search').addEventListener('focus', function () { searching = true; renderResults(); });
$('search').addEventListener('blur', function () {
  later(function () { searching = false; renderResults(); }, BLUR_GRACE);
});
$('search').addEventListener('keydown', function (e) {
  if (e.key !== 'Enter') return;
  var q = query.toLowerCase();
  for (var i = 0; i < places.length; i++) {
    if (q && places[i].label.toLowerCase().indexOf(q) >= 0) {
      var p = places[i];
      closeSearch();
      selectPlace(p);
      centreOn(p.x, p.y);
      return;
    }
  }
});

$('locate').addEventListener('click', function () {
  var t = state.car || state.player;
  if (t) centreOn(t.x, t.y);
});
$('full').addEventListener('click', function () { setFull(!full); });

$('plate-in').addEventListener('input', function (e) {
  plateDraft = (e.value !== undefined ? e.value : $('plate-in').value) || '';
  renderPlate();
});
$('plate-in').addEventListener('keydown', function (e) { if (e.key === 'Enter') applyPlate(); });
$('plate-apply').addEventListener('click', applyPlate);
$('plate-reset').addEventListener('click', resetPlate);

// The card, the search and the map buttons sit inside the map frame, so their clicks bubble up to it. Those are
// not taps on the map: without this check Clear and Send dropped a new pin under the card right after.
var OVERLAYS = ['card', 'find', 'mapbtns', 'tag'];
function fromOverlay(e) {
  for (var n = e.target; n && n !== viewportEl; n = n.parentNode) {
    if (OVERLAYS.indexOf(n.id) >= 0 || OVERLAYS.indexOf(n.className) >= 0) return true;
  }
  return false;
}

viewportEl.addEventListener('click', function (e) {
  if (fromOverlay(e)) return;
  if (searching || query) { closeSearch(); return; }
  var p = inView(e);
  if (!p) { console.warn('[map] click without a position - no pin set'); return; }
  var hit = placeAt(p.x, p.y);
  if (hit) { selectPlace(hit); return; }
  selectPoint((p.x - tx) / (WORLD * zoom), (p.y - ty) / (WORLD * zoom));
});

viewportEl.addEventListener('drag', function (e) {
  if (!e.deltaX && !e.deltaY) return;
  tx += e.deltaX;
  ty += e.deltaY;
  apply();
});

viewportEl.addEventListener('wheel', function (e) {
  var v = view();
  var p = inView(e);
  var px = p ? p.x : v.w / 2;
  var py = p ? p.y : v.h / 2;
  zoomAt(zoom + (e.wheelDelta > 0 ? -WHEEL_STEP : WHEEL_STEP) * scale(), px, py);
});

// Back steps out one level at a time: the result list, full screen, an unsent selection, then the app.
document.addEventListener('back', function (e) {
  if (searching || query) { e.preventDefault(); closeSearch(); return; }
  if (full) { e.preventDefault(); setFull(false); return; }
  if (selected) { e.preventDefault(); selected = null; renderMarks(); renderCard(); }
});

s1.on('yesla.changed', function () {
  read();
  renderAll();
});

s1.on('yesla.places', function () {
  readPlaces();
  renderSpots();
  renderResults();
});

read();
readPlaces();
readPalette();
renderSpots();
renderTabs();
renderAll();
var start = state.car || state.player;
if (start) { zoom = ZOOM_START * scale(); centreOn(start.x, start.y); } else apply();

// The page lives on while the phone is away. Opened again after the car has moved, the map goes to the car; with the
// car where it was, the view stays as the player left it.
var MOVED = 0.005;
s1.on('yesla.opened', function () {
  read();
  var now = state.car || state.player;
  if (now && (!start || Math.abs(now.x - start.x) > MOVED || Math.abs(now.y - start.y) > MOVED)) {
    start = now;
    centreOn(now.x, now.y);
  }
});

window.addEventListener('languagechange', function () { renderTabs(); renderAll(); });
