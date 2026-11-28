// Web Worker: headless simulation jobs off the main thread (study baseline, CPU agreement runs).
import { runJob } from './job.js';
self.onmessage = ({ data: { id, job } }) => {
  try { self.postMessage({ id, result: runJob(job) }); }
  catch (e) { self.postMessage({ id, error: String((e && e.stack) || e) }); }
};
