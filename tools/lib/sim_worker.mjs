import { parentPort } from 'node:worker_threads';
import { runJob } from './sim_job.mjs';
parentPort.on('message', ({ id, job }) => {
  try { parentPort.postMessage({ id, result: runJob(job) }); }
  catch (e) { parentPort.postMessage({ id, error: String((e && e.stack) || e) }); }
});
