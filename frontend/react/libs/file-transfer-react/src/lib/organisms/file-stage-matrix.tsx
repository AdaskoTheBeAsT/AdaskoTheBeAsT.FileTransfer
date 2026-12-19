import { StatusBadge } from '../atoms/status-badge';
import { stages } from '../core/model';
import { FileButton } from '../molecules/file-button';
import { StageSummary } from '../molecules/stage-summary';
import { FileDetails } from './file-details';
import type { FileLayoutProps } from './file-progress-list';

export function FileStageMatrix({ files, expandedId, onToggleFile }: FileLayoutProps) {
  const expandedFile = files.find((file) => file.id === expandedId);
  return (
    <>
      <div className="up-scroll" tabIndex={0} role="region" aria-label="File stage matrix">
        <table className="up-matrix">
          <thead>
            <tr>
              <th scope="col">File</th>
              {stages.map((stage) => (
                <th scope="col" key={stage.id}>
                  {stage.label}
                </th>
              ))}
              <th scope="col">Outcome</th>
            </tr>
          </thead>
          <tbody>
            {files.map((file) => (
              <tr key={file.id} className={file.id === expandedId ? 'up-selected' : undefined}>
                <th scope="row">
                  <FileButton
                    file={file}
                    expanded={file.id === expandedId}
                    onToggle={() => onToggleFile(file.id)}
                  />
                </th>
                {file.stages.map((stage) => (
                  <td key={stage.id}>
                    <StageSummary stage={stage} />
                  </td>
                ))}
                <td>
                  <StatusBadge status={file.outcome} />
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {expandedFile && <FileDetails file={expandedFile} />}
    </>
  );
}
