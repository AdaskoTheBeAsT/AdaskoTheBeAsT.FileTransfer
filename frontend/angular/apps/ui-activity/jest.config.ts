const { resolve } = require('node:path');

const workspaceRoot = resolve(__dirname, '../..');

module.exports = {
  displayName: 'ui-activity',
  preset: '../../jest.preset.js',
  setupFilesAfterEnv: ['<rootDir>/src/test-setup.ts'],
  extensionsToTreatAsEsm: ['.ts'],
  moduleNameMapper: {
    '^@adaskothebeast/file-transfer-angular$': resolve(
      workspaceRoot,
      'libs/file-transfer-angular/src/index.ts',
    ),
  },
  transform: {
    '^.+\\.(ts|mjs|js|html)$': [
      'jest-preset-angular',
      {
        tsconfig: '<rootDir>/tsconfig.spec.json',
        stringifyContentPathRegex: '\\.(html|svg)$',
        useESM: true,
      },
    ],
  },
  transformIgnorePatterns: ['node_modules/(?!.*\\.mjs$)'],
  coverageDirectory: '../../.reports/apps/ui-activity/coverage',
};
