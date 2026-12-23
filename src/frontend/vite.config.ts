import react from '@vitejs/plugin-react';
import { defineConfig } from 'vite';

// The API started by "dotnet run" or scripts/build-test-run.ps1 (spec 012).
const api = 'http://localhost:5251';

export default defineConfig({
  plugins: [react()],
  build: {
    // The API serves this folder; it is build output and is not committed.
    outDir: '../backend/Keyloop.Scheduler.Api/wwwroot',
    emptyOutDir: true,
  },
  server: {
    proxy: { '/v1': api, '/health': api, '/swagger': api },
  },
});
