import { resolve } from 'node:path';

const workspaceRoot = resolve(import.meta.dirname, '../..');

export default {
  displayName: 'file-transfer-react',
  preset: '../../jest.preset.js',
  testEnvironment: 'jsdom',
  moduleNameMapper: {
    '^@adaskothebeast/file-transfer-react$': resolve(
      workspaceRoot,
      'libs/file-transfer-react/src/index.ts',
    ),
  },
  transform: {
    '^(?!.*\\.(js|jsx|ts|tsx|css|json)$)': '@nx/react/plugins/jest',
    '^.+\\.[tj]sx?$': ['babel-jest', { presets: ['@nx/react/babel'] }],
  },
  moduleFileExtensions: ['ts', 'tsx', 'js', 'jsx'],
  coverageDirectory: '../../coverage/libs/file-transfer-react',
};
