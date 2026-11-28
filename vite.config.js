import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

export default defineConfig({
  plugins: [react()],
  worker: { format: 'es' },
  build: { chunkSizeWarningLimit: 1200 },
  server: {
    proxy: { '/api': 'http://localhost:8787' },
    // results, native builds and the Unity project change often or are huge; never watch them
    watch: { ignored: ['**/experiments/**', '**/native/**', '**/data/**', '**/legacy/**', '**/CrowdEvacuationVR/**', '**/dist/**', '**/docs/**'] },
  },
});
