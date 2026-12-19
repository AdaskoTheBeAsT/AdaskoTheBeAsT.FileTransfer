import { render } from '@testing-library/react';
import App from './app';

describe('App (ui-split)', () => {
  it('renders the Split view FileTransfer workbench', () => {
    const { getByRole } = render(<App />);
    expect(getByRole('heading', { level: 1 }).textContent).toContain('Split view');
  });
});
