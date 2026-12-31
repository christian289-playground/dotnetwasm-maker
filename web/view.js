import * as THREE from 'three';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';
import { toCreasedNormals } from 'three/addons/utils/BufferGeometryUtils.js';
import { createSwitch } from '../silk/switch.js';

const BAD = 0xff5a52;
const canvas = document.querySelector('#scene');
const labels = document.querySelector('#labels');

const renderer = new THREE.WebGLRenderer({ canvas, antialias: true, alpha: true });
const output = createSwitch(renderer);
renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
renderer.shadowMap.enabled = true;
renderer.shadowMap.type = THREE.PCFSoftShadowMap;
renderer.toneMapping = THREE.NeutralToneMapping;
renderer.localClippingEnabled = true;

const scene = new THREE.Scene();
const pmrem = new THREE.PMREMGenerator(renderer);
scene.environment = pmrem.fromScene(new RoomEnvironment(), .04).texture;
scene.environmentIntensity = .6;
const camera = new THREE.PerspectiveCamera(32, 1, 5, 6000);
const controls = new OrbitControls(camera, canvas);
controls.enableDamping = !matchMedia('(prefers-reduced-motion: reduce)').matches;
controls.minDistance = 80;
controls.maxDistance = 2400;

const key = new THREE.DirectionalLight(0xfff0dc, 2.5);
key.castShadow = true;
key.shadow.mapSize.set(2048, 2048);
key.shadow.bias = -.0004;
key.shadow.normalBias = .6;
key.shadow.radius = 5;
const rim = new THREE.DirectionalLight(0x9a86ff, 1.5);
rim.position.set(-400, 180, -160);
scene.add(key, key.target, rim);

// Everything below uses the design's own axes: millimetres, Z up, wall at y = 0.
const bench = new THREE.Group();
bench.rotation.x = -Math.PI / 2;
scene.add(bench);
const backdrop = new THREE.Group();
const partGroup = new THREE.Group();
partGroup.matrixAutoUpdate = false;
const itemGroup = new THREE.Group();
bench.add(backdrop, partGroup, itemGroup);

const cutPlane = new THREE.Plane(new THREE.Vector3(-1, 0, 0), 0);
const partMaterial = new THREE.MeshPhysicalMaterial({ color: '#f0a24e', roughness: .5, clearcoat: .22, clearcoatRoughness: .5 });
// Back faces seen through a cut read as the solid inside of the plastic.
const coreMaterial = new THREE.MeshBasicMaterial({ color: 0x8a4b16, side: THREE.BackSide });
const edgeMaterial = new THREE.LineBasicMaterial({ color: 0xffffff, transparent: true, opacity: .16 });
const dimensionMaterial = new THREE.LineBasicMaterial({ color: 0xb9adff, transparent: true, opacity: .8 });

let dirty = true, partBox = new THREE.Box3(), dimensions = [], product = 'cup', view = 'solid', scrub = 0, bed = [256, 256, 256], drawer = null;
const objects = new Map();
const templates = new Map();
export const invalidate = () => { dirty = true; };

/** Collects a model's triangles in metres for measuring in C#. */
export function addTemplate(name, root) {
  const positions = [], triangles = [], v = new THREE.Vector3();
  root.updateMatrixWorld(true);
  root.traverse(mesh => {
    if (!mesh.isMesh) return;
    mesh.castShadow = mesh.receiveShadow = true;
    if (mesh.material.transmission) {
      // Transmission needs a second render of the whole scene; plain blending is enough for clear plastic.
      Object.assign(mesh.material, { transmission: 0, transparent: true, opacity: .42, depthWrite: false, roughness: .08 });
      mesh.castShadow = false;
    }
    const { index, attributes: { position } } = mesh.geometry, base = positions.length / 3;
    for (let i = 0; i < position.count; i++) positions.push(...v.fromBufferAttribute(position, i).applyMatrix4(mesh.matrixWorld));
    for (let i = 0; i < (index?.count ?? position.count); i++) triangles.push(base + (index ? index.getX(i) : i));
  });
  templates.set(name, root);
  return { positions: Float64Array.from(positions), triangles: Int32Array.from(triangles) };
}

