import { boot, ready, fail, model, part, generate } from './lab.js';
import * as view from './view.js';

const $ = selector => document.querySelector(selector);
const $$ = selector => [...document.querySelectorAll(selector)];
const MODELS = [
  ['food_beverage_bottledWater_f01', '물병', 'drinks', 'cup'],
  ['food_beverage_can_n01', '음료 캔', 'drinks', 'cup'],
  ['food_beverage_coffeeCup_f01', '테이크아웃 컵', 'drinks', 'cup'],
  ['dishware_cup_paper_a01', '종이컵', 'drinks', 'cup'],
  ['dishware_glass_8oz_a01', '유리잔', 'drinks', 'cup'],
  ['food_beverage_bottledDrink_c01', '병 음료', 'drinks', 'cup'],
  ['dishware_plastic_cup_a01', '플라스틱 컵', 'drinks', 'cup'],
  ['handTool_wrench_1_2in_b01', '1/2인치 렌치', 'tools', 'rack'],
  ['handTool_hammer_rubberMallet_a01', '고무망치', 'tools', 'rack'],
  ['handTool_screwdriver_phillips_ph1_a01', 'PH1 드라이버', 'tools', 'rack'],
  ['handTool_ratchet_b01', '래칫 렌치', 'tools', 'rack'],
  ['handTool_wrench_3_8in_b01', '3/8인치 렌치', 'tools', 'rack'],
  ['handTool_screwdriver_slotted_55mm_a01', '5.5mm 일자 드라이버', 'tools', 'rack'],
  ['handTool_screwdriver_torx_t30_a01', 'T30 별 드라이버', 'tools', 'rack'],
  ['handTool_socket_1_2in_a01', '1/2인치 소켓', 'tools'],
  ['utensils_scissors_c01', '가위', 'life'],
  ['stationery_pen_metal_a01', '금속 펜', 'life'],
  ['power_battery_9v_a01', '9V 건전지', 'life'],
  ['kitchenware_spoon_b01', '숟가락', 'life'],
  ['kitchenware_fork_d01', '포크', 'life']
].map(([id, name, category, holder], order) => ({ id, name, category, holder, order }));
const catalog = new Map(MODELS.map(m => [m.id, m]));
const available = kind => MODELS.filter(m => kind === 'tray' || m.holder === kind);
const MAX_ITEMS = 10;
// Degrees the round cutters may be turned when Sculta's strict solver meets a grazing seam.
const TWISTS = [2.05, 1.68, .94, 2.79, .41];

// [key, label, min, max, step, unit, products]
const FIELDS = [
  ['wall', '벽 두께', .4, 8, .1, 'mm', 'cup rack tray'],
  ['gap', '물건과의 간극', 0, 5, .05, 'mm', 'cup rack tray'],
  ['screw', '나사 지름', 2, 8, .5, 'mm', 'cup rack'],
  ['cupDepth', '컵 깊이', 15, 150, 1, 'mm', 'cup'],
  ['pocket', '물건이 잠기는 깊이', 20, 100, 1, '%', 'tray'],
  ['drawerW', '서랍 안쪽 폭', 60, 600, 1, 'mm', 'tray'],
  ['drawerD', '서랍 안쪽 깊이', 60, 600, 1, 'mm', 'tray'],
  ['drawerH', '서랍 안쪽 높이', 10, 200, 1, 'mm', 'tray']
];
const DEFAULTS = { wall: 3, gap: .6, screw: 4, cupDepth: 62, pocket: 55, drawerW: 320, drawerD: 260, drawerH: 80, infill: 20 };
const LOADS = {
  cup: ['food_beverage_bottledWater_f01', 'food_beverage_can_n01'],
  rack: ['handTool_wrench_1_2in_b01', 'handTool_hammer_rubberMallet_a01', 'handTool_screwdriver_phillips_ph1_a01'],
  tray: ['food_beverage_bottledWater_f01', 'food_beverage_can_n01', 'handTool_wrench_1_2in_b01', 'handTool_screwdriver_phillips_ph1_a01']
};
const SAMPLE = [
  'handTool_wrench_1_2in_b01', 'handTool_screwdriver_phillips_ph1_a01', 'handTool_wrench_3_8in_b01',
  'handTool_socket_1_2in_a01', 'handTool_socket_1_2in_a01', 'stationery_pen_metal_a01',
  'power_battery_9v_a01', 'power_battery_9v_a01', 'kitchenware_spoon_b01', 'kitchenware_fork_d01'
];

