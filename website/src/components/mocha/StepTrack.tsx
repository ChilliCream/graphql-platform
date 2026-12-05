"use client";

import type { KeyboardEvent, PointerEvent } from "react";

import { FOCUS_RING } from "@/src/components/mocha/controlStyles";
import type { NarratedStep } from "@/src/components/mocha/useStepPlayer";

interface StepTrackProps {
  /** The script; step 0 is the starting state and has no segment. */
  readonly steps: readonly NarratedStep[];
  /** The step on screen. */
  readonly index: number;
  readonly onSeek: (index: number) => void;
}

const KEY_DELTA: Record<string, number> = {
  ArrowLeft: -1,
  ArrowDown: -1,
  ArrowRight: 1,
  ArrowUp: 1,
};

/**
 * One segment per step, filled up to the step on screen. A step that waits
 * for a button is outlined until it is reached. Clicking or dragging jumps to
 * a step; arrow keys, Home and End move between steps.
 */
export function StepTrack({ steps, index, onSeek }: StepTrackProps) {
  const total = steps.length - 1;

  const seekAt = (e: PointerEvent<HTMLDivElement>) => {
    const rect = e.currentTarget.getBoundingClientRect();
    const share = (e.clientX - rect.left) / rect.width;
    onSeek(Math.min(total, Math.max(1, Math.ceil(share * total))));
  };

  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    const to =
      e.key === "Home"
        ? 0
        : e.key === "End"
          ? total
          : e.key in KEY_DELTA
            ? index + KEY_DELTA[e.key]
            : null;
    if (to === null) {
      return;
    }
    e.preventDefault();
    onSeek(to);
  };

  return (
    <div
      role="slider"
      tabIndex={0}
      aria-label="Step"
      aria-valuemin={0}
      aria-valuemax={total}
      aria-valuenow={index}
      aria-valuetext={
        index === 0 ? `Start, ${total} steps` : `Step ${index} of ${total}`
      }
      onKeyDown={onKeyDown}
      onPointerDown={(e) => {
        if (e.button !== 0) {
          return;
        }
        e.currentTarget.setPointerCapture(e.pointerId);
        seekAt(e);
      }}
      onPointerMove={(e) => {
        if (e.currentTarget.hasPointerCapture(e.pointerId)) {
          seekAt(e);
        }
      }}
      className={`flex cursor-pointer touch-pan-y gap-[3px] rounded-sm py-2 select-none ${FOCUS_RING}`}
    >
      {steps.slice(1).map((s, i) => {
        const step = i + 1;
        const fill =
          step === index
            ? "bg-cc-accent"
            : step < index
              ? "bg-cc-accent/45"
              : s.gate
                ? "border border-cc-accent/70"
                : "bg-cc-ink-faint hover:bg-cc-ink-dim/50";
        return (
          <span
            key={step}
            title={`${step}. ${s.gate ? `${s.gate}: ` : ""}${s.narration}`}
            className={`h-1.5 min-w-0 flex-1 rounded-full transition-colors ${fill}`}
          />
        );
      })}
    </div>
  );
}
