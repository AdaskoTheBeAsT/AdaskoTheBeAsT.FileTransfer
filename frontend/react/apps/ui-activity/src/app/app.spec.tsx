import { render } from '@testing-library/react';
import App from './app';

describe('App (ui-activity)', () => {
  it('renders the Activity feed FileTransfer workbench', () => {
    const { getByRole } = render(<App />);
    expect(getByRole('heading', { level: 1 }).textContent).toContain('Activity feed');
  });
});
