"use client";

import { FOCUS_RING } from "@/src/components/mocha/controlStyles";

interface ChoiceOption<T extends string> {
  readonly value: T;
  readonly label: string;
  /** The choice does not apply to the current settings and cannot be picked. */
  readonly disabled?: boolean;
}

interface ChoiceGroupProps<T extends string> {
  /** Names the group for assistive technology, e.g. "Processing strategy". */
  readonly label: string;
  readonly options: readonly ChoiceOption<T>[];
  readonly value: T;
  readonly onChange: (value: T) => void;
}

/** A row of mutually exclusive choices; the selected one is pressed. */
export function ChoiceGroup<T extends string>({
  label,
  options,
  value,
  onChange,
}: ChoiceGroupProps<T>) {
  return (
    <div
      role="group"
      aria-label={label}
      className="border-cc-card-border bg-cc-code-header/60 inline-flex flex-wrap gap-1 rounded-lg border p-1"
    >
      {options.map((o) => {
        const selected = o.value === value;
        return (
          <button
            key={o.value}
            type="button"
            aria-pressed={selected}
            disabled={o.disabled}
            onClick={() => onChange(o.value)}
            className={`cursor-pointer rounded-md px-2.5 py-1 text-[13px] leading-5 transition-colors disabled:cursor-not-allowed disabled:opacity-40 ${FOCUS_RING} ${
              selected
                ? "bg-cc-accent/15 text-cc-heading ring-cc-accent/40 ring-1"
                : "text-cc-ink-dim enabled:hover:bg-cc-hover enabled:hover:text-cc-ink"
            }`}
          >
            {o.label}
          </button>
        );
      })}
    </div>
  );
}
