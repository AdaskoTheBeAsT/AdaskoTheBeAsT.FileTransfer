import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { StatusBadge } from '../atoms/status-badge';
import { TransferMeter } from '../atoms/transfer-meter';
import type { FileView } from '../core/model';
import { FileButton } from '../molecules/file-button';
import { FileDetails } from './file-details';

@Component({
  selector: 'up-file-progress-list',
  standalone: true,
  imports: [StatusBadge, TransferMeter, FileButton, FileDetails],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="up-list-head" aria-hidden="true">
      <span>File</span>
      <span>Current status</span>
      <span>Progress</span>
    </div>
    <ul class="up-list" aria-label="File progress">
      @for (file of files(); track file.id) {
        @let expanded = expandedId() === file.id;
        <li>
          <div class="up-row" [class.up-selected]="expanded">
            <up-file-button
              [file]="file"
              [expanded]="expanded"
              (toggleFile)="toggleFile.emit(file.id)"
            />
            <up-status-badge [status]="file.status" />
            <div>
              @if (file.current?.transfer; as transfer) {
                <up-transfer-meter [transfer]="transfer" />
              }
              @if (file.current?.detail; as detail) {
                <span class="up-small">{{ detail }}</span>
              }
            </div>
          </div>
          @if (expanded) {
            <up-file-details [file]="file" />
          }
        </li>
      }
    </ul>
  `,
})
export class FileProgressList {
  readonly files = input.required<readonly FileView[]>();
  readonly expandedId = input.required<string | null>();
  readonly toggleFile = output<string>();
}
