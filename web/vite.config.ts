import { defineConfig, loadEnv } from 'vite'
import react from '@vitejs/plugin-react'
import { VitePWA } from 'vite-plugin-pwa'

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, '.', '')
  return {
  plugins: [
    react(),
    // Makes the app installable on phones and laptops, and keeps it loading with a weak signal.
    VitePWA({
      registerType: 'autoUpdate',
      manifest: {
        name: 'Sotokoi Water Collection App',
        short_name: 'Sotokoi Water Collection App',
        description: 'Water tap management and collection for Sotokoi Village',
        theme_color: '#0E5E8C',
        background_color: '#F6F3EC',
        display: 'standalone',
        start_url: '/',
        icons: [
          { src: 'icon-192.png', sizes: '192x192', type: 'image/png' },
          { src: 'icon-512.png', sizes: '512x512', type: 'image/png' },
          { src: 'icon-512.png', sizes: '512x512', type: 'image/png', purpose: 'maskable' }
        ]
      },
      workbox: {
        // never cache API answers: money and readings must always be fresh
        navigateFallbackDenylist: [/^\/api\//]
      }
    })
  ],
  server: {
    // During development, send /api/... to the .NET API running on this computer.
    // Change the port to the one `dotnet run` prints.
    // The practice copy sets API_URL to its own API; the real app uses port 5000.
    proxy: { '/api': env.API_URL || 'http://localhost:5000' },
    // lets people open the app through a temporary practice link
    allowedHosts: true
  }
}
})
