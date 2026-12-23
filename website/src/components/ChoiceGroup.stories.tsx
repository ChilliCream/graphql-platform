import type { Meta, StoryObj } from "@storybook/nextjs-vite";
import { useState } from "react";

import { ChoiceGroup } from "@/src/components/ChoiceGroup";
import { ToggleChip } from "@/src/components/ToggleChip";

const ROASTS = [
  { value: "light", label: "Light roast" },
  { value: "medium", label: "Medium roast" },
] as const;

const METHODS = [
  { value: "espresso", label: "Espresso" },
  { value: "pour-over", label: "Pour-over" },
  { value: "french-press", label: "French press" },
  { value: "moka-pot", label: "Moka pot" },
  { value: "cold-brew", label: "Cold brew", disabled: true },
] as const;

interface SettingsProps {
  readonly many: boolean;
}

/** A choice next to a toggle, the way an interactive card's settings sit. */
function Settings({ many }: SettingsProps) {
  const [roast, setRoast] = useState<string>("light");
  const [method, setMethod] = useState<string>("pour-over");
  const [decaf, setDecaf] = useState(false);
  return (
    <div className="flex flex-wrap items-center gap-2">
      {many ? (
        <ChoiceGroup
          label="Brew method"
          options={METHODS}
          value={method}
          onChange={setMethod}
        />
      ) : (
        <ChoiceGroup
          label="Roast"
          options={ROASTS}
          value={roast}
          onChange={setRoast}
        />
      )}
      <ToggleChip
        label="Decaf"
        pressed={decaf}
        onToggle={() => setDecaf((d) => !d)}
      />
    </div>
  );
}

const meta = {
  title: "Components/ChoiceGroup",
  component: Settings,
  parameters: { layout: "fullscreen" },
  args: { many: false },
  decorators: [
    (Story) => (
      <div className="cc-content-dark p-10">
        <div className="w-[760px] max-w-full">
          <Story />
        </div>
      </div>
    ),
  ],
} satisfies Meta<typeof Settings>;

export default meta;
type Story = StoryObj<typeof meta>;

/** Two choices fit on one line, so they stay buttons. */
export const Default: Story = {};

/** Five choices, one of them unavailable. */
export const Many: Story = { args: { many: true } };

/** A phone: five choices do not fit on one line and become a dropdown. */
export const Narrow: Story = {
  args: { many: true },
  decorators: [
    (Story) => (
      <div className="w-[320px]">
        <Story />
      </div>
    ),
  ],
};
