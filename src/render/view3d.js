// 3D view: building mesh, GPU-instanced agents (one draw call, or three LOD tiers), floor overlays
// (fire, smoke, density heat-map, route field), desktop orbit / first-person modes and WebXR
// (teleport, controller-ray exit toggling, floating HUD panel, the participant as an obstacle).
// Floor-plan (x, y) in metres maps to world (x, 0, y), y up.

import * as THREE from 'three';
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js';
import { PointerLockControls } from 'three/examples/jsm/controls/PointerLockControls.js';
import { INF } from '../sim/fields.js';

const WALL_H = 2.6, EYE = 1.65;
const tmpColor = new THREE.Color();

export class EvacView {
  constructor(container, { onExitClick, onFloorClick, onHudAction } = {}) {
    this.container = container;
    this.onExitClick = onExitClick; this.onFloorClick = onFloorClick; this.onHudAction = onHudAction;
    this.options = { heat: true, route: false, lod: false, colorBy: 'speed', mode: 'orbit', wallsOpaque: true };
    this.frameTimes = []; this.xrFrames = []; this.lastT = 0;

    const r = this.renderer = new THREE.WebGLRenderer({ antialias: true, powerPreference: 'high-performance', preserveDrawingBuffer: true });
    r.setPixelRatio(Math.min(2, window.devicePixelRatio || 1));
    r.xr.enabled = true; r.xr.setReferenceSpaceType('local-floor');
    container.appendChild(r.domElement);
    r.domElement.className = 'view3d-canvas';
    this.gl = r.getContext();

    this.scene = new THREE.Scene();
    this.scene.background = new THREE.Color(0x10181d);
    this.scene.fog = new THREE.Fog(0x10181d, 60, 260);
    this.camera = new THREE.PerspectiveCamera(55, 1, 0.05, 600);
    this.rig = new THREE.Group(); this.rig.add(this.camera); this.scene.add(this.rig);
    this.scene.add(new THREE.HemisphereLight(0xdfeaf2, 0x30363a, 1.6));
    const sun = new THREE.DirectionalLight(0xffffff, 1.4); sun.position.set(30, 60, 20); this.scene.add(sun);

    this.orbit = new OrbitControls(this.camera, r.domElement);
    this.orbit.enableDamping = true; this.orbit.maxPolarAngle = Math.PI * 0.48;
    this.walk = new PointerLockControls(this.camera, r.domElement);
    this.keys = new Set();
    this.raycaster = new THREE.Raycaster();
    this.pointer = new THREE.Vector2();

    this.onKey = e => { if (e.type === 'keydown') this.keys.add(e.code); else this.keys.delete(e.code); };
    window.addEventListener('keydown', this.onKey); window.addEventListener('keyup', this.onKey);
    r.domElement.addEventListener('pointerdown', e => { this.downAt = [e.clientX, e.clientY]; });
    r.domElement.addEventListener('pointerup', e => this.handleClick(e));
    this.resizeObs = new ResizeObserver(() => this.resize()); this.resizeObs.observe(container);
    this.setupXR();
    this.resize();
  }

