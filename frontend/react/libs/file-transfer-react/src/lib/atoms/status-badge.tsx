import type { StatusLabel } from '../core/model';

const icons = { neutral: '○', active: '◌', success: '✓', danger: '×', warning: '!' };

export function StatusBadge({ status }: { status: StatusLabel }) {
  return (
    <span className={`up-status up-${status.tone}`}>
      <span aria-hidden="true">{icons[status.tone]}</span>
      {status.label}
    </span>
  );
}