const measured = {}, thumbs = {};
let maker, nextId = 1;
let values, product = 'cup', layouts, viewMode = 'solid', scrubs, selected = null;
let design = null, built = null, revision = 0, timer = 0, buildError = '';

const layout = () => layouts[product];
const nameOf = id => catalog.get(id).name;
const newItem = model => ({ id: nextId++, model, x: 0, y: 0, turn: false });
let category = 'all';

// Only load the models for this product. The other products reuse the same geometry and measurements.
async function loadModels(kind) {
  const missing = available(kind).filter(m => !measured[m.id]);
  return Promise.all(missing.map(async m => ({ ...m, scene: await model(m.id) })));
}

function register(models) {
  if (!models.length) return;
  for (const { id, name, scene } of models) {
    const { positions, triangles } = view.addTemplate(id, scene);
    measured[id] = maker.Measure(id, name, positions, triangles);
  }
  Object.assign(thumbs, view.thumbnails(models.map(m => m.id)));
}

async function switchProduct(next) {
  clearTimeout(timer);
  revision++;
  document.body.dataset.build = 'pending';
  $('.workshop').inert = true;
  $('#status').textContent = '물건 모형을 불러오는 중…';
  try {
    register(await loadModels(next));
    product = next;
    category = 'all';
    selected = null;
    showControls();
    $('#status').textContent = '실행 준비 완료';
  } catch (error) {
    $('#status').textContent = `모형을 불러오지 못했습니다. 다시 선택해 주세요. ${error.message}`;
  } finally {
    $('.workshop').inert = false;
    update({ frame: true, wait: 0 });
  }
}

function reset() {
  values = { ...DEFAULTS };
  layouts = Object.fromEntries(Object.entries(LOADS).map(([key, ids]) => [key, { auto: true, items: ids.map(newItem) }]));
  category = 'all';
  scrubs = { solid: 0, xray: 0, section: 74, bed: 100 };
  selected = null;
}

// ── 설계 ──────────────────────────────────────────────────

const bedSize = () => $('#bed').value.split(',').map(Number);
const drawerSize = () => [values.drawerW, values.drawerD, values.drawerH];

const compute = twist => JSON.parse(maker.Design(JSON.stringify({
  product, ...layout(), twist, bed: bedSize(), drawer: drawerSize(),
  gap: values.gap, wall: values.wall, screw: values.screw, cupDepth: values.cupDepth, pocket: values.pocket
})));

async function solve() {
  for (const [i, twist] of TWISTS.entries()) {
    if (i) design = compute(twist);
    try {
      return await part(design.code);
    } catch (error) {
      if (product !== 'cup' || i === TWISTS.length - 1) throw error;
    }
  }
}

/** Runs the C# design at once and queues the Sculta solid, so dragging stays responsive. */
function update({ frame = false, wait = 90 } = {}) {
  const { items } = layout();
  design = compute(TWISTS[0]);
  for (const p of design.items) {
    const item = items.find(i => i.id === p.id);
    Object.assign(item, { x: p.x, y: p.y, turn: p.turn });
  }
  built = null;
  buildError = '';
  document.body.dataset.build = 'pending';
  revision++;
  show();
  clearTimeout(timer);
  timer = setTimeout(() => build(revision, frame), wait);
}

