import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { StatusBadge } from '../atoms/status-badge';
import { TransferMeter } from '../atoms/transfer-meter';
import type { FileView } from '../core/model';

@Component({
  selector: 'up-file-summary',
  standalone: true,
  imports: [StatusBadge, TransferMeter],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <span class="up-file-summary">
      <span class="up-identity">
        <strong>{{ file().name }}</strong>
        <small>{{ file().size }}</small>
      </span>
      <up-status-badge [status]="file().status" />
      @if (file().current?.detail; as detail) {
        <span class="up-small">{{ detail }}</span>
      }
      @if (file().current?.transfer; as transfer) {
        <up-transfer-meter [transfer]="transfer" />
      }
    </span>
  `,
})
export class FileSummary {
  readonly file = input.required<FileView>();
}
