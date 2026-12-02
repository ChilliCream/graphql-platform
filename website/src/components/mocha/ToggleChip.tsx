"use client";

import { FOCUS_RING } from "@/src/components/mocha/controlStyles";

interface ToggleChipProps {
  readonly label: string;
  readonly pressed: boolean;
  readonly onToggle: () => void;
}

/** An on/off setting with a check box in front of its label. */
export function ToggleChip({ label, pressed, onToggle }: ToggleChipProps) {
  return (
    <button
      type="button"
      aria-pressed={pressed}
      onClick={onToggle}
      className={`border-cc-card-border bg-cc-code-header/60 text-cc-ink hover:border-cc-card-border-hover inline-flex cursor-pointer items-center gap-2 rounded-lg border px-3 py-1.5 text-[13px] leading-5 transition-colors ${FOCUS_RING}`}
    >
      <span
        aria-hidden="true"
        className={`inline-flex size-3.5 items-center justify-center rounded-[4px] border text-[10px] leading-none ${
          pressed
            ? "border-cc-accent bg-cc-accent text-cc-surface"
            : "border-cc-ink-dim/60"
        }`}
      >
        {pressed ? "✓" : ""}
      </span>
      {label}
    </button>
  );
}
