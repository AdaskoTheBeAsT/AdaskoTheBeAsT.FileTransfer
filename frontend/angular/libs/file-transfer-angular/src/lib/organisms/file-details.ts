import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { StatusBadge } from '../atoms/status-badge';
import type { FileView } from '../core/model';
import { StageSummary } from '../molecules/stage-summary';

@Component({
  selector: 'up-file-details',
  standalone: true,
  imports: [StatusBadge, StageSummary],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="up-inspector" [attr.aria-label]="'Stages for ' + file().name">
      <h2>{{ file().name }} · Stage details</h2>
      <ol class="up-steps">
        @for (stage of file().stages; track stage.id) {
          <li class="up-step">
            <strong>{{ stage.title }}</strong>
            <up-stage-summary [stage]="stage" />
            @if (stage.checks.length) {
              <ul class="up-checks">
                @for (check of stage.checks; track check.id) {
                  <li>
                    <strong>{{ check.name }}</strong>
                    <up-status-badge [status]="check" />
                    @if (check.detail; as detail) {
                      <span class="up-small">{{ detail }}</span>
                    }
                  </li>
                }
              </ul>
            }
          </li>
        }
      </ol>
    </section>
  `,
})
export class FileDetails {
  readonly file = input.required<FileView>();
}