/** Photographs each model with the live renderer for the parts list. */
export function thumbnails(names) {
  const studio = new THREE.Scene(), lens = new THREE.PerspectiveCamera(24, 1, .01, 10), result = {};
  studio.environment = scene.environment;
  const light = new THREE.DirectionalLight(0xffffff, 2.5);
  light.position.set(1, 2, 2);
  studio.add(light);
  renderer.setPixelRatio(1);
  renderer.setSize(128, 128, false);
  for (const name of names) {
    const root = templates.get(name);
    studio.add(root);
    const box = new THREE.Box3().setFromObject(root), sphere = box.getBoundingSphere(new THREE.Sphere());
    const flat = box.max.y - box.min.y < box.max.x - box.min.x;
    lens.position.set(.35, flat ? 2.4 : .5, flat ? 1 : 2.4).setLength(sphere.radius * 5.1).add(sphere.center);
    lens.lookAt(sphere.center);
    renderer.render(studio, lens);
    result[name] = canvas.toDataURL();
    studio.remove(root);
  }
  renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
  resize();
  return result;
}

/** Shows a Sculta solid and returns its triangles in design millimetres. */
export function showPart(root) {
  const geometries = [];
  root.updateMatrixWorld(true);
  root.traverse(mesh => {
    if (mesh.isMesh) geometries.push((mesh.geometry.index ? mesh.geometry.toNonIndexed() : mesh.geometry).applyMatrix4(mesh.matrixWorld));
  });
  const metres = geometries[0].attributes.position, mm = new Float32Array(metres.count * 3);
  for (let i = 0; i < metres.count; i++) {
    mm[i * 3] = metres.getX(i) * 1000;
    mm[i * 3 + 1] = -metres.getZ(i) * 1000;
    mm[i * 3 + 2] = metres.getY(i) * 1000;
  }
  const raw = new THREE.BufferGeometry();
  raw.setAttribute('position', new THREE.BufferAttribute(mm, 3));
  const geometry = toCreasedNormals(raw, .5);
  clearPart();
  const solid = new THREE.Mesh(geometry, partMaterial);
  solid.castShadow = solid.receiveShadow = true;
  const core = new THREE.Mesh(geometry, coreMaterial);
  core.name = 'core';
  const edges = new THREE.LineSegments(new THREE.EdgesGeometry(raw, 28), edgeMaterial);
  geometry.computeBoundingBox();
  partBox = geometry.boundingBox.clone();
  partGroup.add(solid, core, edges, measure(partBox));
  applyView();
  return Float64Array.from(mm);
}

export function clearPart() {
  for (const child of [...partGroup.children]) {
    child.geometry?.dispose();
    partGroup.remove(child);
  }
  labels.replaceChildren();
  dimensions = [];
  dirty = true;
}

function measure({ min, max }) {
  const o = 9, t = 3, lines = [];
  const add = (a, b, tick, text) => {
    const [p, q, k] = [a, b, tick].map(v => new THREE.Vector3(...v));
    lines.push(p, q, p.clone().sub(k), p.clone().add(k), q.clone().sub(k), q.clone().add(k));
    const element = document.createElement('span');
    element.textContent = text;
    labels.append(element);
    dimensions.push({ element, ends: [p, q], at: p.clone().add(q).multiplyScalar(.5) });
  };
  add([min.x, min.y - o, min.z], [max.x, min.y - o, min.z], [0, t, 0], `${(max.x - min.x).toFixed(1)}`);
  add([max.x + o, min.y, min.z], [max.x + o, max.y, min.z], [t, 0, 0], `${(max.y - min.y).toFixed(1)}`);
  add([max.x + o, max.y, min.z], [max.x + o, max.y, max.z], [t, 0, 0], `${(max.z - min.z).toFixed(1)}`);
  return new THREE.LineSegments(new THREE.BufferGeometry().setFromPoints(lines), dimensionMaterial);
}

