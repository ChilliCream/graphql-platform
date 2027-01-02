import type { ReactNode } from "react";

import { CheckGlyph } from "@/src/icons/CheckGlyph";
import { CrossGlyph } from "@/src/icons/CrossGlyph";

interface ExampleProps {
  /** What the example shows, in a few words. */
  readonly title?: string;
  /** A fenced code block or `SyntaxTabs`. */
  readonly children: ReactNode;
}

interface DoDontProps {
  /** One `Dont` and one `Do`. */
  readonly children: ReactNode;
}

/** Puts a `Dont` and a `Do` next to each other when the column is wide enough. */
export function DoDont({ children }: DoDontProps) {
  return (
    <div className="@container my-8">
      <div className="grid gap-4 *:my-0 @min-[56rem]:grid-cols-2">
        {children}
      </div>
    </div>
  );
}

/** An example to follow. */
export function Do({ title, children }: ExampleProps) {
  return (
    <Example
      label={<DoLabel />}
      title={title}
      frame="ring-cc-success/35"
      bar="bg-cc-success/10"
    >
      {children}
    </Example>
  );
}

/** An example to avoid. */
export function Dont({ title, children }: ExampleProps) {
  return (
    <Example
      label={<DontLabel />}
      title={title}
      frame="ring-cc-danger/35"
      bar="bg-cc-danger/10"
    >
      {children}
    </Example>
  );
}

/** A green check and "Do", also for table headers. */
export function DoLabel() {
  return (
    <span className="text-cc-success shrink-0 font-bold whitespace-nowrap">
      <CheckGlyph className="mr-2 inline size-4 align-[-0.15em]" />
      Do
    </span>
  );
}

/** A red cross and "Don't", also for table headers. */
export function DontLabel() {
  return (
    <span className="text-cc-danger shrink-0 font-bold whitespace-nowrap">
      <CrossGlyph className="mr-2 inline size-4 align-[-0.15em]" />
      Don&apos;t
    </span>
  );
}

interface FrameProps extends ExampleProps {
  readonly label: ReactNode;
  readonly frame: string;
  readonly bar: string;
}

function Example({ label, title, frame, bar, children }: FrameProps) {
  return (
    <div
      className={`bg-cc-code-bg my-6 min-w-0 overflow-hidden rounded-lg ring-1 ${frame}`}
    >
      <p className={`flex items-baseline gap-3 px-4 py-2.5 text-sm ${bar}`}>
        {label}
        {title && (
          <>
            {/* Separates label and title for screen readers and text exports. */}
            <span className="sr-only">: </span>
            <span className="text-cc-ink text-pretty">{title}</span>
          </>
        )}
      </p>
      {/* The code block fills the frame instead of drawing its own. */}
      <div className="*:my-0 [&_figure]:my-0 [&_figure]:rounded-none [&_figure]:shadow-none [&_figure]:ring-0">
        {children}
      </div>
    </div>
  );
}
