"use client";

import { Bubble } from "./Bubble";
import { CodePane } from "./CodePane";
import { queryOf, toLines } from "./codeLines";
import { OK } from "./palette";
import { REUSE } from "./snippets";
import { useSyntax } from "./syntax";
import { SyntaxLegend } from "./SyntaxLegend";

const SHARED = ["Projects.GetById", "Projects.CanWrite"] as const;
const ROWS: readonly {
  readonly name: string;
  readonly last: string;
  readonly isNew?: boolean;
}[] = [
  { name: "RenameProject", last: "Projects.Write.Rename" },
  { name: "ArchiveProject", last: "Projects.Write.Archive", isNew: true },
];

/** Two compositions as bubbles that differ in the last step, and the second one. */
export function Reuse() {
  const syntax = useSyntax();
  return (
    <div className="border-cc-card-border bg-cc-surface overflow-hidden rounded-2xl border lg:grid lg:grid-cols-2">
      <div className="flex flex-col items-center justify-center gap-6 px-4 py-7 sm:px-6">
        {ROWS.map(({ name, last, isNew }) => (
          <div key={name} className="w-full max-w-[21.75rem]">
            <p className="text-cc-ink mb-2 flex justify-between font-mono text-[0.8rem]">
              {name}
              {isNew && (
                <span className="font-semibold" style={{ color: OK }}>
                  one new step
                </span>
              )}
            </p>
            <div className="grid grid-cols-3">
              {SHARED.map((step) => (
                <Bubble key={step} name={step} />
              ))}
              <Bubble name={last} state={isNew ? "done" : "idle"} />
            </div>
          </div>
        ))}
      </div>
      <div className="border-cc-card-border min-w-0 border-t lg:border-t-0 lg:border-l">
        <CodePane
          name="ArchiveProject.cs"
          lines={queryOf(toLines(REUSE[syntax]), syntax)}
          switchable
          excerpt
        />
        <SyntaxLegend />
      </div>
    </div>
  );
}