  // ------------------------------------------------------------------ scene construction
  setSim(sim) {
    this.sim = sim;
    if (this.world) { this.scene.remove(this.world); this.disposeGroup(this.world); }
    const world = this.world = new THREE.Group(); this.scene.add(world);
    const sc = sim.scene;

    // floor + overlay texture (hazard grid resolution, 0.5 m)
    const hz = sim.hazard;
    this.overlayData = new Uint8Array(hz.w * hz.h * 4);
    this.overlayTex = new THREE.DataTexture(this.overlayData, hz.w, hz.h, THREE.RGBAFormat);
    this.overlayTex.magFilter = THREE.LinearFilter; this.overlayTex.needsUpdate = true;
    const floor = new THREE.Mesh(new THREE.PlaneGeometry(hz.w * hz.cell, hz.h * hz.cell), new THREE.MeshLambertMaterial({ color: 0x8a9aa0 }));
    floor.rotation.x = -Math.PI / 2; floor.position.set(hz.w * hz.cell / 2, 0, hz.h * hz.cell / 2); floor.name = 'floor';
    world.add(floor); this.floor = floor;
    const interior = new THREE.Group();
    for (const rr of sc.interior) {
      const m = new THREE.Mesh(new THREE.PlaneGeometry(rr.x1 - rr.x0, rr.y1 - rr.y0), new THREE.MeshLambertMaterial({ color: 0xd9dfd8 }));
      m.rotation.x = -Math.PI / 2; m.position.set((rr.x0 + rr.x1) / 2, 0.002, (rr.y0 + rr.y1) / 2); interior.add(m);
    }
    world.add(interior);
    const overlay = new THREE.Mesh(new THREE.PlaneGeometry(hz.w * hz.cell, hz.h * hz.cell), new THREE.MeshBasicMaterial({ map: this.overlayTex, transparent: true, depthWrite: false, side: THREE.DoubleSide }));
    overlay.rotation.x = -Math.PI / 2; overlay.position.set(hz.w * hz.cell / 2, 0.01, hz.h * hz.cell / 2);
    // DataTexture row 0 is the bottom (v = 0); flip so overlay row y lines up with floor-plan y
    overlay.scale.y = -1; world.add(overlay);

    // route-field texture at nav resolution
    const nav = sim.nav;
    this.routeData = new Uint8Array(nav.w * nav.h * 4);
    this.routeTex = new THREE.DataTexture(this.routeData, nav.w, nav.h, THREE.RGBAFormat); this.routeTex.needsUpdate = true;
    this.routeMesh = new THREE.Mesh(new THREE.PlaneGeometry(nav.w * nav.cell, nav.h * nav.cell), new THREE.MeshBasicMaterial({ map: this.routeTex, transparent: true, depthWrite: false, opacity: 0.85, side: THREE.DoubleSide }));
    this.routeMesh.rotation.x = -Math.PI / 2; this.routeMesh.scale.y = -1; this.routeMesh.position.set(nav.w * nav.cell / 2, 0.015, nav.h * nav.cell / 2);
    world.add(this.routeMesh); this.routeVersion = -1;

    // walls: one instanced draw of unit boxes
    const wallGeo = new THREE.BoxGeometry(1, 1, 1);
    this.wallMat = new THREE.MeshLambertMaterial({ color: 0x51626b, transparent: true, opacity: 1 });
    const walls = new THREE.InstancedMesh(wallGeo, this.wallMat, sc.walls.length);
    const mtx = new THREE.Matrix4();
    sc.walls.forEach((w, i) => {
      const h = w.x1 - w.x0 > 1 && w.y1 - w.y0 > 1 ? WALL_H : WALL_H; // pillars and walls share height
      mtx.compose(new THREE.Vector3((w.x0 + w.x1) / 2, h / 2, (w.y0 + w.y1) / 2), new THREE.Quaternion(), new THREE.Vector3(w.x1 - w.x0, h, w.y1 - w.y0));
      walls.setMatrixAt(i, mtx);
    });
    walls.name = 'walls'; world.add(walls); this.walls = walls;

    // exits: door slabs (raycast targets) + floating labels
    this.exitMeshes = sc.exits.map(e => {
      const d = e.door, g = new THREE.Group();
      const slab = new THREE.Mesh(new THREE.BoxGeometry(Math.max(0.25, d.x1 - d.x0), WALL_H, Math.max(0.25, d.y1 - d.y0)), new THREE.MeshLambertMaterial({ color: 0x2fbf71, transparent: true, opacity: 0.55, emissive: 0x0a3a20 }));
      slab.position.set((d.x0 + d.x1) / 2, WALL_H / 2, (d.y0 + d.y1) / 2);
      slab.userData.exitId = e.id; g.add(slab);
      const label = makeLabel(e.name, '#ffffff', 'rgba(20,30,36,0.85)');
      label.position.set((d.x0 + d.x1) / 2, WALL_H + 0.5, (d.y0 + d.y1) / 2); g.add(label);
      world.add(g);
      return slab;
    });

    // agents
    this.buildAgents(sim.n);
    this.frameCamera();
    this.updateExits();
  }

