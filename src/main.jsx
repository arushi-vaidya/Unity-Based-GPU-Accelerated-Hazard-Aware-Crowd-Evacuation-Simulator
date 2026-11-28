import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { Activity, BarChart3, Camera, ClipboardList, Cpu, DoorClosed, DoorOpen, Download, Flame, FolderOpen, Gauge, Glasses, Pause, Play, RotateCcw, StepForward, Wind } from 'lucide-react';
import { Simulation, VARIANTS, DEFAULT_PARAMS } from './sim/engine.js';
import { SCENE_LIST, buildScene, registerScene } from './sim/scenes.js';
import { WebGpuSim } from './gpu/webgpuSim.js';
import { EvacView } from './render/view3d.js';
import { createWorkerPool } from './sim/workerClient.js';
import { runGpuScaling, runAgreement, summariseAgreement, runFlowLatency, maxAgentsAt, gpuLabel } from './experiments/gpuExperiments.js';
import { linePlot } from '../tools/lib/svgplot.mjs';
import './app.css';

const API = '/api';
const fmtT = t => (t === null || t === undefined ? '--' : `${Math.floor(t / 60)}:${(t % 60).toFixed(1).padStart(4, '0')}`);
const post = (path, body) => fetch(`${API}${path}`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) }).then(async r => { const j = await r.json(); if (!r.ok) throw new Error(j.error || r.statusText); return j; });

const DEFAULTS = { scene: 'B', doorWidth: 1.2, agents: 800, density: 'uniform', seed: 1, variant: 'counting', backend: 'cpu', workgroup: 128, fire: false, smoke: false, fireP: DEFAULT_PARAMS.fireSpreadP, v0: DEFAULT_PARAMS.v0, heat: true, route: false, lod: false, colorBy: 'speed', walls: true, mode: 'orbit' };
const sceneKey = st => [st.scene, st.doorWidth, st.agents, st.density, st.seed, st.v0].join('|');
const STUDY = { scene: 'B', agents: 600, seed: 42, fire: true, smoke: false, minutes: 3 };

function Field({ label, children, hint }) { return <label className="field"><span>{label}{hint && <em>{hint}</em>}</span>{children}</label>; }
function Toggle({ label, value, onChange, icon }) { return <button className={`toggle ${value ? 'on' : ''}`} onClick={() => onChange(!value)} aria-pressed={value} aria-label={label}>{icon}<span>{label}</span><i /></button>; }
function Stat({ label, value, sub, tone }) { return <div className={`stat ${tone || ''}`}><span>{label}</span><b>{value}</b>{sub && <small>{sub}</small>}</div>; }
function Svg({ markup }) { return <div className="svg-plot" dangerouslySetInnerHTML={{ __html: markup }} />; }

