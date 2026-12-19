import { describe, it, expect } from 'vitest';
import { mount } from '@vue/test-utils';
import App from './App.vue';

describe('App (ui-activity)', () => {
  it('renders the Activity feed FileTransfer workbench', () => {
    const wrapper = mount(App);
    expect(wrapper.find('h1').text()).toContain('Activity feed');
  });
});
