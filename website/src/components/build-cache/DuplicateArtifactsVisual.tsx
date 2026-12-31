import { Headline } from "./Headline";
import { Legend } from "./Legend";
import { LegendItem } from "./LegendItem";

const BIN_DIRECTORIES = ["Core", "Data", "Api", "Api.Tests"] as const;
const WORKTREE_COUNT = 24;
const COPIES = BIN_DIRECTORIES.length * WORKTREE_COUNT;

export function DuplicateArtifactsVisual() {
  return (
    <div>
      <Headline>One Core.dll, stored {COPIES} times.</Headline>
      <div className="grid items-start gap-6 md:grid-cols-[minmax(0,2fr)_minmax(0,3fr)]">
        <div>
          <p className="text-cc-heading mb-2 text-sm font-semibold">
            {BIN_DIRECTORIES.length} copies in one worktree
          </p>
          <div className="bg-cc-code-bg rounded-md p-3 font-mono text-xs leading-6">
            <p className="text-cc-ink-dim">worktrees/agent-01/</p>
            {BIN_DIRECTORIES.map((project, index) => (
              <p key={project} className="text-cc-prose whitespace-nowrap">
                <span className="text-cc-ink-dim">
                  {index === BIN_DIRECTORIES.length - 1 ? "└─ " : "├─ "}
                </span>
                {project}/bin/
                <span
                  className={`rounded px-1 font-bold ${
                    index === 0
                      ? "bg-cc-success/25 text-cc-heading"
                      : "bg-cc-danger/25 text-cc-heading"
                  }`}
                >
                  Core.dll
                </span>
              </p>
            ))}
          </div>
        </div>
        <div>
          <p className="text-cc-heading mb-2 text-sm font-semibold">
            × {WORKTREE_COUNT} worktrees = {COPIES} copies on disk
          </p>
          <div className="grid grid-cols-6 gap-1.5 sm:grid-cols-8">
            {Array.from({ length: WORKTREE_COUNT }, (_, worktree) => (
              <div
                key={worktree}
                className="border-cc-card-border/70 grid grid-cols-2 gap-0.5 rounded border p-1"
              >
                {BIN_DIRECTORIES.map((project, index) => (
                  <span
                    key={project}
                    className={`aspect-square rounded-[2px] ${
                      worktree === 0 && index === 0
                        ? "bg-cc-success"
                        : "bg-cc-danger"
                    }`}
                  />
                ))}
              </div>
            ))}
          </div>
        </div>
      </div>
      <Legend>
        <LegendItem
          swatchClassName="bg-cc-success"
          label="The one file we need"
        />
        <LegendItem
          swatchClassName="bg-cc-danger"
          label="Byte-for-byte identical copy"
        />
      </Legend>
    </div>
  );
}
