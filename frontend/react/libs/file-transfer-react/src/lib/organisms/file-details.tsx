import { StatusBadge } from '../atoms/status-badge';
import type { FileView } from '../core/model';
import { StageSummary } from '../molecules/stage-summary';

export function FileDetails({ file }: { file: FileView }) {
  return (
    <section className="up-inspector" aria-label={`Stages for ${file.name}`}>
      <h2>{file.name} · Stage details</h2>
      <ol className="up-steps">
        {file.stages.map((stage) => (
          <li className="up-step" key={stage.id}>
            <strong>{stage.title}</strong>
            <StageSummary stage={stage} />
            {stage.checks.length > 0 && (
              <ul className="up-checks">
                {stage.checks.map((check) => (
                  <li key={check.id}>
                    <strong>{check.name}</strong>
                    <StatusBadge status={check} />
                    {check.detail && <span className="up-small">{check.detail}</span>}
                  </li>
                ))}
              </ul>
            )}
          </li>
        ))}
      </ol>
    </section>
  );
}
