import type { FileView, Layout, StageId } from './model';

export interface LayoutDefinition {
  readonly id: Layout;
  readonly label: string;
  readonly appName: string;
  readonly description: string;
}

export const layouts = [
  {
    id: 'list',
    label: 'File list',
    appName: 'ui-list',
    description: 'Expand a file inline to inspect upload, MIME, scan, and storage stages.',
  },
  {
    id: 'matrix',
    label: 'Stage matrix',
    appName: 'ui-matrix',
    description: 'Compare all four transfer stages across multiple files in one grid.',
  },
  {
    id: 'cards',
    label: 'Progress cards',
    appName: 'ui-cards',
    description: 'Follow the four milestones on each card and open any card for full stage details.',
  },
  {
    id: 'board',
    label: 'Stage board',
    appName: 'ui-board',
    description: 'Track files as they flow across processing lanes from upload to final storage.',
  },
  {
    id: 'split',
    label: 'Split view',
    appName: 'ui-split',
    description: 'Keep one file inspector pinned beside the live batch list.',
  },
  {
    id: 'inbox',
    label: 'Mobile inbox',
    appName: 'ui-inbox',
    description: 'Filter files by outcome and tap any row to inspect details in a bottom sheet.',
  },
  {
    id: 'swipe',
    label: 'Swipe view',
    appName: 'ui-swipe',
    description: 'Swipe horizontally or step with Previous/Next through vertical stage timelines.',
  },
  {
    id: 'activity',
    label: 'Activity feed',
    appName: 'ui-activity',
    description: 'Watch live transfers alongside a chronological stream of pipeline events.',
  },
] as const satisfies readonly LayoutDefinition[];

export function getLayoutDefinition(layout: Layout): LayoutDefinition {
  return layouts.find((item) => item.id === layout) ?? layouts[0];
}

export const shortLabels: Record<StageId, string> = {
  upload: 'Upload',
  type: 'Type',
  scan: 'Scan',
  save: 'Save',
};

export const filters = ['All', 'Active', 'Issues', 'Ready'] as const;
export type InboxFilter = (typeof filters)[number];

export function filterFiles(files: readonly FileView[], filter: InboxFilter) {
  switch (filter) {
    case 'All':
      return files;
    case 'Active':
      return files.filter((file) => ['active', 'neutral'].includes(file.outcome.tone));
    case 'Issues':
      return files.filter((file) => ['danger', 'warning'].includes(file.outcome.tone));
    case 'Ready':
      return files.filter((file) => file.outcome.tone === 'success');
  }
}

const lanes = {
  waiting: 'Waiting',
  upload: 'Uploading',
  type: 'Checking type',
  scan: 'Scanning',
  save: 'Saving',
  ready: 'Ready',
  issues: 'Needs attention',
};

function laneFor(file: FileView): keyof typeof lanes {
  switch (file.outcome.tone) {
    case 'danger':
    case 'warning':
      return 'issues';
    case 'success':
      return 'ready';
    default:
      return file.current?.id ?? 'waiting';
  }
}

export function groupFiles(files: readonly FileView[]) {
  return Object.entries(lanes)
    .map(([id, label]) => ({
      id,
      label,
      files: files.filter((file) => laneFor(file) === id),
    }))
    .filter((group) => group.id !== 'waiting' || group.files.length > 0);
}

export function selectedIndex(files: readonly FileView[], id: string | null) {
  return Math.max(0, files.findIndex((file) => file.id === id));
}

export function swipeDirection(start: Touch | undefined, end: Touch): number {
  if (!start) return 0;
  const dx = end.clientX - start.clientX;
  const dy = end.clientY - start.clientY;
  if (Math.abs(dx) < 55 || Math.abs(dx) < Math.abs(dy) * 1.6) return 0;
  return dx < 0 ? 1 : -1;
}

export interface ActivityEvent {
  readonly id: string;
  readonly time: string;
  readonly message: string;
  readonly fileName: string;
}
