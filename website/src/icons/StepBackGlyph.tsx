import type { ComponentPropsWithoutRef } from "react";

/** A bar against a reversed play triangle: go back one step. */
export function StepBackGlyph(props: ComponentPropsWithoutRef<"svg">) {
  return (
    <svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true" {...props}>
      <rect x="5" y="5" width="3" height="14" rx="1" />
      <path d="M18 5v14L8 12z" />
    </svg>
  );
}
