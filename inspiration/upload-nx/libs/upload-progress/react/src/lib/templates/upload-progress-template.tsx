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

const views = {
  list: FileProgressList, matrix: FileStageMatrix, cards: ProgressCards, board: StageBoard,
  split: SplitView, inbox: MobileInbox, swipe: SwipeView,
};

export function UploadProgressTemplate({ files, layout, expandedId, onLayoutChange, onToggleFile }: {
  files: readonly FileView[];
  layout: Layout;
  expandedId: string | null;
  onLayoutChange: (layout: Layout) => void;
  onToggleFile: (id: string) => void;
}) {
  const View = views[layout];
  return <section className="upload-progress">
    <h1>File upload progress</h1>
    <BatchSummary files={files} />
    <div className="up-panel">
      <div className="up-toolbar" role="group" aria-label="Progress layout">
        {layouts.map(item => <button key={item.id} type="button" aria-pressed={layout === item.id}
          onClick={() => onLayoutChange(item.id)}>{item.label}</button>)}
        <select aria-label="Layout" value={layout} onChange={event => onLayoutChange(event.target.value as Layout)}>
          {layouts.map(item => <option key={item.id} value={item.id}>{item.label}</option>)}
        </select>
      </div>
      {files.length ? <View files={files} expandedId={expandedId} onToggleFile={onToggleFile} />
        : <p className="up-empty">No files in this batch.</p>}
    </div>
  </section>;
}
