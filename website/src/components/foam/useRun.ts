import { useMemo, useState } from "react";

import type { LineState } from "./CodeLine";
import type {
  Example,
  FrameEvent,
  Outcome,
  StepEvent,
  StepState,
} from "./examples";
import { type Moment, momentsOf } from "./moments";
import { type Playback, usePlayback } from "./Playback";

const LINE_STATES: Partial<Record<StepState, LineState>> = {
  running: "running",
  done: "succeeded",
  failed: "failed",
};

/** The step that runs, or the last one that did, and how to mark its line. */
function currentStep(outcome: Outcome, cursor: number): Run["current"] {
  const event = outcome.events
    .slice(0, cursor)
    .filter((e): e is StepEvent => "step" in e && e.state in LINE_STATES)
    .pop();
  const state = event && LINE_STATES[event.state];
  return state ? { step: event.step, state } : null;
}

export interface Run {
  readonly example: Example;
  readonly outcome: Outcome;
  /** Starts again with another outcome. */
  readonly choose: (label: string) => void;
  readonly moments: readonly Moment[];
  readonly playback: Playback;
  /** What each step shows, or undefined before it runs. */
  readonly steps: readonly (StepEvent | undefined)[];
  readonly frame?: FrameEvent;
  readonly deadline: boolean;
  readonly current: {
    readonly step: number;
    readonly state: LineState;
  } | null;
  /** The caller has started the step, and no part of it runs yet. */
  readonly calling: boolean;
  readonly finished: boolean;
}

/** Goes through an example. Opens at the moment that shows what it is about. */
export function useRun(example: Example): Run {
  const [chosen, setChosen] = useState(0);
  const outcome = example.outcomes[chosen];
  const moments = useMemo(
    () => momentsOf(example, outcome),
    [example, outcome],
  );
  const texts = useMemo(() => moments.map(({ text }) => text), [moments]);
  const playback = usePlayback(texts, example.opensAt);
  const { cursor } = moments[playback.index];

  const steps: (StepEvent | undefined)[] = example.steps.map(() => undefined);
  let frame: FrameEvent | undefined;
  let deadline = false;
  for (const event of outcome.events.slice(0, cursor)) {
    if ("frame" in event) {
      frame = event;
      deadline ||= event.deadline ?? false;
    } else {
      steps[event.step] = event;
    }
  }

  return {
    example,
    outcome,
    choose: (label) => {
      setChosen(example.outcomes.findIndex((o) => o.label === label));
      playback.restart();
    },
    moments,
    playback,
    steps,
    frame,
    deadline,
    current: currentStep(outcome, cursor),
    calling: playback.index === 0,
    finished: playback.index === playback.last,
  };
}
