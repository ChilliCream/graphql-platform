"use client";

import { CodeBand, type Link, linkedLines } from "./CodeBand";
import { CodePane } from "./CodePane";
import { toLines } from "./codeLines";
import { OK } from "./palette";
import { PROVES, REQUIRES } from "./snippets";
import { Verdict } from "./Verdict";

/** The line with the project, which both steps declare in the same place. */
const LINK: Link = { left: [2, 2], right: [2, 2] };
const LINKED = linkedLines(LINK.left);

/** The step that makes sure of something, next to the step that needs it. */
export function Contract() {
  return (
    <div className="border-cc-card-border bg-cc-surface relative overflow-hidden rounded-2xl border lg:grid lg:grid-cols-2">
      <CodeBand link={LINK} />
      <div className="flex min-w-0 flex-col">
        <CodePane name="CanWrite.cs" lines={toLines(PROVES)} states={LINKED} />
        <Verdict title="Ensures states the guarantee" color={OK}>
          When CanWrite succeeds, the project is Writable.
        </Verdict>
      </div>
      <div className="border-cc-card-border flex min-w-0 flex-col max-lg:border-t">
        <CodePane name="Rename.cs" lines={toLines(REQUIRES)} states={LINKED} />
        <Verdict title="Requires asks for the check" color={OK}>
          Rename requires Writable on this same project.
        </Verdict>
      </div>
    </div>
  );
}
