"use client";

import { useState } from "react";

import { CodePane } from "./CodePane";
import { BAD, FILM } from "./palette";
import { PROOFS } from "./proof";
import { useSyntax } from "./syntax";

const BROKEN = PROOFS.find(({ id }) => id === "removed") ?? PROOFS[0];

const PARTS: readonly {
  readonly title: string;
  readonly text: string;
  readonly message: string;
  readonly color: string;
}[] = [
  {
    title: "What is wrong",
    text: "The step, the input, and the value that nobody checked.",
    message: BROKEN.error ?? "",
    color: BAD,
  },
  {
    title: "How to fix it",
    text: "The step that does the check, as code to paste.",
    message:
      "Check the same value before the call using 'ProjectTracker.Projects.CanWrite': 'global::ProjectTracker.Projects.CanWrite(project)'.",
    color: FILM[0],
  },
  {
    title: "What not to do",
    text: "The mistake that would bring the same error back.",
    message:
      "Do not assign to the checked name in Execute. A written name carries no facts.",
    color: FILM[2],
  },
  {
    title: "Where to read more",
    text: "A page on the web, and the same page in the package.",
    message:
      "See https://chillicream.com/docs/foam/diagnostics/foam401 or docs/diagnostics/foam401.md in the Foam package.",
    color: FILM[3],
  },
];

/**
 * Code without its check, the build output for it, and what each part of the
 * message is for. Pointing at a part marks it in the message and below.
 */
export function AgentMessage() {
  const [active, setActive] = useState<string | null>(null);
  const lines = [
    { text: "namespace ProjectTracker;" },
    { text: "" },
    ...BROKEN.code[useSyntax()],
  ];
  const kept = lines.filter(({ change }) => change !== "removed");
  const row = kept.findIndex(({ error }) => error);
  const column = (kept[row].error?.start ?? 0) + 1;
  const fade = (title: string) =>
    active !== null && active !== title ? "opacity-40" : "";
  return (
    <div className="border-cc-card-border bg-cc-surface overflow-hidden rounded-2xl border">
      <div className="lg:grid lg:grid-cols-2">
        <CodePane name="RenameProject.cs" lines={lines} switchable numbered />
        <div className="border-cc-card-border flex min-w-0 flex-col border-t bg-black/40 lg:border-t-0 lg:border-l">
          <div className="border-cc-card-border bg-cc-bg/40 text-cc-ink-dim flex min-h-12 items-center border-b px-4 font-mono text-xs sm:px-5">
            Terminal
          </div>
          <p className="px-4 py-4 font-mono text-xs leading-[1.75] wrap-anywhere sm:px-5 sm:text-[0.8rem]">
            <span className="text-cc-ink-dim">$ </span>
            <span className="text-cc-heading">dotnet build</span>
            <br />
            <span className="text-cc-ink">
              RenameProject.cs({row + 1},{column}):{" "}
            </span>
            <span className="font-semibold" style={{ color: BAD }}>
              error FOAM401:
            </span>
            {PARTS.map(({ title, message, color }) => (
              <span key={title} className="mt-3 block">
                <span
                  className={`transition-opacity duration-200 ${fade(title)}`}
                  style={{ color }}
                  onPointerEnter={() => setActive(title)}
                  onPointerLeave={() => setActive(null)}
                >
                  {message}
                </span>
              </span>
            ))}
          </p>
        </div>
      </div>
      <dl className="border-cc-card-border grid grid-cols-2 gap-x-5 gap-y-5 border-t p-4 sm:gap-x-8 sm:gap-y-7 sm:p-6 lg:grid-cols-4">
        {PARTS.map(({ title, text, color }) => (
          <div
            key={title}
            className={`border-t-2 pt-4 transition-opacity duration-200 ${fade(title)}`}
            style={{ borderColor: color }}
            onPointerEnter={() => setActive(title)}
            onPointerLeave={() => setActive(null)}
          >
            <dt className="font-heading text-h6" style={{ color }}>
              {title}
            </dt>
            <dd className="text-cc-ink text-body mt-1 text-pretty max-sm:hidden">
              {text}
            </dd>
          </div>
        ))}
      </dl>
    </div>
  );
}
