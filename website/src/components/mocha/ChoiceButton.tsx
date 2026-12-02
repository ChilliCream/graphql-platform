"use client";

import { FOCUS_RING } from "@/src/components/mocha/controlStyles";

interface ChoiceButtonProps {
  readonly label: string;
  readonly onClick: () => void;
}

/** One of several actions the reader picks at a decision point. */
export function ChoiceButton({ label, onClick }: ChoiceButtonProps) {
  return (
    <button
      type="button"
      onClick={onClick}
      className={`border-cc-accent/50 text-cc-heading hover:bg-cc-accent/15 inline-flex cursor-pointer items-center rounded-md border px-3 py-1.5 text-[13px] leading-5 transition-colors ${FOCUS_RING}`}
    >
      {label}
    </button>
  );
}
