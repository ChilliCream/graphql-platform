"use client";

import { motion } from "motion/react";
import { useMemo } from "react";

import { CodeBand, type LineRange, type Link, linkedLines } from "./CodeBand";
import type { LineState } from "./CodeLine";
import { CodePane } from "./CodePane";
import { type CodeText, toLines } from "./codeLines";
import { findExample } from "./examples";
import {
  callerLines,
  CALLERS,
  COMPOSITION,
  LEAF,
  PROVES,
  REQUIRES,
} from "./snippets";
import { OutcomeTabs, Stage } from "./Stage";
import { useSyntax } from "./syntax";
import { type Run, useRun } from "./useRun";

const EXAMPLE = findExample("then");

const CALLER = callerLines(CALLERS.rename);
const CALL: LineRange = [0, 1];
/** Lines 2 and 3 of `RenameProject.cs`, which its caller runs. */
const DECLARATION: LineRange = [1, 2];

interface Leaf {
  readonly code: readonly CodeText[];
  /** The lines that do the work, return the value, and return the error. */
  readonly lines: Partial<Record<LineState, LineRange>>;
}

/** The steps of the example, in the order they run. */
const LEAVES: readonly Leaf[] = [
  {
    code: toLines(LEAF),
    lines: { running: [8, 8], succeeded: [9, 9], failed: [10, 11] },
  },
  {
    code: toLines(PROVES),
    lines: { running: [9, 9], succeeded: [10, 10], failed: [11, 12] },
  },
  {
    code: toLines(REQUIRES),
    lines: { running: [13, 17], succeeded: [18, 18] },
  },
];

/** The lines of the caller for the result of a run. */
function resultLines({ outcome }: Run): LineRange {
  const used = outcome.ok
    ? 0
    : CALLERS.rename.arms.findIndex(({ type }) => type === outcome.result);
  return [
    CALLER.findIndex(({ arm }) => arm === used),
    CALLER.findLastIndex(({ arm }) => arm === used),
  ];
}

/**
 * Runs `RenameProject`. The composition stays on the left, and a band leads from
 * its line to the code that runs for it: a step or the caller.
 */
export function Simulation() {
  const run = useRun(EXAMPLE);
  const syntax = useSyntax();
  const { current, finished, outcome } = run;
  const step = current?.step ?? null;
  const state = current?.state ?? "running";
  const line = step === null ? null : EXAMPLE.code[syntax].lines[step];
  const result = finished ? resultLines(run) : null;
  const leaf = step === null || finished ? null : LEAVES[step];
  const failed = state === "failed";

  const [first, last] = result ?? leaf?.lines[state] ?? CALL;
  const link = useMemo<Link>(
    () => ({
      left: line === null ? DECLARATION : [line, line],
      right: [first, last],
      failed,
    }),
    [line, first, last, failed],
  );

  const composition = toLines(COMPOSITION[syntax]);
  const states = new Map(linkedLines(link.left, failed));
  if (failed && line !== null) {
    // The closing brace is not skipped.
    for (let i = line + 1; i < composition.length - 1; i++) {
      states.set(i, "skipped");
    }
  }

  return (
    <div className="border-cc-card-border bg-cc-surface overflow-hidden rounded-2xl border">
      <div className="border-cc-card-border flex min-h-12 border-b px-4 sm:px-6">
        <OutcomeTabs run={run} />
      </div>
      <Stage run={run} />
      <div className="border-cc-card-border relative border-t lg:grid lg:grid-cols-2">
        <CodeBand link={link} />
        <CodePane
          name="RenameProject.cs"
          lines={composition}
          switchable
          states={states}
        />
        <motion.div
          key={leaf ? step : "caller"}
          initial={{ opacity: 0 }}
          animate={{ opacity: 1 }}
          transition={{ duration: 0.25 }}
          className="border-cc-card-border min-h-[18.5rem] min-w-0 max-lg:border-t sm:min-h-[20.5rem]"
        >
          <CodePane
            name={
              leaf && step !== null ? `${EXAMPLE.steps[step]}.cs` : "Your code"
            }
            lines={leaf ? leaf.code : CALLER}
            states={linkedLines(link.right, failed && !outcome.ok)}
          />
        </motion.div>
      </div>
    </div>
  );
}