  buildAgents(n) {
    if (this.agentGroup) { this.world.remove(this.agentGroup); this.disposeGroup(this.agentGroup); }
    const g = this.agentGroup = new THREE.Group(); this.world.add(g);
    const mat = new THREE.MeshLambertMaterial({ color: 0xffffff });
    const near = new THREE.InstancedMesh(new THREE.CapsuleGeometry(0.3, 1.05, 3, 10), mat, Math.max(1, n));
    const mid = new THREE.InstancedMesh(new THREE.CylinderGeometry(0.3, 0.3, 1.65, 6, 1), mat, Math.max(1, n));
    const farGeo = new THREE.PlaneGeometry(0.6, 1.65);
    const far = new THREE.InstancedMesh(farGeo, new THREE.MeshBasicMaterial({ color: 0xffffff, side: THREE.DoubleSide }), Math.max(1, n));
    for (const m of [near, mid, far]) { m.instanceMatrix.setUsage(THREE.DynamicDrawUsage); m.instanceColor = new THREE.InstancedBufferAttribute(new Float32Array(Math.max(1, n) * 3), 3); m.instanceColor.setUsage(THREE.DynamicDrawUsage); m.frustumCulled = false; m.count = 0; g.add(m); }
    this.tiers = [near, mid, far];
  }

  frameCamera() {
    const sc = this.sim.scene, cx = sc.width / 2, cz = sc.height / 2, span = Math.max(sc.width, sc.height);
    this.camera.position.set(cx, span * 0.85, cz + span * 0.75);
    this.orbit.target.set(cx, 0, cz); this.orbit.update();
    this.rig.position.set(0, 0, 0);
  }

  setMode(mode) {
    this.options.mode = mode;
    if (mode === 'walk') {
      this.orbit.enabled = false;
      const sc = this.sim.scene, e = sc.exits[0];
      const spawn = sc.interior[0];
      this.camera.position.set((spawn.x0 + spawn.x1) / 2, EYE, (spawn.y0 + spawn.y1) / 2);
      this.camera.lookAt((e.door.x0 + e.door.x1) / 2, EYE, (e.door.y0 + e.door.y1) / 2);
      this.walk.lock();
    } else {
      this.walk.unlock(); this.orbit.enabled = true; this.frameCamera();
      if (this.sim) this.sim.user = null;
    }
  }
  setOptions(o) { Object.assign(this.options, o); this.wallMat.opacity = this.options.wallsOpaque ? 1 : 0.35; this.wallMat.depthWrite = this.options.wallsOpaque; }

  // ------------------------------------------------------------------ per-frame update
  updateAgents() {
    const s = this.sim, n = s.n, camPos = new THREE.Vector3(); this.camera.getWorldPosition(camPos);
    const [near, mid, far] = this.tiers, lod = this.options.lod;
    const counts = [0, 0, 0];
    const mats = this.tiers.map(t => t.instanceMatrix.array), cols = this.tiers.map(t => t.instanceColor.array);
    const byDensity = this.options.colorBy === 'density', dens = byDensity ? s.densityGrid().grid : null, dw = Math.ceil(s.scene.width);
    const yaw = Math.atan2(camPos.x, camPos.z);
    for (let i = 0; i < n; i++) {
      if (!s.alive[i]) continue;
      const x = s.px[i], z = s.py[i];
      let tier = 0;
      if (lod) { const d = Math.hypot(x - camPos.x, z - camPos.z, camPos.y); tier = d < 18 ? 0 : d < 45 ? 1 : 2; }
      const k = counts[tier]++, m = mats[tier], o = k * 16, sc = s.rad[i] / 0.3;
      if (tier === 2) {
        const cy = Math.cos(Math.atan2(camPos.x - x, camPos.z - z)), sy = Math.sin(Math.atan2(camPos.x - x, camPos.z - z));
        m[o] = cy * sc; m[o + 1] = 0; m[o + 2] = -sy * sc; m[o + 3] = 0; m[o + 4] = 0; m[o + 5] = 1; m[o + 6] = 0; m[o + 7] = 0; m[o + 8] = sy * sc; m[o + 9] = 0; m[o + 10] = cy * sc; m[o + 11] = 0;
      } else { m[o] = sc; m[o + 1] = 0; m[o + 2] = 0; m[o + 3] = 0; m[o + 4] = 0; m[o + 5] = 1; m[o + 6] = 0; m[o + 7] = 0; m[o + 8] = 0; m[o + 9] = 0; m[o + 10] = sc; m[o + 11] = 0; }
      m[o + 12] = x; m[o + 13] = 0.825; m[o + 14] = z; m[o + 15] = 1;
      let t;
      if (byDensity) t = Math.min(1, dens[Math.min(dens.length - 1, (z | 0) * dw + (x | 0))] / 4);
      else t = Math.min(1, Math.hypot(s.vx[i], s.vy[i]) / 2.0);
      // blue (slow / sparse) -> amber -> red (fast / dense)
      if (t < 0.5) tmpColor.setRGB(0.15 + t * 1.6, 0.55 + t * 0.5, 0.95 - t * 1.4); else tmpColor.setRGB(0.95, 0.8 - (t - 0.5) * 1.3, 0.25 - (t - 0.5) * 0.4);
      const c = cols[tier]; c[k * 3] = tmpColor.r; c[k * 3 + 1] = tmpColor.g; c[k * 3 + 2] = tmpColor.b;
    }
    void yaw;
    this.tiers.forEach((t, j) => { t.count = counts[j]; t.instanceMatrix.needsUpdate = true; t.instanceColor.needsUpdate = true; });
    this.drawCalls = counts.filter(Boolean).length;
    this.tierCounts = counts;
  }

