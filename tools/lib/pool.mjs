// Minimal worker_threads pool: runs sim jobs in parallel across CPU cores.
import { Worker } from 'node:worker_threads';
import { cpus } from 'node:os';

export function createPool(size = Math.max(1, cpus().length - 1)) {
  const workers = [], queue = [], waiting = new Map();
  let nextId = 0;
  const idle = [];
  for (let i = 0; i < size; i++) {
    const w = new Worker(new URL('./sim_worker.mjs', import.meta.url));
    w.on('message', ({ id, result, error }) => {
      const p = waiting.get(id); waiting.delete(id);
      error ? p.reject(new Error(error)) : p.resolve(result);
      idle.push(w); pump();
    });
    workers.push(w); idle.push(w);
  }
  function pump() {
    while (idle.length && queue.length) { const w = idle.pop(), { id, job } = queue.shift(); w.postMessage({ id, job }); }
  }
  return {
    size,
    run(job) { return new Promise((resolve, reject) => { const id = nextId++; waiting.set(id, { resolve, reject }); queue.push({ id, job }); pump(); }); },
    close() { workers.forEach(w => w.terminate()); },
  };
}
