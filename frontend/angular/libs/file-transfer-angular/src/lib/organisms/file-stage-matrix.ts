import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { StatusBadge } from '../atoms/status-badge';
import { stages } from '../core/model';
import type { FileView } from '../core/model';
import { FileButton } from '../molecules/file-button';
import { StageSummary } from '../molecules/stage-summary';
import { FileDetails } from './file-details';

@Component({
  selector: 'up-file-stage-matrix',
  standalone: true,
  imports: [StatusBadge, FileButton, StageSummary, FileDetails],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="up-scroll" tabindex="0" role="region" aria-label="File stage matrix">
      <table class="up-matrix">
        <thead>
          <tr>
            <th scope="col">File</th>
            @for (stage of stageDefinitions; track stage.id) {
              <th scope="col">{{ stage.label }}</th>
            }
            <th scope="col">Outcome</th>
          </tr>
        </thead>
        <tbody>
          @for (file of files(); track file.id) {
            <tr [class.up-selected]="expandedId() === file.id">
              <th scope="row">
                <up-file-button
                  [file]="file"
                  [expanded]="expandedId() === file.id"
                  (toggleFile)="toggleFile.emit(file.id)"
                />
              </th>
              @for (stage of file.stages; track stage.id) {
                <td><up-stage-summary [stage]="stage" /></td>
              }
              <td><up-status-badge [status]="file.outcome" /></td>
            </tr>
          }
        </tbody>
      </table>
    </div>
    @if (expandedFile(); as file) {
      <up-file-details [file]="file" />
    }
  `,
})
export class FileStageMatrix {
  readonly files = input.required<readonly FileView[]>();
  readonly expandedId = input.required<string | null>();
  readonly toggleFile = output<string>();
  protected readonly stageDefinitions = stages;
  protected readonly expandedFile = computed(() =>
    this.files().find((file) => file.id === this.expandedId()),
  );
}
