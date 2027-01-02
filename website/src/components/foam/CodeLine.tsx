import { highlightCSharp } from "@/src/components/highlightCSharp";

import type { CodeText } from "./codeLines";
import { BAD } from "./palette";

export type LineState =
  "running" | "succeeded" | "failed" | "skipped" | "linked" | "linkedFailed";

const STATE_CLASSES: Record<LineState, string> = {
  running: "bg-cc-accent/15 shadow-[inset_2px_0_0_var(--color-cc-accent)]",
  succeeded: "bg-cc-success/12 shadow-[inset_2px_0_0_var(--color-cc-success)]",
  failed: "bg-cc-danger/15 shadow-[inset_2px_0_0_var(--color-cc-danger)]",
  skipped: "opacity-55",
  // Next to each other, the panes show a band behind the lines instead.
  linked: "max-lg:bg-cc-accent/13",
  linkedFailed: "max-lg:bg-cc-danger/16",
};

function toneOf({ change, error }: CodeText): string {
  if (change === "removed") {
    return "bg-cc-danger/12";
  }
  if (change === "added") {
    return "bg-cc-hover";
  }
  return error ? "bg-cc-danger/6" : "";
}

interface CodeLineProps {
  readonly line: CodeText;
  /** Line number, null for a line that was removed, or undefined for none. */
  readonly number?: number | null;
  readonly state?: LineState;
}

/** A line of C# that can be struck out, marked as new, underlined, or running. */
export function CodeLine({ line, number, state }: CodeLineProps) {
  const { text, change, error } = line;
  const indent = text.length - text.trimStart().length;
  return (
    <span
      className={`flex min-w-max transition-[background-color,opacity] duration-300 ${
        state ? STATE_CLASSES[state] : toneOf(line)
      }`}
    >
      <span
        aria-hidden="true"
        className={`text-cc-ink-dim shrink-0 select-none ${
          number === undefined
            ? "w-4 sm:w-6"
            : "w-6 pr-2 text-right sm:w-10 sm:pr-4"
        }`}
      >
        {number === null ? "-" : number}
      </span>
      {error ? (
        <span>
          {highlightCSharp(text.slice(0, error.start))}
          <span
            className="text-cc-heading underline decoration-wavy underline-offset-4"
            style={{ textDecorationColor: BAD }}
          >
            {text.slice(error.start, error.start + error.length)}
          </span>
          {highlightCSharp(text.slice(error.start + error.length))}
        </span>
      ) : change === "removed" ? (
        <span className="opacity-60">
          {text.slice(0, indent)}
          <del style={{ textDecorationColor: BAD }}>
            {highlightCSharp(text.slice(indent))}
          </del>
        </span>
      ) : (
        <span>{highlightCSharp(text || " ")}</span>
      )}
      {/* Keeps the lines apart in the Markdown export of the page. */}
      <span hidden>{"\n"}</span>
    </span>
  );
}
