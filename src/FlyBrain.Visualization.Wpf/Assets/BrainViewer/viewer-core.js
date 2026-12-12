// FlyBrain 3D viewer: pure functions shared by viewer.js and the Node tests (tests/js).
// No DOM, no three.js, no network. Colours are linear 0..1 RGB triples.

export const PROTOCOL_VERSION = 1;

/** Role codes (same values as FlyBrain.Visualization.Viewer.ViewerRole). */
export const ROLE = Object.freeze({ OTHER: 0, INPUT: 1, READOUT: 2, BUY: 3, SELL: 4 });

/** Base colour and point size per role; also drives the legend. */
export const ROLE_STYLES = Object.freeze([
  Object.freeze({ code: ROLE.OTHER, name: "other", colour: [0.42, 0.47, 0.55], size: 1.0 }),
  Object.freeze({ code: ROLE.INPUT, name: "input", colour: [0.36, 0.86, 0.58], size: 2.6 }),
  Object.freeze({ code: ROLE.READOUT, name: "readout", colour: [0.32, 0.62, 1.0], size: 1.8 }),
  Object.freeze({ code: ROLE.BUY, name: "BUY pool", colour: [0.2, 0.8, 0.8], size: 1.8 }),
  Object.freeze({ code: ROLE.SELL, name: "SELL pool", colour: [0.95, 0.45, 0.75], size: 1.8 }),
]);

/** Ramp ends for membrane change: hyperpolarised (low) and depolarised (high); spikes flash. */
export const RAMP = Object.freeze({ low: [0.7, 0.3, 1.0], high: [1.0, 0.78, 0.16], flash: [1.0, 1.0, 1.0] });

export const SPIKE_SIZE_FACTOR = 2.5;
/** Level of detail: neurons outside the recorded subset are drawn with this brightness and size factor. */
export const DIM_FACTOR = 0.32;
export const DIM_SIZE_FACTOR = 0.55;
/** Pool overlay: share of a pool neuron's colour position taken from its pool's mean response. */
export const POOL_TINT = 0.6;
export const ACTIVE_SIZE_GAIN = 0.8; // extra size at a fully coloured (|t| = 1) neuron

/**
 * LEARNING overlay (task 0011 L4): compartment label colours (codes as LearningOverlay.LabelCode: 0 PAM, 1 PPL1,
 * 2 mixed). An MBON is blended towards its label colour by LEARNING_TINT_BASE + LEARNING_TINT_GAIN x strength, where
 * strength (0..1) is its compartment's weight change relative to the most changed compartment.
 */
export const LEARNING_LABELS = Object.freeze([
  Object.freeze({ code: 0, name: "PAM (avoid)", colour: [1.0, 0.55, 0.15] }),
  Object.freeze({ code: 1, name: "PPL1 (approach)", colour: [0.25, 0.75, 1.0] }),
  Object.freeze({ code: 2, name: "mixed", colour: [0.8, 0.5, 1.0] }),
]);
export const LEARNING_TINT_BASE = 0.25;
export const LEARNING_TINT_GAIN = 0.75;
export const LEARNING_SIZE_GAIN = 1.0; // extra size of a fully tinted MBON

/** Colour of an MBON with base colour `colour`, compartment label `labelCode` and weight-change strength 0..1. */
export function learningTint(colour, labelCode, strength) {
  const label = (LEARNING_LABELS[labelCode] ?? LEARNING_LABELS[2]).colour;
  const s = Number.isFinite(strength) ? Math.min(1, Math.max(0, strength)) : 0;
  const mix = LEARNING_TINT_BASE + LEARNING_TINT_GAIN * s;
  return [0, 1, 2].map((k) => colour[k] * (1 - mix) + label[k] * mix);
}

/** Learning bar geometry: depression (1 - ratio) relative to the largest depression, 0..1. */
export function learningBar(ratio, largestDepression) {
  if (!(largestDepression > 0) || !Number.isFinite(ratio)) return 0;
  return Math.min(1, Math.max(0, (1 - ratio) / largestDepression));
}

export function roleStyle(code) {
  return ROLE_STYLES[code] ?? ROLE_STYLES[ROLE.OTHER];
}

/** Base64 to bytes (atob exists in browsers and in Node >= 16). */
export function decodeBase64(text) {
  const binary = atob(text);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
  return bytes;
}

/** Base64 little-endian float32 array; throws if the byte length is not a multiple of 4 or differs from expectedCount. */
export function decodeFloat32(text, expectedCount) {
  const bytes = decodeBase64(text);
  if (bytes.length % 4 !== 0) throw new Error(`float32 data has ${bytes.length} bytes`);
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const values = new Float32Array(bytes.length / 4);
  for (let i = 0; i < values.length; i++) values[i] = view.getFloat32(i * 4, true);
  if (expectedCount !== undefined && values.length !== expectedCount) {
    throw new Error(`expected ${expectedCount} float32 values, got ${values.length}`);
  }
  return values;
}

