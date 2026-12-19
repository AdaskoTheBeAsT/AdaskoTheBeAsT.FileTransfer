import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const vue = require('eslint-plugin-vue');
const eslintConfigPrettier = require('eslint-config-prettier');
const baseConfig = require('../../eslint.config.js');

export default [
  ...baseConfig,
  ...vue.configs['flat/recommended'],
  eslintConfigPrettier,
  {
    files: ['**/*.vue'],
    languageOptions: {
      parserOptions: { parser: require('@typescript-eslint/parser') },
    },
  },
  {
    files: ['**/*.ts', '**/*.tsx', '**/*.js', '**/*.jsx', '**/*.vue'],
    rules: {
      'vue/multi-word-component-names': 'off',
      'vue/require-default-prop': 'off',
    },
  },
];
