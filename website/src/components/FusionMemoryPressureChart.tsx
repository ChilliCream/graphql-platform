interface GatewayMemoryRow {
  readonly name: string;
  readonly runtime: string;
  readonly constantMb: number;
  readonly burstMb: number;
  readonly increaseLabel: string;
  readonly highlight?: boolean;
}

const MAX_MB = 600;
const AXIS_TICKS = [0, 150, 300, 450, 600] as const;

const GATEWAYS: readonly GatewayMemoryRow[] = [
  {
    name: "Fusion 16.8",
    runtime: ".NET AOT",
    constantMb: 83,
    burstMb: 99,
    increaseLabel: "+19.8%",
    highlight: true,
  },
  {
    name: "Hive Router Nightly",
    runtime: "Rust",
    constantMb: 87,
    burstMb: 166,
    increaseLabel: "+89.9%",
  },
  {
    name: "WunderGraph Cosmo",
    runtime: "Go",
    constantMb: 167,
    burstMb: 596,
    increaseLabel: "+256.7%",
  },
];

function pct(mb: number): string {
  return `${Math.min(100, (mb / MAX_MB) * 100).toFixed(2)}%`;
}

function ConstantLoadGlyph() {
  return (
    <svg
      aria-hidden="true"
      viewBox="0 0 28 14"
      className="text-cc-accent h-3.5 w-7 shrink-0"
    >
      <line
        x1="1"
        y1="12.5"
        x2="27"
        y2="12.5"
        stroke="currentColor"
        strokeOpacity="0.28"
        strokeWidth="1"
      />
      <polyline
        points="1,9 27,9"
        fill="none"
        stroke="currentColor"
        strokeWidth="2"
        strokeLinecap="round"
      />
    </svg>
  );
}

