import { render } from '@testing-library/react';
import App from './app';

describe('App (ui-cards)', () => {
  it('renders the Progress cards FileTransfer workbench', () => {
    const { getByRole } = render(<App />);
    expect(getByRole('heading', { level: 1 }).textContent).toContain('Progress cards');
  });
});
