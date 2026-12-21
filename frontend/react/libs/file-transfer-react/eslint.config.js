import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const nx = require('@nx/eslint-plugin');
const baseConfig = require('../../eslint.config.js');

export default [
  ...baseConfig,
  ...nx.configs['flat/react'],
  {
    files: ['**/*.ts', '**/*.tsx', '**/*.js', '**/*.jsx'],
    rules: {},
  },
];
