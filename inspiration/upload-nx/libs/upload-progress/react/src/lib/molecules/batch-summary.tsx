import { batchMetrics } from '@upload-progress/core';
import type { FileView } from '@upload-progress/core';

export function BatchSummary({ files }: { files: readonly FileView[] }) {
  return <dl className="up-metrics" aria-label="Batch summary">
    {batchMetrics(files).map(metric => <div key={metric.label} className="up-metric">
      <dt>{metric.label}</dt><dd>{metric.value}</dd>
    </div>)}
  </dl>;
}
