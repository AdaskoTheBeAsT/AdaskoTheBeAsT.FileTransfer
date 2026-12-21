import { useRef } from 'react';
import { selectedIndex, swipeDirection } from '../core/layouts';
import { FileSummary } from '../molecules/file-summary';
import { FileDetails } from './file-details';
import type { FileLayoutProps } from './file-progress-list';

export function SwipeView({ files, expandedId, onToggleFile }: FileLayoutProps) {
  const start = useRef<Touch | undefined>(undefined);
  const index = selectedIndex(files, expandedId);
  const file = files[index];
  if (!file) return null;

  function move(direction: number) {
    if (direction && files.length > 1) {
      onToggleFile(files[(index + direction + files.length) % files.length].id);
    }
  }

  return (
    <div className="up-swipe">
      <nav aria-label="Browse files">
        <button type="button" disabled={files.length < 2} onClick={() => move(-1)}>
          ‹ Previous
        </button>
        <span>
          {index + 1} of {files.length}
        </span>
        <button type="button" disabled={files.length < 2} onClick={() => move(1)}>
          Next ›
        </button>
      </nav>
      <div
        className="up-touch"
        onTouchStart={(event) => {
          start.current = event.touches.length === 1 ? event.nativeEvent.touches[0] : undefined;
        }}
        onTouchEnd={(event) => {
          move(swipeDirection(start.current, event.nativeEvent.changedTouches[0]));
          start.current = undefined;
        }}
      >
        <FileSummary file={file} />
        <FileDetails file={file} />
      </div>
    </div>
  );
}
