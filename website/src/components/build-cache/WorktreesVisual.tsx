import { Headline } from "./Headline";
import { Legend } from "./Legend";
import { LegendItem } from "./LegendItem";
import { ProjectStrip } from "./ProjectStrip";
import { UsageBar } from "./UsageBar";

const AGENT_COUNT = 12;
const PROJECT_COUNT = 20;

export function WorktreesVisual() {
  return (
    <div>
      <Headline>
        {AGENT_COUNT} agents changed {AGENT_COUNT} projects. Their builds
        compiled {AGENT_COUNT * PROJECT_COUNT}.
      </Headline>
      <div className="grid gap-x-6 gap-y-1.5 md:grid-cols-2">
        {Array.from({ length: AGENT_COUNT }, (_, agent) => (
          <div key={agent} className="flex items-center gap-3">
            <span className="text-cc-ink-dim shrink-0 font-mono text-xs">
              worktrees/agent-{String(agent + 1).padStart(2, "0")}
            </span>
            <ProjectStrip
              projectCount={PROJECT_COUNT}
              changedIndex={(agent * 7 + 3) % PROJECT_COUNT}
            />
          </div>
        ))}
      </div>
      <div className="mt-5">
        <UsageBar
          label="All builds share one CPU"
          value="100%"
          percent={100}
          critical
        />
      </div>
      <Legend>
        <LegendItem
          swatchClassName="bg-cc-amber"
          label="Project the agent changed"
        />
        <LegendItem
          swatchClassName="bg-cc-danger"
          label="Recompiled only because of the new commit hash"
        />
      </Legend>
    </div>
  );
}
