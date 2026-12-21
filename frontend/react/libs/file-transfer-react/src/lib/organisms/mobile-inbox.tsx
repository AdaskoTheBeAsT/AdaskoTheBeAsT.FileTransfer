import { useState } from 'react';
import { filterFiles, filters } from '../core/layouts';
import type { InboxFilter } from '../core/layouts';
import type { FileView } from '../core/model';
import { useFileDialog } from './file-dialog';
import { FileTile } from './file-tile';

export function MobileInbox({ files }: { files: readonly FileView[] }) {
  const [filter, setFilter] = useState<InboxFilter>('All');
  const visible = filterFiles(files, filter);
  const { sheet, showFile } = useFileDialog(files);
  return (
    <div className="up-inbox">
      <div className="up-filters" role="group" aria-label="Filter files">
        {filters.map((item) => (
          <button
            key={item}
            type="button"
            aria-pressed={filter === item}
            onClick={() => setFilter(item)}
          >
            {item} {filterFiles(files, item).length}
          </button>
        ))}
      </div>
      {visible.map((file) => (
        <FileTile onOpen={showFile} key={file.id} file={file} />
      ))}
      {!visible.length && <p className="up-empty">No files in this group.</p>}
      {sheet}
    </div>
  );
}