/** Places the real models; `bad` ids glow red and the selected one gets its outline. */
export function showItems(placements, bad, selected) {
  const seen = new Set();
  for (const p of placements) {
    seen.add(p.id);
    let entry = objects.get(p.id);
    if (!entry || entry.model !== p.model) {
      if (entry) removeItem(p.id);
      const root = new THREE.Group(), body = templates.get(p.model).clone();
      root.matrixAutoUpdate = false;
      body.traverse(o => {
        if (!o.isMesh) return;
        o.material = o.material.clone();
        o.userData.glow = o.material.emissive.clone();
        o.userData.item = p.id;
        o.userData.look = { opacity: o.material.opacity, transparent: o.material.transparent, depthWrite: o.material.depthWrite };
      });
      root.add(body);
      const outline = new THREE.LineLoop(new THREE.BufferGeometry(), new THREE.LineBasicMaterial({ depthTest: false, transparent: true }));
      outline.renderOrder = 5;
      itemGroup.add(root, outline);
      entry = { model: p.model, root, body, outline };
      objects.set(p.id, entry);
      dress(entry);
    }
    entry.base = new THREE.Matrix4().fromArray(p.matrix);
    entry.path = p.path;
    const isBad = bad.has(p.id);
    entry.body.traverse(o => { if (o.isMesh) o.material.emissive.copy(o.userData.glow).add(new THREE.Color(isBad ? BAD : 0).multiplyScalar(.45)); });
    entry.outline.visible = isBad || selected === p.id;
    entry.outline.material.color.set(isBad ? BAD : 0xcfc4ff);
    const points = [];
    for (let i = 0; i < p.footprint.length; i += 2) points.push(new THREE.Vector3(p.footprint[i], p.footprint[i + 1], p.footprintZ + .4));
    entry.outline.geometry.dispose();
    entry.outline.geometry = new THREE.BufferGeometry().setFromPoints(points);
  }
  for (const id of [...objects.keys()]) if (!seen.has(id)) removeItem(id);
  explode();
}

/** In a section the objects turn to glass, so the cut walls behind them stay readable. */
function dress({ body }) {
  body.traverse(o => {
    if (!o.isMesh) return;
    Object.assign(o.material, view === 'section' ? { opacity: .3, transparent: true, depthWrite: false } : o.userData.look);
    o.material.needsUpdate = true;
  });
}

function removeItem(id) {
  const { root, outline, body } = objects.get(id);
  itemGroup.remove(root, outline);
  outline.geometry.dispose();
  outline.material.dispose();
  body.traverse(o => { if (o.isMesh) o.material.dispose(); });
  objects.delete(id);
}

function explode() {
  const f = view === 'solid' || view === 'xray' ? scrub / 100 : 0;
  for (const { root, base, path } of objects.values()) {
    let total = 0, offset = new THREE.Vector3();
    const legs = [];
    for (let i = 0; i < path.length; i += 3) {
      const leg = new THREE.Vector3(...path.slice(i, i + 3));
      legs.push(leg);
      total += leg.length();
    }
    let left = total * f;
    for (const leg of legs) {
      const step = Math.min(left, leg.length());
      offset.add(leg.setLength(step));
      left -= step;
    }
    root.matrix.makeTranslation(offset).multiply(base);
    root.matrixWorldNeedsUpdate = true;
  }
  dirty = true;
}

