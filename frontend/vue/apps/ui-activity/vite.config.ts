/// <reference types='vitest/config' />
import { defineConfig } from 'vite';
import type { ManualChunks } from './types/vite-chunking';
import vue from '@vitejs/plugin-vue';
import { compression, defineAlgorithm } from 'vite-plugin-compression2';
import zlib from 'node:zlib';
import { nxReadySignal } from '@nx/vite/plugins/nx-ready-signal.plugin';

const api = 'http://127.0.0.1:53921';

const manualChunks: ManualChunks = (id: string) => {
  if (id.includes('config.ts')) {
    return 'env-config';
  }
};

export default defineConfig({
  root: __dirname,
  cacheDir: '../../node_modules/.vite/apps/ui-activity',

  server: {
    port: 4227,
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
    port: 4327,
    host: 'localhost',
  },

  plugins: [
    vue(),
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
    outDir: '../../dist/apps/ui-activity',
    emptyOutDir: true,
    reportCompressedSize: true,
    commonjsOptions: {
      transformMixedEsModules: true,
    },
    rolldownOptions: {
      output: {
        manualChunks,
      },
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