  updateOverlay() {
    const s = this.sim, hz = s.hazard, d = this.overlayData, heat = this.options.heat;
    const dg = heat ? s.densityGrid() : null;
    for (let y = 0; y < hz.h; y++) for (let x = 0; x < hz.w; x++) {
      const id = y * hz.w + x, o = id * 4;
      let r = 0, g = 0, b = 0, a = 0;
      if (heat) {
        const v = dg.grid[Math.min(dg.h - 1, (y * hz.cell) | 0) * dg.w + Math.min(dg.w - 1, (x * hz.cell) | 0)];
        if (v > 0.15) { const t = Math.min(1, v / 4); r = 255; g = 220 - 180 * t; b = 60; a = 40 + 150 * t; }
      }
      const sm = hz.smoke[id];
      if (sm > 0.02) { const t = Math.min(1, sm); r = r * (1 - t) + 70 * t; g = g * (1 - t) + 70 * t; b = b * (1 - t) + 76 * t; a = Math.max(a, 200 * t); }
      const st = hz.state[id];
      if (st === 1) { const fl = 0.75 + 0.25 * Math.sin(performance.now() / 90 + id); r = 255; g = 90 * fl + 40; b = 20; a = 235; }
      else if (st === 2) { r = 40; g = 30; b = 28; a = 220; }
      d[o] = r; d[o + 1] = g; d[o + 2] = b; d[o + 3] = a;
    }
    this.overlayTex.needsUpdate = true;
  }

  updateRouteField() {
    this.routeMesh.visible = this.options.route;
    if (!this.options.route || this.routeVersion === this.sim.routeUpdates) return;
    this.routeVersion = this.sim.routeUpdates;
    const nav = this.sim.nav, d = this.routeData;
    let max = 0; for (let i = 0; i < nav.n; i++) if (nav.dist[i] < INF && nav.dist[i] > max) max = nav.dist[i];
    for (let i = 0; i < nav.n; i++) {
      const o = i * 4, v = nav.dist[i];
      if (v >= INF) { if (nav.sdf[i] > 0.1 && nav.interior[i]) { d[o] = 120; d[o + 1] = 20; d[o + 2] = 140; d[o + 3] = 160; } else d[o + 3] = 0; continue; }
      const t = v / (max || 1), band = (v % 2) < 0.15 ? 0.6 : 1;
      d[o] = (40 + 200 * t) * band; d[o + 1] = (200 - 120 * t) * band; d[o + 2] = (220 - 160 * t) * band; d[o + 3] = 120;
    }
    this.routeTex.needsUpdate = true;
  }

  updateExits() {
    if (!this.exitMeshes) return;
    this.exitMeshes.forEach((m, i) => {
      const open = this.sim.exitOpen[i];
      m.material.color.set(open ? 0x2fbf71 : 0xe0453a); m.material.emissive.set(open ? 0x0a3a20 : 0x4a0a08); m.material.opacity = open ? 0.45 : 0.9;
    });
  }

