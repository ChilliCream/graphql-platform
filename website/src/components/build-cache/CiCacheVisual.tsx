import { Headline } from "./Headline";
import { Legend } from "./Legend";
import { LegendItem } from "./LegendItem";

const PROJECT_COUNT = 10;

interface BuildAgent {
  readonly start: string;
  readonly compiled: number;
  readonly flow: string;
}

const AGENTS: readonly BuildAgent[] = [
  {
    start: "Clean checkout, empty cache",
    compiled: 10,
    flow: "↓ fills the cache",
  },
  { start: "Clean checkout", compiled: 2, flow: "↑ restores 8 projects" },
  { start: "Clean checkout", compiled: 3, flow: "↑ restores 7 projects" },
];

export function CiCacheVisual() {
  return (
    <div>
      <Headline>Build agents are thrown away. The cache is not.</Headline>
      <div className="grid gap-3 sm:grid-cols-3">
        {AGENTS.map((agent, index) => (
          <div
            key={index}
            className="border-cc-card-border flex flex-col rounded-lg border border-dashed p-4"
          >
            <p className="text-cc-heading text-sm font-semibold">
              Build agent {index + 1}
            </p>
            <p className="text-cc-ink-dim text-xs">{agent.start}</p>
            <p className="font-heading text-h4 text-cc-heading mt-3 font-bold tabular-nums">
              {agent.compiled}
              <span className="text-cc-ink-dim text-h6 font-normal">
                {" "}
                of {PROJECT_COUNT} compiled
              </span>
            </p>
            <div className="mt-2 flex h-3 gap-0.5 overflow-hidden rounded-xs">
              <span
                style={{ width: `${(agent.compiled / PROJECT_COUNT) * 100}%` }}
                className="bg-cc-amber h-full"
              />
              {agent.compiled < PROJECT_COUNT ? (
                <span className="bg-cc-success h-full grow" />
              ) : null}
            </div>
            <p className="text-cc-prose mt-4 text-center font-mono text-xs">
              {agent.flow}
            </p>
          </div>
        ))}
      </div>
      <div className="border-cc-success/70 bg-cc-success/15 mt-3 rounded-lg border px-4 py-3 text-center">
        <p className="text-cc-heading text-sm font-semibold">
          Persistent cache volume
        </p>
        <p className="text-cc-ink-dim text-xs">
          Stays when a build agent is destroyed
        </p>
      </div>
      <Legend>
        <LegendItem swatchClassName="bg-cc-amber" label="Compiled" />
        <LegendItem
          swatchClassName="bg-cc-success"
          label="Restored from cache"
        />
      </Legend>
    </div>
  );
}