function App() {
  const hostRef = useRef(null), viewRef = useRef(null), simRef = useRef(null), gpuRef = useRef(null), workersRef = useRef(null);
  const runningRef = useRef(false), wallStartRef = useRef(0), simStartRef = useRef(0), historyRef = useRef([]);
  const [s, setS] = useState(DEFAULTS);
  const [m, setM] = useState(null);
  const [running, setRunning] = useState(false);
  const [tab, setTab] = useState('live');
  const [env, setEnv] = useState({ api: false, gpu: null, xr: false, gpuName: '' });
  const [notice, setNotice] = useState('');
  const [study, setStudy] = useState(null); // active study session state
  const settingsRef = useRef(s); settingsRef.current = s;

  // ---------------------------------------------------------------- environment probes
  useEffect(() => {
    const probe = () => fetch(`${API}/health`).then(r => setEnv(e => (e.api === r.ok ? e : { ...e, api: r.ok }))).catch(() => setEnv(e => (e.api ? { ...e, api: false } : e)));
    probe(); const healthTimer = setInterval(probe, 5000);
    // floor plans exported from the Unity project (data/scenes), e.g. the user's EvacuationBuilding
    fetch(`${API}/scenes/custom`).then(r => r.json()).then(d => { for (const sc of d.scenes || []) { registerScene(sc); if (!SCENE_LIST.some(o => o.id === sc.id)) SCENE_LIST.push({ id: sc.id, label: `${sc.name} (from Unity)` }); } setEnv(e => ({ ...e, customScenes: (d.scenes || []).length })); }).catch(() => {});
    WebGpuSim.isAvailable().then(ok => setEnv(e => ({ ...e, gpu: ok })));
    navigator.xr?.isSessionSupported('immersive-vr').then(ok => setEnv(e => ({ ...e, xr: ok }))).catch(() => {});
    workersRef.current = createWorkerPool();
    if (import.meta.env.DEV) window.__evac = { simRef, gpuRef, viewRef, workersRef };
    return () => { clearInterval(healthTimer); workersRef.current?.terminate(); };
  }, []);

  // ---------------------------------------------------------------- view + loop
  useEffect(() => {
    const view = viewRef.current = new EvacView(hostRef.current, {
      onExitClick: id => toggleExit(id),
      onFloorClick: (x, y) => { simRef.current?.igniteAt(x, y); setS(o => ({ ...o, fire: true })); },
      onHudAction: a => { if (a === 'run') setRunningBoth(!runningRef.current); if (a === 'heat') setS(o => ({ ...o, heat: !o.heat })); if (a === 'fire') setS(o => ({ ...o, fire: !o.fire })); if (a === 'reset') rebuild(); },
    });
    let last = performance.now(), lastUi = 0;
    view.renderer.setAnimationLoop(t => {
      const sim = simRef.current; if (!sim) return;
      const dt = Math.min(0.1, (t - last) / 1000); last = t;
      if (runningRef.current) {
        try { if (gpuRef.current) gpuRef.current.frame(dt); else sim.advance(dt); }
        catch (err) { setNotice(`Simulation error: ${err.message}`); setRunningBoth(false); }
        if (sim.time - (historyRef.current.at(-1)?.[0] ?? -1) >= 0.5) historyRef.current.push([sim.time, sim.evacuated, sim.casualties]);
      }
      view.render(dt);
      if (t - lastUi > 200) { lastUi = t; publishMetrics(); }
    });
    rebuild();
    return () => view.destroy();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const publishMetrics = () => {
    const sim = simRef.current, view = viewRef.current; if (!sim || !view) return;
    const met = sim.metrics(), fs = view.frameStats();
    const wall = (performance.now() - wallStartRef.current) / 1000;
    const stepMs = gpuRef.current ? null : sim.timing.step / Math.max(1, sim.steps);
    setM({ ...met, frame: fs, stepMs, rtf: runningRef.current && wall > 0.5 ? (sim.time - simStartRef.current) / wall : null, drawCalls: view.drawCalls, tiers: view.tierCounts, history: [...historyRef.current], gpu: !!gpuRef.current, xr: view.renderer.xr.isPresenting, unreachable: sim.unreachable() });
  };

  const setRunningBoth = v => { runningRef.current = v; setRunning(v); wallStartRef.current = performance.now(); simStartRef.current = simRef.current?.time || 0; };

  // ---------------------------------------------------------------- (re)build simulation
  const builtKey = useRef('');
  const rebuild = useCallback(async (over = {}) => {
    const st = { ...settingsRef.current, ...over };
    builtKey.current = sceneKey(st);
    setRunningBoth(false);
    gpuRef.current?.destroy(); gpuRef.current = null;
    const sim = new Simulation({ scene: st.scene, sceneOptions: st.scene === 'A' ? { doorWidth: st.doorWidth } : {}, agents: st.agents, density: st.density, seed: st.seed, variant: st.variant, fire: st.fire, smoke: st.smoke, exitOpen: over.exitOpen, params: { fireSpreadP: st.fireP, v0: st.v0 } });
    simRef.current = sim; historyRef.current = [[0, 0, 0]];
    sim.on((type, data) => { if (type === 'exit' || type === 'routes') viewRef.current?.updateExits(); if (type === 'exit') setNotice(`${sim.scene.exits[data.id].name} ${data.open ? 'opened' : 'closed'} - routes rebuilt in ${data.routeMs.toFixed(1)} ms`); });
    viewRef.current.setSim(sim);
    viewRef.current.setOptions({ heat: st.heat, route: st.route, lod: st.lod, colorBy: st.colorBy, wallsOpaque: st.walls });
    if (st.backend === 'webgpu') await attachGpu(sim, st.workgroup);
    publishMetrics();
    return sim;
  }, []);

  const attachGpu = async (sim, wg) => {
    try { const g = await WebGpuSim.create(sim, { workgroupSize: wg }); if (simRef.current !== sim) { g.destroy(); return; } gpuRef.current = g; setEnv(e => ({ ...e, gpuName: gpuLabel(g) })); setNotice(`WebGPU backend active on ${gpuLabel(g)}`); }
    catch (err) { setNotice(`WebGPU unavailable (${err.message}); CPU reference active`); setS(o => ({ ...o, backend: 'cpu' })); }
  };

  // settings that rebuild the scenario
  const first = useRef(true);
  useEffect(() => { if (first.current) { first.current = false; return; } if (sceneKey(s) !== builtKey.current) rebuild(); }, [s.scene, s.doorWidth, s.agents, s.density, s.seed, s.v0]);
  // settings applied live
  useEffect(() => { const sim = simRef.current; if (!sim) return; sim.opts.variant = s.variant; }, [s.variant]);
  useEffect(() => { const sim = simRef.current; if (!sim || first.current) return; if (s.backend === 'webgpu' && !gpuRef.current) attachGpu(sim, s.workgroup); if (s.backend === 'cpu' && gpuRef.current) { gpuRef.current.destroy(); gpuRef.current = null; setNotice('CPU reference active'); } }, [s.backend]);
  useEffect(() => { const sim = simRef.current; if (!sim || s.backend !== 'webgpu' || !gpuRef.current) return; gpuRef.current.destroy(); gpuRef.current = null; attachGpu(sim, s.workgroup); }, [s.workgroup]);
  useEffect(() => { const sim = simRef.current; if (!sim) return; if (sim.fireOn !== s.fire) sim.setFire(s.fire); if (gpuRef.current) gpuRef.current.hazDirty = true; }, [s.fire]);
  useEffect(() => { const sim = simRef.current; if (!sim) return; sim.setSmoke(s.smoke); }, [s.smoke]);
  useEffect(() => { const sim = simRef.current; if (sim) sim.p.fireSpreadP = s.fireP; }, [s.fireP]);
  useEffect(() => { viewRef.current?.setOptions({ heat: s.heat, route: s.route, lod: s.lod, colorBy: s.colorBy, wallsOpaque: s.walls }); }, [s.heat, s.route, s.lod, s.colorBy, s.walls]);
  useEffect(() => { viewRef.current?.setMode(s.mode); }, [s.mode]);

  const set = (k, v) => setS(o => ({ ...o, [k]: v }));
  const toggleExit = id => {
    const sim = simRef.current; if (!sim) return;
    sim.toggleExit(id);
    setStudy(st => (st && st.phase === 'task' ? { ...st, edits: st.edits + 1, editLog: [...st.editLog, { t: +sim.time.toFixed(2), exit: id, open: sim.exitOpen[id] }] } : st));
  };
  const step = () => { const sim = simRef.current; if (gpuRef.current) { gpuRef.current.run(1); gpuRef.current.flush().then(publishMetrics); } else { sim.step(); publishMetrics(); } };
  const enterXR = async () => { try { await viewRef.current.enterXR(); } catch (e) { setNotice(e.message); } };
  const snapshot = () => { const a = document.createElement('a'); a.download = `evacuation-${s.scene}-${simRef.current.time.toFixed(0)}s.png`; a.href = viewRef.current.snapshot(); a.click(); };

  const sceneInfo = useMemo(() => buildScene(s.scene, s.scene === 'A' ? { doorWidth: s.doorWidth } : {}), [s.scene, s.doorWidth]);

  return <div className="app">
    <header className="top">
      <div className="brand"><span className="mark">EV</span><div><b>Hazard-Aware Crowd Evacuation</b><small>Social-force simulator · WebGPU compute · WebXR</small></div></div>
      <div className="pills">
        <span className={`pill ${env.api ? 'ok' : ''}`}>{env.api ? 'API online' : 'API offline'}</span>
        <span className={`pill ${m?.gpu ? 'ok' : env.gpu ? '' : 'warn'}`}>{m?.gpu ? `WebGPU · ${env.gpuName}` : env.gpu ? 'WebGPU available' : env.gpu === false ? 'No WebGPU' : 'Probing GPU'}</span>
        <button className={`xr ${env.xr ? '' : 'disabled'}`} onClick={enterXR} title={env.xr ? 'Enter immersive VR' : 'No immersive-vr device detected'}><Glasses size={16} />Enter VR</button>
      </div>
    </header>
    <main className="layout">
      <aside className="side">
        <section><h3>Scenario</h3>
          <Field label="Floor plan"><select value={s.scene} onChange={e => set('scene', e.target.value)}>{SCENE_LIST.map(o => <option key={o.id} value={o.id}>{o.label}</option>)}</select></Field>
          {s.scene === 'A' && <Field label="Door width" hint={`${s.doorWidth.toFixed(1)} m`}><input type="range" min="0.8" max="2.0" step="0.1" value={s.doorWidth} onChange={e => set('doorWidth', +e.target.value)} /></Field>}
          <div className="row2">
            <Field label="Agents" hint={m && m.agents !== m.requested ? `placed ${m.agents}` : ''}><input type="number" min="10" max={sceneInfo.maxAgents} step="50" value={s.agents} onChange={e => set('agents', Math.max(10, Math.min(sceneInfo.maxAgents, +e.target.value || 10)))} /></Field>
            <Field label="Seed"><input type="number" min="1" value={s.seed} onChange={e => set('seed', Math.max(1, +e.target.value || 1))} /></Field>
          </div>
          <div className="row2">
            <Field label="Spawn"><select value={s.density} onChange={e => set('density', e.target.value)}><option value="uniform">Uniform</option><option value="packed">Packed at exits</option></select></Field>
            <Field label="Desired speed" hint={`${s.v0.toFixed(1)} m/s`}><input type="range" min="0.6" max="5" step="0.1" value={s.v0} onChange={e => set('v0', +e.target.value)} /></Field>
          </div>
        </section>
        <section><h3>Compute</h3>
          <Field label="Neighbour search"><select value={s.variant} onChange={e => set('variant', e.target.value)}>{Object.entries(VARIANTS).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</select></Field>
          <div className="row2">
            <Field label="Backend"><select value={s.backend} onChange={e => set('backend', e.target.value)}><option value="cpu">CPU reference</option><option value="webgpu" disabled={env.gpu === false}>WebGPU</option></select></Field>
            <Field label="Workgroup"><select value={s.workgroup} onChange={e => set('workgroup', +e.target.value)} disabled={s.backend !== 'webgpu'}>{[64, 128, 256, 512].map(v => <option key={v}>{v}</option>)}</select></Field>
          </div>
        </section>
        <section><h3>Hazard</h3>
          <div className="toggles"><Toggle label="Fire" icon={<Flame size={15} />} value={s.fire} onChange={v => set('fire', v)} /><Toggle label="Smoke" icon={<Wind size={15} />} value={s.smoke} onChange={v => set('smoke', v)} /></div>
          <Field label="Ignition probability p" hint={s.fireP.toFixed(3)}><input type="range" min="0.01" max="0.3" step="0.005" value={s.fireP} onChange={e => set('fireP', +e.target.value)} /></Field>
          <p className="hint">Shift-click the floor to start a fire there.</p>
        </section>
        <section><h3>View</h3>
          <div className="seg">{[['orbit', 'Overview'], ['walk', 'First person']].map(([k, l]) => <button key={k} className={s.mode === k ? 'on' : ''} onClick={() => set('mode', k)}>{l}</button>)}</div>
          <div className="toggles"><Toggle label="Heat-map" value={s.heat} onChange={v => set('heat', v)} /><Toggle label="Route field" value={s.route} onChange={v => set('route', v)} /><Toggle label="LOD tiers" value={s.lod} onChange={v => set('lod', v)} /><Toggle label="Solid walls" value={s.walls} onChange={v => set('walls', v)} /></div>
          <Field label="Colour agents by"><select value={s.colorBy} onChange={e => set('colorBy', e.target.value)}><option value="speed">Speed</option><option value="density">Local density</option></select></Field>
          {s.mode === 'walk' && <p className="hint">Click the view to look around, WASD to walk, Shift to run, Esc to release. You are an obstacle the crowd avoids.</p>}
        </section>
      </aside>

      <section className="stage">
        <div className="viewport" ref={hostRef}>
          <div className="chips">
            <span className={`chip ${running ? 'live' : ''}`}>{running ? 'RUNNING' : 'PAUSED'} · {m?.gpu ? 'WebGPU' : 'CPU'} · {VARIANTS[s.variant]}</span>
            {m?.noRoute && <span className="chip danger">No route: every exit is closed</span>}
            {m?.capHit && running && <span className="chip warn">Slower than real time (step cap reached)</span>}
            {m?.unreachable > 0 && !m?.noRoute && <span className="chip warn">{m.unreachable} agents cut off</span>}
          </div>
          {notice && <div className="notice" onClick={() => setNotice('')}>{notice}</div>}
        </div>
        <div className="transport">
          <button className="primary" onClick={() => setRunningBoth(!running)}>{running ? <Pause size={16} /> : <Play size={16} />}{running ? 'Pause' : 'Run'}</button>
          <button onClick={step} disabled={running}><StepForward size={16} />Step</button>
          <button onClick={() => rebuild()}><RotateCcw size={16} />Reset</button>
          <button onClick={snapshot}><Camera size={16} />Snapshot</button>
          <div className="exits">{sceneInfo.exits.map((e, i) => { const open = m?.exitOpen?.[i] ?? true; return <button key={e.id} className={`exit ${open ? 'open' : 'closed'}`} onClick={() => toggleExit(i)} title={`${open ? 'Close' : 'Open'} ${e.name}`} aria-label={`${e.name} ${open ? 'open' : 'closed'}: toggle`}>{open ? <DoorOpen size={15} /> : <DoorClosed size={15} />}{e.name}<small>{m?.exitCounts?.[i] ?? 0}</small></button>; })}</div>
        </div>
      </section>

      <aside className="panel">
        <nav className="tabs">{[['live', 'Live', Activity], ['experiments', 'Experiments', BarChart3], ['study', 'Study', ClipboardList], ['results', 'Results', FolderOpen]].map(([k, l, I]) => <button key={k} className={tab === k ? 'on' : ''} onClick={() => setTab(k)}><I size={15} />{l}</button>)}</nav>
        {tab === 'live' && <LivePanel m={m} scene={sceneInfo} />}
        {tab === 'experiments' && <ExperimentsPanel env={env} workers={workersRef} viewRef={viewRef} simRef={simRef} settings={s} setNotice={setNotice} />}
        {tab === 'study' && <StudyPanel study={study} setStudy={setStudy} simRef={simRef} viewRef={viewRef} rebuild={rebuild} setS={setS} setRunning={setRunningBoth} workers={workersRef} env={env} m={m} enterXR={enterXR} />}
        {tab === 'results' && <ResultsPanel env={env} />}
      </aside>
    </main>
  </div>;
}

// ------------------------------------------------------------------ live telemetry
function LivePanel({ m, scene }) {
  if (!m) return <div className="pad muted">Building scene...</div>;
  const f = m.frame, pct = m.agents ? (m.evacuated / m.agents) * 100 : 0;
  const curve = m.history.length > 1 ? linePlot([{ name: 'evacuated', points: m.history.map(h => [h[0], h[1]]) }, ...(m.casualties ? [{ name: 'casualty flags', points: m.history.map(h => [h[0], h[2]]) }] : [])], { title: '', xLabel: 'simulated time (s)', yLabel: 'agents' }) : null;
  return <div className="pad">
    <div className="progress"><i style={{ width: `${pct}%` }} /><span>{m.evacuated} / {m.agents} evacuated ({pct.toFixed(0)}%)</span></div>
    <div className="stats">
      <Stat label="Simulated time" value={fmtT(m.time)} sub={`${m.steps} steps of ${DEFAULT_PARAMS.dt * 1000} ms`} />
      <Stat label="Evacuation time" value={fmtT(m.evacuationTime)} sub={m.evacuationTime ? 'all agents out' : 'in progress'} tone={m.evacuationTime ? 'good' : ''} />
      <Stat label="Frame" value={`${f.meanMs.toFixed(1)} ms`} sub={`${f.fps.toFixed(0)} FPS · p95 ${(f.p95Ms || 0).toFixed(1)} ms`} tone={f.meanMs > 16.7 ? 'warn' : ''} />
      <Stat label="Sim step" value={m.stepMs === null ? 'GPU' : `${m.stepMs.toFixed(3)} ms`} sub={m.stepMs === null ? 'async; see Experiments' : 'CPU mean per step'} />
      <Stat label="Real-time factor" value={m.rtf ? `${m.rtf.toFixed(2)}x` : '--'} sub="sim s per wall s" tone={m.rtf && m.rtf < 0.95 ? 'warn' : ''} />
      <Stat label="Casualty flags" value={m.casualties} sub="model assumption" tone={m.casualties ? 'danger' : ''} />
      <Stat label="Burning cells" value={m.burning} sub={`${m.hazardUpdates} hazard steps`} />
      <Stat label="Route updates" value={m.routeUpdates} sub={`last ${m.lastRouteMs.toFixed(1)} ms`} />
      <Stat label="Draw calls (agents)" value={m.drawCalls} sub={m.tiers ? `tiers ${m.tiers.join(' / ')}` : ''} />
      <Stat label="Cell occupancy" value={m.occupancy.max || '--'} sub={m.occupancy.mean ? `mean ${m.occupancy.mean.toFixed(2)} (counting grid)` : 'counting grid only'} />
    </div>
    <h4>Evacuation curve</h4>
    {curve ? <Svg markup={curve} /> : <p className="muted">Run the simulation to plot the curve.</p>}
    <h4>Exit flow</h4>
    <div className="bars">{scene.exits.map((e, i) => { const c = m.exitCounts[i] || 0, max = Math.max(1, ...m.exitCounts); return <div key={i} className="bar"><span>{e.name}</span><div><i style={{ width: `${(c / max) * 100}%` }} className={m.exitOpen[i] ? '' : 'closed'} /></div><b>{c}</b></div>; })}</div>
  </div>;
}

// ------------------------------------------------------------------ experiments
function ExperimentsPanel({ env, workers, viewRef, simRef, settings, setNotice }) {
  const [cfg, setCfg] = useState({ Ns: '1000,2000,5000,10000,20000,50000,100000', variants: { brute: true, sorted: true, counting: true }, densities: { uniform: true, packed: true }, seeds: 1, steps: 300 });
  const [busy, setBusy] = useState(null), [progress, setProgress] = useState(null), [out, setOut] = useState({});
  const stop = useRef(false);
  const save = async (kind, name, rows, meta) => {
    if (!env.api) return 'API offline: results not saved';
    const r = kind === 'bench' ? await post('/bench', { name, rows, meta }) : await post('/table', { name, rows, meta });
    return `saved experiments/results/${r.file} (${r.rows} rows)`;
  };
  const run = async (id, fn) => {
    if (busy) return; setBusy(id); stop.current = false; setProgress(null);
    try { const res = await fn(); setOut(o => ({ ...o, [id]: res })); }
    catch (e) { setOut(o => ({ ...o, [id]: { error: e.message } })); }
    finally { setBusy(null); setProgress(null); }
  };
  const e1 = () => run('e1', async () => {
    const Ns = cfg.Ns.split(',').map(v => parseInt(v, 10)).filter(v => v > 0);
    const rows = await runGpuScaling({ Ns, variants: Object.keys(cfg.variants).filter(k => cfg.variants[k]), densities: Object.keys(cfg.densities).filter(k => cfg.densities[k]), seeds: Array.from({ length: cfg.seeds }, (_, i) => 101 + i * 102), steps: cfg.steps, onProgress: setProgress, shouldStop: () => stop.current });
    const saved = await save('bench', 'web_e1_scaling_webgpu', rows, { experiment: 'E1/E3', gpu: gpuLabel(), userAgent: navigator.userAgent });
    return { rows, saved };
  });
  const e4 = () => run('e4', async () => {
    const rows = await runGpuScaling({ Ns: [20000], variants: ['sorted', 'counting'], densities: ['uniform'], seeds: [101], workgroupSizes: [64, 128, 256, 512], steps: cfg.steps, onProgress: setProgress, shouldStop: () => stop.current });
    const saved = await save('bench', 'web_e4_workgroup_webgpu', rows, { experiment: 'E4 block size', gpu: gpuLabel() });
    return { rows, saved };
  });
  const o1 = () => run('o1', async () => {
    const rows = await runAgreement({ workers: workers.current, onProgress: setProgress, shouldStop: () => stop.current });
    const summary = summariseAgreement(rows);
    const saved = await save('table', 'web_o1_cpu_gpu_agreement', rows, { experiment: 'O1', summary });
    return { rows, summary, saved };
  });
  const o7 = () => run('o7', async () => { const rows = await runFlowLatency({ onProgress: setProgress }); return { rows, saved: await save('table', 'web_o7_route_latency_gpu', rows, { experiment: 'O7' }) }; });
  const e5 = () => run('e5', async () => {
    const view = viewRef.current, rows = [];
    for (const lod of [false, true]) {
      view.setOptions({ lod }); view.frameTimes = []; view.xrFrames = [];
      setProgress({ done: lod ? 2 : 1, total: 2, label: `capturing 8 s, LOD ${lod ? 'on' : 'off'}` });
      await new Promise(r => setTimeout(r, 8000));
      const f = view.frameStats();
      rows.push({ scene: settings.scene, agents: simRef.current.n, backend: settings.backend, lod, xr: view.renderer.xr.isPresenting, mean_frame_ms: f.meanMs, p95_ms: f.p95Ms, p99_ms: f.p99Ms, fps: f.fps, dropped_frac: f.dropped, agent_draw_calls: view.drawCalls, viewport: `${view.renderer.domElement.width}x${view.renderer.domElement.height}`, gpu: gpuLabel() });
    }
    view.setOptions({ lod: settings.lod });
    return { rows, saved: await save('table', `web_e5_render_${settings.scene}_${simRef.current.n}`, rows, { experiment: 'E5', note: 'run the simulation while capturing for a loaded measurement' }) };
  });
  const e1res = out.e1?.rows, budgets = e1res ? [[16.7, 60], [11.1, 90]].map(([b, fps]) => ({ fps, list: maxAgentsAt(e1res, b, fps) })) : null;
  const plot = rows => linePlot([...new Set(rows.map(r => `${r.variant} ${r.density}`))].map(k => ({ name: k, points: [...new Set(rows.filter(r => `${r.variant} ${r.density}` === k).map(r => r.agents))].map(n => { const v = rows.filter(r => `${r.variant} ${r.density}` === k && r.agents === n); return [n, v.reduce((a, r) => a + r.mean_step_ms, 0) / v.length]; }) })), { title: `E1 WebGPU step time - ${gpuLabel()}`, xLabel: 'agents N', yLabel: 'step time (ms)', logX: true, logY: true, hlines: [{ y: 16.7, label: '16.7 ms' }, { y: 11.1, label: '11.1 ms' }] });
  const Table = ({ rows, cols }) => <div className="table"><table><thead><tr>{cols.map(c => <th key={c}>{c}</th>)}</tr></thead><tbody>{rows.map((r, i) => <tr key={i}>{cols.map(c => <td key={c}>{typeof r[c] === 'number' ? (Number.isInteger(r[c]) ? r[c] : r[c].toPrecision(4)) : String(r[c])}</td>)}</tr>)}</tbody></table></div>;
  const Res = ({ id, children }) => out[id] ? (out[id].error ? <p className="err">{out[id].error}</p> : <>{children}<p className="saved">{out[id].saved}</p></>) : null;
  return <div className="pad">
    {env.gpu === false && <p className="err">WebGPU is not available in this browser, so GPU experiments are disabled. CPU experiments run headless: <code>npm run experiments</code>.</p>}
    {busy && <div className="busy"><Gauge size={16} />{progress ? `${progress.label} (${progress.done}/${progress.total})` : 'starting...'}<button onClick={() => { stop.current = true; }}>Stop</button></div>}
    <div className="exp">
      <h4>E1 / E3 · WebGPU scaling</h4>
      <p className="muted">Step time per neighbour-search variant and density regime. Each row also checks GPU positions against the CPU reference after 3 steps.</p>
      <Field label="Agent counts"><input value={cfg.Ns} onChange={e => setCfg(c => ({ ...c, Ns: e.target.value }))} /></Field>
      <div className="checks">{Object.keys(cfg.variants).map(k => <label key={k}><input type="checkbox" checked={cfg.variants[k]} onChange={e => setCfg(c => ({ ...c, variants: { ...c.variants, [k]: e.target.checked } }))} />{VARIANTS[k].split(':')[0]}</label>)}{Object.keys(cfg.densities).map(k => <label key={k}><input type="checkbox" checked={cfg.densities[k]} onChange={e => setCfg(c => ({ ...c, densities: { ...c.densities, [k]: e.target.checked } }))} />{k}</label>)}</div>
      <div className="row2"><Field label="Seeds"><input type="number" min="1" max="5" value={cfg.seeds} onChange={e => setCfg(c => ({ ...c, seeds: +e.target.value }))} /></Field><Field label="Timed steps"><input type="number" min="50" step="50" value={cfg.steps} onChange={e => setCfg(c => ({ ...c, steps: +e.target.value }))} /></Field></div>
      <button className="primary" disabled={!!busy || !env.gpu} onClick={e1}>Run E1</button>
      <Res id="e1">{e1res?.length > 0 && <><Svg markup={plot(e1res)} />{budgets.map(b => <div key={b.fps}><h5>Max agents in real time at {b.fps} FPS ({(1 / DEFAULT_PARAMS.dt / b.fps).toFixed(2)} steps/frame)</h5><Table rows={b.list.map(x => ({ variant: x.variant, density: x.density, maxN: x.maxN ?? `< ${Math.min(...e1res.map(r => r.agents))}`, note: x.fitsAll ? `fits at every N measured (to ${x.measuredUpTo})` : '' }))} cols={['variant', 'density', 'maxN', 'note']} /></div>)}<Table rows={e1res} cols={['variant', 'density', 'agents', 'mean_step_ms', 'neighbour_ms', 'force_ms', 'indexing_valid']} /></>}</Res>
    </div>
    <div className="exp"><h4>E4 · Workgroup size sweep</h4><p className="muted">20,000 agents, grid variants, workgroup 64 to 512.</p><button disabled={!!busy || !env.gpu} onClick={e4}>Run E4</button><Res id="e4">{out.e4?.rows && <Table rows={out.e4.rows} cols={['variant', 'workgroup', 'agents', 'mean_step_ms', 'std_step_ms']} />}</Res></div>
    <div className="exp"><h4>O1 · CPU vs GPU agreement</h4><p className="muted">Mean evacuation time over 10 seeds, Scene A (200 agents) and B (500). Criterion: within 5%.</p><button disabled={!!busy || !env.gpu} onClick={o1}>Run O1</button><Res id="o1">{out.o1?.summary && <Table rows={out.o1.summary.map(r => ({ scene: r.scene, seeds: r.n, gpu_mean_s: r.gpuMean, cpu_mean_s: r.cpuMean, diff_pct: r.diffPct, status: r.pass ? 'PASS' : 'FAIL' }))} cols={['scene', 'seeds', 'gpu_mean_s', 'cpu_mean_s', 'diff_pct', 'status']} />}</Res></div>
    <div className="exp"><h4>O7 · Exit-toggle route update</h4><p className="muted">CPU Dijkstra vs GPU Bellman-Ford relaxation per scene. Target under 500 ms.</p><button disabled={!!busy || !env.gpu} onClick={o7}>Run O7</button><Res id="o7">{out.o7?.rows && <Table rows={out.o7.rows} cols={['scene', 'nav_cells', 'cpu_route_ms', 'gpu_relax_ms', 'gpu_iterations']} />}</Res></div>
    <div className="exp"><h4>E5 · Rendering frame time</h4><p className="muted">Captures 8 s with LOD off then on at the current scene and agent count. Run the simulation (or enter VR) first for a loaded measurement.</p><button disabled={!!busy} onClick={e5}>Capture E5</button><Res id="e5">{out.e5?.rows && <Table rows={out.e5.rows} cols={['agents', 'lod', 'xr', 'mean_frame_ms', 'p95_ms', 'dropped_frac', 'agent_draw_calls']} />}</Res></div>
  </div>;
}

// ------------------------------------------------------------------ user study (Section 8)
const LIKERT = [
  ['use_easy', 'Changing exits was easy to do'], ['use_understand', 'I understood how my changes affected the crowd'], ['use_confident', 'I felt confident using the system'],
  ['pres_there', 'I felt like I was inside the building'], ['pres_crowd', 'The crowd felt like it was around me'], ['comfort', 'The session was physically comfortable'],
];
function StudyPanel({ study, setStudy, simRef, viewRef, rebuild, setS, setRunning, workers, env, m, enterXR }) {
  const [form, setForm] = useState({ consent: false, priorVR: 'none', mode: 'desktop' });
  const [answers, setAnswers] = useState({}), [disc, setDisc] = useState(0), [comments, setComments] = useState(''), [msg, setMsg] = useState('');
  const timerRef = useRef(null);
  const newCode = () => `P-${Array.from(crypto.getRandomValues(new Uint8Array(4)), b => '0123456789ABCDEFGHJKLMNPQRSTUVWXYZ'[b % 34]).join('')}`;
  const [code, setCode] = useState(newCode);
  const begin = async () => {
    setS(o => ({ ...o, scene: STUDY.scene, agents: STUDY.agents, seed: STUDY.seed, fire: STUDY.fire, smoke: STUDY.smoke, density: 'uniform', v0: DEFAULT_PARAMS.v0 }));
    const sim = await rebuild({ scene: STUDY.scene, agents: STUDY.agents, seed: STUDY.seed, fire: STUDY.fire, smoke: STUDY.smoke, density: 'uniform', v0: DEFAULT_PARAMS.v0 });
    const baseline = workers.current.run({ opts: { scene: STUDY.scene, agents: STUDY.agents, seed: STUDY.seed, fire: STUDY.fire, smoke: STUDY.smoke, variant: 'sorted' }, maxTime: 900 });
    setStudy({ phase: 'task', participant: code, ...form, edits: 0, editLog: [], started: performance.now(), baseline: null });
    baseline.then(b => setStudy(st => st && { ...st, baseline: b }));
    if (form.mode === 'vr') await enterXR();
    setRunning(true);
    clearInterval(timerRef.current);
    timerRef.current = setInterval(() => setStudy(st => {
      if (!st || st.phase !== 'task') return st;
      const sim = simRef.current, el = (performance.now() - st.started) / 1000;
      if (sim.aliveCount === 0 || el > STUDY.minutes * 60) { clearInterval(timerRef.current); setRunning(false); return { ...st, phase: 'questions', achieved: sim.evacuationTime ?? sim.time, completed: sim.aliveCount === 0, remaining: sim.aliveCount, finalExits: [...sim.exitOpen], frameStats: viewRef.current.frameStats() }; }
      return { ...st, elapsed: el };
    }), 250);
    void sim;
  };
  useEffect(() => () => clearInterval(timerRef.current), []);
  const submit = async () => {
    const st = study, likert = Object.fromEntries(LIKERT.map(([k]) => [k, answers[k]]));
    if (LIKERT.some(([k]) => !answers[k])) { setMsg('Please answer every statement.'); return; }
    if (!st.baseline) { setMsg('Default-configuration baseline is still running; try again in a few seconds.'); return; }
    const rec = { participant: st.participant, consent: true, priorVR: st.priorVR, mode: st.mode, scene: STUDY.scene, agents: STUDY.agents, seed: STUDY.seed, achievedTime: +st.achieved.toFixed(2), defaultTime: +(st.baseline.evacuationTime ?? st.baseline.simTime).toFixed(2), completed: st.completed, remaining: st.remaining, edits: st.edits, editLog: st.editLog, finalExits: st.finalExits, likert, discomfort: disc, comments, frameStats: { meanMs: +st.frameStats.meanMs.toFixed(2), p95Ms: +(st.frameStats.p95Ms || 0).toFixed(2), dropped: +st.frameStats.dropped.toFixed(4) } };
    try { if (!env.api) throw new Error('API offline: record not saved'); await post('/study', rec); setStudy({ phase: 'done', rec }); setMsg(''); } catch (e) { setMsg(e.message); }
  };
  if (!study || study.phase === 'consent') return <div className="pad">
    <h4>Exit-editing study</h4>
    <p className="muted">A fire starts at a fixed place in Scene B with {STUDY.agents} occupants. You have {STUDY.minutes} minutes to open or close exits (click the exit buttons, the doors in the view, or point and pull the trigger in VR) to get everyone out as fast as you can. Your time is compared with leaving every exit open.</p>
    <div className="consent">
      <p>Participation is voluntary and you can stop at any time. Sessions last under 10 minutes; please stay seated in VR. Only an anonymous code ({code}), your answers and the simulation log are stored. No name or contact detail is recorded.</p>
      <label className="check"><input type="checkbox" checked={form.consent} onChange={e => setForm(f => ({ ...f, consent: e.target.checked }))} />I have read this and agree to take part.</label>
    </div>
    <div className="row2"><Field label="Prior VR experience"><select value={form.priorVR} onChange={e => setForm(f => ({ ...f, priorVR: e.target.value }))}><option value="none">None</option><option value="some">A few times</option><option value="regular">Regular user</option></select></Field>
      <Field label="Mode"><select value={form.mode} onChange={e => setForm(f => ({ ...f, mode: e.target.value }))}><option value="desktop">Desktop</option><option value="vr" disabled={!env.xr}>VR headset</option></select></Field></div>
    <button className="primary" disabled={!form.consent} onClick={() => { setStudy({ phase: 'consent' }); begin(); }}>Start task</button>
    <p className="muted small">Researcher: records are written to data/study.json; analyse with <code>python3 tools/analyze_study.py</code>.</p>
  </div>;
  if (study.phase === 'task') { const left = Math.max(0, STUDY.minutes * 60 - (study.elapsed || 0)); return <div className="pad"><h4>Task in progress · {study.participant}</h4><div className="stats"><Stat label="Time left" value={fmtT(left)} tone={left < 30 ? 'warn' : ''} /><Stat label="Evacuated" value={`${m?.evacuated ?? 0} / ${m?.agents ?? 0}`} /><Stat label="Exit edits" value={study.edits} /><Stat label="Default baseline" value={study.baseline ? fmtT(study.baseline.evacuationTime ?? study.baseline.simTime) : 'computing'} sub="hidden from the participant in a real session" /></div><p className="muted">Toggle exits below the view. The task ends when everyone is out or the timer runs out.</p></div>; }
  if (study.phase === 'questions') return <div className="pad">
    <h4>Questionnaire · {study.participant}</h4>
    <p className="muted">Your evacuation time: <b>{fmtT(study.achieved)}</b>{!study.completed && ` (${study.remaining} still inside when time ran out)`}.</p>
    {LIKERT.map(([k, q]) => <div key={k} className="likert"><span>{q}</span><div>{[1, 2, 3, 4, 5].map(v => <button key={v} className={answers[k] === v ? 'on' : ''} onClick={() => setAnswers(a => ({ ...a, [k]: v }))}>{v}</button>)}</div></div>)}
    <p className="small muted">1 = strongly disagree, 5 = strongly agree</p>
    <Field label="Discomfort (nausea, eye strain, dizziness)" hint={`${disc} / 10`}><input type="range" min="0" max="10" value={disc} onChange={e => setDisc(+e.target.value)} /></Field>
    <Field label="Comments (optional)"><textarea rows="3" value={comments} onChange={e => setComments(e.target.value)} /></Field>
    <button className="primary" onClick={submit}>Submit</button>{msg && <p className="err">{msg}</p>}
  </div>;
  return <div className="pad"><h4>Thank you</h4><p>Record {study.rec.participant} saved. Achieved {fmtT(study.rec.achievedTime)} vs default {fmtT(study.rec.defaultTime)} ({study.rec.achievedTime < study.rec.defaultTime ? 'beat the default' : 'did not beat the default'}).</p><button onClick={() => { setStudy(null); setCode(newCode()); setAnswers({}); setDisc(0); setComments(''); setForm(f => ({ ...f, consent: false })); }}>Next participant</button></div>;
}

// ------------------------------------------------------------------ results browser (native + web)
function ResultsPanel({ env }) {
  const [files, setFiles] = useState([]), [sel, setSel] = useState(null), [content, setContent] = useState(''), [filter, setFilter] = useState('all');
  useEffect(() => { if (env.api) fetch(`${API}/results`).then(r => r.json()).then(d => setFiles(d.files || [])).catch(() => {}); }, [env.api]);
  const open = async f => { setSel(f); setContent(''); if (!f.name.endsWith('.svg')) setContent(await (await fetch(`${API}/results/${encodeURIComponent(f.name)}`)).text()); };
  if (!env.api) return <div className="pad"><p className="err">Start the API (<code>npm run dev</code>) to browse experiments/results.</p></div>;
  const shown = files.filter(f => filter === 'all' || f.origin === filter);
  let body = null;
  if (sel?.name.endsWith('.svg')) body = <img className="result-img" src={`${API}/results/${encodeURIComponent(sel.name)}`} alt={sel.name} />;
  else if (sel?.name.endsWith('.csv') && content) { const lines = content.trim().split('\n'), head = lines[0].split(','); body = <div className="table"><table><thead><tr>{head.map(h => <th key={h}>{h}</th>)}</tr></thead><tbody>{lines.slice(1, 201).map((l, i) => <tr key={i}>{l.split(',').map((c, j) => <td key={j}>{c}</td>)}</tr>)}</tbody></table>{lines.length > 201 && <p className="muted small">first 200 of {lines.length - 1} rows</p>}</div>; }
  else if (content) body = <pre className="pre">{content}</pre>;
  return <div className="pad">
    <div className="seg">{['all', 'web', 'native'].map(k => <button key={k} className={filter === k ? 'on' : ''} onClick={() => setFilter(k)}>{k}</button>)}</div>
    <div className="files">{shown.map(f => <button key={f.name} className={sel?.name === f.name ? 'on' : ''} onClick={() => open(f)}><span className={`tag ${f.origin}`}>{f.origin}</span>{f.name}<small>{(f.size / 1024).toFixed(1)} KB</small></button>)}</div>
    {sel && <div className="viewer"><div className="viewer-head"><b>{sel.name}</b><a href={`${API}/results/${encodeURIComponent(sel.name)}`} download><Download size={14} /></a></div>{body}</div>}
  </div>;
}

createRoot(document.getElementById('root')).render(<App />);
void Cpu;
