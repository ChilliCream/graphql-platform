"use client";

import { useLayoutEffect, useRef, useState } from "react";

import { FOCUS_RING } from "@/src/components/focusRing";
import { ChevronDownIcon } from "@/src/icons/ChevronDown";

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

/**
 * Mutually exclusive choices: a row of buttons where the selected one is
 * pressed, or a dropdown where the row does not fit on one line of its
 * container.
 */
export function ChoiceGroup<T extends string>({
  label,
  options,
  value,
  onChange,
}: ChoiceGroupProps<T>) {
  const rootRef = useRef<HTMLDivElement>(null);
  const measureRef = useRef<HTMLDivElement>(null);
  const [compact, setCompact] = useState(false);

  useLayoutEffect(() => {
    const row = measureRef.current;
    const container = rootRef.current?.parentElement;
    if (!row || !container) {
      return;
    }
    const update = () => {
      const style = getComputedStyle(container);
      const space =
        container.clientWidth -
        parseFloat(style.paddingLeft) -
        parseFloat(style.paddingRight);
      setCompact(row.offsetWidth > space);
    };
    const observer = new ResizeObserver(update);
    observer.observe(container);
    observer.observe(row);
    update();
    return () => observer.disconnect();
  }, []);

  return (
    <div
      ref={rootRef}
      className={`relative min-w-0 ${compact ? "w-full" : "max-w-full"}`}
    >
      {/* The row at its natural width, to tell whether it fits. */}
      <div
        ref={measureRef}
        aria-hidden="true"
        inert
        className="pointer-events-none invisible absolute top-0 left-0 w-max"
      >
        <ChoiceRow label={label} options={options} value={value} />
      </div>
      {compact ? (
        <div className="relative">
          <select
            aria-label={label}
            value={value}
            onChange={(e) => onChange(e.target.value as T)}
            className={`border-cc-card-border bg-cc-code-header/60 text-cc-heading hover:border-cc-card-border-hover h-[38px] w-full cursor-pointer appearance-none rounded-lg border pr-9 pl-3 text-[13px] leading-5 [color-scheme:dark] transition-colors ${FOCUS_RING}`}
          >
            {options.map((o) => (
              <option
                key={o.value}
                value={o.value}
                disabled={o.disabled}
                className="bg-cc-surface text-cc-ink"
              >
                {o.label}
              </option>
            ))}
          </select>
          <ChevronDownIcon
            aria-hidden="true"
            fill="currentColor"
            className="text-cc-ink-dim pointer-events-none absolute top-1/2 right-3 size-3 -translate-y-1/2"
          />
        </div>
      ) : (
        <ChoiceRow
          label={label}
          options={options}
          value={value}
          onChange={onChange}
        />
      )}
    </div>
  );
}

interface ChoiceRowProps<T extends string> {
  readonly label: string;
  readonly options: readonly ChoiceOption<T>[];
  readonly value: T;
  /** Left out for the copy that is only measured. */
  readonly onChange?: (value: T) => void;
}

function ChoiceRow<T extends string>({
  label,
  options,
  value,
  onChange,
}: ChoiceRowProps<T>) {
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
            onClick={() => onChange?.(o.value)}
            className={`cursor-pointer rounded-md px-2.5 py-1 text-[13px] leading-5 whitespace-nowrap transition-colors disabled:cursor-not-allowed disabled:opacity-40 ${FOCUS_RING} ${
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
