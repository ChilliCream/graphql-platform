import type { Meta, StoryObj } from "@storybook/nextjs-vite";

import { PaymentTimeoutVisual } from "./PaymentTimeoutVisual";

const meta = {
  title: "Mocha/PaymentTimeoutVisual",
  component: PaymentTimeoutVisual,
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
} satisfies Meta<typeof PaymentTimeoutVisual>;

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
