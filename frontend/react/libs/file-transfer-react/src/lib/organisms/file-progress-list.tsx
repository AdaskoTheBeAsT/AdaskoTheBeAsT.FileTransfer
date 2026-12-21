import { StatusBadge } from '../atoms/status-badge';
import { TransferMeter } from '../atoms/transfer-meter';
import type { FileView } from '../core/model';
import { FileButton } from '../molecules/file-button';
import { FileDetails } from './file-details';

export interface FileLayoutProps {
  files: readonly FileView[];
  expandedId: string | null;
  onToggleFile: (id: string) => void;
}

export function FileProgressList({ files, expandedId, onToggleFile }: FileLayoutProps) {
  return (
    <>
      <div className="up-list-head" aria-hidden="true">
        <span>File</span>
        <span>Current status</span>
        <span>Progress</span>
      </div>
      <ul className="up-list" aria-label="File progress">
        {files.map((file) => {
          const expanded = expandedId === file.id;
          return (
            <li key={file.id}>
              <div className={expanded ? 'up-row up-selected' : 'up-row'}>
                <FileButton
                  file={file}
                  expanded={expanded}
                  onToggle={() => onToggleFile(file.id)}
                />
                <StatusBadge status={file.status} />
                <div>
                  {file.current?.transfer && <TransferMeter transfer={file.current.transfer} />}
                  {file.current?.detail && <span className="up-small">{file.current.detail}</span>}
                </div>
              </div>
              {expanded && <FileDetails file={file} />}
            </li>
          );
        })}
      </ul>
    </>
  );
}
