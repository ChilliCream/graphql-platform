"use client";

import type { ComponentType, ReactNode } from "react";

import { FOCUS_RING } from "@/src/components/focusRing";
import { StepTrack } from "@/src/components/step-player/StepTrack";
import {
  type NarratedStep,
  PLAYBACK_SPEEDS,
  type PlaybackSpeed,
  type StepOutcomeTone,
  type StepPlayer,
} from "@/src/components/step-player/useStepPlayer";
import { ArrowRightIcon } from "@/src/icons/ArrowRight";
import { CheckGlyph } from "@/src/icons/CheckGlyph";
import { CrossGlyph } from "@/src/icons/CrossGlyph";
import { PauseGlyph } from "@/src/icons/PauseGlyph";
import { PlayGlyph } from "@/src/icons/PlayGlyph";
import { ReplayGlyph } from "@/src/icons/ReplayGlyph";
import { StepBackGlyph } from "@/src/icons/StepBackGlyph";
import { StepForwardGlyph } from "@/src/icons/StepForwardGlyph";
import { WarningIcon } from "@/src/icons/Warning";

interface StepChoice {
  readonly label: string;
  readonly onSelect: () => void;
}

interface StepPlayerPanelProps {
  readonly player: StepPlayer;
  /** The script the player steps through. */
  readonly steps: readonly NarratedStep[];
  /** Actions the reader picks from to go on, shown instead of playback. */
  readonly choices?: readonly StepChoice[] | null;
  /** Replaces the player's own start over, e.g. to clear a choice too. */
  readonly onRestart?: () => void;
}

/**
 * Playback for a step player: a track of every step, the buttons, and the
 * current step's narration, with the outcome on the last step. The main
 * button plays, pauses or plays again, and at a gated step it is the gate's
 * button. Start over, previous and next sit together, and the speed buttons
 * change how long each step stays. Previous and next pass gates and pause.
 * The narration keeps the
 * height of the longest step, so content below does not move while it plays.
 */
export function StepPlayerPanel({
  player,
  steps,
  choices,
  onRestart,
}: StepPlayerPanelProps) {
  const { index, atEnd, gate } = player;
  const restart = onRestart ?? player.restart;
  const last = steps.length - 1;
  const current = steps[index];
  const outcome = atEnd ? current.outcome : null;

  return (
    <div className="border-cc-card-border bg-cc-surface/60 @container flex flex-col rounded-xl border">
      <div className="px-2 pt-1.5 sm:px-3">
        <StepTrack
          steps={steps}
          index={index}
          running={player.running}
          stepMs={player.stepMs}
          waiting={gate !== null}
          onSeek={player.seek}
        />
      </div>
      <div className="flex flex-wrap items-center gap-2 px-3 pb-3 sm:px-4">
        <div className="border-cc-card-border bg-cc-code-header flex overflow-hidden rounded-lg border">
          <StepButton
            label="Start over"
            onClick={restart}
            disabled={index === 0}
          >
            <ReplayGlyph className="size-3.5" />
          </StepButton>
          <span className="bg-cc-card-border w-px" aria-hidden="true" />
          <StepButton
            label="Previous step"
            onClick={() => player.seek(index - 1)}
            disabled={index === 0}
          >
            <StepBackGlyph className="size-3.5" />
          </StepButton>
          <span className="bg-cc-card-border w-px" aria-hidden="true" />
          <StepButton
            label="Next step"
            onClick={() => player.seek(index + 1)}
            disabled={atEnd}
          >
            <StepForwardGlyph className="size-3.5" />
          </StepButton>
        </div>
        <div className="order-last flex basis-full flex-wrap gap-2 @lg:order-none @lg:basis-auto">
          {choices && choices.length > 0 ? (
            choices.map((c) => (
              <button
                key={c.label}
                type="button"
                onClick={c.onSelect}
                className={`bg-cc-accent/10 text-cc-heading ring-cc-accent/50 hover:bg-cc-accent/20 group inline-flex h-8 grow cursor-pointer items-center justify-center gap-1.5 rounded-lg px-3 text-[13px] font-medium ring-1 transition-colors ring-inset @lg:grow-0 ${FOCUS_RING}`}
              >
                {c.label}
                <ArrowRightIcon className="text-cc-accent size-3.5 transition-transform group-hover:translate-x-0.5" />
              </button>
            ))
          ) : (
            <MainButton player={player} onRestart={onRestart} />
          )}
        </div>
        <SpeedControl speed={player.speed} onChange={player.setSpeed} />
      </div>
      <p className="sr-only" aria-live="polite">
        {current.narration}
        {outcome ? ` ${outcome.text}` : null}
      </p>
      <div
        aria-hidden="true"
        className="border-cc-card-border grid border-t px-4 pt-3 pb-4 sm:px-5"
      >
        {steps.map((s, step) => (
          <div
            key={step}
            className={`[grid-area:1/1] ${step === index ? "animate-step-in" : "invisible"}`}
          >
            <p className="font-mono text-[11px] leading-5 tracking-wider uppercase">
              {step === 0 ? (
                <span className="text-cc-ink-dim">Start</span>
              ) : (
                <>
                  <span className="text-cc-accent">Step {step}</span>
                  <span className="text-cc-ink-dim"> of {last}</span>
                </>
              )}
            </p>
            <p className="text-cc-heading mt-1 text-[15px] leading-6 text-pretty">
              {s.narration}
            </p>
          </div>
        ))}
        {outcome ? (
          <OutcomeNote text={outcome.text} tone={outcome.tone} />
        ) : null}
      </div>
    </div>
  );
}

interface MainButtonProps {
  readonly player: StepPlayer;
  /** Runs before playing again, e.g. to clear a choice. */
  readonly onRestart?: () => void;
}

