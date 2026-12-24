import type { ComponentType } from "react";

import { CiCacheVisual } from "@/src/components/build-cache/CiCacheVisual";
import { CiFanOutVisual } from "@/src/components/build-cache/CiFanOutVisual";
import { CommitHashVisual } from "@/src/components/build-cache/CommitHashVisual";
import { DependencyGraphVisual } from "@/src/components/build-cache/DependencyGraphVisual";
import { DevLoopVisual } from "@/src/components/build-cache/DevLoopVisual";
import { DuplicateArtifactsVisual } from "@/src/components/build-cache/DuplicateArtifactsVisual";
import { HardLinksVisual } from "@/src/components/build-cache/HardLinksVisual";
import { RepositoryVisual } from "@/src/components/build-cache/RepositoryVisual";
import { WorktreesVisual } from "@/src/components/build-cache/WorktreesVisual";

interface VisualEntry {
  readonly component: ComponentType;
  /** Data figures stay readable by assistive technology and Markdown export. */
  readonly data?: boolean;
}

const VISUALS: Record<string, VisualEntry> = {
  "dev-loop": { component: DevLoopVisual },
  "commit-hash": { component: CommitHashVisual },
  worktrees: { component: WorktreesVisual },
  "duplicate-artifacts": { component: DuplicateArtifactsVisual },
  "ci-fan-out": { component: CiFanOutVisual },
  "dependency-graph": { component: DependencyGraphVisual },
  "hard-links": { component: HardLinksVisual },
  "ci-cache": { component: CiCacheVisual },
  repository: { component: RepositoryVisual },
};

interface BuildCacheVisualProps {
  readonly name: string;
  readonly caption: string;
}

/**
 * A figure of the build cache article: one of its infographics with a
 * caption. Illustrative ones are hidden from assistive technology, the caption
 * describes them.
 */
export function BuildCacheVisual({ name, caption }: BuildCacheVisualProps) {
  const entry = VISUALS[name];
  if (!entry) {
    throw new Error(
      `Unknown build cache visual "${name}". Use one of: ${Object.keys(VISUALS).join(", ")}.`,
    );
  }

  const Visual = entry.component;
  const decorative = entry.data
    ? {}
    : { "aria-hidden": true, "data-llms-ignore": true };

  return (
    <figure className="my-8">
      <div
        {...decorative}
        className="border-cc-card-border bg-cc-card-bg rounded-xl border p-5 sm:p-7"
      >
        <Visual />
      </div>
      <figcaption className="text-cc-ink-dim mt-3 text-center text-sm text-pretty">
        {caption}
      </figcaption>
    </figure>
  );
}
