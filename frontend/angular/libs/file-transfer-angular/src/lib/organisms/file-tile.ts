import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import type { FileView } from '../core/model';
import { FileSummary } from '../molecules/file-summary';
import { StageRail } from '../molecules/stage-rail';

@Component({
  selector: 'up-file-tile',
  standalone: true,
  imports: [FileSummary, StageRail],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="up-tile">
      @if (rail()) {
        <up-stage-rail [file]="file()" />
      }
      <button
        class="up-open"
        type="button"
        aria-haspopup="dialog"
        (click)="openFile.emit(file().id)"
      >
        <up-file-summary [file]="file()" />
        <span aria-hidden="true">›</span>
      </button>
    </div>
  `,
})
export class FileTile {
  readonly file = input.required<FileView>();
  readonly rail = input(false);
  readonly openFile = output<string>();
}