  walkUpdate(dt) {
    if (this.options.mode !== 'walk' || !this.walk.isLocked) return;
    const speed = (this.keys.has('ShiftLeft') ? 3.0 : 1.4) * dt;
    const fwd = new THREE.Vector3(); this.camera.getWorldDirection(fwd); fwd.y = 0; fwd.normalize();
    const right = new THREE.Vector3().crossVectors(fwd, new THREE.Vector3(0, 1, 0));
    const mv = new THREE.Vector3();
    if (this.keys.has('KeyW')) mv.add(fwd); if (this.keys.has('KeyS')) mv.sub(fwd);
    if (this.keys.has('KeyD')) mv.add(right); if (this.keys.has('KeyA')) mv.sub(right);
    if (mv.lengthSq() > 0) {
      mv.normalize().multiplyScalar(speed);
      const p = this.camera.position, nx = p.x + mv.x, nz = p.z + mv.z, nav = this.sim.nav;
      if (nav.sample(nav.sdf, nx, nz) > 0.3) { p.x = nx; p.z = nz; }
    }
    this.sim.user = { x: this.camera.position.x, y: this.camera.position.z, r: 0.3 };
  }

  render(dtSeconds) {
    if (!this.sim) return;
    const t = performance.now();
    if (this.lastT) { this.frameTimes.push(t - this.lastT); if (this.frameTimes.length > 240) this.frameTimes.shift(); }
    this.lastT = t;
    this.walkUpdate(dtSeconds);
    if (this.renderer.xr.isPresenting) this.xrUpdate();
    else if (this.options.mode === 'orbit') this.orbit.update();
    this.updateAgents();
    this.updateOverlay();
    this.updateRouteField();
    if (this.hud) this.drawHud();
    this.renderer.render(this.scene, this.camera);
  }

  frameStats() {
    const ft = this.renderer.xr.isPresenting ? this.xrFrames : this.frameTimes;
    if (!ft.length) return { meanMs: 0, p95Ms: 0, p99Ms: 0, fps: 0, dropped: 0 };
    const sorted = [...ft].sort((a, b) => a - b), mean = ft.reduce((a, b) => a + b, 0) / ft.length;
    const target = this.xrTargetMs || 1000 / 60;
    return { meanMs: mean, p95Ms: sorted[Math.floor(sorted.length * 0.95)], p99Ms: sorted[Math.floor(sorted.length * 0.99)], fps: 1000 / mean, dropped: ft.filter(v => v > target * 1.5).length / ft.length };
  }

  // ------------------------------------------------------------------ desktop picking
  handleClick(e) {
    if (!this.sim || this.options.mode === 'walk') return;
    if (this.downAt && Math.hypot(e.clientX - this.downAt[0], e.clientY - this.downAt[1]) > 5) return; // was a drag
    const rect = this.renderer.domElement.getBoundingClientRect();
    this.pointer.set(((e.clientX - rect.left) / rect.width) * 2 - 1, -((e.clientY - rect.top) / rect.height) * 2 + 1);
    this.raycaster.setFromCamera(this.pointer, this.camera);
    const hit = this.raycaster.intersectObjects([...this.exitMeshes, this.floor], false)[0];
    if (!hit) return;
    if (hit.object.userData.exitId !== undefined) this.onExitClick?.(hit.object.userData.exitId);
    else if (e.shiftKey) this.onFloorClick?.(hit.point.x, hit.point.z);
  }

