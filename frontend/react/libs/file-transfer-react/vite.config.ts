import { resolve } from 'node:path';
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { viteStaticCopy } from 'vite-plugin-static-copy';

export default defineConfig({
  root: import.meta.dirname,
  cacheDir: '../../node_modules/.vite/libs/file-transfer-react',
  plugins: [
    react(),
    viteStaticCopy({
      targets: [
        { src: 'package.json', dest: '.' },
        { src: 'src/lib/core/styles.css', dest: '.', rename: { stripBase: true } },
      ],
    }),
  ],
  build: {
    outDir: '../../dist/libs/file-transfer-react',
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
        'react',
        'react-dom',
        'react/jsx-runtime',
        '@microsoft/signalr',
        '@azure/msal-browser',
        '@azure/msal-browser/redirect-bridge',
      ],
    },
  },
});