function applyView() {
  const cutting = view === 'section' || view === 'bed';
  const planes = cutting ? [cutPlane] : [];
  Object.assign(partMaterial, { transparent: view === 'xray', opacity: view === 'xray' ? .24 : 1, depthWrite: view !== 'xray', clippingPlanes: planes });
  coreMaterial.clippingPlanes = edgeMaterial.clippingPlanes = planes;
  edgeMaterial.opacity = view === 'xray' ? .55 : .16;
  partMaterial.needsUpdate = coreMaterial.needsUpdate = edgeMaterial.needsUpdate = true;
  partGroup.traverse(o => { if (o.name === 'core') o.visible = cutting; });
  itemGroup.visible = view !== 'bed';
  objects.forEach(dress);
  partGroup.matrix.identity();
  // The rack prints lying on its back plate.
  if (view === 'bed' && product === 'rack') partGroup.matrix.makeRotationX(-Math.PI / 2);
  partGroup.matrixWorldNeedsUpdate = true;
  const box = posedBox();
  if (view === 'section') {
    cutPlane.normal.set(-1, 0, 0);
    cutPlane.constant = box.min.x + (box.max.x - box.min.x) * scrub / 100 + .01;
  } else {
    // World up is the design's Z.
    cutPlane.normal.set(0, -1, 0);
    cutPlane.constant = box.min.z + (box.max.z - box.min.z) * scrub / 100 + .01;
  }
  setBackdrop();
  explode();
}

const posedBox = () => partBox.clone().applyMatrix4(partGroup.matrix);

function setBackdrop() {
  backdrop.traverse(o => { o.geometry?.dispose(); o.material?.dispose(); });
  backdrop.clear();
  const box = posedBox();
  if (box.isEmpty()) return;
  const center = box.getCenter(new THREE.Vector3());
  if (view === 'bed') {
    const plate = new THREE.Mesh(new THREE.BoxGeometry(bed[0], bed[1], 4), new THREE.MeshStandardMaterial({ color: 0x22242e, roughness: .75, metalness: .35 }));
    plate.position.set(center.x, center.y, box.min.z - 2.1);
    plate.receiveShadow = true;
    const lines = [], [w, d] = [bed[0] / 2, bed[1] / 2];
    for (let x = -w; x <= w; x += 20) lines.push(new THREE.Vector3(x, -d, 0), new THREE.Vector3(x, d, 0));
    for (let y = -d; y <= d; y += 20) lines.push(new THREE.Vector3(-w, y, 0), new THREE.Vector3(w, y, 0));
    const grid = new THREE.LineSegments(new THREE.BufferGeometry().setFromPoints(lines), new THREE.LineBasicMaterial({ color: 0x59607a, transparent: true, opacity: .55 }));
    grid.position.set(center.x, center.y, box.min.z - .05);
    const limit = new THREE.LineSegments(new THREE.EdgesGeometry(new THREE.BoxGeometry(...bed)), new THREE.LineBasicMaterial({ color: 0x7a70b8, transparent: true, opacity: .4 }));
    limit.position.set(center.x, center.y, box.min.z + bed[2] / 2);
    backdrop.add(plate, grid, limit);
  } else if (drawer) {
    const [w, d, h] = drawer, wood = new THREE.MeshStandardMaterial({ color: 0x3a3230, roughness: .85 });
    const slab = (sx, sy, sz, x, y, z) => {
      const mesh = new THREE.Mesh(new THREE.BoxGeometry(sx, sy, sz), wood);
      mesh.position.set(center.x + x, center.y + y, box.min.z + z);
      mesh.receiveShadow = true;
      backdrop.add(mesh);
    };
    slab(w + 24, d + 24, 8, 0, 0, -4.2);
    // Low rails mark the sides without hiding the tray; the line above marks the closing height.
    const rail = Math.min(16, h);
    slab(12, d + 24, rail, -(w / 2 + 6), 0, rail / 2);
    slab(12, d + 24, rail, w / 2 + 6, 0, rail / 2);
    slab(w, 12, rail, 0, d / 2 + 6, rail / 2);
    slab(w, 12, rail, 0, -(d / 2 + 6), rail / 2);
    const limit = new THREE.LineSegments(new THREE.EdgesGeometry(new THREE.BoxGeometry(w, d, h)), new THREE.LineBasicMaterial({ color: 0x8f86c9, transparent: true, opacity: .35 }));
    limit.position.set(center.x, center.y, box.min.z + h / 2);
    backdrop.add(limit);
  } else {
    const wall = new THREE.Mesh(new THREE.PlaneGeometry(6000, 6000), new THREE.MeshStandardMaterial({ color: 0x454a60, roughness: .95 }));
    wall.rotation.x = Math.PI / 2;
    wall.position.set(center.x, .15, center.z);
    wall.receiveShadow = true;
    backdrop.add(wall);
  }
}

