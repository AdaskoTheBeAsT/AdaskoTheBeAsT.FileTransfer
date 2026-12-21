import type { ActivityEvent, FileView } from '@upload-progress/core';
import { useFileDialog } from './file-dialog';
import { FileTile } from './file-tile';

export function ActivityFeed({ files, events }: { files: readonly FileView[]; events: readonly ActivityEvent[] }) {
  const { sheet, showFile } = useFileDialog(files);
  return <section className="up-feed">
    <h2>Live transfers</h2>
    {files.filter(file => file.current?.transfer).map(file => <FileTile onOpen={showFile} key={file.id} file={file} />)}
    <h2>Activity</h2>
    <ol>{events.map(event => <li key={event.id}>
      <time>{event.time}</time> <strong>{event.fileName}</strong> · {event.message}
    </li>)}</ol>
    {sheet}
  </section>;
}
