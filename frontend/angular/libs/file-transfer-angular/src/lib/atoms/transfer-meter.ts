import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import type { TransferView } from '../core/model';

@Component({
  selector: 'up-transfer-meter',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <span class="up-transfer">
      @if (transfer().percent !== undefined) {
        <strong>{{ transfer().percent }}%</strong>
      }
      <progress
        max="100"
        [attr.value]="transfer().percent ?? null"
        [attr.aria-label]="transfer().label"
      ></progress>
      @if (transfer().bytesLabel; as bytes) {
        <span class="up-small">{{ bytes }}</span>
      }
    </span>
  `,
})
export class TransferMeter {
  readonly transfer = input.required<TransferView>();
}
