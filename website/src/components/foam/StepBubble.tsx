import { motion } from "motion/react";

import { FOCUS_RING } from "@/src/components/focusRing";

import { BubbleArt, BubbleName, Words } from "./Bubble";
import type { StepState } from "./examples";
import { BAD, FILM, OK } from "./palette";

const NOTE_COLORS: Partial<Record<StepState, string>> = {
  done: OK,
  failed: BAD,
};

interface StepBubbleProps {
  readonly name: string;
  readonly state: StepState;
  /** Shown below the bubble: what the step returned, or why it did not. */
  readonly note?: string;
  /** Whether the ring closes slowly, because the run plays. */
  readonly playing: boolean;
  /** Goes to the moment the step runs. */
  readonly onSelect: () => void;
}

/** A step of a run. A ring closes around its bubble while the step runs. */
export function StepBubble({
  name,
  state,
  note,
  playing,
  onSelect,
}: StepBubbleProps) {
  return (
    <div>
      <button
        type="button"
        onClick={onSelect}
        className={`group relative grid aspect-square w-full cursor-pointer place-items-center rounded-full ${FOCUS_RING}`}
      >
        <span className="bg-cc-heading/0 group-hover:bg-cc-heading/8 absolute inset-[3%] rounded-full transition-colors" />
        <BubbleArt state={state} className="absolute inset-0 h-full w-full">
          {state === "running" && (
            <motion.circle
              cx="50"
              cy="50"
              r="48"
              fill="none"
              stroke={FILM[1]}
              strokeWidth="1.8"
              strokeLinecap="round"
              transform="rotate(-90 50 50)"
              initial={{ pathLength: 0 }}
              animate={{ pathLength: 1 }}
              transition={{ duration: playing ? 1.8 : 0, ease: "linear" }}
            />
          )}
        </BubbleArt>
        <BubbleName name={name} state={state} />
      </button>
      <p
        className="text-cc-ink-dim mt-2 min-h-8 px-1 text-center font-mono text-[0.68rem] leading-snug sm:text-[0.8rem]"
        style={{ color: NOTE_COLORS[state] }}
      >
        {note && <Words text={note} />}
      </p>
    </div>
  );
}
