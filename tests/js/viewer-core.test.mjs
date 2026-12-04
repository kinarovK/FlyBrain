// Node tests for the viewer's pure functions: node --test tests/js
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import {
  ACTIVE_SIZE_GAIN, PROTOCOL_VERSION, RAMP, ROLE, ROLE_STYLES, SPIKE_SIZE_FACTOR, applyFrame, decodeFloat32,
  decodeFrame, describeNeuron, isValidMessage, normaliseLayout, normalisedDelta, pickNearest, rampColour,
} from "../../src/FlyBrain.Visualization.Wpf/Assets/BrainViewer/viewer-core.js";

const fixture = JSON.parse(readFileSync(new URL("./fixtures/layout-normalisation.json", import.meta.url), "utf8"));
const close = (actual, expected, tolerance = 1e-6) => assert.ok(Math.abs(actual - expected) <= tolerance, `${actual} != ${expected}`);
const closeAll = (actual, expected, tolerance = 1e-6) => {
  assert.equal(actual.length, expected.length);
  Array.from(actual).forEach((value, i) => close(value, expected[i], tolerance));
};
const f32b64 = (values) => Buffer.from(new Float32Array(values).buffer).toString("base64");

test("normaliseLayout centres, scales and flips y and z like the C# LayoutNormaliser", () => {
  const { positions, centre, scale } = normaliseLayout(Float32Array.from(fixture.positionsUm.flat()), Uint8Array.from(fixture.hasPosition));
  fixture.expected.centre.forEach((value, axis) => close(centre[axis], value, 1e-4));
  close(scale, fixture.expected.scale, 1e-9);
  fixture.expected.positions.flat().forEach((value, i) => close(positions[i], value, 1e-5));
});

test("normaliseLayout puts the largest half-extent at 1 and keeps left/right on x", () => {
  // left neuron at small FlyWire x, right at large x; dorsal = small FlyWire y.
  const { positions } = normaliseLayout(Float32Array.from([200, 100, 50, 800, 300, 250]), null);
  close(positions[0], -1);
  close(positions[3], 1);
  assert.ok(positions[1] > positions[4], "dorsal (small FlyWire y) must end up higher (larger viewer y)");
});

test("normaliseLayout handles an empty or single-point layout", () => {
  assert.equal(normaliseLayout(new Float32Array(0), null).positions.length, 0);
  const single = normaliseLayout(Float32Array.from([5, 6, 7]), null);
  assert.deepEqual(Array.from(single.positions).map((v) => Math.abs(v)), [0, 0, 0]);
  assert.equal(single.scale, 1);
});

test("colour ramp edges, centre, clamping and NaN", () => {
  const base = ROLE_STYLES[ROLE.OTHER].colour;
  closeAll(rampColour(base, 0), base);
  closeAll(rampColour(base, 1), RAMP.high);
  closeAll(rampColour(base, -1), RAMP.low);
  closeAll(rampColour(base, 7), RAMP.high);
  assert.equal(normalisedDelta(0.5, -0.25, 0.25), 1);
  assert.equal(normalisedDelta(-0.5, -0.25, 0.25), -1);
  assert.equal(normalisedDelta(0.125, -0.25, 0.25), 0.5);
  assert.equal(normalisedDelta(-0.1, -0.2, 0.4), -0.5);
  assert.equal(normalisedDelta(Number.NaN, -1, 1), 0);
  assert.equal(normalisedDelta(Infinity, -1, 1), 1);
  const half = rampColour([0, 0, 0], 0.5, [0, 0, 1], [1, 1, 1]);
  closeAll(half, [0.5, 0.5, 0.5]);
});

test("applyFrame colours by role at rest, by membrane change when active and flashes spikes", () => {
  const roles = Uint8Array.from([ROLE.OTHER, ROLE.INPUT, ROLE.READOUT, ROLE.OTHER]);
  const colours = new Float32Array(12);
  const sizes = new Float32Array(4);
  applyFrame({ roles, deltas: null, spikes: null, colours, sizes, range: { min: -0.25, max: 0.25 } });
  closeAll(colours.slice(3, 6), ROLE_STYLES[ROLE.INPUT].colour);
  close(sizes[2], ROLE_STYLES[ROLE.READOUT].size);

  applyFrame({ roles, deltas: Float32Array.from([0.25, 0, -1, 0.0625]), spikes: [1], colours, sizes, range: { min: -0.25, max: 0.25 } });
  closeAll(colours.slice(0, 3), RAMP.high);
  closeAll(colours.slice(3, 6), RAMP.flash);
  close(sizes[1], ROLE_STYLES[ROLE.INPUT].size * SPIKE_SIZE_FACTOR);
  closeAll(colours.slice(6, 9), RAMP.low);
  close(sizes[0], ROLE_STYLES[ROLE.OTHER].size * (1 + ACTIVE_SIZE_GAIN));
  close(sizes[3], ROLE_STYLES[ROLE.OTHER].size * (1 + ACTIVE_SIZE_GAIN * 0.25));
  assert.throws(() => applyFrame({ roles, deltas: new Float32Array(3), spikes: null, colours, sizes, range: { min: -1, max: 1 } }));
});

test("decodeFloat32 and decodeFrame read little-endian float32 base64", () => {
  closeAll(decodeFloat32(f32b64([1.5, -0.01, 0])), [1.5, -0.01, 0]);
  assert.throws(() => decodeFloat32(f32b64([1, 2]), 3));
  assert.throws(() => decodeFloat32(Buffer.from([1, 2, 3]).toString("base64")));
  const frame = decodeFrame({ index: 4, step: 9, deltaF32: f32b64([0, 0.2]), spikes: [1] }, 2);
  assert.equal(frame.index, 4);
  assert.equal(frame.step, 9);
  assert.ok(frame.spikeSet.has(1));
  close(frame.deltas[1], 0.2);
});

test("pickNearest returns the point closest to the ray within the tolerance", () => {
  const positions = Float32Array.from([0, 0, 0, 0.05, 0, 0, 0, 0, -1, 2, 2, 2]);
  const origin = [0, 0, 5];
  const direction = [0, 0, -1];
  assert.equal(pickNearest(positions, origin, direction, 0.01), 0); // point 0 and 2 both on the ray: nearer wins
  assert.equal(pickNearest(positions, [0.05, 0, 5], direction, 0.01), 1);
  assert.equal(pickNearest(positions, [1, 1, 5], direction, 0.01), -1);
  assert.equal(pickNearest(positions, [0, 0, -5], [0, 0, -1], 0.01), -1); // behind the ray origin
});

test("describeNeuron and message validation", () => {
  const layout = { ids: ["720575940602977248"], cellTypes: ["ORN_DA1"], sides: ["right"], hasPosition: Uint8Array.from([1]) };
  const lines = describeNeuron(layout, 0, { deltas: Float32Array.from([0.0123]), spikeSet: new Set([0]) });
  assert.deepEqual(lines, ["root 720575940602977248", "ORN_DA1 · right", "Δ membrane +0.0123 mV", "spiked: yes"]);
  assert.ok(isValidMessage({ v: PROTOCOL_VERSION, type: "seek" }));
  assert.ok(!isValidMessage({ v: 2, type: "seek" }));
  assert.ok(!isValidMessage({ type: "seek" }));
  assert.ok(!isValidMessage(null));
});
