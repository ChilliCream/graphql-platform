"use client";

import { useState } from "react";

import { CallerCode } from "./CallerCode";
import { type Example, findExample } from "./examples";
import { OutcomeTabs, Stage } from "./Stage";
import { StepCode } from "./StepCode";
import { TextTabs } from "./TextTabs";
import { useRun } from "./useRun";

const EXAMPLES: readonly Example[] = [
  "orelse",
  "retry",
  "whenall",
  "foreach",
  "timeout",
  "using",
].map(findExample);

interface ExamplePanelProps {
  readonly example: Example;
}

/** An example above its code and the code that runs it. */
function ExamplePanel({ example }: ExamplePanelProps) {
  const run = useRun(example);
  return (
    <>
      <div className="grow items-center lg:grid lg:grid-cols-[minmax(0,1fr)_minmax(0,1.5fr)]">
        <div className="px-4 pt-7 sm:px-6 lg:py-7">
          <h3 className="font-heading text-cc-heading text-h5 text-balance">
            {example.title}
          </h3>
          <p className="text-cc-ink text-body mt-3 text-pretty">
            {example.text}
          </p>
          <div className="mt-3 flex">
            <OutcomeTabs run={run} />
          </div>
        </div>
        <Stage run={run} />
      </div>
      <div className="border-cc-card-border border-t lg:grid lg:min-h-[23rem] lg:grid-cols-2">
        <StepCode run={run} />
        <div className="border-cc-card-border min-w-0 border-t lg:border-t-0 lg:border-l">
          <CallerCode run={run} />
        </div>
      </div>
    </>
  );
}

/** What steps can do beyond running one after the other. */
export function Explorer() {
  const [active, setActive] = useState(EXAMPLES[0]);
  return (
    <div className="border-cc-card-border bg-cc-surface flex flex-col overflow-hidden rounded-2xl border lg:min-h-[46.5rem]">
      <div className="border-cc-card-border flex min-h-12 border-b px-4 sm:px-6">
        <TextTabs
          label="Example"
          options={EXAMPLES.map(({ id, tab }) => ({ value: id, label: tab }))}
          value={active.id}
          onChange={(id) => setActive(findExample(id))}
        />
      </div>
      <ExamplePanel key={active.id} example={active} />
    </div>
  );
}
