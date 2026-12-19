import { useEffect, useRef, useState } from 'react';
import type { FileView } from '../core/model';
import { FileDetails } from './file-details';

export function useFileDialog(files: readonly FileView[]) {
  const [fileId, setFileId] = useState<string | null>(null);
  const dialog = useRef<HTMLDialogElement>(null);
  const file = files.find((item) => item.id === fileId);
  const visible = Boolean(file);

  useEffect(() => {
    const el = dialog.current;
    if (!el) return;
    if (visible) {
      if (!el.open && typeof el.showModal === 'function') {
        el.showModal();
      }
    } else if (el.open && typeof el.close === 'function') {
      el.close();
    }
  }, [visible]);

  const handleClose = () => {
    if (dialog.current && typeof dialog.current.close === 'function') {
      dialog.current.close();
    }
    setFileId(null);
  };

  const sheet = (
    <dialog
      className="up-sheet"
      ref={dialog}
      aria-label={file?.name}
      onClose={() => setFileId(null)}
    >
      <button className="up-close" type="button" onClick={handleClose}>
        Close
      </button>
      {file && <FileDetails file={file} />}
    </dialog>
  );

  return { sheet, showFile: setFileId };
}
