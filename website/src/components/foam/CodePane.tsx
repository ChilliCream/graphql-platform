"use client";

import {
  type PointerEvent,
  type RefObject,
  useEffect,
  useRef,
  useState,
} from "react";

import { CodeLine, type LineState } from "./CodeLine";
import type { CodeText } from "./codeLines";
import { SyntaxSwitch } from "./SyntaxSwitch";

/** Height of a line of code, relative to its font size. */
const LINE_HEIGHT = 1.6;

interface CodePaneProps {
  /** File name, shown above the code. */
  readonly name: string;
  /** Whether the name is a title instead of a file name. */
  readonly titled?: boolean;
  readonly numbered?: boolean;
  /** Shown next to the name, e.g. whether the code builds. */
  readonly status?: { readonly text: string; readonly color: string };
  readonly lines: readonly CodeText[];
  /** Whether the code exists in LINQ and fluent syntax. */
  readonly switchable?: boolean;
  /** Marks lines by index, e.g. the one that is running. */
  readonly states?: ReadonlyMap<number, LineState>;
  /** Larger text, for a few lines without the code around them. */
  readonly excerpt?: boolean;
  /** Receives the index of the line under the pointer, or null for none. */
  readonly onLine?: (line: number | null) => void;
}

/** Whether the element has more content than it can show side by side. */
function useOverflows(ref: RefObject<HTMLElement | null>): boolean {
  const [overflows, setOverflows] = useState(false);
  useEffect(() => {
    const element = ref.current;
    const content = element?.firstElementChild;
    if (!element || !content) {
      return;
    }
    const observer = new ResizeObserver(() =>
      setOverflows(element.scrollWidth > element.clientWidth),
    );
    observer.observe(element);
    observer.observe(content);
    return () => observer.disconnect();
  }, [ref]);
  return overflows;
}

/** A code editor pane: a bar with the file name and the syntax, and the code. */
export function CodePane({
  name,
  titled = false,
  numbered = false,
  status,
  lines,
  switchable = false,
  states,
  excerpt = false,
  onLine,
}: CodePaneProps) {
  const codeRef = useRef<HTMLDivElement>(null);
  const overflows = useOverflows(codeRef);
  let number = 0;
  const point = (event: PointerEvent) => {
    const { target } = event;
    const line = target instanceof Element && target.closest("code > *");
    onLine?.(
      line ? [...(line.parentElement?.children ?? [])].indexOf(line) : null,
    );
  };
  return (
    <div className="min-w-0">
      <div
        className={`border-cc-card-border bg-cc-bg/40 flex min-h-12 items-stretch justify-between gap-3 border-b px-4 ${numbered ? "sm:px-5" : "sm:px-6"}`}
      >
        <span
          className={`self-center truncate ${
            titled
              ? "font-heading text-cc-heading text-h6"
              : "text-cc-ink-dim font-mono text-xs"
          }`}
        >
          {name}
          {status && (
            <span
              className="font-body ml-3 text-sm font-semibold"
              style={{ color: status.color }}
            >
              {status.text}
            </span>
          )}
        </span>
        {switchable && (
          <div className="flex shrink-0">
            <SyntaxSwitch />
          </div>
        )}
      </div>
      <div
        ref={codeRef}
        role="region"
        aria-label={name}
        tabIndex={overflows ? 0 : undefined}
        style={{ lineHeight: LINE_HEIGHT }}
        onPointerMove={onLine && point}
        onPointerDown={onLine && point}
        onPointerLeave={(event) => {
          // A finger leaves as soon as it lifts, so a tap keeps its line.
          if (event.pointerType === "mouse") {
            onLine?.(null);
          }
        }}
        className={`focus-visible:ring-cc-accent overflow-x-auto py-3.5 font-mono focus-visible:ring-2 focus-visible:outline-none focus-visible:ring-inset ${
          excerpt
            ? "text-xs sm:text-[15px] sm:leading-[1.75]!"
            : "text-xs sm:text-[13px]"
        }`}
      >
        <pre>
          <code className="relative block">
            {lines.map((line, i) => (
              <CodeLine
                key={`${i}-${line.text}`}
                line={line}
                number={
                  !numbered
                    ? undefined
                    : line.change === "removed"
                      ? null
                      : ++number
                }
                state={states?.get(i)}
              />
            ))}
          </code>
        </pre>
      </div>
    </div>
  );
}