export function setScene(next) {
  ({ product, bed, drawer } = next);
  applyView();
}

export function setView(next, value) {
  view = next;
  scrub = value;
  applyView();
}

/** Printed height at the current slider position, in millimetres. */
export function cutAt() {
  const box = posedBox();
  return view === 'bed' ? (box.max.z - box.min.z) * scrub / 100 : (box.max.x - box.min.x) * scrub / 100;
}

export function setColor(color) {
  partMaterial.color.set(color);
  coreMaterial.color.set(color).multiplyScalar(.5);
  dirty = true;
}

export function frame(keepAngle = false) {
  scene.updateMatrixWorld(true);
  const box = posedBox();
  if (view === 'bed') {
    const c = box.getCenter(new THREE.Vector3());
    box.expandByPoint(new THREE.Vector3(c.x - bed[0] / 2, c.y - bed[1] / 2, box.min.z)).expandByPoint(new THREE.Vector3(c.x + bed[0] / 2, c.y + bed[1] / 2, box.min.z));
  } else {
    const inverse = bench.matrixWorld.clone().invert();
    for (const { root } of objects.values()) box.union(new THREE.Box3().setFromObject(root).applyMatrix4(inverse));
  }
  if (box.isEmpty()) return;
  const direction = view === 'bed' ? [.95, -1, .8] : product === 'tray' ? [.28, -.72, 1] : [.62, -1, .52];
  const center = box.getCenter(new THREE.Vector3()), out = new THREE.Vector3(...direction).normalize();
  // World (x, y, z) is design (x, −z, y).
  if (keepAngle) out.set(camera.position.x - controls.target.x, controls.target.z - camera.position.z, camera.position.y - controls.target.y).normalize();
  const right = new THREE.Vector3(0, 0, 1).cross(out).normalize(), up = out.clone().cross(right);
  const tanY = Math.tan(camera.fov * Math.PI / 360), tanX = tanY * camera.aspect;
  const { clientWidth: w, clientHeight: h } = canvas;
  let distance = 0;
  /** Backs away until the point clears every edge by the given pixels. */
  const fit = (point, padX = 0, padY = 0) => {
    point.sub(center);
    distance = Math.max(distance, point.dot(out) + Math.max(
      Math.abs(point.dot(right)) / (tanX * (1 - 2 * padX / w)), Math.abs(point.dot(up)) / (tanY * (1 - 2 * padY / h))));
  };
  for (let i = 0; i < 8; i++)
    fit(new THREE.Vector3(i & 1 ? box.max.x : box.min.x, i & 2 ? box.max.y : box.min.y, i & 4 ? box.max.z : box.min.z));
  // Labels keep their pixel size however small the part looks, so they need room of their own.
  for (const { element, at, ends } of dimensions) {
    for (const end of ends) fit(end.clone().applyMatrix4(partGroup.matrix), 4, 4);
    fit(at.clone().applyMatrix4(partGroup.matrix), element.offsetWidth / 2 + 4, element.offsetHeight / 2 + 4);
  }
  bench.localToWorld(controls.target.copy(center));
  const fitDistance = distance * 1.04;
  controls.maxDistance = Math.max(2400, fitDistance * 1.2);
  bench.localToWorld(camera.position.copy(center).addScaledVector(out, fitDistance));
  const reach = Math.max(260, box.getSize(new THREE.Vector3()).length() * .8);
  key.target.position.copy(controls.target);
  key.position.copy(controls.target).add(new THREE.Vector3(.5, 1.1, 1).setLength(900));
  Object.assign(key.shadow.camera, { left: -reach, right: reach, top: reach, bottom: -reach, near: 100, far: 2000 });
  key.shadow.camera.updateProjectionMatrix();
  controls.update();
  dirty = true;
}