/** Plays, pauses or plays again; at a gated step, it is the gate's button. */
function MainButton({ player, onRestart }: MainButtonProps) {
  const base = `inline-flex h-8 min-w-[6.5rem] grow cursor-pointer items-center justify-center gap-2 rounded-lg px-3 text-[13px] font-medium transition-colors @lg:grow-0 ${FOCUS_RING}`;

  if (player.gate !== null) {
    return (
      <button
        type="button"
        onClick={player.next}
        className={`bg-cc-accent text-cc-surface hover:bg-cc-accent-hover shadow-cc-accent/40 group shadow-[0_0_20px_-4px] ${base}`}
      >
        <GateMark />
        {player.gate}
        <ArrowRightIcon className="size-3.5 transition-transform group-hover:translate-x-0.5" />
      </button>
    );
  }

  if (player.running) {
    return (
      <button
        type="button"
        onClick={player.pause}
        className={`bg-cc-code-header text-cc-ink ring-cc-card-border hover:text-cc-heading ring-1 ring-inset ${base}`}
      >
        <PauseGlyph className="size-3.5" />
        Pause
      </button>
    );
  }

  return (
    <button
      type="button"
      onClick={() => {
        if (player.atEnd) {
          onRestart?.();
        }
        player.play();
      }}
      className={`bg-cc-accent/15 text-cc-heading ring-cc-accent/40 hover:bg-cc-accent/25 ring-1 ring-inset ${base}`}
    >
      {player.atEnd ? (
        <ReplayGlyph className="text-cc-accent size-3.5" />
      ) : (
        <PlayGlyph className="text-cc-accent size-3.5" />
      )}
      {player.atEnd ? "Play again" : "Play"}
    </button>
  );
}

interface SpeedControlProps {
  readonly speed: PlaybackSpeed;
  readonly onChange: (speed: PlaybackSpeed) => void;
}

/** The playback speeds as a row of buttons; the current one is pressed. */
function SpeedControl({ speed, onChange }: SpeedControlProps) {
  return (
    <div
      role="group"
      aria-label="Playback speed"
      title="Playback speed"
      className="border-cc-card-border bg-cc-code-header ml-auto flex h-8 items-center gap-0.5 rounded-lg border p-0.5"
    >
      {PLAYBACK_SPEEDS.map((s) => (
        <button
          key={s}
          type="button"
          aria-pressed={s === speed}
          aria-label={`${s}x speed`}
          onClick={() => onChange(s)}
          className={`inline-flex h-full w-9 cursor-pointer items-center justify-center rounded-md text-xs font-medium tabular-nums transition-colors ${FOCUS_RING} ${
            s === speed
              ? "bg-cc-accent/15 text-cc-heading ring-cc-accent/40 ring-1 ring-inset"
              : "text-cc-ink-dim hover:bg-cc-hover hover:text-cc-ink"
          }`}
        >
          {/* Trimmed to the digits, so they center on what is drawn. */}
          <span className="[text-box:trim-both_cap_alphabetic]">{s}×</span>
        </button>
      ))}
    </div>
  );
}

/** The ring that marks a gated step on the track, pulsing. */
function GateMark() {
  return (
    <span className="relative flex size-2.5" aria-hidden="true">
      <span className="absolute inline-flex size-full animate-ping rounded-full bg-current opacity-50 motion-reduce:animate-none" />
      <span className="relative inline-flex size-2.5 rounded-full border-2 border-current" />
    </span>
  );
}

interface StepButtonProps {
  readonly label: string;
  readonly onClick: () => void;
  readonly disabled: boolean;
  readonly children: ReactNode;
}

function StepButton({ label, onClick, disabled, children }: StepButtonProps) {
  return (
    <button
      type="button"
      onClick={onClick}
      disabled={disabled}
      aria-label={label}
      title={label}
      className={`text-cc-ink-dim hover:bg-cc-hover hover:text-cc-heading disabled:hover:text-cc-ink-dim inline-flex size-8 cursor-pointer items-center justify-center transition-colors focus-visible:ring-inset disabled:cursor-not-allowed disabled:opacity-35 disabled:hover:bg-transparent ${FOCUS_RING}`}
    >
      {children}
    </button>
  );
}

const OUTCOME_LOOK: Record<
  StepOutcomeTone,
  {
    readonly box: string;
    readonly Icon: ComponentType<{ className?: string }> | null;
  }
> = {
  good: {
    box: "bg-cc-success/10 text-cc-success ring-cc-success/30",
    Icon: CheckGlyph,
  },
  bad: {
    box: "bg-cc-danger/10 text-cc-danger ring-cc-danger/30",
    Icon: CrossGlyph,
  },
  warn: {
    box: "bg-cc-warning/10 text-cc-warning ring-cc-warning/30",
    Icon: WarningIcon,
  },
  info: { box: "bg-cc-accent/10 text-cc-accent ring-cc-accent/30", Icon: null },
  neutral: {
    box: "bg-cc-hover text-cc-heading ring-cc-card-border",
    Icon: null,
  },
};

interface OutcomeNoteProps {
  readonly text: string;
  readonly tone: StepOutcomeTone;
}

function OutcomeNote({ text, tone }: OutcomeNoteProps) {
  const { box, Icon } = OUTCOME_LOOK[tone];
  return (
    <p
      className={`mt-3 flex items-start gap-2 rounded-lg px-3 py-2 text-sm leading-6 font-medium text-pretty ring-1 ring-inset ${box}`}
    >
      {Icon ? <Icon className="mt-1 size-4 shrink-0" /> : null}
      {text}
    </p>
  );
}
