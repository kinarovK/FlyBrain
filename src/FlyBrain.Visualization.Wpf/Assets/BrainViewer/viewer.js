// FlyBrain 3D viewer: DOM and three.js glue. Data arrives only as messages from the C# host
// (window.chrome.webview); this page never makes network requests of its own.
import * as THREE from "three";
import { OrbitControls } from "three/addons/controls/OrbitControls.js";
import {
  PROTOCOL_VERSION, ROLE_STYLES, RAMP, LEARNING_LABELS, applyFrame, decodeBase64, decodeFloat32, decodeFrame, decodeInt32,
  describeNeuron, isValidMessage, learningBar, normaliseLayout, pickNearest, poolBar,
} from "./viewer-core.js";

const host = window.chrome && window.chrome.webview ? window.chrome.webview : null;
const post = (message) => {
  const full = { v: PROTOCOL_VERSION, ...message };
  if (host) host.postMessage(full);
  else window.dispatchEvent(new CustomEvent("brainviewer-post", { detail: full }));
};

const state = {
  layout: null, // { ids, cellTypes, sides, hasPosition, positions }
  roles: null,
  subset: null, // Int32Array of layout indices covered by the frames (level of detail), or null for all roots
  subsetIndex: null, // Map layout index -> subset position
  frames: [],
  current: -1,
  range: { min: -0.25, max: 0.25 },
  timer: null,
  loop: true,
  learning: null, // { indices, labels, strength } MBON tint of the LEARNING overlay, or null
};

// ---- three.js scene -------------------------------------------------------------------------
const canvasHost = document.getElementById("scene");
let renderer;
try {
  renderer = new THREE.WebGLRenderer({ antialias: true, powerPreference: "high-performance" });
} catch (error) {
  document.getElementById("nowebgl").hidden = false;
  post({ type: "ready", webgl: false });
  throw error;
}
renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
renderer.setClearColor(0x121a23, 1);
canvasHost.appendChild(renderer.domElement);

const scene = new THREE.Scene();
const camera = new THREE.PerspectiveCamera(40, 1, 0.01, 100);
camera.position.set(0, 0, 3.2);
const controls = new OrbitControls(camera, renderer.domElement);
controls.enableDamping = true;
controls.dampingFactor = 0.12;
controls.addEventListener("change", requestRender);

const geometry = new THREE.BufferGeometry();
const material = new THREE.ShaderMaterial({
  uniforms: { uScale: { value: 1 } },
  vertexShader: `
    attribute vec3 aColor;
    attribute float aSize;
    uniform float uScale;
    varying vec3 vColor;
    void main() {
      vColor = aColor;
      vec4 mv = modelViewMatrix * vec4(position, 1.0);
      gl_PointSize = max(1.5, aSize * uScale / -mv.z);
      gl_Position = projectionMatrix * mv;
    }`,
  fragmentShader: `
    varying vec3 vColor;
    void main() {
      vec2 p = gl_PointCoord - vec2(0.5);
      float r = dot(p, p);
      if (r > 0.25) discard;
      float edge = smoothstep(0.25, 0.16, r);
      gl_FragColor = vec4(vColor * (0.65 + 0.35 * edge), 1.0);
    }`,
});
const points = new THREE.Points(geometry, material);
points.frustumCulled = false;
scene.add(points);

let colours = new Float32Array(0);
let sizes = new Float32Array(0);

function resize() {
  const w = canvasHost.clientWidth || window.innerWidth;
  const h = canvasHost.clientHeight || window.innerHeight;
  renderer.setSize(w, h, false);
  camera.aspect = w / Math.max(h, 1);
  camera.updateProjectionMatrix();
  // Point size in pixels at distance 1 for size 1: proportional to viewport height.
  material.uniforms.uScale.value = h * renderer.getPixelRatio() * 0.012 * pointScaleForCount(state.layout ? state.layout.ids.length : 0);
  requestRender();
}
window.addEventListener("resize", resize);

function pointScaleForCount(count) {
  // Smaller points for big populations so the whole brain stays readable.
  if (count > 50000) return 0.3;
  if (count > 5000) return 0.5;
  return 1.0;
}

// ---- rendering on demand + fps meter ---------------------------------------------------------
let renderQueued = false;
let fpsFrames = 0;
let fpsStart = performance.now();
let fps = 0;
let continuous = false;

function requestRender() {
  if (renderQueued) return;
  renderQueued = true;
  requestAnimationFrame(renderFrame);
}

function renderFrame() {
  renderQueued = false;
  if (controls.update()) requestRender();
  renderer.render(scene, camera);
  fpsFrames++;
  const now = performance.now();
  if (now - fpsStart >= 1000) {
    fps = (fpsFrames * 1000) / (now - fpsStart);
    fpsFrames = 0;
    fpsStart = now;
    updateHud();
  }
  if (continuous) requestRender();
}