/** Lets people drag objects: calls back with the id on press and the design-space offset on move. */
export function onDrag({ start, move, end }) {
  const ray = new THREE.Raycaster(), pointer = new THREE.Vector2(), plane = new THREE.Plane(), from = new THREE.Vector3(), to = new THREE.Vector3();
  let active = null;
  const aim = event => {
    const r = canvas.getBoundingClientRect();
    pointer.set((event.clientX - r.left) / r.width * 2 - 1, 1 - (event.clientY - r.top) / r.height * 2);
    ray.setFromCamera(pointer, camera);
  };
  const pick = event => {
    if (view === 'bed') return null;
    aim(event);
    return ray.intersectObjects([...objects.values()].map(o => o.root), true)[0] ?? null;
  };
  // Capture phase: decide before the orbit controls see the press.
  canvas.addEventListener('pointerdown', event => {
    if (active !== null || event.button !== 0) return;
    const hit = pick(event);
    start(hit?.object.userData.item ?? null);
    if (!hit) return;
    controls.enabled = false;
    active = event.pointerId;
    from.copy(hit.point);
    plane.setFromNormalAndCoplanarPoint(product === 'tray' ? new THREE.Vector3(0, 1, 0) : new THREE.Vector3(0, 0, 1), from);
    canvas.setPointerCapture(active);
    canvas.classList.add('dragging');
  }, true);
  canvas.addEventListener('pointermove', event => {
    if (event.pointerId === active) {
      aim(event);
      if (ray.ray.intersectPlane(plane, to)) move(to.x - from.x, from.z - to.z);
    } else if (active === null && event.buttons === 0 && event.pointerType === 'mouse') canvas.classList.toggle('over', !!pick(event));
  });
  const stop = event => {
    if (event.pointerId !== active) return;
    active = null;
    controls.enabled = true;
    canvas.classList.remove('dragging');
    end();
  };
  canvas.addEventListener('pointerup', stop);
  canvas.addEventListener('pointercancel', stop);
}

/** Client coordinates of an object's middle, for keyboardless automation and tests. */
export function screenOf(id) {
  const p = new THREE.Box3().setFromObject(objects.get(id).root).getCenter(new THREE.Vector3()).project(camera), r = canvas.getBoundingClientRect();
  return [r.left + (p.x + 1) / 2 * r.width, r.top + (1 - p.y) / 2 * r.height];
}

function resize() {
  const { clientWidth: w, clientHeight: h } = canvas.parentElement;
  renderer.setSize(w, h, false);
  camera.aspect = w / h;
  camera.updateProjectionMatrix();
  dirty = true;
}
let lastAspect = 0;
new ResizeObserver(() => {
  resize();
  if (Math.abs(camera.aspect - lastAspect) > .2) frame();
  lastAspect = camera.aspect;
}).observe(canvas.parentElement);

const spot = new THREE.Vector3();
function draw() {
  requestAnimationFrame(draw);
  if (controls.update()) dirty = true;
  if (!dirty) return;
  dirty = false;
  output.render(scene, camera);
  const { clientWidth: w, clientHeight: h } = canvas;
  for (const { element, at } of dimensions) {
    spot.copy(at).applyMatrix4(partGroup.matrixWorld).project(camera);
    // After turning or zooming, a label near the edge slides inward whole; one whose line has left goes away.
    const halfX = element.offsetWidth / 2 + 4, halfY = element.offsetHeight / 2 + 4;
    const x = THREE.MathUtils.clamp((spot.x + 1) / 2 * w, halfX, w - halfX), y = THREE.MathUtils.clamp((1 - spot.y) / 2 * h, halfY, h - halfY);
    element.style.visibility = Math.max(Math.abs(spot.x), Math.abs(spot.y), Math.abs(spot.z)) > 1 ? 'hidden' : '';
    element.style.transform = `translate(${x.toFixed(1)}px, ${y.toFixed(1)}px) translate(-50%, -50%)`;
  }
}
controls.addEventListener('change', invalidate);
output.mount(document.querySelector('.intro'), invalidate);
resize();
requestAnimationFrame(draw);