async function build(mine, frame) {
  if (!design.code) {
    view.clearPart();
    document.body.dataset.build = 'invalid';
    show();
    return;
  }
  try {
    const { scene, parts } = await solve();
    if (mine !== revision) return;
    const triangles = view.showPart(scene);
    built = { ...parts.body, fit: JSON.parse(maker.Fit(triangles)) };
    view.setScene({ product, bed: bedSize(), drawer: product === 'tray' ? drawerSize() : null });
    document.body.dataset.build = 'done';
  } catch (error) {
    if (mine !== revision) return;
    view.clearPart();
    buildError = `Sculta가 형상을 만들지 못했습니다: ${error.message.split('\n')[0]}`;
    document.body.dataset.build = 'invalid';
  }
  show();
  if (frame) view.frame();
}

function findings() {
  const list = design.checks.map(c => ({ ...c }));
  if (buildError) list.push({ level: 'error', id: 'solid', text: buildError, items: [] });
  if (!built) return list;
  const drift = (built.volume / design.volume - 1) * 100;
  if (!built.watertight || built.components !== 1)
    list.push({ level: 'error', id: 'solid', text: '형상이 닫혀 있지 않거나 여러 조각으로 떨어졌습니다. 물건 사이를 좁히거나 벽을 두껍게 하세요.', items: [] });
  else list.push({ level: 'ok', id: 'solid', text: `한 덩어리로 닫힌 형상 · C# 예상 부피와 ${Math.abs(drift).toFixed(2)}% 차이`, items: [] });
  const { fit } = built;
  for (const f of fit.items) {
    if (!f.resting && !f.moving) continue;
    const name = nameOf(layout().items.find(i => i.id === f.id).model);
    list.push({ level: 'error', id: 'fit', text: `${name}의 표면점 ${Math.max(f.resting, f.moving)}개가 ${f.resting ? '놓인 자리에서' : '넣고 빼는 길에서'} 플라스틱과 부딪힙니다.`, items: [f.id] });
  }
  if (!list.some(c => c.id === 'fit'))
    list.push({ level: 'ok', id: 'fit', text: `표면점 ${fit.points.toLocaleString()}개를 ${fit.poses}개 위치에서 확인, 부딪힘 없음`, items: [] });
  if (!list.some(c => c.id === 'bed'))
    list.push({ level: 'ok', id: 'bed', text: `출력판 안에 들어감 · 놓인 크기 ${design.printSize.map(v => v.toFixed(0)).join(' × ')} mm`, items: [] });
  const rank = { error: 0, warn: 1, ok: 2 };
  return list.sort((a, b) => rank[a.level] - rank[b.level]);
}

// ── 화면 ──────────────────────────────────────────────────

