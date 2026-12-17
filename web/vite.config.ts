import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'

export default defineConfig({
  plugins: [react(), tailwindcss()],
  // Read VITE_* values from the repo's root .env (only VITE_-prefixed names ever reach the browser).
  envDir: '..',
  server: { port: 5176, strictPort: true, proxy: { '/api': 'http://127.0.0.1:8092', '/health': 'http://127.0.0.1:8092' } },
  preview: { port: 4176, proxy: { '/api': 'http://127.0.0.1:8092' } },
})
