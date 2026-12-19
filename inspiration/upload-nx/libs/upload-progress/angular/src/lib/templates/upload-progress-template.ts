import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { layouts } from '@upload-progress/core';
import type { FileView, Layout } from '@upload-progress/core';
import { BatchSummary } from '../molecules/batch-summary';
import { FileProgressList } from '../organisms/file-progress-list';
import { FileStageMatrix } from '../organisms/file-stage-matrix';
import { ProgressCards } from '../organisms/progress-cards';
import { StageBoard } from '../organisms/stage-board';
import { SplitView } from '../organisms/split-view';
import { MobileInbox } from '../organisms/mobile-inbox';
import { SwipeView } from '../organisms/swipe-view';

@Component({
  selector: 'up-upload-progress-template',
  standalone: true,
  imports: [BatchSummary, FileProgressList, FileStageMatrix, ProgressCards, StageBoard, SplitView, MobileInbox, SwipeView],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="upload-progress">
      <h1>File upload progress</h1>
      <up-batch-summary [files]="files()" />
      <div class="up-panel">
        <div class="up-toolbar" role="group" aria-label="Progress layout">
          @for (item of layouts; track item.id) {
            <button type="button" [attr.aria-pressed]="layout() === item.id" (click)="layoutChange.emit(item.id)">{{ item.label }}</button>
          }
          <select aria-label="Layout" #picker (change)="choose(picker.value)">
            @for (item of layouts; track item.id) {
              <option [value]="item.id" [selected]="item.id === layout()">{{ item.label }}</option>
            }
          </select>
        </div>
        @if (!files().length) {
          <p class="up-empty">No files in this batch.</p>
        } @else {
          @switch (layout()) {
            @case ('list') { <up-file-progress-list [files]="files()" [expandedId]="expandedId()" (toggleFile)="toggleFile.emit($event)" /> }
            @case ('matrix') { <up-file-stage-matrix [files]="files()" [expandedId]="expandedId()" (toggleFile)="toggleFile.emit($event)" /> }
            @case ('cards') { <up-progress-cards [files]="files()" /> }
            @case ('board') { <up-stage-board [files]="files()" /> }
            @case ('split') { <up-split-view [files]="files()" [expandedId]="expandedId()" (toggleFile)="toggleFile.emit($event)" /> }
            @case ('inbox') { <up-mobile-inbox [files]="files()" /> }
            @case ('swipe') { <up-swipe-view [files]="files()" [expandedId]="expandedId()" (toggleFile)="toggleFile.emit($event)" /> }
          }
        }
      </div>
    </section>
  `,
})
export class UploadProgressTemplate {
  readonly files = input.required<readonly FileView[]>();
  readonly layout = input.required<Layout>();
  readonly expandedId = input.required<string | null>();
  readonly layoutChange = output<Layout>();
  readonly toggleFile = output<string>();
  protected readonly layouts = layouts;

  protected choose(id: string) {
    const item = layouts.find(option => option.id === id);
    if (item) this.layoutChange.emit(item.id);
  }
}
