"use client";

import { useState } from "react";

import { BubbleArt } from "./Bubble";
import type { LineState } from "./CodeLine";
import { CodePane } from "./CodePane";
import { toLines } from "./codeLines";
import { BAD, FILM, OK } from "./palette";
import { LEAF } from "./snippets";

interface Part {
  readonly name: string;
  readonly role: string;
  readonly color: string;
  /** Line of the code that declares or returns it, and how to mark it. */
  readonly line: number;
  readonly state: LineState;
  /** Middle of the words. */
  readonly x: number;
  readonly y: number;
  readonly arrow: string;
}

const PARTS: readonly Part[] = [
  {
    name: "Id",
    role: "goes in",
    color: FILM[1],
    line: 4,
    state: "running",
    x: 42,
    y: 118,
    arrow: "M78 118H112m-7 -6l7 6l-7 6",
  },
  {
    name: "Project",
    role: "comes out",
    color: OK,
    line: 9,
    state: "succeeded",
    x: 392,
    y: 118,
    arrow: "M314 118H348m-7 -6l7 6l-7 6",
  },
  {
    name: "ProjectNotFound",
    role: "or an error",
    color: BAD,
    line: 11,
    state: "failed",
    x: 213,
    y: 276,
    arrow: "M213 220V252m-6 -7l6 7l6 -7",
  },
];

/** What a step is: a bubble with an input, a result, and an error. */
export function StepAnatomy() {
  const [active, setActive] = useState<Part | null>(null);
  return (
    <div className="border-cc-card-border bg-cc-surface overflow-hidden rounded-2xl border lg:grid lg:grid-cols-2">
      <div className="grid place-items-center px-4 py-8 sm:px-6">
        <svg
          viewBox="0 0 440 304"
          role="img"
          aria-label="Id goes into Projects.GetById. Project comes out, or the error ProjectNotFound."
          className="w-full max-w-[27.5rem]"
        >
          <BubbleArt x="117" y="22" width="192" height="192" state="running" />
          <text
            x="213"
            y="123"
            textAnchor="middle"
            className="fill-cc-heading font-mono text-[16px] font-semibold"
          >
            Projects.GetById
          </text>
          {PARTS.map((part) => (
            <g
              key={part.name}
              onPointerEnter={() => setActive(part)}
              onPointerLeave={() => setActive(null)}
              className={`transition-opacity duration-200 ${active && active !== part ? "opacity-40" : ""}`}
            >
              <rect
                x={part.x - 66}
                y={part.y - 24}
                width="132"
                height="52"
                fill="transparent"
              />
              <path
                d={part.arrow}
                fill="none"
                stroke={part.color}
                strokeWidth="2"
                strokeLinecap="round"
                strokeLinejoin="round"
              />
              <text
                x={part.x}
                y={part.y}
                textAnchor="middle"
                fill={part.color}
                className="font-mono text-[15px] font-semibold"
              >
                {part.name}
              </text>
              <text
                x={part.x}
                y={part.y + 20}
                textAnchor="middle"
                className="fill-cc-ink text-[14px]"
              >
                {part.role}
              </text>
            </g>
          ))}
        </svg>
      </div>
      <div className="border-cc-card-border min-w-0 border-t lg:border-t-0 lg:border-l">
        <CodePane
          name="Projects.GetById.cs"
          lines={toLines(LEAF)}
          states={active ? new Map([[active.line, active.state]]) : undefined}
        />
      </div>
    </div>
  );
}
