import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { shortLabels } from '../core/layouts';
import type { FileView } from '../core/model';

@Component({
  selector: 'up-stage-rail',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ol class="up-rail">
      @for (stage of file().stages; track stage.id) {
        <li
          [attr.data-tone]="stage.tone"
          [attr.aria-label]="stage.title + ' · ' + stage.label"
        >
          {{ labels[stage.id] }}
        </li>
      }
    </ol>
  `,
})
export class StageRail {
  readonly file = input.required<FileView>();
  protected readonly labels = shortLabels;
}
