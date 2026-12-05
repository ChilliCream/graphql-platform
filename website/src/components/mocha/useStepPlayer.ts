"use client";

import { type RefObject, useCallback, useEffect, useState } from "react";

import { useReducedMotionPreference } from "@/src/nitro/lib/motion";

export interface PlayerStep {
  /** How long the step stays on screen before the next one plays. */
  readonly ms: number;
  /**
   * Label of the button that starts this step, such as "Restart worker".
   * Playback stops in front of a gated step until the reader presses it.
   */
  readonly gate?: string;
}

/** A step with the sentence shown while it is on screen. */
export interface NarratedStep extends PlayerStep {
  readonly narration: string;
}

export interface StepPlayer {
  /** The step on screen; 0 is the starting state, before anything happens. */
  readonly index: number;
  /** Steps advance on their own. */
  readonly running: boolean;
  /** The last step is on screen. */
  readonly atEnd: boolean;
  /** Label of the button the next step waits for, if it waits for one. */
  readonly gate: string | null;
  readonly play: () => void;
  readonly pause: () => void;
  /** Shows the next step, or the gated step when called from its button. */
  readonly next: () => void;
  /** Shows the given step, clamped to the script, and pauses. */
  readonly seek: (index: number) => void;
  /** Returns to the starting state and plays again where motion is allowed. */
  readonly restart: () => void;
  /** Plays on from the current step, e.g. after the script grew. */
  readonly resume: () => void;
}

/**
 * Steps an interactive diagram through a script. Playback starts the first
 * time the diagram scrolls into view, holds while it is out of view, and stops
 * in front of gated steps. Under reduced motion nothing plays on its own; the
 * reader steps through with the buttons.
 */
export function useStepPlayer(
  rootRef: RefObject<HTMLElement | null>,
  steps: readonly PlayerStep[],
): StepPlayer {
  const reducedMotion = useReducedMotionPreference();
  const [index, setIndex] = useState(0);
  const [playing, setPlaying] = useState(false);
  const [visible, setVisible] = useState(false);
  const [seen, setSeen] = useState(false);

  const last = steps.length - 1;
  const at = Math.min(index, last);
  const atEnd = at >= last;
  const gate = atEnd ? null : (steps[at + 1].gate ?? null);
  const running = playing && visible && !atEnd && gate === null;

  useEffect(() => {
    const root = rootRef.current;
    if (!root) {
      return;
    }
    const io = new IntersectionObserver(
      (entries) => {
        const inView = entries[entries.length - 1]?.isIntersecting ?? false;
        setVisible(inView);
        if (inView) {
          setSeen(true);
        }
      },
      { threshold: 0.35 },
    );
    io.observe(root);
    return () => io.disconnect();
  }, [rootRef]);

  // The first time the diagram is seen, it starts playing by itself.
  const [autoStarted, setAutoStarted] = useState(false);
  if (seen && !autoStarted) {
    setAutoStarted(true);
    if (!reducedMotion) {
      setPlaying(true);
    }
  }

  useEffect(() => {
    if (!running) {
      return;
    }
    const id = window.setTimeout(
      () => setIndex((i) => Math.min(i + 1, last)),
      steps[at].ms,
    );
    return () => window.clearTimeout(id);
  }, [running, at, last, steps]);

  const play = useCallback(() => {
    if (atEnd) {
      setIndex(0);
    }
    setPlaying(true);
  }, [atEnd]);

  const pause = useCallback(() => setPlaying(false), []);

  const next = useCallback(() => {
    if (atEnd) {
      return;
    }
    setIndex(at + 1);
    // Pressing a gate's button carries on playing; stepping pauses.
    setPlaying(gate !== null && !reducedMotion);
  }, [at, atEnd, gate, reducedMotion]);

  const seek = useCallback(
    (to: number) => {
      setIndex(Math.max(0, Math.min(to, last)));
      setPlaying(false);
    },
    [last],
  );

  const restart = useCallback(() => {
    setIndex(0);
    setPlaying(!reducedMotion);
  }, [reducedMotion]);

  const resume = useCallback(() => {
    setPlaying(!reducedMotion);
  }, [reducedMotion]);

  return {
    index: at,
    running,
    atEnd,
    gate,
    play,
    pause,
    next,
    seek,
    restart,
    resume,
  };
}
