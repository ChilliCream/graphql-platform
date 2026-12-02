import type { ComponentPropsWithoutRef } from "react";

/** A play triangle against a bar: advance one step. */
export function StepForwardGlyph(props: ComponentPropsWithoutRef<"svg">) {
  return (
    <svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true" {...props}>
      <path d="M6 5v14l10-7z" />
      <rect x="16" y="5" width="3" height="14" rx="1" />
    </svg>
  );
}
