import { Headline } from "./Headline";
import { Legend } from "./Legend";
import { LegendItem } from "./LegendItem";

interface Area {
  readonly name: string;
  readonly projects: number;
  /** Projects that compile, the changed library included. */
  readonly compiled: number;
  readonly containsChange?: boolean;
}

/**
 * The projects of `src/All.slnx` that depend on HotChocolate.Fusion.Execution,
 * counted from their project references.
 */
const AREAS: readonly Area[] = [
  { name: "Fusion", projects: 49, compiled: 26, containsChange: true },
  { name: "Adapters", projects: 11, compiled: 4 },
  { name: "Cost analysis", projects: 9, compiled: 2 },
  {
    name: "Everything else: Hot Chocolate, Mocha, Strawberry Shake, Green Donut, Nitro, …",
    projects: 309,
    compiled: 0,
  },
];

const TOTAL = AREAS.reduce((sum, area) => sum + area.projects, 0);
const COMPILED = AREAS.reduce((sum, area) => sum + area.compiled, 0);

function squareClassName(area: Area, index: number): string {
  if (area.containsChange && index === 0) {
    return "bg-cc-amber";
  }
  return index < area.compiled
    ? "border border-cc-amber bg-cc-amber/30"
    : "bg-cc-success/70";
}

export function RepositoryVisual() {
  return (
    <div>
      <Headline>
        One library changed: {COMPILED} of {TOTAL} projects compile,{" "}
        {TOTAL - COMPILED} are restored from the cache.
      </Headline>
      <div className="space-y-4">
        {AREAS.map((area) => (
          <div key={area.name}>
            <div className="mb-1.5 flex items-baseline justify-between gap-4 text-xs">
              <span className="text-cc-heading font-semibold">{area.name}</span>
              <span className="text-cc-ink-dim shrink-0 tabular-nums">
                {area.compiled > 0
                  ? `${area.compiled} of ${area.projects} compile`
                  : `all ${area.projects} restored`}
              </span>
            </div>
            <div className="flex flex-wrap gap-0.5">
              {Array.from({ length: area.projects }, (_, index) => (
                <span
                  key={index}
                  className={`h-2.5 w-2.5 rounded-[2px] ${squareClassName(area, index)}`}
                />
              ))}
            </div>
          </div>
        ))}
      </div>
      <Legend>
        <LegendItem
          swatchClassName="bg-cc-amber"
          label="HotChocolate.Fusion.Execution, changed"
        />
        <LegendItem
          swatchClassName="border border-cc-amber bg-cc-amber/30"
          label="Depends on it, compiles"
        />
        <LegendItem
          swatchClassName="bg-cc-success/70"
          label="Restored from the cache"
        />
      </Legend>
    </div>
  );
}
