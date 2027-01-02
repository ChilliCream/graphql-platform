import { type ReactNode, useEffect, useState } from "react";

import { FOCUS_RING } from "@/src/components/focusRing";
import { PauseGlyph } from "@/src/icons/PauseGlyph";
import { PlayGlyph } from "@/src/icons/PlayGlyph";
import { ReplayGlyph } from "@/src/icons/ReplayGlyph";
import { StepBackGlyph } from "@/src/icons/StepBackGlyph";
import { useReducedMotionPreference } from "@/src/nitro/lib/motion";

/** Time to read a text and find the marked code, in milliseconds. */
function readingTime(text: string): number {
  return 1800 + text.split(" ").length * 200;
}

export interface Playback {
  readonly index: number;
  readonly last: number;
  readonly playing: boolean;
  /** Stops playing and goes to a position. */
  readonly jump: (index: number) => void;
  /** Goes to the start and waits there. */
  readonly restart: () => void;
  /** Plays or pauses. Plays from the start at the end. */
  readonly toggle: () => void;
}

/**
 * A position in a run that the reader moves, or that moves on by itself after a
 * click on play. `texts` is what is said at each position. Keep the array between
 * renders.
 */
export function usePlayback(texts: readonly string[], start: number): Playback {
  const [index, setIndex] = useState(start);
  const [started, setStarted] = useState(false);
  const last = texts.length - 1;
  const playing = started && index < last;

  useEffect(() => {
    if (!playing) {
      return;
    }
    const timer = setTimeout(
      () => setIndex(index + 1),
      readingTime(texts[index]),
    );
    return () => clearTimeout(timer);
  }, [playing, index, texts]);

  const jump = (next: number) => {
    setStarted(false);
    setIndex(next);
  };
  return {
    index,
    last,
    playing,
    jump,
    restart: () => jump(0),
    toggle: () => {
      if (index === last) {
        setIndex(0);
      }
      setStarted(!playing);
    },
  };
}

interface ControlProps {
  readonly label: string;
  readonly disabled?: boolean;
  readonly onClick: () => void;
  readonly children: ReactNode;
}

function Control({ label, disabled, onClick, children }: ControlProps) {
  return (
    <button
      type="button"
      aria-label={label}
      aria-disabled={disabled}
      onClick={disabled ? undefined : onClick}
      className={`border-cc-card-border text-cc-heading not-aria-disabled:hover:bg-cc-hover grid size-11 shrink-0 cursor-pointer place-items-center rounded-lg border transition-colors aria-disabled:cursor-default aria-disabled:opacity-35 [&>svg]:size-5 ${FOCUS_RING}`}
    >
      {children}
    </button>
  );
}

interface PlaybackControlsProps {
  readonly playback: Playback;
}

/** Buttons to go back, to go on, and to play or pause. */
export function PlaybackControls({ playback }: PlaybackControlsProps) {
  const { index, last, playing, jump, restart, toggle } = playback;
  const reducedMotion = useReducedMotionPreference();
  const ended = index === last;
  return (
    <div className="flex items-center gap-2">
      <Control
        label="Back"
        disabled={index === 0}
        onClick={() => jump(index - 1)}
      >
        <StepBackGlyph />
      </Control>
      <button
        type="button"
        onClick={() => (ended ? restart() : jump(index + 1))}
        className={`bg-cc-heading text-cc-surface hover:bg-cc-white h-11 w-32 cursor-pointer rounded-lg text-sm font-semibold transition-colors ${FOCUS_RING}`}
      >
        {ended ? "Start over" : "Next"}
      </button>
      {!reducedMotion && (
        <Control
          label={ended ? "Play again" : playing ? "Pause" : "Play"}
          onClick={toggle}
        >
          {ended ? <ReplayGlyph /> : playing ? <PauseGlyph /> : <PlayGlyph />}
        </Control>
      )}
    </div>
  );
}
