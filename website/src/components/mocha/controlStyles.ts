/** Shared styles for the controls of the interactive Mocha diagrams. */

export const FOCUS_RING =
  "focus-visible:ring-cc-accent/50 focus-visible:ring-2 focus-visible:outline-none";

/** How a value reads: as expected, a success, a warning or a failure. */
export type Tone = "neutral" | "good" | "warn" | "bad" | "info";

export const TONE_DOT: Record<Tone, string> = {
  neutral: "bg-cc-ink-dim/70",
  good: "bg-cc-success",
  warn: "bg-cc-warning",
  bad: "bg-cc-danger",
  info: "bg-cc-accent",
};

export const TONE_TEXT: Record<Tone, string> = {
  neutral: "text-cc-heading",
  good: "text-cc-success",
  warn: "text-cc-warning",
  bad: "text-cc-danger",
  info: "text-cc-accent",
};
