import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

export default defineConfig({
  plugins: [react()],
  server: {
    // In development, API calls go to `dotnet run`
    proxy: { '/api': 'http://localhost:5126' },
  },
  build: {
    // The API serves the built page, so there is one thing to deploy and no CORS
    outDir: '../api/src/PremLeague.Api/wwwroot',
    emptyOutDir: true,
  },
})
