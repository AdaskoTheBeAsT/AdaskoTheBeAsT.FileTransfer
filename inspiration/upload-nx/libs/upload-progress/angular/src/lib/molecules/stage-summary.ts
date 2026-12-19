import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import type { StageView } from '@upload-progress/core';
import { StatusBadge } from '../atoms/status-badge';
import { TransferMeter } from '../atoms/transfer-meter';

@Component({
  selector: 'up-stage-summary',
  standalone: true,
  imports: [StatusBadge, TransferMeter],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <up-status-badge [status]="stage()" />
    @if (stage().detail; as detail) { <span class="up-small">{{ detail }}</span> }
    @if (stage().transfer; as transfer) { <up-transfer-meter [transfer]="transfer" /> }
  `,
})
export class StageSummary {
  readonly stage = input.required<StageView>();
}
