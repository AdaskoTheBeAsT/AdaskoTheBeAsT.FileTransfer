import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { shortLabels } from '@upload-progress/core';
import type { FileView } from '@upload-progress/core';

@Component({
  selector: 'up-stage-rail',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ol class="up-rail">
      @for (stage of file().stages; track stage.id) {
        <li [attr.data-tone]="stage.tone" [attr.aria-label]="stage.title + ' · ' + stage.label">{{ labels[stage.id] }}</li>
      }
    </ol>
  `,
})
export class StageRail {
  readonly file = input.required<FileView>();
  protected readonly labels = shortLabels;
}