/**
 * FlyWire positions (um, interleaved x,y,z) to viewer coordinates. Same transform as
 * FlyBrain.Visualization.Viewer.LayoutNormaliser: centre of the bounding box of real positions,
 * largest half-extent scaled to 1, y and z negated (180 degree rotation about x: dorsal up, not mirrored).
 */
export function normaliseLayout(positionsUm, hasPosition) {
  const count = positionsUm.length / 3;
  const min = [Infinity, Infinity, Infinity];
  const max = [-Infinity, -Infinity, -Infinity];
  for (let i = 0; i < count; i++) {
    if (hasPosition && !hasPosition[i]) continue;
    for (let a = 0; a < 3; a++) {
      const v = positionsUm[i * 3 + a];
      if (v < min[a]) min[a] = v;
      if (v > max[a]) max[a] = v;
    }
  }
  let centre = [0, 0, 0];
  let scale = 1;
  if (min[0] !== Infinity) {
    centre = [0, 1, 2].map((a) => (min[a] + max[a]) / 2);
    const half = Math.max(max[0] - min[0], max[1] - min[1], max[2] - min[2]) / 2;
    scale = half > 0 ? 1 / half : 1;
  }
  const positions = new Float32Array(count * 3);
  for (let i = 0; i < count; i++) {
    positions[i * 3] = (positionsUm[i * 3] - centre[0]) * scale;
    positions[i * 3 + 1] = -(positionsUm[i * 3 + 1] - centre[1]) * scale;
    positions[i * 3 + 2] = -(positionsUm[i * 3 + 2] - centre[2]) * scale;
  }
  return { positions, centre, scale };
}

/** Membrane change scaled to [-1, 1] with separate negative/positive ranges; NaN gives 0. */
export function normalisedDelta(deltaMv, minDeltaMv, maxDeltaMv) {
  if (Number.isNaN(deltaMv)) return 0;
  if (deltaMv >= 0) return Math.min(deltaMv / maxDeltaMv, 1);
  return -Math.min(deltaMv / minDeltaMv, 1);
}

/** Colour at ramp position t in [-1, 1]: the role colour at 0, RAMP.low at -1, RAMP.high at +1. */
export function rampColour(base, t, low = RAMP.low, high = RAMP.high) {
  const target = t >= 0 ? high : low;
  const w = Math.min(Math.abs(t), 1);
  return [0, 1, 2].map((a) => base[a] + (target[a] - base[a]) * w);
}

/** Ramp position of a pool neuron: its own position blended with its pool's mean position. */
export function poolTint(ownT, poolT) {
  return POOL_TINT * poolT + (1 - POOL_TINT) * ownT;
}

/**
 * Writes per-point colours (rgb) and sizes for one frame.
 * roles: Uint8Array of role codes (layout order); deltas: Float32Array of membrane change (mV) or null for no frame;
 * spikes: indices that spiked in this frame; range: {min, max} in mV.
 * subset (level of detail): Int32Array of layout indices the frame covers, or null when it covers every root.
 * With a subset, deltas/spikes index into the subset, the subset is drawn as usual and every other root dimmed.
 * pool: [buyMean, sellMean] in mV for the pool overlay (tints BUY/SELL pool roots), or null.
 * learning: { indices (layout), labels, strength } of the LEARNING overlay (tints MBONs), or null. Spikes still flash.
 */
export function applyFrame({ roles, deltas, spikes, colours, sizes, range, subset = null, pool = null, learning = null }) {
  const count = roles.length;
  if (colours.length !== count * 3 || sizes.length !== count) throw new Error("output buffers do not match the root count");
  const covered = subset ? subset.length : count;
  if (deltas && deltas.length !== covered) throw new Error("frame size does not match the root count");
  const write = (i, colour, size) => {
    colours[i * 3] = colour[0];
    colours[i * 3 + 1] = colour[1];
    colours[i * 3 + 2] = colour[2];
    sizes[i] = size;
  };
  const poolT = pool ? [normalisedDelta(pool[0], range.min, range.max), normalisedDelta(pool[1], range.min, range.max)] : null;
  const paintRoot = (i, delta) => {
    const style = roleStyle(roles[i]);
    let t = delta === null ? 0 : normalisedDelta(delta, range.min, range.max);
    if (poolT && roles[i] === ROLE.BUY) t = poolTint(t, poolT[0]);
    else if (poolT && roles[i] === ROLE.SELL) t = poolTint(t, poolT[1]);
    write(i, rampColour(style.colour, t), style.size * (1 + ACTIVE_SIZE_GAIN * Math.abs(t)));
  };
  if (subset) {
    for (let i = 0; i < count; i++) {
      const style = roleStyle(roles[i]);
      write(i, style.colour.map((v) => v * DIM_FACTOR), style.size * DIM_SIZE_FACTOR);
    }
    for (let j = 0; j < subset.length; j++) {
      const i = subset[j];
      if (i >= 0 && i < count) paintRoot(i, deltas ? deltas[j] : null);
    }
  } else {
    for (let i = 0; i < count; i++) paintRoot(i, deltas ? deltas[i] : null);
  }
  if (learning) {
    for (let k = 0; k < learning.indices.length; k++) {
      const i = learning.indices[k];
      if (i < 0 || i >= count) continue;
      const colour = learningTint([colours[i * 3], colours[i * 3 + 1], colours[i * 3 + 2]], learning.labels[k], learning.strength[k]);
      write(i, colour, sizes[i] * (1 + LEARNING_SIZE_GAIN * Math.min(1, Math.max(0, learning.strength[k]))));
    }
  }
  if (spikes) {
    for (const k of spikes) {
      if (k < 0 || k >= covered) continue;
      const i = subset ? subset[k] : k;
      if (i < 0 || i >= count) continue;
      write(i, RAMP.flash, roleStyle(roles[i]).size * SPIKE_SIZE_FACTOR);
    }
  }
}

