import { render } from '@testing-library/react';
import App from './app';

describe('App (ui-board)', () => {
  it('renders the Stage board FileTransfer workbench', () => {
    const { getByRole } = render(<App />);
    expect(getByRole('heading', { level: 1 }).textContent).toContain('Stage board');
  });
});
