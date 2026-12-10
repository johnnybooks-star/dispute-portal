import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  server: {
    // During `npm run dev`, API calls go to the locally running gateway, exactly as they do in production.
    proxy: {
      '/api': 'http://localhost:8080',
    },
  },
})