// ---- layout, roles and frames ----------------------------------------------------------------
function setLayout(message) {
  const count = message.count;
  const positionsUm = decodeFloat32(message.positionsF32, count * 3);
  const hasPosition = decodeBase64(message.hasPositionU8);
  const { positions } = normaliseLayout(positionsUm, hasPosition);
  state.layout = { ids: message.ids, cellTypes: message.cellTypes, sides: message.sides, hasPosition, positions };
  state.roles = new Uint8Array(count);
  state.subset = null;
  state.subsetIndex = null;
  state.frames = [];
  state.current = -1;
  state.learning = null;
  renderLearningPanel(null);
  colours = new Float32Array(count * 3);
  sizes = new Float32Array(count);
  geometry.setAttribute("position", new THREE.BufferAttribute(positions, 3));
  geometry.setAttribute("aColor", new THREE.BufferAttribute(colours, 3).setUsage(THREE.DynamicDrawUsage));
  geometry.setAttribute("aSize", new THREE.BufferAttribute(sizes, 1).setUsage(THREE.DynamicDrawUsage));
  geometry.computeBoundingSphere();
  paint(null);
  resize();
  post({ type: "layoutLoaded", count });
}

function setRoles(message) {
  if (!state.layout || message.roles.length !== state.layout.ids.length) throw new Error("roles do not match the layout");
  state.roles = Uint8Array.from(message.roles);
  paint(state.frames[state.current] ?? null);
}

function setSubset(message) {
  if (!state.layout) throw new Error("setSubset before setLayout");
  if (!message.indicesI32) {
    state.subset = null;
    state.subsetIndex = null;
  } else {
    const subset = decodeInt32(message.indicesI32, message.count);
    for (const i of subset) if (i < 0 || i >= state.layout.ids.length) throw new Error("subset index outside the layout");
    state.subset = subset;
    state.subsetIndex = new Map(Array.from(subset, (layoutIndex, k) => [layoutIndex, k]));
  }
  state.frames = [];
  state.current = -1;
  paint(null);
  updateHud();
}

function pushFrames(message) {
  if (!state.layout) throw new Error("pushFrames before setLayout");
  const covered = state.subset ? state.subset.length : state.layout.ids.length;
  for (const frame of message.frames) {
    state.frames[frame.index] = decodeFrame(frame, covered);
  }
  updateHud();
}

function paint(frame) {
  if (!state.layout) return;
  applyFrame({ roles: state.roles, deltas: frame ? frame.deltas : null, spikes: frame ? frame.spikes : null, colours, sizes, range: state.range, subset: state.subset, pool: frame ? frame.pool : null, learning: state.learning });
  updatePoolBars(frame ? frame.pool : null);
  geometry.getAttribute("aColor").needsUpdate = true;
  geometry.getAttribute("aSize").needsUpdate = true;
  requestRender();
}

function show(index) {
  const frame = state.frames[index];
  if (!frame) return;
  state.current = index;
  paint(frame);
  updateHud();
  updateTooltip();
  // Reported immediately (not from requestAnimationFrame) so hidden hosts still get it.
  post({ type: "frameShown", index, step: frame.step });
}

function play(message) {
  pause();
  state.loop = message.loop !== false;
  const interval = 1000 / Math.max(0.5, Math.min(60, message.fps || 8));
  state.timer = setInterval(() => {
    const count = state.frames.length;
    if (count === 0) return;
    let next = state.current + 1;
    if (next >= count) {
      if (!state.loop) { pause(); return; }
      next = 0;
    }
    show(next);
  }, interval);
}

function pause() {
  if (state.timer !== null) clearInterval(state.timer);
  state.timer = null;
}

function clearFrames() {
  pause();
  state.frames = [];
  state.current = -1;
  selected = -1;
  paint(null);
  updateHud();
  updateTooltip();
}

// Synthetic camera orbit used to measure rendering speed (frames per second).
function benchmark(message) {
  const duration = message.milliseconds || 3000;
  const start = performance.now();
  const startPosition = camera.position.clone();
  let rendered = 0;
  const tick = () => {
    const elapsed = performance.now() - start;
    const angle = (elapsed / duration) * Math.PI * 2;
    const radius = Math.hypot(startPosition.x, startPosition.z) || 3.2;
    camera.position.set(Math.sin(angle) * radius, startPosition.y, Math.cos(angle) * radius);
    camera.lookAt(0, 0, 0);
    renderer.render(scene, camera);
    rendered++;
    if (elapsed < duration) { requestAnimationFrame(tick); return; }
    camera.position.copy(startPosition);
    camera.lookAt(0, 0, 0);
    requestRender();
    post({ type: "benchmarkResult", fps: (rendered * 1000) / elapsed, count: state.layout ? state.layout.ids.length : 0 });
  };
  requestAnimationFrame(tick);
}

