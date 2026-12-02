import {
  TONE_DOT,
  TONE_TEXT,
  type Tone,
} from "@/src/components/mocha/controlStyles";

export interface Status {
  readonly label: string;
  readonly value: string;
  readonly tone?: Tone;
}

interface StatusRowProps {
  readonly items: readonly Status[];
}

/**
 * The state the diagram is about, as text that updates per step. Tiles keep
 * their place when values change, so the card does not reflow while playing.
 */
export function StatusRow({ items }: StatusRowProps) {
  return (
    <dl
      className={`grid grid-cols-2 gap-2 ${items.length >= 4 ? "sm:grid-cols-4" : "sm:grid-cols-3"}`}
    >
      {items.map((s) => (
        <div
          key={s.label}
          className="border-cc-card-border bg-cc-surface/70 flex min-w-0 flex-col gap-0.5 rounded-md border px-2.5 py-1.5"
        >
          <dt className="text-cc-ink-dim flex items-center gap-1.5 text-[11px] tracking-[0.08em] uppercase">
            <span
              aria-hidden="true"
              className={`size-1.5 shrink-0 rounded-full ${TONE_DOT[s.tone ?? "neutral"]}`}
            />
            {s.label}
          </dt>
          <dd
            className={`font-mono text-[13px] leading-5 ${TONE_TEXT[s.tone ?? "neutral"]}`}
          >
            {s.value}
          </dd>
        </div>
      ))}
    </dl>
  );
}