function BurstLoadGlyph() {
  return (
    <svg
      aria-hidden="true"
      viewBox="0 0 28 14"
      className="text-cc-warning h-3.5 w-7 shrink-0"
    >
      <line
        x1="1"
        y1="12.5"
        x2="27"
        y2="12.5"
        stroke="currentColor"
        strokeOpacity="0.28"
        strokeWidth="1"
      />
      <polygon
        points="1,12.5 1,10 6,10 19,2 27,10 27,12.5"
        fill="currentColor"
        fillOpacity="0.16"
      />
      <polyline
        points="1,10 6,10 19,2 27,10"
        fill="none"
        stroke="currentColor"
        strokeWidth="2"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
}

export function FusionMemoryPressureChart() {
  return (
    <figure className="border-cc-card-border bg-cc-card-bg my-8 rounded-xl border p-5 sm:p-7">
      <div className="border-cc-card-border flex flex-wrap items-center justify-between gap-3 border-b pb-4">
        <p className="text-cc-ink-dim text-xs font-semibold tracking-wider uppercase">
          Peak memory consumption · Lower is better
        </p>
        <div
          aria-hidden="true"
          className="text-cc-ink-dim flex items-center gap-4 text-xs"
        >
          <span className="flex items-center gap-1.5">
            <span className="bg-cc-ink-dim/50 inline-block h-2.5 w-2.5 rounded-xs" />
            <span>Constant baseline</span>
          </span>
          <span className="flex items-center gap-1.5">
            <span className="bg-cc-ink-dim/25 border-cc-ink-dim/40 inline-block h-2.5 w-2.5 rounded-xs border" />
            <span>Burst growth</span>
          </span>
        </div>
      </div>

      {/* Constant load */}
      <div className="mt-6">
        <div className="mb-3.5 flex items-center gap-2.5">
          <ConstantLoadGlyph />
          <p className="text-cc-heading text-sm font-semibold sm:text-base">
            Constant load{" "}
            <span className="text-cc-ink-dim font-normal">
              · 50 virtual users
            </span>
          </p>
        </div>

        <div className="space-y-3">
          {GATEWAYS.map((row) => (
            <div
              key={`const-${row.name}`}
              className="grid grid-cols-1 items-center gap-1.5 sm:grid-cols-[13.5rem_minmax(0,1fr)_8.25rem] sm:gap-4"
            >
              <div className="flex items-center justify-between sm:justify-start sm:gap-2">
                <span
                  className={`text-sm ${
                    row.highlight
                      ? "text-cc-heading font-semibold"
                      : "text-cc-prose font-medium"
                  }`}
                >
                  {row.name}
                </span>{" "}
                <span className="border-cc-card-border bg-cc-surface/80 text-cc-ink-dim rounded-full border px-2 py-0.5 font-mono text-[10px] font-semibold tracking-wide">
                  {row.runtime}
                </span>
              </div>

              <div className="bg-cc-surface/80 border-cc-card-border/70 relative h-7 overflow-hidden rounded-md border">
                {AXIS_TICKS.slice(1, -1).map((tick) => (
                  <span
                    key={tick}
                    aria-hidden="true"
                    style={{ left: pct(tick) }}
                    className="bg-cc-card-border/70 pointer-events-none absolute inset-y-0 w-px"
                  />
                ))}
                <div
                  style={{ width: pct(row.constantMb) }}
                  className={`relative h-full rounded-r-[5px] ${
                    row.highlight
                      ? "bg-cc-success shadow-[0_0_18px_rgba(52,211,153,0.28)]"
                      : "bg-cc-ink-dim/45"
                  }`}
                />
              </div>

              <div className="flex items-baseline justify-end gap-2 font-mono tabular-nums">
                <span
                  className={`text-sm font-bold ${
                    row.highlight ? "text-cc-heading" : "text-cc-prose"
                  }`}
                >
                  {row.constantMb} MB
                </span>
              </div>
            </div>
          ))}
        </div>
      </div>

      {/* Burst load */}
      <div className="border-cc-card-border/60 mt-7 border-t pt-6">
        <div className="mb-3.5 flex items-center gap-2.5">
          <BurstLoadGlyph />
          <p className="text-cc-heading text-sm font-semibold sm:text-base">
            Burst load{" "}
            <span className="text-cc-ink-dim font-normal">
              · Up to 500 virtual users
            </span>
          </p>
        </div>

        <div className="space-y-3">
          {GATEWAYS.map((row) => {
            const deltaMb = row.burstMb - row.constantMb;
            return (
              <div
                key={`burst-${row.name}`}
                className="grid grid-cols-1 items-center gap-1.5 sm:grid-cols-[13.5rem_minmax(0,1fr)_8.25rem] sm:gap-4"
              >
                <div className="flex items-center justify-between sm:justify-start sm:gap-2">
                  <span
                    className={`text-sm ${
                      row.highlight
                        ? "text-cc-heading font-semibold"
                        : "text-cc-prose font-medium"
                    }`}
                  >
                    {row.name}
                  </span>{" "}
                  <span className="border-cc-card-border bg-cc-surface/80 text-cc-ink-dim rounded-full border px-2 py-0.5 font-mono text-[10px] font-semibold tracking-wide">
                    {row.runtime}
                  </span>
                </div>

                <div className="bg-cc-surface/80 border-cc-card-border/70 relative flex h-7 overflow-hidden rounded-md border">
                  {AXIS_TICKS.slice(1, -1).map((tick) => (
                    <span
                      key={tick}
                      aria-hidden="true"
                      style={{ left: pct(tick) }}
                      className="bg-cc-card-border/70 pointer-events-none absolute inset-y-0 w-px"
                    />
                  ))}
                  {/* Constant load baseline segment */}
                  <div
                    style={{ width: pct(row.constantMb) }}
                    className={`relative h-full shrink-0 ${
                      row.highlight ? "bg-cc-success" : "bg-cc-ink-dim/45"
                    }`}
                  />
                  {/* Burst memory growth segment */}
                  <div
                    style={{ width: pct(deltaMb) }}
                    className={`relative h-full shrink-0 rounded-r-[5px] border-l ${
                      row.highlight
                        ? "border-cc-bg/40 bg-cc-success/65 shadow-[0_0_18px_rgba(52,211,153,0.28)]"
                        : "border-cc-bg/50 bg-cc-ink-dim/25"
                    }`}
                  />
                </div>

                <div className="flex items-center justify-end gap-2 font-mono tabular-nums">
                  <span
                    className={`rounded px-1.5 py-0.5 text-[11px] font-semibold ${
                      row.highlight
                        ? "bg-cc-success/15 text-cc-success"
                        : "bg-cc-hover text-cc-ink-dim"
                    }`}
                  >
                    {row.increaseLabel}
                  </span>{" "}
                  <span
                    className={`w-14 text-right text-sm font-bold ${
                      row.highlight ? "text-cc-heading" : "text-cc-prose"
                    }`}
                  >
                    {row.burstMb} MB
                  </span>
                </div>
              </div>
            );
          })}
        </div>

        {/* Shared 0..600 MB axis scale */}
        <div
          aria-hidden="true"
          className="mt-2.5 hidden sm:grid sm:grid-cols-[13.5rem_minmax(0,1fr)_8.25rem] sm:gap-4"
        >
          <span />
          <div className="text-cc-ink-dim/75 relative h-4 font-mono text-[10px] tabular-nums">
            {AXIS_TICKS.map((tick, idx) => (
              <span
                key={tick}
                style={{ left: pct(tick) }}
                className={`absolute top-0 whitespace-nowrap ${
                  idx === 0
                    ? "translate-x-0"
                    : idx === AXIS_TICKS.length - 1
                      ? "-translate-x-full"
                      : "-translate-x-1/2"
                }`}
              >
                {tick} MB
              </span>
            ))}
          </div>
          <span />
        </div>
      </div>
    </figure>
  );
}
