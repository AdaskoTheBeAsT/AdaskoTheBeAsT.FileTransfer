import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

const api = "http://127.0.0.1:53921";
export default defineConfig({
  plugins: [react()],
  server: {
    host: "127.0.0.1",
    port: 4201,
    strictPort: true,
    proxy: {
      "/demo": api,
      "/uploads": api,
      "/hubs": { target: api, ws: true },
    },
  },
  build: { outDir: "../../dist/react-demo", emptyOutDir: true },
});
