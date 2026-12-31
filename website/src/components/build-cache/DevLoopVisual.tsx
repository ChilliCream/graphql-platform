import { Headline } from "./Headline";
import { UsageBar } from "./UsageBar";

const AGENT_COUNT = 12;
/** Agents that are running tests, the others are compiling. */
const TESTING = new Set([3, 8]);

const PANEL = "border-cc-card-border flex flex-col rounded-lg border p-4";
const PANEL_TITLE = "text-cc-heading mb-3 text-sm font-semibold";
const BUILD =
  "border-cc-amber/60 bg-cc-amber/15 text-cc-heading rounded border px-1.5 py-0.5 whitespace-nowrap";
const TEST =
  "border-cc-accent/60 bg-cc-accent/15 text-cc-heading rounded border px-1.5 py-0.5 whitespace-nowrap";

export function DevLoopVisual() {
  return (
    <div>
      <Headline>
        While one agent waits for its tests, the others are already compiling.
      </Headline>
      <div className="grid gap-4 md:grid-cols-[minmax(0,2fr)_minmax(0,5fr)]">
        <div className={PANEL}>
          <p className={PANEL_TITLE}>One developer</p>
          <div className="flex items-center gap-2 font-mono text-xs">
            <span className="text-cc-ink-dim">you</span>
            <span className={TEST}>dotnet test</span>
          </div>
          <div className="mt-auto pt-5">
            <UsageBar label="CPU" value="mostly idle" percent={14} />
            <p className="text-cc-prose mt-3 text-sm">
              Test results in <strong>seconds</strong>
            </p>
          </div>
        </div>
        <div className={PANEL}>
          <p className={PANEL_TITLE}>Twelve agents, same machine</p>
          <div className="grid grid-cols-2 gap-x-4 gap-y-1.5 font-mono text-xs sm:grid-cols-3">
            {Array.from({ length: AGENT_COUNT }, (_, index) => {
              const testing = TESTING.has(index);
              return (
                <div key={index} className="flex items-center gap-2">
                  <span className="text-cc-ink-dim">
                    <span className="hidden sm:inline">agent-</span>
                    {String(index + 1).padStart(2, "0")}
                  </span>
                  <span className={testing ? TEST : BUILD}>
                    {testing ? "dotnet test" : "dotnet build"}
                  </span>
                </div>
              );
            })}
          </div>
          <div className="mt-auto pt-5">
            <UsageBar label="CPU" value="100%" percent={100} critical />
            <p className="text-cc-prose mt-3 text-sm">
              Test results take{" "}
              <strong className="text-cc-danger">much longer</strong>, the tests
              wait behind ten builds
            </p>
          </div>
        </div>
      </div>
    </div>
  );
}
