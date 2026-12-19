import { render } from '@testing-library/react';
import App from './app';

describe('App (ui-list)', () => {
  it('renders the File list FileTransfer workbench', () => {
    const { getByRole } = render(<App />);
    expect(getByRole('heading', { level: 1 }).textContent).toContain('File list');
  });
});
