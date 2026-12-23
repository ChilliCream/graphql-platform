import type { Meta, StoryObj } from "@storybook/nextjs-vite";

import { OutboxInboxVisual } from "./OutboxInboxVisual";

const meta = {
  title: "Mocha/OutboxInboxVisual",
  component: OutboxInboxVisual,
  parameters: { layout: "fullscreen" },
  // Plays timed steps once it scrolls into view, so visual snapshots would be
  // nondeterministic.
  tags: ["no-snapshot"],
  decorators: [
    (Story) => (
      <div className="cc-content-dark p-10">
        <div className="w-[860px] max-w-full">
          <Story />
        </div>
      </div>
    ),
  ],
} satisfies Meta<typeof OutboxInboxVisual>;

export default meta;
type Story = StoryObj<typeof meta>;

export const Default: Story = {};

/** A phone: the drawing scrolls sideways and follows the current step. */
export const Narrow: Story = {
  decorators: [
    (Story) => (
      <div className="w-[350px]">
        <Story />
      </div>
    ),
  ],
};
