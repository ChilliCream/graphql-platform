"use client";

import { type Syntax, useSyntax } from "./syntax";

const ENTRIES: Record<
  Syntax,
  readonly { readonly keyword: string; readonly meaning: string }[]
> = {
  linq: [
    { keyword: "from", meaning: "runs a step and names its result." },
    { keyword: "where", meaning: "runs a check and stops if it fails." },
    { keyword: "select", meaning: "returns the value." },
  ],
  fluent: [
    { keyword: ".Do", meaning: "runs a check and stops if it fails." },
    { keyword: ".Then", meaning: "runs the next step with the value." },
  ],
};

/** What the keywords of the selected syntax do. */
export function SyntaxLegend() {
  return (
    <dl className="border-cc-card-border grid grid-cols-[auto_1fr] gap-x-4 gap-y-2 border-t px-4 py-5 sm:px-6">
      {ENTRIES[useSyntax()].map(({ keyword, meaning }) => (
        <div key={keyword} className="contents">
          <dt className="text-cc-heading font-mono text-sm leading-6">
            {keyword}
          </dt>
          <dd className="text-cc-ink text-body leading-6">{meaning}</dd>
        </div>
      ))}
    </dl>
  );
}