// ---- HUD, legend and tooltip -----------------------------------------------------------------
const hud = document.getElementById("hud");
const tooltip = document.getElementById("tooltip");
let selected = -1;

function updateHud() {
  const count = state.layout ? state.layout.ids.length : 0;
  const frame = state.frames[state.current];
  const frameText = frame ? `frame ${state.current + 1}/${state.frames.length} · step ${frame.step}` : "no frames";
  const lod = state.subset ? ` · ${state.subset.length.toLocaleString("en-US")} bright (level of detail)` : "";
  hud.textContent = `${count.toLocaleString("en-US")} neurons${lod} · ${frameText} · ${fps.toFixed(0)} fps`;
}

function buildLegend() {
  const legend = document.getElementById("legend");
  const rgb = (c) => `rgb(${c.map((v) => Math.round(v * 255)).join(",")})`;
  const roles = ROLE_STYLES.map((s) => `<div class="row"><span class="dot" style="background:${rgb(s.colour)}"></span>${s.name}</div>`).join("");
  legend.innerHTML = `${roles}
    <div class="ramp" style="background:linear-gradient(90deg, ${rgb(RAMP.low)}, ${rgb(ROLE_STYLES[0].colour)}, ${rgb(RAMP.high)})"></div>
    <div class="ramp-labels"><span id="range-min"></span><span>Δ mV</span><span id="range-max"></span></div>
    <div class="row"><span class="dot" style="background:${rgb(RAMP.flash)}"></span>spike (flash)</div>
    <div id="pools" hidden>
      <div class="pool-title">pool mean response</div>
      <div class="pool"><span>BUY</span><div class="track"><div id="pool-buy" class="bar"></div></div><span id="pool-buy-value"></span></div>
      <div class="pool"><span>SELL</span><div class="track"><div id="pool-sell" class="bar"></div></div><span id="pool-sell-value"></span></div>
    </div>`;
  updateRangeLabels();
}

// Legend bars for the Trader pool overlay (pool means arrive with each frame).
function updatePoolBars(pool) {
  const box = document.getElementById("pools");
  if (!box) return;
  box.hidden = !pool;
  if (!pool) return;
  const rgb = (c) => `rgb(${c.map((v) => Math.round(v * 255)).join(",")})`;
  [["buy", pool[0]], ["sell", pool[1]]].forEach(([name, mean]) => {
    const bar = poolBar(mean, state.range.max);
    const element = document.getElementById(`pool-${name}`);
    element.style.width = `${(bar.width * 100).toFixed(1)}%`;
    element.style.background = rgb(bar.colour);
    document.getElementById(`pool-${name}-value`).textContent = `${mean >= 0 ? "+" : ""}${mean.toFixed(4)}`;
  });
}

function updateRangeLabels() {
  const min = document.getElementById("range-min");
  const max = document.getElementById("range-max");
  if (min) min.textContent = state.range.min.toFixed(2);
  if (max) max.textContent = `+${state.range.max.toFixed(2)}`;
}

function updateTooltip() {
  if (selected < 0 || !state.layout) { tooltip.hidden = true; return; }
  const subsetIndexOf = state.subsetIndex ? (i) => state.subsetIndex.get(i) ?? -1 : null;
  tooltip.innerHTML = describeNeuron(state.layout, selected, state.frames[state.current] ?? null, subsetIndexOf).map((line) => `<div>${escapeHtml(line)}</div>`).join("");
  tooltip.hidden = false;
}

function escapeHtml(text) {
  return String(text).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
}

let downAt = null;
renderer.domElement.addEventListener("pointerdown", (e) => { downAt = [e.clientX, e.clientY]; });
renderer.domElement.addEventListener("pointerup", (e) => {
  if (!downAt || !state.layout) return;
  const moved = Math.hypot(e.clientX - downAt[0], e.clientY - downAt[1]);
  downAt = null;
  if (moved > 4) return; // a drag rotates the view, it is not a click
  const rect = renderer.domElement.getBoundingClientRect();
  const ndc = new THREE.Vector2(((e.clientX - rect.left) / rect.width) * 2 - 1, -((e.clientY - rect.top) / rect.height) * 2 + 1);
  const raycaster = new THREE.Raycaster();
  raycaster.setFromCamera(ndc, camera);
  const distance = camera.position.distanceTo(controls.target);
  const worldPerPixel = (2 * distance * Math.tan(THREE.MathUtils.degToRad(camera.fov / 2))) / rect.height;
  const o = raycaster.ray.origin;
  const d = raycaster.ray.direction;
  selected = pickNearest(state.layout.positions, [o.x, o.y, o.z], [d.x, d.y, d.z], worldPerPixel * 6);
  tooltip.style.left = `${e.clientX - rect.left + 14}px`;
  tooltip.style.top = `${e.clientY - rect.top + 14}px`;
  updateTooltip();
  if (selected >= 0) post({ type: "neuronClicked", rootId: state.layout.ids[selected] });
});

