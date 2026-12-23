import type { Meta, StoryObj } from "@storybook/nextjs-vite";
import { useMemo, useRef, useState } from "react";

import { StepPlayerPanel } from "@/src/components/step-player/StepPlayerPanel";
import {
  type NarratedStep,
  useStepPlayer,
} from "@/src/components/step-player/useStepPlayer";

const BREW: readonly NarratedStep[] = [
  {
    ms: 1400,
    narration: "Heat 500 ml of water to 94 °C and fold a paper filter.",
  },
  {
    ms: 1600,
    narration: "Rinse the filter with hot water and pour the water away.",
  },
  { ms: 1600, narration: "Add 30 g of medium-fine coffee and level the bed." },
  {
    ms: 1800,
    gate: "Start the timer",
    narration: "Pour 60 ml of water and let the coffee bloom for 30 seconds.",
  },
  { ms: 1800, narration: "Pour the rest of the water in slow circles." },
  {
    ms: 1600,
    narration: "Let the water drain through. It should finish around 3:30.",
    outcome: { text: "A clean, sweet cup of coffee.", tone: "good" },
  },
];

type Serving = "now" | "later";

const SERVINGS: Record<Serving, NarratedStep> = {
  now: {
    ms: 1600,
    narration: "Serve the coffee while it is hot.",
    outcome: { text: "The coffee is served at its best.", tone: "good" },
  },
  later: {
    ms: 1600,
    narration: "Leave the coffee on the counter for twenty minutes.",
    outcome: { text: "The coffee is cold and flat.", tone: "bad" },
  },
};

/** The recipe without its outcome, before the reader picks a serving. */
const UNSERVED: readonly NarratedStep[] = BREW.map((s) => ({
  ...s,
  outcome: null,
}));

/** A pour-over recipe played step by step, without a diagram. */
function BrewWalkthrough() {
  const rootRef = useRef<HTMLDivElement>(null);
  const player = useStepPlayer(rootRef, BREW);
  return (
    <div ref={rootRef}>
      <StepPlayerPanel player={player} steps={BREW} />
    </div>
  );
}

/** The recipe ends with a choice that adds the last step. */
function BrewWithChoice() {
  const rootRef = useRef<HTMLDivElement>(null);
  const [serving, setServing] = useState<Serving | null>(null);
  const steps = useMemo(
    () => (serving === null ? UNSERVED : [...UNSERVED, SERVINGS[serving]]),
    [serving],
  );
  const player = useStepPlayer(rootRef, steps);
  const choose = (s: Serving) => {
    setServing(s);
    player.resume();
  };

  return (
    <div ref={rootRef}>
      <StepPlayerPanel
        player={player}
        steps={steps}
        onRestart={() => {
          setServing(null);
          player.restart();
        }}
        choices={
          serving === null && player.atEnd
            ? [
                { label: "Serve it now", onSelect: () => choose("now") },
                { label: "Serve it later", onSelect: () => choose("later") },
              ]
            : null
        }
      />
    </div>
  );
}

const meta = {
  title: "Components/StepPlayerPanel",
  component: BrewWalkthrough,
  parameters: { layout: "fullscreen" },
  // Plays timed steps once it scrolls into view, so visual snapshots would be
  // nondeterministic.
  tags: ["no-snapshot"],
  decorators: [
    (Story) => (
      <div className="cc-content-dark p-10">
        <div className="w-[760px] max-w-full">
          <Story />
        </div>
      </div>
    ),
  ],
} satisfies Meta<typeof BrewWalkthrough>;

export default meta;
type Story = StoryObj<typeof meta>;

/** Plays on its own, and stops in front of the gated bloom step. */
export const Default: Story = {};

/** The last step waits for the reader to pick how the coffee is served. */
export const WithChoices: Story = {
  render: () => <BrewWithChoice />,
};

/** A phone. */
export const Narrow: Story = {
  decorators: [
    (Story) => (
      <div className="w-[350px]">
        <Story />
      </div>
    ),
  ],
};
