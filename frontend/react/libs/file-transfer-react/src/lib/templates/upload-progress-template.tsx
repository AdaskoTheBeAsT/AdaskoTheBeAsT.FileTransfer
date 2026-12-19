import { layouts } from '../core/layouts';
import type { ActivityEvent } from '../core/layouts';
import type { FileView, Layout } from '../core/model';
import { BatchSummary } from '../molecules/batch-summary';
import { ActivityFeed } from '../organisms/activity-feed';
import { FileProgressList } from '../organisms/file-progress-list';
import { FileStageMatrix } from '../organisms/file-stage-matrix';
import { MobileInbox } from '../organisms/mobile-inbox';
import { ProgressCards } from '../organisms/progress-cards';
import { SplitView } from '../organisms/split-view';
import { StageBoard } from '../organisms/stage-board';
import { SwipeView } from '../organisms/swipe-view';

export function UploadProgressTemplate({
  files,
  events = [],
  layout,
  expandedId,
  showToolbar = true,
  heading = '',
  onLayoutChange,
  onToggleFile,
}: {
  files: readonly FileView[];
  events?: readonly ActivityEvent[];
  layout: Layout;
  expandedId: string | null;
  showToolbar?: boolean;
  heading?: string;
  onLayoutChange: (layout: Layout) => void;
  onToggleFile: (id: string) => void;
}) {
  const renderBody = () => {
    if (!files.length && layout !== 'activity') {
      return (
        <p className="up-empty">
          No files in this batch yet. Select files above or switch to Simulated Batch.
        </p>
      );
    }
    switch (layout) {
      case 'list':
        return (
          <FileProgressList
            files={files}
            expandedId={expandedId}
            onToggleFile={onToggleFile}
          />
        );
      case 'matrix':
        return (
          <FileStageMatrix
            files={files}
            expandedId={expandedId}
            onToggleFile={onToggleFile}
          />
        );
      case 'cards':
        return <ProgressCards files={files} />;
      case 'board':
        return <StageBoard files={files} />;
      case 'split':
        return <SplitView files={files} expandedId={expandedId} onToggleFile={onToggleFile} />;
      case 'inbox':
        return <MobileInbox files={files} />;
      case 'swipe':
        return <SwipeView files={files} expandedId={expandedId} onToggleFile={onToggleFile} />;
      case 'activity':
        return <ActivityFeed files={files} events={events} />;
    }
  };

  return (
    <section className="upload-progress">
      {heading && <h2>{heading}</h2>}
      <BatchSummary files={files} />
      <div className="up-panel">
        {showToolbar && (
          <div className="up-toolbar" role="group" aria-label="Progress layout">
            {layouts.map((item) => (
              <button
                key={item.id}
                type="button"
                aria-pressed={layout === item.id}
                onClick={() => onLayoutChange(item.id)}
              >
                {item.label}
              </button>
            ))}
            <select
              aria-label="Layout"
              value={layout}
              onChange={(event) => onLayoutChange(event.target.value as Layout)}
            >
              {layouts.map((item) => (
                <option key={item.id} value={item.id}>
                  {item.label}
                </option>
              ))}
            </select>
          </div>
        )}
        {renderBody()}
      </div>
    </section>
  );
}
