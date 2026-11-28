// Promise wrapper around a small pool of module workers.
export function createWorkerPool(size = Math.max(1, Math.min(6, (navigator.hardwareConcurrency || 4) - 2))) {
  const workers = [], idle = [], queue = [], waiting = new Map();
  let next = 0;
  for (let i = 0; i < size; i++) {
    const w = new Worker(new URL('./worker.js', import.meta.url), { type: 'module' });
    w.onmessage = ({ data: { id, result, error } }) => { const p = waiting.get(id); waiting.delete(id); error ? p.reject(new Error(error)) : p.resolve(result); idle.push(w); pump(); };
    workers.push(w); idle.push(w);
  }
  const pump = () => { while (idle.length && queue.length) { const w = idle.pop(), m = queue.shift(); w.postMessage(m); } };
  return {
    run(job) { return new Promise((resolve, reject) => { const id = next++; waiting.set(id, { resolve, reject }); queue.push({ id, job }); pump(); }); },
    terminate() { workers.forEach(w => w.terminate()); },
  };
}