/** Base64 little-endian int32 array (layout indices of a level-of-detail subset). */
export function decodeInt32(text, expectedCount) {
  const bytes = decodeBase64(text);
  if (bytes.length % 4 !== 0) throw new Error(`int32 data has ${bytes.length} bytes`);
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const values = new Int32Array(bytes.length / 4);
  for (let i = 0; i < values.length; i++) values[i] = view.getInt32(i * 4, true);
  if (expectedCount !== undefined && values.length !== expectedCount) throw new Error(`expected ${expectedCount} int32 values, got ${values.length}`);
  return values;
}

/**
 * Index of the point closest to a ray (origin + s * direction, s > 0, direction normalised) within
 * maxDistance of the ray, or -1. Ties go to the point nearer the ray origin.
 */
export function pickNearest(positions, origin, direction, maxDistance) {
  let best = -1;
  let bestDistance = Infinity;
  let bestAlong = Infinity;
  const count = positions.length / 3;
  for (let i = 0; i < count; i++) {
    const px = positions[i * 3] - origin[0];
    const py = positions[i * 3 + 1] - origin[1];
    const pz = positions[i * 3 + 2] - origin[2];
    const along = px * direction[0] + py * direction[1] + pz * direction[2];
    if (along <= 0) continue;
    const dx = px - along * direction[0];
    const dy = py - along * direction[1];
    const dz = pz - along * direction[2];
    const distance = Math.sqrt(dx * dx + dy * dy + dz * dz);
    if (distance > maxDistance) continue;
    if (distance < bestDistance - 1e-12 || (Math.abs(distance - bestDistance) <= 1e-12 && along < bestAlong)) {
      best = i;
      bestDistance = distance;
      bestAlong = along;
    }
  }
  return best;
}

/** Tooltip lines for a neuron in the shown frame. */
export function describeNeuron(layout, index, frame, subsetIndexOf = null) {
  const lines = [`root ${layout.ids[index]}`, `${layout.cellTypes[index] || "unknown type"} · ${layout.sides[index] || "side unknown"}`];
  if (layout.hasPosition && !layout.hasPosition[index]) lines.push("placeholder position (no annotation)");
  if (frame) {
    const k = subsetIndexOf ? subsetIndexOf(index) : index;
    if (k < 0) {
      lines.push("not in the recorded subset (level of detail)");
    } else {
      const delta = frame.deltas ? frame.deltas[k] : 0;
      lines.push(`Δ membrane ${delta >= 0 ? "+" : ""}${delta.toFixed(4)} mV`);
      lines.push(frame.spikeSet && frame.spikeSet.has(k) ? "spiked: yes" : "spiked: no");
    }
  }
  return lines;
}

/** True for a well-formed protocol message of the supported version. */
export function isValidMessage(message) {
  return message !== null && typeof message === "object" && message.v === PROTOCOL_VERSION && typeof message.type === "string";
}

/** Parses a pushFrames frame into {index, step, deltas, spikes, spikeSet, pool}. rootCount = roots the frame covers. */
export function decodeFrame(frame, rootCount) {
  const deltas = decodeFloat32(frame.deltaF32, rootCount);
  const spikes = Int32Array.from(frame.spikes ?? []);
  const pool = Array.isArray(frame.pool) && frame.pool.length === 2 ? [Number(frame.pool[0]), Number(frame.pool[1])] : null;
  return { index: frame.index, step: frame.step, deltas, spikes, spikeSet: new Set(spikes), pool };
}

/** Width share (0..1) and colour of a legend bar for a pool mean of meanMv with colour-range half-width rangeMv. */
export function poolBar(meanMv, rangeMv) {
  const t = Number.isFinite(meanMv) && rangeMv > 0 ? Math.max(-1, Math.min(1, meanMv / rangeMv)) : 0;
  return { width: Math.abs(t), colour: t >= 0 ? RAMP.high : RAMP.low };
}
