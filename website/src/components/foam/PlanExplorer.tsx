"use client";

import { useState } from "react";

import { FOCUS_RING } from "@/src/components/focusRing";

import { Bubble } from "./Bubble";
import type { StepState } from "./examples";
import { OK } from "./palette";
import { SoonTag } from "./SoonTag";

interface PlannedStep {
  readonly name: string;
  readonly note: string;
  readonly state?: StepState;
}

interface View {
  readonly title: string;
  /** Foam cannot do this yet. */
  readonly planned?: boolean;
  readonly text: string;
  readonly steps: readonly PlannedStep[];
}

const LOOKUP: PlannedStep = {
  name: "Projects.GetById",
  note: "can fail with ProjectNotFound",
};
const CHECK: PlannedStep = {
  name: "Projects.CanWrite",
  note: "can fail with AccessDenied",
};

const VIEWS: readonly View[] = [
  {
    title: "Read it",
    planned: true,
    text: "See every step, what it needs, and how it can fail.",
    steps: [
      LOOKUP,
      CHECK,
      { name: "Projects.Write.Rename", note: "needs a checked project" },
    ],
  },
  {
    title: "Replace a step",
    text: "In a test, run a function in place of one step, and keep the others.",
    steps: [
      LOOKUP,
      CHECK,
      {
        name: "Projects.Write.Rename",
        note: "runs your function",
        state: "done",
      },
    ],
  },
];

/** The execution plan of `RenameProject` and two things to do with it. */
export function PlanExplorer() {
  const [view, setView] = useState(VIEWS[0]);
  return (
    <div className="grid items-center gap-8 lg:grid-cols-12 lg:gap-16">
      <div
        role="group"
        aria-label="What you can do with the steps"
        className="flex flex-col gap-1 lg:col-span-5"
      >
        {VIEWS.map((option) => (
          <button
            key={option.title}
            type="button"
            aria-pressed={option === view}
            onClick={() => setView(option)}
            className={`cursor-pointer rounded-xl px-4 py-3 text-left transition-colors lg:px-5 lg:py-4 ${FOCUS_RING} ${
              option === view ? "bg-cc-accent/15" : "hover:bg-cc-hover"
            }`}
          >
            <span className="font-heading text-cc-heading text-h6 block">
              {option.title} {option.planned && <SoonTag />}
            </span>
            <span className="text-cc-ink text-body mt-1 block">
              {option.text}
            </span>
          </button>
        ))}
      </div>
      <ol
        aria-label="Execution plan of RenameProject"
        className="mx-auto grid w-full max-w-[30rem] grid-cols-3 lg:col-span-7"
      >
        {view.steps.map(({ name, note, state = "idle" }) => (
          <li key={name}>
            <Bubble name={name} state={state} />
            <p
              className="text-cc-ink mt-3 min-h-15 px-2 text-center text-xs leading-5 text-balance sm:text-sm"
              style={{ color: state === "done" ? OK : undefined }}
            >
              {note}
            </p>
          </li>
        ))}
      </ol>
    </div>
  );
}
