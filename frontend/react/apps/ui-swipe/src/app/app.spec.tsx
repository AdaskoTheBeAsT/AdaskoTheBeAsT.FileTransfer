import { render } from '@testing-library/react';
import App from './app';

describe('App (ui-swipe)', () => {
  it('renders the Swipe view FileTransfer workbench', () => {
    const { getByRole } = render(<App />);
    expect(getByRole('heading', { level: 1 }).textContent).toContain('Swipe view');
  });
});
