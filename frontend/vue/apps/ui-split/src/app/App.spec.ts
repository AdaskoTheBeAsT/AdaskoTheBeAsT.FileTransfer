import { describe, it, expect } from 'vitest';
import { mount } from '@vue/test-utils';
import App from './App.vue';

describe('App (ui-split)', () => {
  it('renders the Split view FileTransfer workbench', () => {
    const wrapper = mount(App);
    expect(wrapper.find('h1').text()).toContain('Split view');
  });
});
