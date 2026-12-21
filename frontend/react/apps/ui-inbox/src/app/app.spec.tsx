import { render } from '@testing-library/react';
import App from './app';

describe('App (ui-inbox)', () => {
  it('renders the Mobile inbox FileTransfer workbench', () => {
    const { getByRole } = render(<App />);
    expect(getByRole('heading', { level: 1 }).textContent).toContain('Mobile inbox');
  });
});
