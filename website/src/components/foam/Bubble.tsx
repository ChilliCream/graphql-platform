import { type ComponentPropsWithoutRef, Fragment, useId } from "react";

import type { StepState } from "./examples";
import { BAD, FILM, OK, STOPPED } from "./palette";

interface Look {
  /** Colors of the film, from the top left to the bottom right. */
  readonly film: readonly [string, string];
  /** How bright the film and the body are, from 0 to 1. */
  readonly light: number;
}

const LOOKS: Record<StepState, Look> = {
  idle: { film: [FILM[1], FILM[3]], light: 0.6 },
  running: { film: [FILM[1], FILM[3]], light: 0.9 },
  done: { film: [OK, FILM[2]], light: 1 },
  failed: { film: [BAD, FILM[3]], light: 1 },
  skipped: { film: [STOPPED, STOPPED], light: 0.18 },
  canceled: { film: [STOPPED, STOPPED], light: 0.35 },
};

interface BubbleArtProps extends ComponentPropsWithoutRef<"svg"> {
  readonly state?: StepState;
}

/** A soap bubble without a name. Also works inside another SVG. */
export function BubbleArt({
  state = "idle",
  children,
  ...props
}: BubbleArtProps) {
  const id = useId();
  const { film, light } = LOOKS[state];
  return (
    <svg
      // Ends at the film, so bubbles next to each other touch.
      viewBox="2 2 96 96"
      overflow="visible"
      aria-hidden="true"
      {...props}
    >
      <defs>
        <radialGradient id={`${id}body`} cx="0.42" cy="0.38" r="0.62">
          <stop offset="0" stopColor={film[0]} stopOpacity="0.03" />
          <stop offset="0.65" stopColor={film[0]} stopOpacity="0.1" />
          <stop offset="1" stopColor={film[1]} stopOpacity="0.34" />
        </radialGradient>
        <linearGradient id={`${id}film`} x1="0" y1="0" x2="1" y2="1">
          <stop offset="0" stopColor={film[0]} />
          <stop offset="0.5" stopColor={film[1]} stopOpacity="0.55" />
          <stop offset="1" stopColor={film[0]} />
        </linearGradient>
      </defs>
      <g className="transition-opacity duration-150" opacity={light}>
        <circle cx="50" cy="50" r="47.5" fill={`url(#${id}body)`} />
        {/* Lines keep their width in pixels, however large the bubble is. */}
        <circle
          cx="50"
          cy="50"
          r="48"
          fill="none"
          stroke={`url(#${id}film)`}
          strokeWidth="7"
          vectorEffect="non-scaling-stroke"
          opacity="0.14"
        />
        <circle
          cx="50"
          cy="50"
          r="48"
          fill="none"
          stroke={`url(#${id}film)`}
          strokeWidth="1.5"
          vectorEffect="non-scaling-stroke"
        />
        <g
          fill="none"
          stroke="#fff"
          strokeLinecap="round"
          strokeWidth="2"
          opacity="0.42"
        >
          <path
            d="M17.8 32.4A36.5 36.5 0 0 1 34.1 17.2"
            vectorEffect="non-scaling-stroke"
          />
          <path
            d="M39.6 15A36.5 36.5 0 0 1 42.6 14.3"
            vectorEffect="non-scaling-stroke"
          />
        </g>
      </g>
      {children}
    </svg>
  );
}

export function stepNameParts(name: string): string[] {
  return name.includes(".")
    ? name.split(/(?<=\.)/)
    : name.split(/(?<=[a-z])(?=[A-Z])/);
}

interface WordsProps {
  readonly text: string;
}

/** Keep each part of a qualified name on its own line. */
export function Words({ text }: WordsProps) {
  const parts = stepNameParts(text);
  if (text.includes(".")) {
    return parts.map((part) => (
      <span key={part} className="block whitespace-nowrap">
        {part}
      </span>
    ));
  }
  return parts.map((word) => (
    <Fragment key={word}>
      <wbr />
      {word}
    </Fragment>
  ));
}

interface BubbleNameProps {
  readonly name: string;
  readonly state?: StepState;
}

/** The name of a step, for the middle of its bubble. */
export function BubbleName({ name, state = "idle" }: BubbleNameProps) {
  const quiet = state === "skipped" || state === "canceled";
  return (
    <span
      className={`relative px-2 text-center font-mono text-[0.68rem] leading-tight font-semibold transition-colors duration-300 sm:text-[0.8rem] ${
        quiet ? "text-cc-ink-dim" : "text-cc-heading"
      }`}
    >
      <Words text={name} />
    </span>
  );
}

/** A step as a soap bubble with its name, as wide as its parent. */
export function Bubble({ name, state }: BubbleNameProps) {
  return (
    <div className="relative grid aspect-square place-items-center">
      <BubbleArt state={state} className="absolute inset-0 h-full w-full" />
      <BubbleName name={name} state={state} />
    </div>
  );
}
