import { defineConfig } from 'vite';
import type { ManualChunks } from './types/vite-chunking';
import react from '@vitejs/plugin-react';
import { compression, defineAlgorithm } from 'vite-plugin-compression2';
import zlib from 'node:zlib';
import { nxReadySignal } from '@nx/vite/plugins/nx-ready-signal.plugin';

const api = 'http://127.0.0.1:15392';

const manualChunks: ManualChunks = (id) => {
  if (id.includes('node_modules')) {
    return 'vendor';
  }
  if (id.includes('config.ts')) {
    return 'env-config';
  }
};

export default defineConfig({
  root: __dirname,
  cacheDir: '../../node_modules/.vite/apps/ui-matrix',

  server: {
    port: 4211,
    host: 'localhost',
    proxy: {
      '/auth': api,
      '/signin-oidc': api,
      '/signout-callback-oidc': api,
      '/demo': api,
      '/uploads': api,
      '/events': api,
      '/hubs': { target: api, ws: true },
    },
  },

  preview: {
    port: 4311,
    host: 'localhost',
  },

  plugins: [
    react(),
    compression({
      threshold: 1025,
      exclude: [/env-config.*\.js$/],
      algorithms: [
        defineAlgorithm('gzip', { level: 9 }),
        defineAlgorithm('brotliCompress', {
          params: {
            [zlib.constants.BROTLI_PARAM_QUALITY]: 11,
          },
        }),
        defineAlgorithm('zstd', {
          params: {
            [zlib.constants.ZSTD_c_compressionLevel]: 19,
          },
        }),
      ],
    }),
    nxReadySignal(),
  ],

  resolve: {
    tsconfigPaths: true,
  },

  build: {
    outDir: '../../dist/apps/ui-matrix',
    emptyOutDir: true,
    reportCompressedSize: true,
    rolldownOptions: {
      output: {
        manualChunks,
      },
    },
  },
});
