import { useMemo, useState } from 'react';
import { toFileViews } from '@upload-progress/core';
import type { Layout, UploadFile } from '@upload-progress/core';
import { UploadProgressTemplate } from '../templates/upload-progress-template';

export function UploadProgressPage({ files, initialLayout = 'list' }: {
  files: readonly UploadFile[];
  initialLayout?: Layout;
}) {
  const [layout, setLayout] = useState(initialLayout);
  const [expandedId, setExpandedId] = useState<string | null>(null);
  const views = useMemo(() => toFileViews(files), [files]);

  return <UploadProgressTemplate
    files={views}
    layout={layout}
    expandedId={expandedId}
    onLayoutChange={setLayout}
    onToggleFile={id => setExpandedId(current => current === id ? null : id)}
  />;
}