function show() {
  const list = findings(), errors = list.filter(c => c.level === 'error'), warnings = list.filter(c => c.level === 'warn');
  view.showItems(design.items, new Set(errors.flatMap(c => c.items)), selected);
  // Keep every affected object highlighted but group repeated messages from identical objects.
  const messages = new Map();
  for (const c of list) {
    const report = messages.get(c.text);
    if (report) report.count++;
    else messages.set(c.text, { ...c, count: 1 });
  }
  $('#checks').replaceChildren(...Array.from(messages.values(), c => {
    const li = document.createElement('li');
    Object.assign(li.dataset, { level: c.level, check: c.id });
    const textContent = c.count === 1 ? c.text : `${c.text} (${c.count}건)`;
    li.append(Object.assign(document.createElement('span'), { textContent }));
    return li;
  }));
  const worst = errors[0] ?? warnings[0];
  $('#verdict').textContent = worst?.text ?? (built ? '출력할 수 있습니다' : '');
  $('#verdict').dataset.level = worst?.level ?? 'ok';

  $('#size').textContent = design.code ? `${design.size.map(v => v.toFixed(1)).join(' × ')} mm` : '–';
  $('#spacing').textContent = design.minSpacing < 0 ? '한 자리' : `${design.minSpacing.toFixed(1)} mm`;
  if (built) {
    const [grams, metres] = maker.Filament(built.volume, built.surface_area, Number($('#material').value), values.infill);
    $('#volume').textContent = `${(built.volume / 1000).toFixed(1)} cm³`;
    $('#filament').textContent = `${grams.toFixed(0)} g · ${metres.toFixed(1)} m`;
  } else $('#volume').textContent = $('#filament').textContent = '–';

  const exportable = built && !errors.length;
  $$('[data-export]').forEach(b => { b.disabled = !exportable; });
  const item = layout().items.find(i => i.id === selected);
  $('#move').hidden = !item;
  if (item) $('#move-name').textContent = `${nameOf(item.model)} 옮기기 · ${product === 'tray' ? `${item.x.toFixed(0)}, ${item.y.toFixed(0)}` : item.x.toFixed(0)} mm`;
  $$('[data-tray]').forEach(b => { b.hidden = product !== 'tray'; });
  $('#arrange').disabled = layout().auto;
  $('#arrange').textContent = layout().auto ? '자동으로 배치됨' : '자동 배치로 되돌리기';
}

function showCounts() {
  const total = layout().items.length;
  $('#item-count').textContent = `${total} / ${MAX_ITEMS}개`;
  $('#clear-items').disabled = total === 0;
  $('#empty-selection').hidden = category !== 'selected' || total !== 0;
  for (const li of $$('#objects li')) {
    const count = layout().items.filter(i => i.model === li.dataset.model).length;
    li.hidden = category === 'selected' ? !count : category !== 'all' && category !== li.dataset.category;
    li.classList.toggle('packed', count > 0);
    li.querySelector('output').textContent = count;
    li.querySelector('[data-step="-1"]').disabled = !count;
    li.querySelector('[data-step="1"]').disabled = total >= MAX_ITEMS;
  }
}

function filterObjects(next) {
  category = next;
  $$('#categories button').forEach(b => b.setAttribute('aria-pressed', b.dataset.category === category));
  showCounts();
  $('#objects').scrollTop = 0;
}

function showControls() {
  $$('[data-product]').forEach(b => b.setAttribute('aria-pressed', b.dataset.product === product));
  $$('#fields .field').forEach(f => { f.hidden = !f.dataset.products.includes(product); });
  $$('.field').forEach(f => f.sync());
  const choices = available(product);
  $('#model-count').textContent = `${choices.length}종`;
  $('#objects').replaceChildren(...choices.map(({ id, name, category }) => {
    const li = document.createElement('li');
    li.dataset.model = id;
    li.dataset.category = category;
    li.innerHTML = `<img src="${thumbs[id]}" alt=""><div><strong>${name}</strong><span class="size">${measured[id].map(v => v.toFixed(1)).join('×')}&nbsp;mm</span></div>
      <div class="stepper"><button data-step="-1" aria-label="${name} 빼기">−</button><output>0</output><button data-step="1" aria-label="${name} 더하기">+</button></div>`;
    return li;
  }));
  filterObjects(category);
}

function field([key, label, min, max, step, unit, products = '']) {
  const row = document.createElement('div');
  row.className = 'field';
  row.dataset.products = products;
  row.innerHTML = `<label for="${key}">${label}</label><input type="range" id="${key}-range" min="${min}" max="${max}" step="${step}" aria-label="${label} 조절">
    <span class="number"><input type="number" id="${key}" min="${min}" max="${max}" step="${step}" inputmode="decimal">${unit}</span>`;
  const [range, number] = row.querySelectorAll('input');
  row.sync = () => { range.value = number.value = values[key]; number.removeAttribute('aria-invalid'); };
  const change = (value, other) => {
    // An empty box is an invalid size; C# reports it like any other.
    values[key] = Number.isFinite(value) ? value : -1;
    if (other) other.value = value;
    number.setAttribute('aria-invalid', !(value >= min && value <= max));
    if (key === 'infill') show();
    else update();
  };
  range.addEventListener('input', () => change(range.valueAsNumber, number));
  number.addEventListener('input', () => change(number.valueAsNumber, Number.isFinite(number.valueAsNumber) ? range : null));
  return row;
}

