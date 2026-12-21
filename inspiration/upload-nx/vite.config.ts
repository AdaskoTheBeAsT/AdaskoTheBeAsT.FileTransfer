import { defineConfig } from 'vite';
import vue from '@vitejs/plugin-vue';
import { resolve } from 'node:path';

export default defineConfig(({ mode }) => {
  const root = resolve('apps', mode);
  const source = mode === 'angular' ? '.angular-out/libs/upload-progress' : 'libs/upload-progress';
  const extension = mode === 'angular' ? 'js' : 'ts';
  return {
    root,
    plugins: mode === 'vue' ? [vue()] : [],
    resolve: {
      alias: {
        '@upload-progress/core': resolve(source, 'core/src/index.' + extension),
        ['@upload-progress/' + mode]: resolve(source, mode + '/src/index.' + extension),
      },
    },
    build: { outDir: resolve('dist', mode), emptyOutDir: true },
    preview: { host: '127.0.0.1', strictPort: true },
  };
});
