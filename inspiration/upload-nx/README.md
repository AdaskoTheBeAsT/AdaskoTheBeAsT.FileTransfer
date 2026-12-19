# Upload progress · Nx workspace

Explore the same simulated batch in Angular 22, React 19 and Vue 3. Each demo offers seven layouts and preserves the simulation clock when switching views. For a smaller screen, select **Mobile inbox** or **Swipe view** from the layout menu.

## Run locally

Use Node.js 24 and npm. From this directory run `npm ci`, then choose a demo.

| Command | Preview |
| --- | --- |
| `npm run angular` | http://127.0.0.1:4200 |
| `npm run react` | http://127.0.0.1:4201 |
| `npm run vue` | http://127.0.0.1:4202 |

Each command builds the app and serves its compiled output through Vite preview. Restart the command after editing the source. Run `npm run typecheck` to validate all four libraries or `npm run build` to compile the three applications into `dist`. Nx uses the workspace's local TypeScript, Angular compiler, Vue type checker and Vite through explicit project targets. The Angular target runs `ngc` before bundling and the demo imports the Angular compiler for partially compiled framework dependencies.

## Layouts

| Selector value | Export | Interaction |
| --- | --- | --- |
| `list` | `FileProgressList` | Expand a file inline |
| `matrix` | `FileStageMatrix` | Compare four stages across multiple files |
| `cards` | `ProgressCards` | Follow the four milestones and open a card for details |
| `board` | `StageBoard` | Track files as they move between processing stages |
| `split` | `SplitView` | Keep one file open beside the batch |
| `inbox` | `MobileInbox` | Filter by outcome and tap to open a bottom sheet |
| `swipe` | `SwipeView` | Swipe horizontally or use Previous and Next to browse vertical timelines |

The optional `ActivityFeed` export takes `files: readonly FileView[]` and `events: readonly ActivityEvent[]`. It displays current transfers plus the event history supplied by the host in the order received. Pass newest events first. Each event contains `id`, `fileName`, `message` and a display string for `time`.

## Atomic design

The source lives under `libs/upload-progress`. Each framework has its own `src/lib` tree and public `src/index.ts`. All three applications use the same domain types and stylesheet.

| Layer | Responsibility |
| --- | --- |
| `core` | File and stage snapshots, view models, filtering, grouping, gesture thresholds, CSS and demo fixtures |
| `atoms` | Status badge and transfer meter |
| `molecules` | File summary, file button, progress rail, stage summary and batch totals |
| `organisms` | Seven layouts, detail sheet, check results, and optional activity feed |
| `templates` | Layout selector, empty state and page composition |
| `pages` | Snapshot mapping, selection state and optional simulation controls |

## Reuse in another workspace

1. Use your workspace's library generators for a TypeScript library and the UI libraries you need. Copy the matching `src` directories into the generated libraries. Keep the generated project configuration and naming conventions.
2. Resolve `@upload-progress/core` to `core/src/index.ts`. If your generated core uses a different name, replace the imports with that name. With path-based linking, add the alias to the root TypeScript paths and use the same mapping in your bundler. With package-manager workspaces, give the generated core package that name, expose its entry point in its package exports, and declare it as a workspace dependency of each consuming library. [Nx project linking](https://nx.dev/docs/kb/typescript-project-linking)
3. Add `core/src/styles.css` to each application's global styles. For Angular, add its workspace-relative path to the app's global styles configuration. For React or Vue, import it at the app entry point using the path to the file, or expose a CSS subpath in the core package and import that.

### Mount the page

The UI examples use `@upload-progress/angular`, `@upload-progress/react`, and `@upload-progress/vue` as example library names. Import from the generated names in your workspace.

**Angular** · Import the standalone component into your host's component imports.

```ts
import { UploadProgressPage } from '@upload-progress/angular';
```

```html
<up-upload-progress-page [files]="files()" initialLayout="matrix" />
```

**React**

```tsx
import { UploadProgressPage } from '@upload-progress/react';

<UploadProgressPage files={files} initialLayout="matrix" />;
```

**Vue**

```vue
<script setup lang="ts">
import type { UploadFile } from '@upload-progress/core';
import { UploadProgressPage } from '@upload-progress/vue';

defineProps<{ files: readonly UploadFile[] }>();
</script>

<template>
  <UploadProgressPage :files="files" initial-layout="matrix" />
</template>
```

Omit `initialLayout` to start in the file list. To mount a fixed layout, pass `toFileViews(files)` as its files input. List, matrix, split and swipe also accept `expandedId` and emit `toggleFile` (React uses `onToggleFile`). Store the selected ID in the host. List and matrix support closing the expanded row by selecting it again. Wrap a standalone layout in an element with the `upload-progress` class to enable the shared styles. For a live example with fixture data, mount `UploadProgressDemo` from the same package. Its Angular selector is `up-upload-progress-demo`.

## Connect progress data

Pass an immutable array of `UploadFile` snapshots to the page. Replace the affected file and stage objects when new progress arrives. Stable file and check IDs keep details open and preserve the rendered controls during updates. The uploader, event transport, and backend policy belong to the host app.

| Stage | Snapshot fields |
| --- | --- |
| Upload from device | `upload` with `transferredBytes` and `totalBytes` when available |
| Check file type | `type.checks` with independent results for each checker |
| Scan for threats | `scan.checks` with independent results for ClamAV and YARA-X |
| Save to final storage | `save` with its own byte counts and a `complete` state after the final object is available |

A running transfer with unknown total uses an indeterminate meter. If byte counts are known, the UI shows the amount transferred and derives percent from those counts. The check and scan stages show counts and individual outcomes. A `rejected` stage blocks the file. A `failed` stage displays an operational issue such as a timeout. Set later stages to `skipped` for files whose processing has stopped. A file is ready when final storage is complete and no stage has a failure or rejection.

Example file halfway through upload:

```ts
import type { UploadFile } from '@upload-progress/core';

const file: UploadFile = {
  id: 'report-1',
  name: 'report.pdf',
  sizeBytes: 2_000_000,
  stages: {
    upload: { status: 'running', transferredBytes: 1_000_000, totalBytes: 2_000_000 },
    type: { status: 'waiting' },
    scan: { status: 'waiting' },
    save: { status: 'waiting' },
  },
};
```
