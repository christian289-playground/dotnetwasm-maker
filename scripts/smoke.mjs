import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { inflateRawSync } from 'node:zlib';
import { verify } from './browser.mjs';
import { compareRenderers } from './renderers.mjs';

const near = (actual, expected, tolerance, what) =>
  assert.ok(Math.abs(actual - expected) <= tolerance, `${what}: ${actual} ≠ ${expected} (±${tolerance})`);

/** Independent of the app's own reader: size of a binary STL. */
function stlSize(file) {
  const count = file.readUInt32LE(80), min = [1e9, 1e9, 1e9], max = [-1e9, -1e9, -1e9];
  assert.equal(file.length, 84 + count * 50);
  for (let t = 0; t < count; t++)
    for (let v = 0; v < 9; v++) {
      const value = file.readFloatLE(84 + t * 50 + 12 + v * 4);
      min[v % 3] = Math.min(min[v % 3], value);
      max[v % 3] = Math.max(max[v % 3], value);
    }
  return max.map((v, i) => v - min[i]);
}

/** Reads the model XML through the zip's central directory. */
function model3mf(file) {
  let at = file.readUInt32LE(file.lastIndexOf(Buffer.from('PK\x05\x06', 'latin1')) + 16);
  while (file.readUInt32LE(at) === 0x02014b50) {
    const name = file.toString('utf8', at + 46, at + 46 + file.readUInt16LE(at + 28));
    if (name.endsWith('.model')) {
      const local = file.readUInt32LE(at + 42), start = local + 30 + file.readUInt16LE(local + 26) + file.readUInt16LE(local + 28);
      const data = file.subarray(start, start + file.readUInt32LE(at + 20));
      return (file.readUInt16LE(at + 10) ? inflateRawSync(data) : data).toString('utf8');
    }
    at += 46 + file.readUInt16LE(at + 28) + file.readUInt16LE(at + 30) + file.readUInt16LE(at + 32);
  }
  assert.fail('3MF 모형 없음');
}

