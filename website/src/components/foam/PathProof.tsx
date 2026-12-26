"use client";

import { useState } from "react";

import { CodePane } from "./CodePane";
import { queryOf } from "./codeLines";
import { BAD, OK } from "./palette";
import { PathGraph } from "./PathGraph";
import { PROOFS } from "./proof";
import { useSyntax } from "./syntax";
import { TextTabs } from "./TextTabs";

/** An edit to `RenameProject` next to the ways through the code it leads to. */
export function PathProof() {
  const [active, setActive] = useState(PROOFS[0]);
  const { label, code, error, explanation } = active;
  const syntax = useSyntax();
  return (
    <div className="border-cc-card-border bg-cc-surface overflow-hidden rounded-2xl border">
      <div className="border-cc-card-border flex min-h-12 border-b px-4 sm:px-6">
        <TextTabs
          label="Version of the code"
          options={PROOFS.map((proof) => ({
            value: proof.label,
            label: proof.label,
          }))}
          value={label}
          onChange={(next) =>
            setActive(PROOFS.find((proof) => proof.label === next) ?? active)
          }
        />
      </div>
      <div className="lg:grid lg:min-h-[21.5rem] lg:grid-cols-2">
        <CodePane
          name="RenameProject.cs"
          lines={queryOf(code[syntax], syntax)}
          switchable
          excerpt
        />
        <div className="border-cc-card-border grid min-w-0 place-items-center border-t px-4 py-8 sm:px-6 lg:border-t-0 lg:border-l">
          <PathGraph variant={active.id} />
        </div>
      </div>
      <p
        role="status"
        className="border-cc-card-border border-t px-4 py-5 text-base text-pretty max-sm:min-h-29 sm:px-6 sm:text-lg"
      >
        <span className="font-semibold" style={{ color: error ? BAD : OK }}>
          {error ? "The build fails." : "The code builds."}
        </span>{" "}
        <span className="text-cc-prose">{explanation}</span>
      </p>
    </div>
  );
}
