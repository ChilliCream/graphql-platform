import type { ReactNode } from "react";

interface InteractiveCardProps {
  /** Settings above the diagram. */
  readonly controls: ReactNode;
  /** The drawing, hidden from assistive technology by the caller. */
  readonly children: ReactNode;
  /** Durable state below the drawing. */
  readonly status: ReactNode;
  /** Narration and playback below the state. */
  readonly footer: ReactNode;
}

/**
 * The card around an interactive Mocha diagram: settings, the drawing (in a
 * `FollowScroller` where it can be wider than the column), state and
 * playback. Controls stay reachable for keyboard and screen reader users.
 */
export function InteractiveCard({
  controls,
  children,
  status,
  footer,
}: InteractiveCardProps) {
  return (
    <div
      data-llms-ignore
      className="border-cc-card-border bg-cc-card-bg relative flex w-full flex-col gap-4 overflow-hidden rounded-2xl border p-4 backdrop-blur sm:p-5"
    >
      <div className="pointer-events-none absolute inset-x-0 top-0 h-px bg-gradient-to-r from-transparent via-white/10 to-transparent" />
      <div className="flex flex-wrap items-center gap-2">{controls}</div>
      {children}
      {status}
      {footer}
    </div>
  );
}
