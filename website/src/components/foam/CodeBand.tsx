import { motion } from "motion/react";
import { useLayoutEffect, useRef, useState } from "react";

import { useReducedMotionPreference } from "@/src/nitro/lib/motion";

import type { LineState } from "./CodeLine";

/** The first and the last of some lines, by index. */
export type LineRange = readonly [first: number, last: number];

/** Lines of the left code, and the lines of the right code they lead to. */
export interface Link {
  readonly left: LineRange;
  /** Null for a band that ends between the panes. */
  readonly right: LineRange | null;
  readonly failed?: boolean;
}

/** Where the band bends, measured from the middle between the panes. */
const BEND_START = -44;
const BEND_END = 14;
/** Space above and below the lines in the band. */
const PADDING = 2;

/** The upper and lower edge of some lines, from the top of `root`. */
function edges(root: HTMLElement, pane: number, [first, last]: LineRange) {
  const lines = root.querySelectorAll("code")[pane]?.children;
  const upper = lines?.[first]?.getBoundingClientRect();
  const lower = lines?.[last]?.getBoundingClientRect();
  const { top } = root.getBoundingClientRect();
  return upper && lower
    ? [upper.top - top - PADDING, lower.bottom - top + PADDING]
    : null;
}

/** All bands have the same commands, so one can turn into another. */
function bandPath(root: HTMLElement, { left, right }: Link): string | null {
  const from = edges(root, 0, left);
  const to = right ? edges(root, 1, right) : from;
  if (!from || !to) {
    return null;
  }
  const [y1, y2] = from;
  const [y3, y4] = to;
  const width = root.clientWidth;
  const a = width / 2 + BEND_START;
  const b = right ? width / 2 + BEND_END : a;
  const end = right ? width : a;
  const middle = (a + b) / 2;
  return `M0 ${y1}L${a} ${y1}C${middle} ${y1} ${middle} ${y3} ${b} ${y3}L${end} ${y3}L${end} ${y4}L${b} ${y4}C${middle} ${y4} ${middle} ${y2} ${a} ${y2}L0 ${y2}Z`;
}

/** Marks lines in the band, for screens too narrow to show it. */
export function linkedLines(
  range: LineRange | null | undefined,
  failed = false,
): ReadonlyMap<number, LineState> {
  const [first, last] = range ?? [0, -1];
  return new Map(
    Array.from({ length: last - first + 1 }, (_, i) => [
      first + i,
      failed ? "linkedFailed" : "linked",
    ]),
  );
}

interface CodeBandProps {
  /** What to connect, or null to show no band. */
  readonly link: Link | null;
}

/**
 * A band from lines of one code pane to lines of the pane next to it, as in a
 * diff. Belongs into the element around the panes. Hidden where they are stacked.
 */
export function CodeBand({ link }: CodeBandProps) {
  const ref = useRef<SVGSVGElement>(null);
  const [path, setPath] = useState<string | null>(null);
  const reducedMotion = useReducedMotionPreference();

  useLayoutEffect(() => {
    const root = ref.current?.parentElement;
    if (!root) {
      return;
    }
    const observer = new ResizeObserver(() =>
      setPath(link && bandPath(root, link)),
    );
    observer.observe(root);
    return () => observer.disconnect();
  }, [link]);

  return (
    <svg
      ref={ref}
      aria-hidden="true"
      className="pointer-events-none absolute inset-0 h-full w-full max-lg:hidden"
    >
      {path && (
        <motion.path
          className={`transition-[fill] duration-300 ${link?.failed ? "fill-cc-danger/16" : "fill-cc-accent/13"}`}
          initial={false}
          animate={{ d: path }}
          transition={{ duration: reducedMotion ? 0 : 0.45, ease: "easeInOut" }}
        />
      )}
    </svg>
  );
}