// ---- LEARNING overlay (task 0011 L4) ---------------------------------------------------------
function setLearning(message) {
  const overlay = message.overlay;
  if (!overlay) {
    state.learning = null;
  } else {
    if (!state.layout) throw new Error("setLearning before setLayout");
    const indices = decodeInt32(overlay.tint.indicesI32, overlay.tint.count);
    const labels = decodeBase64(overlay.tint.labelsU8);
    const strength = decodeFloat32(overlay.tint.strengthF32, overlay.tint.count);
    if (labels.length !== indices.length) throw new Error("learning tint arrays differ in length");
    state.learning = { indices, labels, strength };
  }
  renderLearningPanel(overlay ?? null);
  paint(state.frames[state.current] ?? null);
}

function renderLearningPanel(overlay) {
  const panel = document.getElementById("learning");
  if (!panel) return;
  panel.hidden = !overlay;
  if (!overlay) { panel.innerHTML = ""; return; }
  const rgb = (c) => `rgb(${c.map((v) => Math.round(v * 255)).join(",")})`;
  const labelColour = (label) => rgb((LEARNING_LABELS[label] ?? LEARNING_LABELS[2]).colour);
  const largest = Math.max(0, ...overlay.compartments.map((c) => 1 - c.mean));
  const groupScale = Math.max(1e-9, Math.abs(overlay.approach), Math.abs(overlay.avoid));
  const fmt = (x, digits = 3) => `${x >= 0 ? "+" : ""}${x.toFixed(digits)}`;
  const group = (name, value, colour) => `<div class="lgroup"><span>${name}</span><div class="track"><div class="bar" style="width:${(Math.min(1, Math.abs(value) / groupScale) * 100).toFixed(1)}%;background:${colour}"></div></div><span>${value.toFixed(2)}</span></div>`;
  const rows = overlay.compartments.map((c) => {
    const mean = learningBar(c.mean, largest);
    const min = learningBar(c.min, Math.max(largest, 1 - Math.min(...overlay.compartments.map((x) => x.min))));
    return `<div class="lrow" title="${escapeHtml(c.name)}: mean w/w0 ${c.mean.toFixed(5)}, min ${c.min.toFixed(4)}, ${c.below} pairs below w0, response ${c.response.toFixed(3)}">`
      + `<span class="dot" style="background:${labelColour(c.label)}"></span><span class="lname">${escapeHtml(c.name)}</span>`
      + `<div class="track"><div class="bar" style="width:${(mean * 100).toFixed(1)}%;background:${labelColour(c.label)}"></div><div class="lmin" style="left:${(min * 100).toFixed(1)}%"></div></div>`
      + `<span class="lval">${c.mean.toFixed(4)} · ${c.min.toFixed(2)}</span></div>`;
  }).join("");
  panel.innerHTML = `<div class="ltitle">LEARNING · ${escapeHtml(overlay.title)}${overlay.plastic ? "" : " · frozen weights"}</div>`
    + group("approach", overlay.approach, labelColour(1)) + group("avoid", overlay.avoid, labelColour(0))
    + `<div class="lvalence">V = approach − avoid = <b>${fmt(overlay.valence)}</b></div>`
    + `<div class="lhead"><span></span><span>compartment</span><span>1 − w/w0 (bar mean, tick min)</span><span>mean · min w/w0</span></div>${rows}`;
}

// ---- messages from C# ------------------------------------------------------------------------
function handle(message) {
  if (!isValidMessage(message)) {
    post({ type: "error", message: "unsupported message or protocol version" });
    return;
  }
  try {
    switch (message.type) {
      case "setLayout": setLayout(message); break;
      case "setRoles": setRoles(message); break;
      case "pushFrames": pushFrames(message); break;
      case "setSubset": setSubset(message); break;
      case "setLearning": setLearning(message); break;
      case "seek": show(message.index); break;
      case "play": play(message); break;
      case "pause": pause(); break;
      case "clear": clearFrames(); break;
      case "setColourRange":
        state.range = { min: message.minDeltaMv, max: message.maxDeltaMv };
        updateRangeLabels();
        paint(state.frames[state.current] ?? null);
        break;
      case "setContinuousRendering": continuous = !!message.enabled; requestRender(); break;
      case "benchmark": benchmark(message); break;
      default: post({ type: "error", message: `unknown message type ${message.type}` });
    }
  } catch (error) {
    post({ type: "error", message: String(error && error.message ? error.message : error) });
  }
}

if (host) host.addEventListener("message", (event) => handle(event.data));
window.brainViewer = { handle }; // for manual debugging in DevTools

buildLegend();
resize();
updateHud();
post({ type: "ready", webgl: true });
