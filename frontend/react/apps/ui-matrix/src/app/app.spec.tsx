import { render } from '@testing-library/react';
import App from './app';

describe('App (ui-matrix)', () => {
  it('renders the Stage matrix FileTransfer workbench', () => {
    const { getByRole } = render(<App />);
    expect(getByRole('heading', { level: 1 }).textContent).toContain('Stage matrix');
  });
});
