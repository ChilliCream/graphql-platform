"use client";

import { type ReactNode, useEffect, useRef, useState } from "react";

import { useReducedMotionPreference } from "@/src/nitro/lib/motion";
import { ArrowRightIcon } from "@/src/icons/ArrowRight";

interface FollowScrollerProps {
  /**
   * Horizontal range of the drawing, in its own pixels, that the current step
   * is about. When it is out of view the scroller brings it to the middle.
   */
  readonly focus: readonly [number, number] | null;
  readonly children: ReactNode;
}

/**
 * Lets an interactive diagram that is wider than the column scroll sideways,
 * as `VisualScroller` does for the looping ones, and follows the step being
 * shown so a reader on a phone does not miss it. Edge fades and a hint show
 * that there is more.
 */
export function FollowScroller({ focus, children }: FollowScrollerProps) {
  const ref = useRef<HTMLDivElement>(null);
  const reducedMotion = useReducedMotionPreference();
  const [overflows, setOverflows] = useState(false);
  const [atStart, setAtStart] = useState(true);
  const [atEnd, setAtEnd] = useState(false);

  useEffect(() => {
    const el = ref.current;
    if (!el) {
      return;
    }
    const update = () => {
      setOverflows(el.scrollWidth > el.clientWidth + 1);
      setAtStart(el.scrollLeft <= 1);
      setAtEnd(el.scrollLeft + el.clientWidth >= el.scrollWidth - 1);
    };
    update();
    const ro = new ResizeObserver(update);
    ro.observe(el);
    if (el.firstElementChild) {
      ro.observe(el.firstElementChild);
    }
    el.addEventListener("scroll", update, { passive: true });
    return () => {
      ro.disconnect();
      el.removeEventListener("scroll", update);
    };
  }, []);

  const lo = focus?.[0];
  const hi = focus?.[1];

  useEffect(() => {
    const el = ref.current;
    if (!el || lo === undefined || hi === undefined) {
      return;
    }
    if (el.scrollWidth <= el.clientWidth + 1) {
      return;
    }
    const margin = 16;
    const left = el.scrollLeft;
    const right = left + el.clientWidth;
    if (lo >= left + margin && hi <= right - margin) {
      return;
    }
    el.scrollTo({
      left: Math.max(0, (lo + hi) / 2 - el.clientWidth / 2),
      behavior: reducedMotion ? "auto" : "smooth",
    });
  }, [lo, hi, reducedMotion]);

  return (
    <div>
      <div className="relative">
        <div
          ref={ref}
          tabIndex={overflows ? 0 : undefined}
          role={overflows ? "region" : undefined}
          aria-label={overflows ? "Diagram, scrolls sideways" : undefined}
          className="focus-visible:ring-cc-accent/50 overflow-x-auto overscroll-x-contain rounded-lg focus-visible:ring-2 focus-visible:outline-none"
        >
          {children}
        </div>
        {overflows && !atStart ? (
          <div
            aria-hidden="true"
            className="from-cc-surface pointer-events-none absolute inset-y-0 left-0 w-8 bg-gradient-to-r to-transparent"
          />
        ) : null}
        {overflows && !atEnd ? (
          <div
            aria-hidden="true"
            className="from-cc-surface pointer-events-none absolute inset-y-0 right-0 w-8 bg-gradient-to-l to-transparent"
          />
        ) : null}
      </div>
      {overflows ? (
        <p
          aria-hidden="true"
          className="text-cc-ink-dim mt-2 flex items-center justify-center gap-1.5 text-xs"
        >
          Scroll sideways to see the whole diagram
          <ArrowRightIcon className="size-3.5" />
        </p>
      ) : null}
    </div>
  );
}
