import { FOCUS_RING } from "@/src/components/focusRing";

interface TextTabsProps<T extends string> {
  /** Names the group for assistive technology. */
  readonly label: string;
  readonly options: readonly { readonly value: T; readonly label: string }[];
  readonly value: T;
  readonly onChange: (value: T) => void;
}

/**
 * Exclusive choices as plain text, the selected one underlined. The line lies on
 * the lower border of the bar when the tabs fill its height. Tabs that do not fit
 * scroll, and fade out at the right edge.
 */
export function TextTabs<T extends string>({
  label,
  options,
  value,
  onChange,
}: TextTabsProps<T>) {
  return (
    <div
      role="group"
      aria-label={label}
      className="scroll-fade relative -mx-4 -mb-px flex [scrollbar-width:none] gap-x-5 overflow-x-auto px-4 pb-px sm:-mx-2 sm:gap-x-6 sm:px-2"
    >
      {options.map((option) => {
        const selected = option.value === value;
        return (
          <button
            key={option.value}
            type="button"
            aria-pressed={selected}
            onClick={({ currentTarget: tab }) => {
              const bar = tab.parentElement;
              if (bar) {
                bar.scrollLeft =
                  tab.offsetLeft - (bar.clientWidth - tab.offsetWidth) / 2;
              }
              onChange(option.value);
            }}
            className={`relative min-h-11 shrink-0 cursor-pointer rounded-sm text-[13px] whitespace-nowrap transition-colors before:absolute before:-inset-x-2 before:inset-y-0 after:absolute after:inset-x-0 after:-bottom-px after:h-0.5 after:transition-colors sm:text-sm ${FOCUS_RING} ${
              selected
                ? "text-cc-heading after:bg-cc-accent"
                : "text-cc-ink-dim hover:text-cc-heading"
            }`}
          >
            {option.label}
          </button>
        );
      })}
    </div>
  );
}
