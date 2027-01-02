"use client";

import { useInView } from "motion/react";
import { useEffect, useMemo, useRef, useState } from "react";

import { useReducedMotionPreference } from "@/src/nitro/lib/motion";

import { CodeBand, type Link, linkedLines } from "./CodeBand";
import { CodePane } from "./CodePane";
import { type CodeText, toLines } from "./codeLines";
import { BAD, OK } from "./palette";
import { PROOFS, type ProofVariant } from "./proof";
import { HANDLER } from "./snippets";
import { useSyntax } from "./syntax";
import { Verdict } from "./Verdict";

const HANDLER_LINES = toLines(HANDLER);

function handlerPart(step: string, start: string, lines: number) {
  const from = HANDLER_LINES.findIndex(({ text }) =>
    text.trimStart().startsWith(start),
  );
  return { step, from, to: from + lines - 1 };
}

/** The parts of the handler, and the step that does the work of each. */
const PARTS = [
  handlerPart("Projects.GetById", "var project =", 6),
  handlerPart("Projects.CanWrite", "if (!project.Writable)", 5),
  handlerPart("Projects.Write.Rename", "var renamed =", 6),
];
const CHECK = PARTS[1];

/** The handler without its access check. */
const UNCHECKED_LINES: readonly CodeText[] = HANDLER_LINES.map((line, i) =>
  i >= CHECK.from && i <= CHECK.to ? { ...line, change: "removed" } : line,
);

/** Time to compare a part with its step, in milliseconds. */
const PART_TIME = 3200;

interface ComparisonProps {
  readonly variant: ProofVariant;
}

/**
 * A handler as most apps have it, next to the same handler with Foam. A band
 * connects one part of the handler with its step. It moves on by itself and
 * follows the pointer. Without the check, only one of the two still builds.
 */
export function Comparison({ variant }: ComparisonProps) {
  const syntax = useSyntax();
  const proof = PROOFS.find(({ id }) => id === variant) ?? PROOFS[0];
  const code = proof.code[syntax];
  const deleted = variant === "removed";
  const [part, setPart] = useState(0);
  const [pointed, setPointed] = useState(false);
  const rootRef = useRef<HTMLElement>(null);
  const inView = useInView(rootRef, { amount: 0.4 });
  const reducedMotion = useReducedMotionPreference();
  const moves = inView && !pointed && !deleted && !reducedMotion;

  useEffect(() => {
    if (!moves) {
      return;
    }
    const timer = setTimeout(
      () => setPart((part + 1) % PARTS.length),
      PART_TIME,
    );
    return () => clearTimeout(timer);
  }, [moves, part]);

  const link = useMemo<Link | null>(() => {
    if (deleted) {
      return null;
    }
    const { step, from, to } = PARTS[part];
    const call = code.findIndex(({ text }) => text.includes(`${step}(`));
    return { left: [from, to], right: [call, call] };
  }, [deleted, part, code]);

  const point = (index: number) => {
    setPointed(index >= 0);
    if (index >= 0) {
      setPart(index);
    }
  };

  return (
    <section
      ref={rootRef}
      aria-label="A handler before and after Foam"
      className="border-cc-card-border bg-cc-surface/95 relative z-20 overflow-hidden rounded-2xl border shadow-2xl shadow-black/50"
    >
      <div className="relative lg:grid lg:grid-cols-2">
        <CodeBand link={link} />
        <div className="flex min-w-0 flex-col">
          <CodePane
            name="Your handler today"
            status={deleted ? { text: "still builds", color: BAD } : undefined}
            titled
            lines={deleted ? UNCHECKED_LINES : HANDLER_LINES}
            states={linkedLines(link?.left)}
            onLine={(line) =>
              point(
                PARTS.findIndex(
                  ({ from, to }) => line !== null && line >= from && line <= to,
                ),
              )
            }
          />
          <div aria-live="polite" className="mt-auto lg:min-h-30">
            {deleted ? (
              <Verdict title="No build error" color={BAD}>
                The handler now renames even read-only projects.
              </Verdict>
            ) : (
              <Verdict title="Manual error handling" color="inherit">
                Check for a missing project, then for write access. Repeat in
                the next handler.
              </Verdict>
            )}
          </div>
        </div>
        <div className="border-cc-card-border flex min-w-0 flex-col max-lg:border-t">
          <CodePane
            name="With Foam"
            status={deleted ? { text: "build fails", color: OK } : undefined}
            titled
            lines={code}
            switchable
            states={linkedLines(link?.right)}
            onLine={(line) =>
              point(
                PARTS.findIndex(
                  ({ step }) =>
                    line !== null && code[line].text.includes(`${step}(`),
                ),
              )
            }
          />
          <div aria-live="polite" className="mt-auto lg:min-h-30">
            {deleted ? (
              <Verdict title="Caught by the compiler" color={OK}>
                <span className="font-mono text-xs leading-relaxed wrap-anywhere">
                  <span style={{ color: BAD }}>error FOAM401:</span>{" "}
                  {proof.error}
                </span>
              </Verdict>
            ) : (
              <Verdict title="One step per job" color={OK}>
                Reuse the lookup and the check in other handlers. If either
                fails, the caller gets its error.
              </Verdict>
            )}
          </div>
        </div>
      </div>
    </section>
  );
}
