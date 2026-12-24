import type { ComponentPropsWithoutRef } from "react";

/** A hand-drawn arrow from a note above to the bubble below it. */
export function PopArrow(props: ComponentPropsWithoutRef<"svg">) {
  return (
    <svg
      viewBox="0 0 40 44"
      fill="none"
      stroke="currentColor"
      strokeWidth={2.25}
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
      {...props}
    >
      <path d="M5 4C24 5 33 18 25 39" />
      <path d="M14 30L25 40L34 28" />
    </svg>
  );
}