function setView(next) {
  viewMode = next;
  $$('[data-view]').forEach(b => b.setAttribute('aria-pressed', b.dataset.view === next));
  $('#scrub-name').textContent = { solid: '분해', xray: '분해', section: '자르는 위치', bed: '출력 높이' }[next];
  $('#scrub').value = scrubs[next];
  scrub();
}

function scrub() {
  scrubs[viewMode] = Number($('#scrub').value);
  view.setView(viewMode, scrubs[viewMode]);
  $('#scrub-value').textContent = viewMode === 'solid' || viewMode === 'xray' ? `${scrubs[viewMode]}%` : `${view.cutAt().toFixed(1)} mm`;
}

// ── 조작 ──────────────────────────────────────────────────

function select(id) {
  selected = id;
  show();
}

function moveSelected(dx, dy) {
  const item = layout().items.find(i => i.id === selected);
  if (!item) return;
  layout().auto = false;
  item.x += dx;
  if (product === 'tray') item.y += dy;
  update({ wait: 220 });
}

function turnSelected() {
  const item = layout().items.find(i => i.id === selected);
  if (!item || product !== 'tray') return;
  layout().auto = false;
  item.turn = !item.turn;
  update();
}

function exportFile(format) {
  const report = $('#file-report');
  try {
    const { bytes } = generate(design.printCode, format);
    const read = JSON.parse(maker.ReadFile(format, bytes));
    // Never hand over a file that does not read back as the part on screen.
    if (read.size.some((v, i) => Math.abs(v - design.printSize[i]) > .05)) throw new Error('파일 크기가 설계와 다릅니다.');
    if (read.openEdges || Math.abs(read.volume / built.volume - 1) > .005) throw new Error('파일의 면이 닫혀 있지 않습니다.');
    if (format === '3mf' && read.unit !== 'millimeter') throw new Error('3MF 단위가 mm가 아닙니다.');
    const link = document.createElement('a');
    const url = URL.createObjectURL(new Blob([bytes], { type: format === 'stl' ? 'model/stl' : 'model/3mf' }));
    link.href = url;
    link.download = `${{ cup: 'cup-holder', rack: 'tool-rack', tray: 'drawer-tray' }[product]}-${design.printSize.map(Math.round).join('x')}mm.${format}`;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 60000);
    report.dataset.level = 'ok';
    report.textContent = `${read.format} 확인 완료 · ${read.size.map(v => v.toFixed(1)).join(' × ')} mm · 삼각형 ${read.triangles.toLocaleString()}개 · 열린 모서리 0${format === 'stl' ? ' · 슬라이서에서 mm로 여세요' : ''}`;
  } catch (error) {
    report.dataset.level = 'error';
    report.textContent = `${format.toUpperCase()}를 만들지 못했습니다. ${error.message}`;
  }
}

