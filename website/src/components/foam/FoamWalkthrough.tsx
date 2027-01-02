"use client";

import type { ReactNode } from "react";

import { CallerCode } from "./CallerCode";
import { findExample } from "./examples";
import { OutcomeTabs, Stage } from "./Stage";
import { StepCode } from "./StepCode";
import { useRun } from "./useRun";

interface FoamWalkthroughProps {
  /** ID of the example, e.g. "retry". */
  readonly name: string;
  /** Heading and text about the example. */
  readonly children: ReactNode;
}

/**
 * A runnable Foam example next to its code, for docs pages with `layout: wide`.
 * The code fills the right edge of the page. The shorter side stays in view.
 */
export function FoamWalkthrough({ name, children }: FoamWalkthroughProps) {
  const run = useRun(findExample(name));
  return (
    <section className="border-cc-card-border -mx-5 mt-10 border-t sm:-mx-12 xl:grid xl:grid-cols-[minmax(0,1fr)_clamp(27rem,42%,44rem)] [&:not(:has(+section))]:mb-10 [&:not(:has(+section))]:border-b [section+&]:mt-0">
      <div className="min-w-0 px-5 pt-10 pb-8 sm:px-12 xl:sticky xl:top-30 xl:self-start xl:pb-12">
        <div className="max-w-2xl [&_h2]:mt-0 [&_h2]:scroll-mt-40! [&_h2]:border-b-0 [&_h2]:pb-0">
          {children}
        </div>
        <div className="border-cc-card-border bg-cc-surface mt-8 overflow-hidden rounded-2xl border [--bubble-size:clamp(10rem,10vw,13rem)]">
          <div className="border-cc-card-border flex min-h-12 border-b px-4 sm:px-6">
            <OutcomeTabs run={run} />
          </div>
          <Stage run={run} />
        </div>
      </div>
      <div className="bg-cc-card-bg border-cc-card-border min-w-0 border-t xl:border-t-0 xl:border-l">
        <div className="xl:sticky xl:top-30">
          <StepCode run={run} />
          <div className="border-cc-card-border border-t">
            <CallerCode run={run} />
          </div>
        </div>
      </div>
    </section>
  );
}
