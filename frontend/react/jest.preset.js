const path = require('node:path');
const nxPreset = require('@nx/jest/preset').default;

module.exports = {
  ...nxPreset,
  moduleNameMapper: {
    ...nxPreset.moduleNameMapper,
    '\\.(css|scss|sass|less)$': path.resolve(__dirname, 'jest-style-mock.js'),
  },
};
