"use client";

import { findExample } from "./examples";
import { OutcomeTabs, Stage } from "./Stage";
import { useRun } from "./useRun";

interface FoamVisualProps {
  /** ID of the example, e.g. "retry". */
  readonly name: string;
  /** One sentence on what the example shows, rendered below it. */
  readonly caption: string;
}

/** A runnable Foam example with a caption, for use in Markdown content. */
export function FoamVisual({ name, caption }: FoamVisualProps) {
  const run = useRun(findExample(name));
  return (
    <figure className="my-8">
      <div className="border-cc-card-border bg-cc-surface overflow-hidden rounded-2xl border">
        <div className="border-cc-card-border flex min-h-12 border-b px-4 sm:px-6">
          <OutcomeTabs run={run} />
        </div>
        <Stage run={run} />
      </div>
      <figcaption className="text-cc-ink-dim mt-3 text-center text-sm text-pretty">
        {caption}
      </figcaption>
    </figure>
  );
}
