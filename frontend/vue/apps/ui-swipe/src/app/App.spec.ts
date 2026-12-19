import { describe, it, expect } from 'vitest';
import { mount } from '@vue/test-utils';
import App from './App.vue';

describe('App (ui-swipe)', () => {
  it('renders the Swipe view FileTransfer workbench', () => {
    const wrapper = mount(App);
    expect(wrapper.find('h1').text()).toContain('Swipe view');
  });
});
