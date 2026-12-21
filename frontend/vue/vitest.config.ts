import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: {
    projects: ['apps/*/vite.config.ts', 'libs/*/vite.config.ts'],
  },
});
