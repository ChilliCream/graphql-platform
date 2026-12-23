"use client";

import { type KeyboardEvent, type PointerEvent, useRef, useState } from "react";

import { FOCUS_RING } from "@/src/components/focusRing";
import type { NarratedStep } from "@/src/components/step-player/useStepPlayer";
import { useReducedMotionPreference } from "@/src/nitro/lib/motion";

interface StepTrackProps {
  /** The script; step 0 is the starting state. */
  readonly steps: readonly NarratedStep[];
  /** The step on screen. */
  readonly index: number;
  /** The step on screen moves on by itself after its time is up. */
  readonly running: boolean;
  /** How long the step on screen stays before the next one plays. */
  readonly stepMs: number;
  /** The next step waits for its button. */
  readonly waiting: boolean;
  readonly onSeek: (index: number) => void;
}

const KEY_DELTA: Record<string, number> = {
  ArrowLeft: -1,
  ArrowDown: -1,
  ArrowRight: 1,
  ArrowUp: 1,
};

/**
 * One dot per step on a line, filled up to the step on screen. While playing,
 * the line to the next step fills until it shows. A step that waits for a
 * button is a ring, and pulses while playback waits for it. Hovering a dot
 * previews its narration; clicking or dragging jumps to it, and arrow keys,
 * Home and End move between steps.
 */
export function StepTrack({
  steps,
  index,
  running,
  stepMs,
  waiting,
  onSeek,
}: StepTrackProps) {
  const reducedMotion = useReducedMotionPreference();
  const railRef = useRef<HTMLDivElement>(null);
  const [hovered, setHovered] = useState<number | null>(null);
  const last = steps.length - 1;
  const share = (step: number) => (last === 0 ? 0 : step / last);
  const at = (step: number) => `${share(step) * 100}%`;

  const stepAt = (clientX: number) => {
    const rail = railRef.current?.getBoundingClientRect();
    if (!rail || rail.width === 0) {
      return 0;
    }
    const x = (clientX - rail.left) / rail.width;
    return Math.min(last, Math.max(0, Math.round(x * last)));
  };

  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    const to =
      e.key === "Home"
        ? 0
        : e.key === "End"
          ? last
          : e.key in KEY_DELTA
            ? index + KEY_DELTA[e.key]
            : null;
    if (to === null) {
      return;
    }
    e.preventDefault();
    onSeek(to);
  };

  const onPointerDown = (e: PointerEvent<HTMLDivElement>) => {
    if (e.button !== 0) {
      return;
    }
    e.currentTarget.setPointerCapture(e.pointerId);
    onSeek(stepAt(e.clientX));
  };

  const onPointerMove = (e: PointerEvent<HTMLDivElement>) => {
    const step = stepAt(e.clientX);
    setHovered(step);
    if (e.currentTarget.hasPointerCapture(e.pointerId)) {
      onSeek(step);
    }
  };

  const preview = hovered === null ? null : steps[hovered];

  return (
    <div
      role="slider"
      tabIndex={0}
      aria-label="Step"
      aria-valuemin={0}
      aria-valuemax={last}
      aria-valuenow={index}
      aria-valuetext={
        index === 0 ? `Start, ${last} steps` : `Step ${index} of ${last}`
      }
      onKeyDown={onKeyDown}
      onPointerDown={onPointerDown}
      onPointerMove={onPointerMove}
      onPointerLeave={() => setHovered(null)}
      className={`relative h-7 cursor-pointer touch-pan-y rounded-md select-none ${FOCUS_RING}`}
    >
      <div ref={railRef} className="absolute inset-x-2 top-1/2">
        <span className="bg-cc-ink-faint absolute inset-x-0 -top-px h-0.5 rounded-full" />
        <span
          className="bg-cc-accent/60 absolute -top-px left-0 h-0.5 rounded-full"
          style={{ width: at(index) }}
        />
        {running && !reducedMotion && index < last ? (
          <span
            key={`${index}:${stepMs}`}
            className="animate-step-fill bg-cc-accent/60 absolute -top-px h-0.5 origin-left rounded-full"
            style={{
              left: at(index),
              width: at(1),
              animationDuration: `${stepMs}ms`,
            }}
          />
        ) : null}
        {steps.map((s, step) => (
          <StepDot
            key={step}
            left={at(step)}
            state={
              step < index ? "done" : step === index ? "current" : "upcoming"
            }
            gated={s.gate !== undefined}
            pulsing={waiting && step === index + 1}
            hovered={step === hovered}
          />
        ))}
      </div>
      {preview && hovered !== null ? (
        <div
          aria-hidden="true"
          className="pointer-events-none absolute bottom-full z-20 mb-1.5 w-60"
          style={{
            left: `clamp(0px, calc(0.5rem + (100% - 1rem) * ${share(hovered)} - 7.5rem), calc(100% - 15rem))`,
          }}
        >
          <div className="border-cc-card-border bg-cc-code-header rounded-lg border px-3 py-2 text-xs leading-5 shadow-lg shadow-black/40">
            <div className="text-cc-ink-dim font-mono text-[10px] tracking-wider uppercase">
              {hovered === 0 ? "Start" : `Step ${hovered}`}
              {preview.gate ? (
                <span className="text-cc-accent"> · {preview.gate}</span>
              ) : null}
            </div>
            <p className="text-cc-ink mt-0.5 line-clamp-3">
              {preview.narration}
            </p>
          </div>
        </div>
      ) : null}
    </div>
  );
}

interface StepDotProps {
  readonly left: string;
  readonly state: "done" | "current" | "upcoming";
  /** The step waits for a button. */
  readonly gated: boolean;
  /** Playback waits for this step's button. */
  readonly pulsing: boolean;
  readonly hovered: boolean;
}

function StepDot({ left, state, gated, pulsing, hovered }: StepDotProps) {
  const look =
    state === "current"
      ? "bg-cc-accent ring-cc-accent/25 size-3 ring-4"
      : state === "done"
        ? "bg-cc-accent size-2"
        : gated
          ? "border-cc-accent bg-cc-surface size-2.5 border-2"
          : "border-cc-ink-dim/50 bg-cc-surface size-2 border";

  return (
    <span
      className="absolute top-0 flex -translate-x-1/2 -translate-y-1/2 items-center justify-center"
      style={{ left }}
    >
      {pulsing ? (
        <span className="bg-cc-accent/60 absolute inline-flex size-2.5 animate-ping rounded-full motion-reduce:animate-none" />
      ) : null}
      <span
        className={`relative inline-flex rounded-full transition-[transform,background-color] duration-200 ${look} ${hovered ? "scale-150" : ""}`}
      />
    </span>
  );
}
