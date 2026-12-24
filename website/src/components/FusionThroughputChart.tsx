interface ThroughputScenario {
  readonly title: string;
  readonly subtitle: string;
  readonly kind: "latency" | "raw";
  readonly earlyRps: number;
  readonly currentRps: number;
  readonly improvementLabel: string;
}

const MAX_RPS = 6500;
const AXIS_TICKS = [0, 1500, 3000, 4500, 6000] as const;

const SCENARIOS: readonly ThroughputScenario[] = [
  {
    title: "Constant latency",
    subtitle: "Fixed downstream subgraph latency",
    kind: "latency",
    earlyRps: 1432,
    currentRps: 3935,
    improvementLabel: "+174.8%",
  },
  {
    title: "Raw throughput",
    subtitle: "No artificial subgraph latency",
    kind: "raw",
    earlyRps: 1855,
    currentRps: 6051,
    improvementLabel: "+226.2%",
  },
];

function pct(rps: number): string {
  return `${Math.min(100, (rps / MAX_RPS) * 100).toFixed(2)}%`;
}

function formatRps(rps: number): string {
  return rps.toLocaleString("en-US");
}

function ScenarioGlyph({ kind }: { readonly kind: "latency" | "raw" }) {
  if (kind === "latency") {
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
          points="1,8 7,8 10,3.5 14,10.5 17,6 21,8 27,8"
          fill="none"
          stroke="currentColor"
          strokeWidth="1.8"
          strokeLinecap="round"
          strokeLinejoin="round"
        />
      </svg>
    );
  }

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
      <polygon
        points="1,12.5 1,10.5 10,8.5 19,4.5 27,2 27,12.5"
        fill="currentColor"
        fillOpacity="0.16"
      />
      <polyline
        points="1,10.5 10,8.5 19,4.5 27,2"
        fill="none"
        stroke="currentColor"
        strokeWidth="2"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
}

export function FusionThroughputChart() {
  return (
    <figure className="border-cc-card-border bg-cc-card-bg my-8 rounded-xl border p-5 sm:p-7">
      <div className="border-cc-card-border flex flex-wrap items-center justify-between gap-3 border-b pb-4">
        <p className="text-cc-ink-dim text-xs font-semibold tracking-wider uppercase">
          Gateway throughput · Higher is better
        </p>
        <div
          aria-hidden="true"
          className="text-cc-ink-dim flex items-center gap-4 text-xs"
        >
          <span className="flex items-center gap-1.5">
            <span className="bg-cc-ink-dim/45 inline-block h-2.5 w-2.5 rounded-xs" />
            <span>Early 2026</span>
          </span>
          <span className="flex items-center gap-1.5">
            <span className="bg-cc-accent inline-block h-2.5 w-2.5 rounded-xs" />
            <span>Fusion 16.8</span>
          </span>
        </div>
      </div>

      {SCENARIOS.map((scenario, index) => (
        <div
          key={scenario.title}
          className={
            index === 0 ? "mt-6" : "border-cc-card-border/60 mt-7 border-t pt-6"
          }
        >
          <div className="mb-3.5 flex items-center gap-2.5">
            <ScenarioGlyph kind={scenario.kind} />
            <p className="text-cc-heading text-sm font-semibold sm:text-base">
              {scenario.title}{" "}
              <span className="text-cc-ink-dim font-normal">
                · {scenario.subtitle}
              </span>
            </p>
          </div>

          <div className="space-y-3">
            {/* Early 2026 row */}
            <div className="grid grid-cols-1 items-center gap-1.5 sm:grid-cols-[8.5rem_minmax(0,1fr)_10.5rem] sm:gap-4">
              <span className="text-cc-prose text-sm font-medium">
                Early 2026
              </span>

              <div className="bg-cc-surface/80 border-cc-card-border/70 relative h-7 overflow-hidden rounded-md border">
                {AXIS_TICKS.slice(1).map((tick) => (
                  <span
                    key={tick}
                    aria-hidden="true"
                    style={{ left: pct(tick) }}
                    className="bg-cc-card-border/70 pointer-events-none absolute inset-y-0 w-px"
                  />
                ))}
                <div
                  style={{ width: pct(scenario.earlyRps) }}
                  className="bg-cc-ink-dim/45 relative h-full rounded-r-[5px]"
                />
              </div>

              <div className="flex items-center justify-end gap-2 font-mono tabular-nums">
                <span className="text-cc-prose w-24 text-right text-sm font-bold">
                  {formatRps(scenario.earlyRps)} req/s
                </span>
              </div>
            </div>

            {/* Fusion 16.8 row */}
            <div className="grid grid-cols-1 items-center gap-1.5 sm:grid-cols-[8.5rem_minmax(0,1fr)_10.5rem] sm:gap-4">
              <span className="text-cc-heading text-sm font-semibold">
                Fusion 16.8
              </span>

              <div className="bg-cc-surface/80 border-cc-card-border/70 relative h-7 overflow-hidden rounded-md border">
                {AXIS_TICKS.slice(1).map((tick) => (
                  <span
                    key={tick}
                    aria-hidden="true"
                    style={{ left: pct(tick) }}
                    className="bg-cc-card-border/70 pointer-events-none absolute inset-y-0 w-px"
                  />
                ))}
                <div
                  style={{ width: pct(scenario.currentRps) }}
                  className="bg-cc-accent relative h-full rounded-r-[5px] shadow-[0_0_18px_rgba(22,185,228,0.32)]"
                />
              </div>

              <div className="flex items-center justify-end gap-2 font-mono tabular-nums">
                <span className="bg-cc-accent/15 text-cc-accent rounded px-1.5 py-0.5 text-[11px] font-semibold">
                  {scenario.improvementLabel}
                </span>{" "}
                <span className="text-cc-heading w-24 text-right text-sm font-bold">
                  {formatRps(scenario.currentRps)} req/s
                </span>
              </div>
            </div>
          </div>
        </div>
      ))}

      {/* Shared 0..6,000+ req/s axis scale */}
      <div
        aria-hidden="true"
        className="mt-2.5 hidden sm:grid sm:grid-cols-[8.5rem_minmax(0,1fr)_10.5rem] sm:gap-4"
      >
        <span />
        <div className="text-cc-ink-dim/75 relative h-4 font-mono text-[10px] tabular-nums">
          {AXIS_TICKS.map((tick, idx) => (
            <span
              key={tick}
              style={{ left: pct(tick) }}
              className={`absolute top-0 whitespace-nowrap ${
                idx === 0 ? "translate-x-0" : "-translate-x-1/2"
              }`}
            >
              {formatRps(tick)} req/s
            </span>
          ))}
        </div>
        <span />
      </div>
    </figure>
  );
}
