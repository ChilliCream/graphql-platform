"use client";

import type { ReactNode } from "react";

import {
  FOCUS_RING,
  TONE_TEXT,
  type Tone,
} from "@/src/components/mocha/controlStyles";
import { StepTrack } from "@/src/components/mocha/StepTrack";
import type {
  NarratedStep,
  StepPlayer,
} from "@/src/components/mocha/useStepPlayer";
import { PauseGlyph } from "@/src/icons/PauseGlyph";
import { PlayGlyph } from "@/src/icons/PlayGlyph";
import { ReplayGlyph } from "@/src/icons/ReplayGlyph";
import { StepBackGlyph } from "@/src/icons/StepBackGlyph";
import { StepForwardGlyph } from "@/src/icons/StepForwardGlyph";

interface TransportBarProps {
  readonly player: StepPlayer;
  /** The script; the current step's narration is read out when it changes. */
  readonly steps: readonly NarratedStep[];
  /** Set on the last step: how the scenario ended. */
  readonly outcome?: { readonly text: string; readonly tone: Tone } | null;
  /** Buttons that replace stepping at a decision, such as recovery choices. */
  readonly choices?: ReactNode;
  /** Replaces the player's own start over, e.g. to clear a decision too. */
  readonly onRestart?: () => void;
}

/**
 * A track of every step, previous, play, next and start-over buttons, and the
 * narration of the current step. At a gated step the gate's button plays on;
 * stepping or the track pass the gate and pause.
 */
export function TransportBar({
  player,
  steps,
  outcome,
  choices,
  onRestart,
}: TransportBarProps) {
  const { index, running, atEnd, gate } = player;
  const waiting = gate !== null || choices != null;
  const total = steps.length - 1;

  return (
    <div className="flex flex-col gap-2">
      <StepTrack steps={steps} index={index} onSeek={player.seek} />
      <div className="flex flex-wrap items-center gap-2">
        <IconControl
          label="Previous step"
          onClick={() => player.seek(index - 1)}
          disabled={index === 0}
        >
          <StepBackGlyph className="size-3.5" />
        </IconControl>
        <IconControl
          label={running ? "Pause" : atEnd ? "Play again" : "Play"}
          onClick={running ? player.pause : player.play}
          disabled={!running && waiting}
        >
          {running ? (
            <PauseGlyph className="size-3.5" />
          ) : (
            <PlayGlyph className="size-3.5" />
          )}
        </IconControl>
        <IconControl
          label="Next step"
          onClick={() => player.seek(index + 1)}
          disabled={atEnd}
        >
          <StepForwardGlyph className="size-3.5" />
        </IconControl>
        <IconControl
          label="Start over"
          onClick={onRestart ?? player.restart}
          disabled={index === 0}
        >
          <ReplayGlyph className="size-3.5" />
        </IconControl>
        {gate !== null ? (
          <button
            type="button"
            onClick={player.next}
            className={`bg-cc-accent text-cc-surface hover:bg-cc-accent-hover ml-1 inline-flex cursor-pointer items-center gap-2 rounded-md px-3 py-1.5 text-[13px] leading-5 font-medium transition-colors ${FOCUS_RING}`}
          >
            <span className="relative flex size-2" aria-hidden="true">
              <span className="bg-cc-surface/60 absolute inline-flex size-full animate-ping rounded-full motion-reduce:animate-none" />
              <span className="bg-cc-surface relative inline-flex size-2 rounded-full" />
            </span>
            {gate}
          </button>
        ) : null}
        {choices}
      </div>
      <div
        aria-live="polite"
        className="border-cc-card-border bg-cc-surface/70 mt-1 min-h-[3.25rem] rounded-lg border px-3 py-2 text-sm leading-6 text-pretty"
      >
        <span className="text-cc-ink-dim mr-2 font-mono text-xs">
          {index}/{total}
        </span>
        <span className="text-cc-ink">{steps[index].narration}</span>
        {outcome ? (
          <span className={`mt-1 block font-medium ${TONE_TEXT[outcome.tone]}`}>
            {outcome.text}
          </span>
        ) : null}
      </div>
    </div>
  );
}

interface IconControlProps {
  readonly label: string;
  readonly onClick: () => void;
  readonly disabled?: boolean;
  readonly children: ReactNode;
}

function IconControl({ label, onClick, disabled, children }: IconControlProps) {
  return (
    <button
      type="button"
      onClick={onClick}
      disabled={disabled}
      aria-label={label}
      title={label}
      className={`border-cc-card-border bg-cc-code-header text-cc-ink-dim hover:text-cc-ink disabled:hover:text-cc-ink-dim inline-flex size-8 cursor-pointer items-center justify-center rounded-md border transition-colors disabled:cursor-not-allowed disabled:opacity-40 ${FOCUS_RING}`}
    >
      {children}
    </button>
  );
}
