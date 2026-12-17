import { svelte } from '@sveltejs/vite-plugin-svelte';
import { defineConfig } from 'vite';

export default defineConfig({
  plugins: [svelte()],

  build: {
    // Step one of the two-step build: Vite writes the SPA into the backend's
    // wwwroot, then `dotnet build` copies it beside the executable. The folder is
    // gitignored - it is output, not source.
    outDir: '../Flux.Web.Server/wwwroot',
    emptyOutDir: true,
  },

  server: {
    proxy: {
      // So `npm run dev` gets hot reload and a real beat feed at the same time.
      // changeOrigin is deliberately left off: the page's own Host and Origin pass
      // through unchanged, and the backend accepts them as the dev server's
      // (Web:DevServerPort, 5173 unless the dev server is moved). The proxy connects
      // from this PC, so it needs no page key.
      //
      // The default mirrors Web:Port in src/Flux.App/appsettings.json; when that
      // changes, set FLUX_PORT rather than editing this file.
      '/ws': { target: `ws://localhost:${process.env.FLUX_PORT ?? '5050'}`, ws: true },
      '/api': { target: `http://localhost:${process.env.FLUX_PORT ?? '5050'}` },
    },
  },
});