  // ------------------------------------------------------------------ WebXR
  setupXR() {
    const r = this.renderer;
    this.controllers = [0, 1].map(i => {
      const c = r.xr.getController(i);
      const line = new THREE.Line(new THREE.BufferGeometry().setFromPoints([new THREE.Vector3(0, 0, 0), new THREE.Vector3(0, 0, -1)]), new THREE.LineBasicMaterial({ color: 0x7fe3ff }));
      line.scale.z = 12; line.name = 'ray'; c.add(line);
      const tip = new THREE.Mesh(new THREE.SphereGeometry(0.04), new THREE.MeshBasicMaterial({ color: 0x7fe3ff })); tip.visible = false; this.scene.add(tip); c.userData.tip = tip;
      c.addEventListener('selectstart', () => this.xrSelect(c));
      c.addEventListener('squeezestart', () => this.onHudAction?.('heat'));
      c.addEventListener('connected', ev => { c.userData.gamepad = ev.data.gamepad; c.userData.hand = ev.data.handedness; });
      this.rig.add(c);
      const grip = r.xr.getControllerGrip(i);
      grip.add(new THREE.Mesh(new THREE.BoxGeometry(0.04, 0.03, 0.12), new THREE.MeshLambertMaterial({ color: 0x2a3640 })));
      this.rig.add(grip);
      return c;
    });
    // floating HUD panel (canvas texture), placed in front of the user when a session starts
    this.hudCanvas = document.createElement('canvas'); this.hudCanvas.width = 1024; this.hudCanvas.height = 640;
    this.hudTex = new THREE.CanvasTexture(this.hudCanvas);
    this.hud = new THREE.Mesh(new THREE.PlaneGeometry(1.0, 0.625), new THREE.MeshBasicMaterial({ map: this.hudTex, transparent: true }));
    this.hud.visible = false; this.hud.name = 'hud'; this.rig.add(this.hud);
    this.hudButtons = [
      { id: 'run', label: 'Run / pause', x: 40, y: 470, w: 220, h: 120 },
      { id: 'heat', label: 'Heat-map', x: 280, y: 470, w: 220, h: 120 },
      { id: 'fire', label: 'Fire', x: 520, y: 470, w: 220, h: 120 },
      { id: 'reset', label: 'Reset', x: 760, y: 470, w: 220, h: 120 },
    ];
    r.xr.addEventListener('sessionstart', () => {
      this.xrFrames = [];
      const sc = this.sim.scene, sp = sc.interior[0];
      // stand inside the building, near the middle of the first interior region
      this.rig.position.set((sp.x0 + sp.x1) / 2, 0, (sp.y0 + sp.y1) / 2 + 2);
      this.hud.visible = true; this.hud.position.set(0, 1.35, -1.1); this.hud.rotation.set(-0.25, 0, 0);
      const session = r.xr.getSession();
      const rate = session.frameRate; this.xrTargetMs = rate ? 1000 / rate : 1000 / 72;
      this.orbit.enabled = false;
    });
    r.xr.addEventListener('sessionend', () => { this.hud.visible = false; this.rig.position.set(0, 0, 0); this.orbit.enabled = true; this.frameCamera(); if (this.sim) this.sim.user = null; });
  }

  async enterXR() {
    if (!navigator.xr) throw new Error('WebXR is not available in this browser');
    const ok = await navigator.xr.isSessionSupported('immersive-vr');
    if (!ok) throw new Error('immersive-vr sessions are not supported on this device');
    const session = await navigator.xr.requestSession('immersive-vr', { optionalFeatures: ['local-floor', 'bounded-floor'] });
    await this.renderer.xr.setSession(session);
    try { if (session.supportedFrameRates?.includes(90)) await session.updateTargetFrameRate(90); } catch { /* optional */ }
    return session;
  }

