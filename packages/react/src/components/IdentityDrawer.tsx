"use client";

import { useEffect, useId, useRef, type ReactNode } from "react";
import { IdentityButton } from "./IdentityButton";

export interface IdentityDrawerProps {
  readonly open: boolean;
  readonly title: string;
  readonly description?: string;
  readonly busy?: boolean;
  readonly onClose: () => void;
  readonly children: ReactNode;
  readonly footer?: ReactNode;
}

/** Shared modal side sheet. Native dialog provides modality, focus trapping and Escape handling. */
export function IdentityDrawer({ open, title, description, busy = false, onClose, children, footer }: IdentityDrawerProps) {
  const ref = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  const descriptionId = useId();
  useEffect(() => {
    const dialog = ref.current;
    if (!dialog || !open) return;
    const opener = document.activeElement;
    if (!dialog.open) dialog.showModal();
    return () => {
      if (dialog.open) dialog.close();
      if (opener instanceof HTMLElement && opener.isConnected) opener.focus();
    };
  }, [open]);

  return (
    <dialog ref={ref} className="gi-drawer" data-gi-component="drawer"
      aria-labelledby={titleId} aria-describedby={description ? descriptionId : undefined}
      aria-busy={busy}
      onCancel={event => { event.preventDefault(); if (!busy) onClose(); }}>
      <header className="gi-drawer-header">
        <div>
          <p className="gi-drawer-eyebrow">Identity &amp; Access</p>
          <h2 id={titleId}>{title}</h2>
          {description ? <p id={descriptionId} className="gi-muted">{description}</p> : null}
        </div>
        <IdentityButton className="gi-drawer-close" disabled={busy} aria-label="Close drawer" onClick={onClose}>×</IdentityButton>
      </header>
      <div className="gi-drawer-body">{children}</div>
      {footer ? <footer className="gi-drawer-footer">{footer}</footer> : null}
    </dialog>
  );
}
