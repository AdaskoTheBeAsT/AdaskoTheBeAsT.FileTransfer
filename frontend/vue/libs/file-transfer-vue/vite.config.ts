/// <reference types='vitest/config' />
import { resolve } from 'node:path';
import { defineConfig } from 'vite';
import vue from '@vitejs/plugin-vue';
import { viteStaticCopy } from 'vite-plugin-static-copy';

export default defineConfig({
  root: import.meta.dirname,
  cacheDir: '../../node_modules/.vite/libs/file-transfer-vue',
  plugins: [
    vue(),
    viteStaticCopy({
      targets: [
        { src: 'package.json', dest: '.' },
        { src: 'src/lib/core/styles.css', dest: '.', rename: { stripBase: true } },
      ],
    }),
  ],
  resolve: {
    tsconfigPaths: true,
  },
  build: {
    outDir: '../../dist/libs/file-transfer-vue',
    emptyOutDir: true,
    reportCompressedSize: true,
    lib: {
      entry: resolve(import.meta.dirname, 'src/index.ts'),
      formats: ['es'],
      fileName: () => 'index.js',
      cssFileName: 'styles',
    },
    rolldownOptions: {
      external: [
        'vue',
        '@microsoft/signalr',
        '@azure/msal-browser',
        '@azure/msal-browser/redirect-bridge',
      ],
    },
  },
  test: {
    watch: false,
    globals: true,
    environment: 'jsdom',
    include: ['src/**/*.{test,spec}.{js,mjs,cjs,ts,mts,cts,jsx,tsx}'],
    reporters: ['default'],
  },
});
