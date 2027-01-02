"use client";

import { CodeBand, type Link, linkedLines } from "./CodeBand";
import { CodePane } from "./CodePane";
import { toLines } from "./codeLines";
import { OK } from "./palette";
import { PROVES, REQUIRES } from "./snippets";
import { Verdict } from "./Verdict";

/** The check ensures the same condition that the write requires. */
const LINK: Link = { left: [6, 6], right: [7, 8] };

/** The step that makes sure of something, next to the step that needs it. */
export function Contract() {
  return (
    <div className="border-cc-card-border bg-cc-surface relative overflow-hidden rounded-2xl border lg:grid lg:grid-cols-2">
      <CodeBand link={LINK} />
      <div className="flex min-w-0 flex-col">
        <CodePane
          name="Projects.CanWrite.cs"
          lines={toLines(PROVES)}
          states={linkedLines(LINK.left)}
        />
        <Verdict title="Ensures states the guarantee" color={OK}>
          When CanWrite succeeds, the project is Writable.
        </Verdict>
      </div>
      <div className="border-cc-card-border flex min-w-0 flex-col max-lg:border-t">
        <CodePane
          name="Projects.Write.Rename.cs"
          lines={toLines(REQUIRES)}
          states={linkedLines(LINK.right)}
        />
        <Verdict title="Requires asks for the check" color={OK}>
          Rename requires Writable on this same project.
        </Verdict>
      </div>
    </div>
  );
}
