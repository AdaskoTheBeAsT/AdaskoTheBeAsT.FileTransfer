import { selectedIndex } from '../core/layouts';
import { FileSummary } from '../molecules/file-summary';
import { FileDetails } from './file-details';
import type { FileLayoutProps } from './file-progress-list';

export function SplitView({ files, expandedId, onToggleFile }: FileLayoutProps) {
  const selected = files[selectedIndex(files, expandedId)];
  return (
    <div className="up-split">
      <div className="up-choices">
        {files.map((file) => (
          <button
            type="button"
            key={file.id}
            aria-pressed={selected?.id === file.id}
            onClick={() => {
              if (file.id !== selected?.id) onToggleFile(file.id);
            }}
          >
            <FileSummary file={file} />
          </button>
        ))}
      </div>
      {selected && <FileDetails file={selected} />}
    </div>
  );
}
