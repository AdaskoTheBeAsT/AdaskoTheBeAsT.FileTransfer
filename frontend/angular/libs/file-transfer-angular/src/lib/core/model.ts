export const stages = [
  { id: 'upload', label: 'Upload from device', active: 'Uploading', complete: 'Uploaded' },
  { id: 'type', label: 'Check file type', active: 'Checking file type', complete: 'Type verified' },
  { id: 'scan', label: 'Scan for threats', active: 'Scanning for threats', complete: 'Scans passed' },
  { id: 'save', label: 'Save to final storage', active: 'Saving to final storage', complete: 'Saved' },
] as const;

export type StageId = (typeof stages)[number]['id'];
export type Layout =
  | 'list'
  | 'matrix'
  | 'cards'
  | 'board'
  | 'split'
  | 'inbox'
  | 'swipe'
  | 'activity';

export interface CheckResult {
  readonly id: string;
  readonly label: string;
  readonly status: 'waiting' | 'running' | 'passed' | 'rejected' | 'failed' | 'skipped';
  readonly detail?: string;
}

export type StageProgress =
  | { readonly status: 'waiting' | 'skipped' }
  | {
      readonly status: 'running' | 'complete';
      readonly transferredBytes?: number;
      readonly totalBytes?: number;
      readonly checks?: readonly CheckResult[];
    }
  | {
      readonly status: 'rejected' | 'failed';
      readonly label: string;
      readonly detail?: string;
      readonly checks?: readonly CheckResult[];
    };

export interface UploadFile {
  readonly id: string;
  readonly name: string;
  readonly sizeBytes: number;
  readonly stages: Readonly<Record<StageId, StageProgress>>;
}

export type Tone = 'neutral' | 'active' | 'success' | 'danger' | 'warning';

export interface StatusLabel {
  readonly tone: Tone;
  readonly label: string;
}

export interface TransferView {
  readonly percent?: number;
  readonly bytesLabel?: string;
  readonly label: string;
}

export interface CheckView extends StatusLabel {
  readonly id: string;
  readonly name: string;
  readonly detail?: string;
}

export interface StageView extends StatusLabel {
  readonly id: StageId;
  readonly title: string;
  readonly detail?: string;
  readonly transfer?: TransferView;
  readonly checks: readonly CheckView[];
}

export interface FileView {
  readonly id: string;
  readonly name: string;
  readonly size: string;
  readonly current: StageView | undefined;
  readonly status: StatusLabel;
  readonly outcome: StatusLabel;
  readonly stages: readonly StageView[];
}
