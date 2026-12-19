import type { FileView } from '../core/model';
import { batchMetrics } from '../core/presentation';

export function BatchSummary({ files }: { files: readonly FileView[] }) {
  return (
    <dl className="up-metrics" aria-label="Batch summary">
      {batchMetrics(files).map((metric) => (
        <div key={metric.label} className="up-metric">
          <dt>{metric.label}</dt>
          <dd>{metric.value}</dd>
        </div>
      ))}
    </dl>
  );
}
