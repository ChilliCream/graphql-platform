import { motion } from "motion/react";

import { useReducedMotionPreference } from "@/src/nitro/lib/motion";

import type { FrameEvent } from "./examples";
import { BAD, FILM, OK, STOPPED } from "./palette";
import { PlaybackControls } from "./Playback";
import { StepBubble } from "./StepBubble";
import { TextTabs } from "./TextTabs";
import type { Run } from "./useRun";

const FRAME_COLORS: Record<FrameEvent["frame"], string> = {
  open: FILM[1],
  closed: STOPPED,
  failed: BAD,
};

interface RunProps {
  readonly run: Run;
}

/** Chooses how the run ends. */
export function OutcomeTabs({ run }: RunProps) {
  return (
    <TextTabs
      label="Outcome"
      options={run.example.outcomes.map(({ label }) => ({
        value: label,
        label,
      }))}
      value={run.outcome.label}
      onChange={run.choose}
    />
  );
}

/**
 * A run to step through: every step is a bubble, and steps that run one after the
 * other touch. A bubble goes to the moment its step runs.
 */
export function Stage({ run }: RunProps) {
  const { example, outcome, moments, playback, steps, frame, finished } = run;
  const { index, playing, jump } = playback;
  const reducedMotion = useReducedMotionPreference();
  return (
    <div data-llms-ignore className="px-4 pt-9 pb-6 sm:px-8">
      <div
        className={`grid justify-center ${
          example.parallel
            ? "gap-x-6 sm:gap-x-12"
            : example.frame
              ? "gap-x-4 sm:gap-x-10"
              : ""
        }`}
        style={{
          gridTemplateColumns: `repeat(${example.steps.length}, minmax(0, var(--bubble-size, 8.25rem)))`,
        }}
      >
        {example.frame && (
          <div
            className={`relative -mx-1.5 -mt-5 rounded-3xl border transition-opacity duration-300 sm:-mx-5 ${
              frame ? "opacity-100" : "opacity-0"
            }`}
            style={{
              gridColumn: `${example.frame.from + 1} / ${example.frame.to + 2}`,
              gridRow: 1,
              borderColor: `${FRAME_COLORS[frame?.frame ?? "closed"]}66`,
            }}
          >
            <span className="bg-cc-surface text-cc-prose absolute top-0 left-1/2 -translate-x-1/2 -translate-y-1/2 px-2 text-xs whitespace-nowrap">
              {frame?.note}
            </span>
            {frame && run.deadline && (
              <motion.span
                aria-hidden="true"
                className="absolute inset-x-5 -bottom-px h-0.5 origin-left"
                style={{ backgroundColor: FRAME_COLORS[frame.frame] }}
                initial={{ scaleX: 0 }}
                animate={{ scaleX: frame.frame === "failed" ? 1 : 0.6 }}
                transition={{ duration: reducedMotion ? 0 : 0.8 }}
              />
            )}
          </div>
        )}
        {example.steps.map((name, i) => {
          const step = steps[i];
          return (
            <div key={name} style={{ gridColumn: i + 1, gridRow: 1 }}>
              <StepBubble
                name={name}
                state={step?.state ?? "idle"}
                note={step?.value ?? step?.note}
                playing={playing}
                onSelect={() =>
                  jump(moments.findIndex((m) => m.steps.includes(i)))
                }
              />
            </div>
          );
        })}
      </div>
      <div className="mt-3 flex flex-col items-center gap-4">
        <p
          role="status"
          aria-live={playing ? "off" : "polite"}
          className="text-cc-heading grid min-h-14 place-content-center text-center text-base text-balance sm:min-h-12 sm:text-lg sm:leading-6"
        >
          <span>
            {moments[index].text}
            {finished && (
              <>
                {" "}
                <span
                  className="font-mono text-[0.9em] font-semibold"
                  style={{ color: outcome.ok ? OK : BAD }}
                >
                  {outcome.result}
                </span>
              </>
            )}
          </span>
        </p>
        <PlaybackControls playback={playback} />
      </div>
    </div>
  );
}
