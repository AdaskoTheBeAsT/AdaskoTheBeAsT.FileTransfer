import type { ActivityEvent } from '../core/layouts';
import type { FileView } from '../core/model';
import { useFileDialog } from './file-dialog';
import { FileTile } from './file-tile';

export function ActivityFeed({
  files,
  events,
}: {
  files: readonly FileView[];
  events: readonly ActivityEvent[];
}) {
  const { sheet, showFile } = useFileDialog(files);
  const transfers = files.filter((file) => Boolean(file.current?.transfer));
  return (
    <section className="up-feed">
      <h2>Live transfers</h2>
      {transfers.length > 0 ? (
        transfers.map((file) => <FileTile onOpen={showFile} key={file.id} file={file} />)
      ) : (
        <p className="up-empty">No active byte transfers right now.</p>
      )}
      <h2>Activity</h2>
      {events.length > 0 ? (
        <ol>
          {events.map((event) => (
            <li key={event.id}>
              <time>{event.time}</time> <strong>{event.fileName}</strong> · {event.message}
            </li>
          ))}
        </ol>
      ) : (
        <p className="up-empty">No activity events recorded yet.</p>
      )}
      {sheet}
    </section>
  );
}