await verify(async (page, checkPage) => {
  const settled = async (expected = 'done') => {
    await page.waitForFunction(() => document.body.dataset.build !== 'pending');
    assert.equal(await page.getAttribute('body', 'data-build'), expected, await page.textContent('#checks'));
  };
  const state = () => page.evaluate(() => window.maker.state());
  const type = async (id, value) => { await page.fill('#' + id, String(value)); await page.dispatchEvent('#' + id, 'input'); };
  const errors = () => page.locator('#checks [data-level=error]').evaluateAll(rows => rows.map(r => r.dataset.check));
  const exportable = async expected => {
    for (const format of ['stl', '3mf']) assert.equal(await page.isEnabled(`[data-export="${format}"]`), expected);
  };

  /** A valid design: one closed solid, as predicted by C#, that the objects slide in and out of. */
  async function sound() {
    await settled();
    const { design, built } = await state();
    assert.deepEqual(await errors(), []);
    assert.ok(built.watertight && built.components === 1);
    near(built.volume / design.volume, 1, .005, 'C# 부피와 Sculta 부피');
    built.size.forEach((v, i) => near(v, design.size[i], .02, '외형'));
    assert.ok(built.fit.points > 500 && built.fit.items.every(f => !f.resting && !f.moving));
    await exportable(true);
    return design;
  }

  async function download() {
    const { design } = await state();
    for (const format of ['stl', '3mf']) {
      const [file] = await Promise.all([page.waitForEvent('download'), page.click(`[data-export="${format}"]`)]);
      assert.ok(file.suggestedFilename().endsWith('.' + format));
      const bytes = readFileSync(await file.path());
      let size;
      if (format === 'stl') size = stlSize(bytes);
      else {
        const xml = model3mf(bytes);
        assert.match(xml, /<model[^>]+unit="millimeter"/);
        const points = [...xml.matchAll(/<vertex x="([^"]+)" y="([^"]+)" z="([^"]+)"/g)].map(m => m.slice(1).map(Number));
        size = [0, 1, 2].map(i => points.reduce((m, p) => Math.max(m, p[i]), -1e9) - points.reduce((m, p) => Math.min(m, p[i]), 1e9));
      }
      size.forEach((v, i) => near(v, design.printSize[i], .02, `${format} 실제 크기(mm)`));
      assert.match(await page.textContent('#file-report'), /확인 완료 .* 열린 모서리 0/);
    }
  }

  // 컵 홀더: 실제 캔 지름에서 나온 구멍, 치수 변경, 잘못된 값
  const cup = await sound();
  await compareRenderers(page, '.viewport');
  assert.equal(cup.items.length, 2);
  await download();
  const footprint = cup.items[1].footprint, xs = footprint.filter((_, i) => i % 2 === 0);
  near(Math.max(...xs) - Math.min(...xs), 67.2 + 1.2, .4, '캔 구멍 지름');
  await type('gap', 1.6);
  near((await sound()).size[0], cup.size[0] + 4, .05, '간극 1 mm 증가에 따른 폭');
  await type('gap', '');
  await settled('invalid');
  assert.deepEqual(await errors(), ['range']);
  await exportable(false);
  await type('gap', .05);
  await settled();
  assert.deepEqual(await errors(), ['gap']);
  await type('gap', .6);
  await type('screw', 8);
  await settled();
  assert.deepEqual(await errors(), ['screw']);
  await page.click('#reset');
  await sound();

  // 끌어서 겹치기 → 충돌과 실형상 침범을 모두 잡고 내보내기를 막는다
  const [bottle, can] = (await state()).items;
  const from = await page.evaluate(id => window.maker.screenOf(id), can.id), to = await page.evaluate(id => window.maker.screenOf(id), bottle.id);
  await page.mouse.move(...from);
  await page.mouse.down();
  await page.mouse.move((from[0] + to[0]) / 2, (from[1] + to[1]) / 2, { steps: 4 });
  await page.mouse.up();
  await settled();
  assert.ok((await errors()).includes('collision'));
  await exportable(false);
  await page.click('#arrange');
  await sound();

  // 보기 방식
  for (const view of ['xray', 'section', 'bed', 'solid']) {
    await page.click(`[data-view="${view}"]`);
    await page.locator('#scrub').fill('40');
    assert.equal(await page.getAttribute(`[data-view="${view}"]`, 'aria-pressed'), 'true');
    assert.match(await page.textContent('#scrub-value'), view === 'section' || view === 'bed' ? /mm$/ : /40%/);
  }

  // 공구 거치대: 간극이 커지면 공구가 구멍으로 빠진다
  await page.click('[data-product=rack]');
  const [wrenchHang, malletHang, driverHang] = (await sound()).items;
  // 자루가 더 굵어지는 렌치와 망치는 앞에서 끼우고, 가는 드라이버만 위에서 꽂는다.
  assert.ok(wrenchHang.path[4] < 0 && malletHang.path[4] < 0);
  assert.equal(driverHang.path.length, 3);
  await download();
  await type('gap', 5);
  await settled();
  assert.ok((await errors()).includes('seat'));
  await exportable(false);
  await type('gap', .6);
  await page.selectOption('#bed', '180,180,180');
  await settled();
  assert.deepEqual(await errors(), ['bed']);
  await page.selectOption('#bed', '256,256,256');
  await sound();

  // 서랍 정리함: 배치, 서랍 한계, 키보드 이동과 회전
  await page.click('[data-product=tray]');
  const tray = await sound();
  assert.equal(tray.items.length, 4);
  assert.ok(tray.minSpacing >= 3 - .005);
  await download();
  await type('drawerH', 40);
  await settled();
  assert.deepEqual(await errors(), ['height']);
  await type('drawerH', 80);
  await type('drawerW', 120);
  await settled();
  assert.ok((await errors()).includes('drawer'));
  await type('drawerW', 320);
  await sound();
  const wrench = tray.items[2];
  await page.mouse.click(...await page.evaluate(id => window.maker.screenOf(id), wrench.id));
  await page.waitForSelector('#move:not([hidden])');
  const before = (await state()).items.find(i => i.id === wrench.id);
  assert.match(await page.textContent('#move-name'), /렌치/);
  await page.focus('#scene');
  await page.keyboard.press('Shift+ArrowUp');
  await page.keyboard.press('r');
  await settled();
  const after = (await state()).items.find(i => i.id === wrench.id);
  near(after.y - before.y, 5, 1e-6, '키보드 이동');
  assert.equal(after.turn, !before.turn);
  await page.click('#arrange');
  await sound();

  // 물건을 모두 빼면 만들 것이 없고, 초기화하면 돌아온다
  for (let i = 0; i < 4; i++) await page.locator('#objects [data-step="-1"]:enabled').first().click();
  await settled('invalid');
  assert.deepEqual(await errors(), ['empty']);
  await page.click('#reset');
  await sound();

  // 좁은 화면에서도 치수 세 개가 잘리지 않고, 표시된 값이 설계 치수와 같다
  const labels = () => page.evaluate(() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(() => {
    const v = document.querySelector('#viewport').getBoundingClientRect();
    done([...document.querySelectorAll('#labels span')].map(e => {
      const r = e.getBoundingClientRect();
      return { text: e.textContent, hidden: e.style.visibility === 'hidden', whole: r.left >= v.left && r.right <= v.right && r.top >= v.top && r.bottom <= v.bottom };
    }));
  }))));
  await page.setViewportSize({ width: 390, height: 844 });
  for (const product of ['rack', 'tray', 'cup']) {
    await page.click(`[data-product=${product}]`);
    const { size } = await sound();
    for (const view of ['xray', 'section', 'bed', 'solid']) {
      await page.click(`[data-view="${view}"]`);
      await page.click('#recenter');
      const shown = await labels();
      assert.deepEqual(shown.map(l => l.text), size.map(v => v.toFixed(1)));
      assert.ok(shown.every(l => l.whole && !l.hidden), `${product} ${view} 390px 치수 잘림: ${JSON.stringify(shown)}`);
    }
  }
  // 시점을 돌린 뒤에도 보이는 치수는 글자 전체가 보인다
  await page.locator('#viewport').scrollIntoViewIfNeeded();
  const stage = await page.locator('#viewport').boundingBox();
  await page.mouse.move(stage.x + 20, stage.y + stage.height - 30);
  await page.mouse.down();
  await page.mouse.move(stage.x + 150, stage.y + stage.height - 60, { steps: 5 });
  await page.mouse.up();
  assert.ok((await labels()).every(l => l.hidden || l.whole));
  await checkPage();
});
