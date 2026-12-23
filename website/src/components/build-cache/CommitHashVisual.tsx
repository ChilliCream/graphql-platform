import { Headline } from "./Headline";
import { Legend } from "./Legend";
import { LegendItem } from "./LegendItem";
import { ProjectStrip } from "./ProjectStrip";

const PROJECT_COUNT = 20;
const COMMIT_BEFORE = "3f9c2ab";
const COMMIT_AFTER = "b71e04d";

const CARD = "border-cc-card-border flex flex-col rounded-lg border p-4";
const STEP = "text-cc-heading mb-3 text-sm font-semibold";
const CODE =
  "bg-cc-code-bg mt-auto rounded-md p-2.5 font-mono text-xs break-all";

export function CommitHashVisual() {
  return (
    <div>
      <Headline>
        One changed line, one commit, and all {PROJECT_COUNT} projects are
        recompiled.
      </Headline>
      <div className="grid gap-3 md:grid-cols-3">
        <div className={CARD}>
          <p className={STEP}>1. An agent changes one line</p>
          <div className={CODE}>
            <p className="text-cc-ink-dim">Data/OrderRepository.cs</p>
            <p className="text-cc-danger mt-1.5">- return orders;</p>
            <p className="text-cc-success">+ return orders.ToList();</p>
          </div>
        </div>
        <div className={CARD}>
          <p className={STEP}>2. It commits</p>
          <div className={CODE}>
            <p className="text-cc-prose">$ git commit</p>
            <p className="mt-1.5">
              <span className="text-cc-ink-dim">{COMMIT_BEFORE} → </span>
              <span className="text-cc-heading bg-cc-danger/25 rounded px-0.5 font-bold">
                {COMMIT_AFTER}
              </span>
            </p>
          </div>
        </div>
        <div className={CARD}>
          <p className={STEP}>3. Every project gets a new version</p>
          <div className={CODE}>
            <p className="text-cc-ink-dim">Generated into each project</p>
            <p className="text-cc-prose mt-1.5">InformationalVersion:</p>
            <p className="text-cc-prose whitespace-nowrap">
              1.0.0+
              <span className="text-cc-heading bg-cc-danger/25 rounded px-0.5 font-bold">
                {COMMIT_AFTER}
              </span>
            </p>
          </div>
        </div>
      </div>
      <div className="mt-5 flex items-center gap-4">
        <ProjectStrip projectCount={PROJECT_COUNT} changedIndex={7} />
        <p className="text-cc-heading shrink-0 font-mono text-sm font-bold">
          {PROJECT_COUNT} of {PROJECT_COUNT} recompiled
        </p>
      </div>
      <Legend>
        <LegendItem swatchClassName="bg-cc-amber" label="Source changed" />
        <LegendItem
          swatchClassName="bg-cc-danger"
          label="Only the commit hash changed"
        />
      </Legend>
    </div>
  );
}