  xrRayHit(c) {
    const m = new THREE.Matrix4().extractRotation(c.matrixWorld);
    this.raycaster.ray.origin.setFromMatrixPosition(c.matrixWorld);
    this.raycaster.ray.direction.set(0, 0, -1).applyMatrix4(m);
    return this.raycaster.intersectObjects([this.hud, ...this.exitMeshes, this.floor], false)[0];
  }
  xrSelect(c) {
    const hit = this.xrRayHit(c); if (!hit) return;
    if (hit.object === this.hud) {
      const u = hit.uv.x * this.hudCanvas.width, v = (1 - hit.uv.y) * this.hudCanvas.height;
      const b = this.hudButtons.find(bt => u >= bt.x && u <= bt.x + bt.w && v >= bt.y && v <= bt.y + bt.h);
      if (b) this.onHudAction?.(b.id);
    } else if (hit.object.userData.exitId !== undefined) this.onExitClick?.(hit.object.userData.exitId);
    else if (hit.object === this.floor) {
      // teleport: move the rig so the user's head lands on the hit point (only onto free floor)
      const nav = this.sim.nav; if (nav.sample(nav.sdf, hit.point.x, hit.point.z) < 0.35) return;
      const head = new THREE.Vector3(); this.camera.getWorldPosition(head);
      this.rig.position.x += hit.point.x - head.x; this.rig.position.z += hit.point.z - head.z;
    }
  }
  xrUpdate() {
    const t = performance.now();
    if (this.lastXR) { this.xrFrames.push(t - this.lastXR); if (this.xrFrames.length > 2000) this.xrFrames.shift(); }
    this.lastXR = t;
    for (const c of this.controllers) {
      const hit = this.xrRayHit(c), tip = c.userData.tip;
      tip.visible = !!hit; if (hit) tip.position.copy(hit.point);
      c.getObjectByName('ray').scale.z = hit ? hit.distance : 12;
      // snap turn on thumbstick
      const gp = c.userData.gamepad;
      if (gp && gp.axes.length >= 4) {
        const ax = gp.axes[2];
        if (Math.abs(ax) > 0.7 && !c.userData.turned) { this.rig.rotateY(ax > 0 ? -Math.PI / 6 : Math.PI / 6); c.userData.turned = true; }
        else if (Math.abs(ax) < 0.3) c.userData.turned = false;
      }
    }
    const head = new THREE.Vector3(); this.camera.getWorldPosition(head);
    this.sim.user = { x: head.x, y: head.z, r: 0.3 }; // inject the participant as a static agent
  }
  drawHud() {
    if (!this.hud.visible) return;
    const now = performance.now(); if (this.lastHud && now - this.lastHud < 150) return; this.lastHud = now;
    const c = this.hudCanvas.getContext('2d'), s = this.sim, m = s.metrics(), fs = this.frameStats();
    c.clearRect(0, 0, 1024, 640);
    c.fillStyle = 'rgba(14,22,27,0.88)'; roundRect(c, 0, 0, 1024, 640, 36); c.fill();
    c.fillStyle = '#7fe3ff'; c.font = 'bold 44px system-ui'; c.fillText('Evacuation status', 40, 70);
    c.fillStyle = '#fff'; c.font = '36px system-ui';
    c.fillText(`Time ${m.time.toFixed(1)} s   Evacuated ${m.evacuated} / ${m.agents}`, 40, 140);
    c.fillText(`Casualty flags ${m.casualties}   Burning cells ${m.burning}`, 40, 195);
    c.fillText(`Frame ${fs.meanMs.toFixed(1)} ms   p95 ${fs.p95Ms?.toFixed(1)} ms   dropped ${(fs.dropped * 100).toFixed(1)}%`, 40, 250);
    c.fillText(m.exitOpen.map((o, i) => `${s.scene.exits[i].name.split(' ')[0]} ${o ? 'open' : 'CLOSED'}`).join('   '), 40, 305);
    if (m.noRoute) { c.fillStyle = '#ff7a6b'; c.fillText('No route: every exit is closed', 40, 360); }
    c.font = 'bold 34px system-ui';
    for (const b of this.hudButtons) { c.fillStyle = '#1f6f8b'; roundRect(c, b.x, b.y, b.w, b.h, 20); c.fill(); c.fillStyle = '#fff'; c.fillText(b.label, b.x + 18, b.y + 72); }
    c.fillStyle = '#9fb3bd'; c.font = '26px system-ui'; c.fillText('Trigger: toggle exit / teleport / press   Grip: heat-map   Stick: turn', 40, 440);
    this.hudTex.needsUpdate = true;
  }

  // ------------------------------------------------------------------ housekeeping
  resize() {
    const w = this.container.clientWidth || 800, h = this.container.clientHeight || 500;
    this.renderer.setSize(w, h, false); this.camera.aspect = w / h; this.camera.updateProjectionMatrix();
  }
  snapshot() { return this.renderer.domElement.toDataURL('image/png'); }
  disposeGroup(g) { g.traverse(o => { o.geometry?.dispose?.(); if (o.material) (Array.isArray(o.material) ? o.material : [o.material]).forEach(m => { m.map?.dispose?.(); m.dispose?.(); }); }); }
  destroy() {
    window.removeEventListener('keydown', this.onKey); window.removeEventListener('keyup', this.onKey);
    this.resizeObs.disconnect(); this.renderer.setAnimationLoop(null); this.renderer.dispose(); this.renderer.domElement.remove();
  }
}

function roundRect(c, x, y, w, h, r) { c.beginPath(); c.moveTo(x + r, y); c.arcTo(x + w, y, x + w, y + h, r); c.arcTo(x + w, y + h, x, y + h, r); c.arcTo(x, y + h, x, y, r); c.arcTo(x, y, x + w, y, r); c.closePath(); }
function makeLabel(text, fg, bg) {
  const cv = document.createElement('canvas'); cv.width = 256; cv.height = 96;
  const c = cv.getContext('2d'); c.fillStyle = bg; roundRect(c, 0, 0, 256, 96, 18); c.fill();
  c.fillStyle = fg; c.font = 'bold 40px system-ui'; c.textAlign = 'center'; c.fillText(text.split(' ')[0], 128, 62);
  const sp = new THREE.Sprite(new THREE.SpriteMaterial({ map: new THREE.CanvasTexture(cv), depthTest: false }));
  sp.scale.set(1.6, 0.6, 1); return sp;
}
