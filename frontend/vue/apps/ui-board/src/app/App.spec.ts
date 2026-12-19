import { describe, it, expect } from 'vitest';
import { mount } from '@vue/test-utils';
import App from './App.vue';

describe('App (ui-board)', () => {
  it('renders the Stage board FileTransfer workbench', () => {
    const wrapper = mount(App);
    expect(wrapper.find('h1').text()).toContain('Stage board');
  });
});
