import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { FileView } from '../core/model';
import { batchMetrics } from '../core/presentation';

@Component({
  selector: 'up-batch-summary',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <dl class="up-metrics" aria-label="Batch summary">
      @for (metric of metrics(); track metric.label) {
        <div class="up-metric">
          <dt>{{ metric.label }}</dt>
          <dd>{{ metric.value }}</dd>
        </div>
      }
    </dl>
  `,
})
export class BatchSummary {
  readonly files = input.required<readonly FileView[]>();
  protected readonly metrics = computed(() => batchMetrics(this.files()));
}