function wire() {
  $('#products').addEventListener('click', e => {
    const next = e.target.dataset.product;
    if (!next || next === product) return;
    switchProduct(next);
  });
  $('#categories').addEventListener('click', e => {
    if (e.target.dataset.category) filterObjects(e.target.dataset.category);
  });
  $('#clear-items').addEventListener('click', () => {
    layouts[product] = { auto: true, items: [] };
    selected = null;
    if (category === 'selected') filterObjects('all');
    else showCounts();
    update({ wait: 0 });
  });
  $('#sample-tray').addEventListener('click', () => {
    layouts.tray = { auto: true, items: SAMPLE.map(newItem) };
    selected = null;
    filterObjects('selected');
    update({ frame: true, wait: 0 });
  });
  $('#views').addEventListener('click', e => {
    const next = e.target.dataset.view;
    if (!next) return;
    const refit = (next === 'bed') !== (viewMode === 'bed');
    setView(next);
    if (refit) view.frame();
  });
  $('#scrub').addEventListener('input', () => {
    scrub();
    // Pull back as the pieces move apart, keeping the angle the user chose.
    if (viewMode === 'solid' || viewMode === 'xray') view.frame(true);
  });
  $('#recenter').addEventListener('click', () => view.frame());
  $('#objects').addEventListener('click', e => {
    const step = Number(e.target.dataset.step), id = e.target.closest('li')?.dataset.model;
    if (!step) return;
    const { items } = layout();
    if (step > 0) items.push(newItem(id));
    else items.splice(items.findLastIndex(i => i.model === id), 1);
    items.sort((a, b) => catalog.get(a.model).order - catalog.get(b.model).order);
    showCounts();
    layout().auto = true;
    selected = null;
    update({ frame: true });
  });
  $('#move').addEventListener('click', e => {
    if (e.target.dataset.move) moveSelected(...e.target.dataset.move.split(',').map(Number));
  });
  $('#turn').addEventListener('click', turnSelected);
  $('#arrange').addEventListener('click', () => { layout().auto = true; update({ frame: true }); });
  $('#reset').addEventListener('click', () => {
    reset();
    $('#bed').value = '256,256,256';
    $('#material').value = '1.24';
    showControls();
    setView('solid');
    update({ frame: true });
  });
  $('#bed').addEventListener('change', () => update({ frame: viewMode === 'bed' }));
  $('#material').addEventListener('change', show);
  $('#colors').addEventListener('click', e => {
    if (!e.target.dataset.color) return;
    $$('[data-color]').forEach(b => b.setAttribute('aria-pressed', b === e.target));
    view.setColor(e.target.dataset.color);
  });
  $$('[data-color]').forEach(b => b.style.setProperty('--swatch', b.dataset.color));
  $$('[data-export]').forEach(b => b.addEventListener('click', () => exportFile(b.dataset.export)));
  $('#scene').addEventListener('keydown', e => {
    const by = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, 1], ArrowDown: [0, -1] }[e.key];
    if (selected === null) return;
    if (by) moveSelected(...by.map(v => v * (e.shiftKey ? 5 : 1)));
    else if (e.key.toLowerCase() === 'r') turnSelected();
    else if (e.key === 'Escape') select(null);
    else return;
    e.preventDefault();
  });
  let origin = null;
  view.onDrag({
    start(id) {
      select(id);
      const item = layout().items.find(i => i.id === id);
      origin = item && { item, x: item.x, y: item.y };
    },
    move(dx, dy) {
      if (Math.hypot(dx, dy) < 1 && layout().auto) return;
      layout().auto = false;
      origin.item.x = origin.x + dx;
      if (product === 'tray') origin.item.y = origin.y + dy;
      update({ wait: 220 });
    },
    end() { origin = null; }
  });
}

try {
  const [{ exports }, models] = await Promise.all([boot(), loadModels(product)]);
  maker = exports.Maker;
  register(models);
  $('#fields').replaceChildren(...FIELDS.map(field));
  reset();
  $('#infill-field').replaceChildren(field(['infill', '내부 채움', 5, 100, 5, '%']));
  wire();
  showControls();
  view.setColor('#f0a24e');
  setView('solid');
  update({ wait: 1e6 });
  clearTimeout(timer);
  await build(revision, true);
  if (!built) throw new Error(buildError || '첫 설계를 만들지 못했습니다.');
  // For the browser tests: where an object is on screen, and the current design.
  window.maker = { screenOf: view.screenOf, state: () => ({ design, built, items: layout().items }) };
  $('.workshop').inert = false;
  ready();
} catch (error) {
  fail(error);
}
