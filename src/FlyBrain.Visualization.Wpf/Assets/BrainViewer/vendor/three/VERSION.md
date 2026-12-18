# three.js (vendored)

- Package: `three` from the npm registry, version **0.187.0** (release r187), licence MIT (see `LICENSE`).
- Tarball: `https://registry.npmjs.org/three/-/three-0.187.0.tgz`, integrity
  `sha512-Qiu7R+Cmh8CstZsY1uJOSWnVlfo7ZtNLV7mF8Jltk3LB3AtDu9cRZlcnRKkAk8Y4z6KKw35z7Y7Urd7jWY8etA==`
  (matches the registry metadata; downloaded 2026-12-05).
- Files are copied unchanged from the package. r187 ships no minified build, so the unminified
  `build/three.module.js` (which imports `./three.core.js`) is used; `index.html` maps `three` to it
  with an import map. `controls/OrbitControls.js` is `examples/jsm/controls/OrbitControls.js`.
- The viewer runs offline; nothing is loaded from a CDN.

To update: download a new tarball, copy the same four files, update this table and run the
`.NET` vendor checksum test (`ThreeJsVendorTests`).

| File | Source in package | SHA-256 |
|---|---|---|
| `three.module.js` | `build/three.module.js` | `104f56145899722094556490d787aae0617cc2fc3382f31df02d724ea1aee341` |
| `three.core.js` | `build/three.core.js` | `613e370f76638fdef83926642bf256dc9615684922de1ce1f63a8583e5d78578` |
| `controls/OrbitControls.js` | `examples/jsm/controls/OrbitControls.js` | `e7fca2fe9e7670a828af9b28084669a5909445b7f36f1f26cee9bf8f2961c32c` |
| `LICENSE` | `LICENSE` | `8b378ebe60e2fe500158cb0ac71cb5e8b7d92953c2abcc63a0eb90499653b5bc` |
