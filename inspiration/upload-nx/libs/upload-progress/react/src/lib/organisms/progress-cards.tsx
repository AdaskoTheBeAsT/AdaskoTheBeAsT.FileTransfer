import type { FileView } from '@upload-progress/core';
import { useFileDialog } from './file-dialog';
import { FileTile } from './file-tile';

export function ProgressCards({ files }: { files: readonly FileView[] }) {
  const { sheet, showFile } = useFileDialog(files);
  return <div className="up-cards">
    {files.map(file => <FileTile onOpen={showFile} key={file.id} file={file} rail />)}
    {sheet}
  </div>;
}
