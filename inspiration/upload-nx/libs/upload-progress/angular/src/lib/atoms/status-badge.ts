import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import type { StatusLabel } from '@upload-progress/core';

@Component({
  selector: 'up-status-badge',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <span [class]="'up-status up-' + status().tone">
      <span aria-hidden="true">{{ icons[status().tone] }}</span>{{ status().label }}
    </span>
  `,
})
export class StatusBadge {
  readonly status = input.required<StatusLabel>();
  protected readonly icons = { neutral: '○', active: '◌', success: '✓', danger: '×', warning: '!' };
}
