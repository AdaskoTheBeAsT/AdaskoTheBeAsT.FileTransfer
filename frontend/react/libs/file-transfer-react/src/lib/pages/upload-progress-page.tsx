import { useMemo, useState } from 'react';
import type { ActivityEvent } from '../core/layouts';
import type { Layout, UploadFile } from '../core/model';
import { toFileViews } from '../core/presentation';
import { UploadProgressTemplate } from '../templates/upload-progress-template';

export function UploadProgressPage({
  files,
  events = [],
  initialLayout = 'list',
  showToolbar = true,
  heading = '',
}: {
  files: readonly UploadFile[];
  events?: readonly ActivityEvent[];
  initialLayout?: Layout;
  showToolbar?: boolean;
  heading?: string;
}) {
  const [layout, setLayout] = useState<Layout>(initialLayout);
  const [expandedId, setExpandedId] = useState<string | null>(null);
  const views = useMemo(() => toFileViews(files), [files]);

  return (
    <UploadProgressTemplate
      files={views}
      events={events}
      layout={layout}
      expandedId={expandedId}
      showToolbar={showToolbar}
      heading={heading}
      onLayoutChange={setLayout}
      onToggleFile={(id) => setExpandedId((current) => (current === id ? null : id))}
    />
  );
}
