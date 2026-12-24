import { BubbleArt } from "./Bubble";
import { BAD, OK, STOPPED } from "./palette";
import type { ProofVariant } from "./proof";

const WIDTH = 380;

interface Graph {
  readonly steps: readonly string[];
  /** Whether the project in front of `Rename` passed the check. */
  readonly checked: boolean;
  /** Whether the error of `CanWrite` leads on to `Rename`. */
  readonly ignored?: boolean;
  /** The picture in words. */
  readonly description: string;
}

const GRAPHS: Record<ProofVariant, Graph> = {
  written: {
    steps: ["GetProjectById", "CanWrite", "Rename"],
    checked: true,
    description:
      "GetProjectById leads to CanWrite, or stops with ProjectNotFound. CanWrite leads to Rename, or stops with AccessDenied.",
  },
  removed: {
    steps: ["GetProjectById", "Rename"],
    checked: false,
    description:
      "GetProjectById leads straight to Rename, or stops with ProjectNotFound.",
  },
  swapped: {
    steps: ["GetProjectById", "CanWrite", "copy", "Rename"],
    checked: false,
    description:
      "GetProjectById leads to CanWrite, or stops with ProjectNotFound. CanWrite stops with AccessDenied, or leads to a copy, and the unchecked copy leads to Rename.",
  },
  ignored: {
    steps: ["GetProjectById", "CanWrite", "Rename"],
    checked: true,
    ignored: true,
    description:
      "GetProjectById leads to CanWrite, or stops with ProjectNotFound. CanWrite leads to Rename, and so does its error AccessDenied.",
  },
};

const ERRORS: Partial<Record<string, string>> = {
  GetProjectById: "ProjectNotFound",
  CanWrite: "AccessDenied",
};

interface PathGraphProps {
  readonly variant: ProofVariant;
}

/**
 * All ways through `RenameProject`, from the left to the right. The wall in front
 * of `Rename` is red when an unchecked project gets there, as in the hero.
 */
export function PathGraph({ variant }: PathGraphProps) {
  const { steps, checked, ignored = false, description } = GRAPHS[variant];
  const crowded = steps.length > 3;
  const radius = crowded ? 46 : 62;
  const pitch = 2 * radius;
  const middle = 66;
  const bottom = middle + radius;
  const at = (i: number) => WIDTH / 2 + (i - (steps.length - 1) / 2) * pitch;
  const rename = at(steps.length - 1);
  const wall = rename - pitch / 2;
  const wallColor = checked ? OK : BAD;
  // Side by side, the errors of small bubbles would overlap.
  const errorAt = (i: number) => bottom + 56 + (crowded && i > 0 ? 34 : 0);
  return (
    <svg
      viewBox={`0 0 ${WIDTH} 214`}
      role="img"
      aria-label={description}
      className="w-full max-w-[26rem] overflow-visible"
    >
      {steps.map((name, i) => {
        const x = at(i);
        const error = ERRORS[name];
        const y = errorAt(i);
        const goesOn = ignored && name === "CanWrite";
        const words =
          crowded && name === "GetProjectById"
            ? ["GetProject", "ById"]
            : [name];
        return (
          <g key={name}>
            <BubbleArt
              x={x - radius}
              y={middle - radius}
              width={2 * radius}
              height={2 * radius}
              state={
                name === "Rename"
                  ? checked && !ignored
                    ? "done"
                    : "failed"
                  : "running"
              }
            />
            {words.map((word, line) => (
              <text
                key={word}
                x={x}
                y={middle + 4.5 + (line - (words.length - 1) / 2) * 15}
                textAnchor="middle"
                className="fill-cc-heading font-mono text-[12.5px] font-semibold"
              >
                {word}
              </text>
            ))}
            {error && (
              <>
                <path
                  d={`M${x} ${bottom + 6}V${y - 16}`}
                  fill="none"
                  stroke={goesOn ? BAD : STOPPED}
                  strokeWidth="2"
                  strokeLinecap="round"
                  strokeDasharray={goesOn ? undefined : "1 6"}
                />
                <text
                  x={x}
                  y={y}
                  textAnchor="middle"
                  className="fill-cc-heading font-mono text-[12.5px]"
                >
                  {error}
                </text>
                <text
                  x={x}
                  y={y + 18}
                  textAnchor="middle"
                  fill={goesOn ? BAD : STOPPED}
                  className="text-[13px]"
                >
                  {goesOn ? "ignored" : "stops here"}
                </text>
              </>
            )}
          </g>
        );
      })}
      <g stroke={wallColor} strokeLinecap="round">
        <path
          d={`M${wall} ${middle - radius * 0.42}V${middle + radius * 0.42}`}
          strokeWidth="10"
          opacity="0.22"
        />
        <path
          d={`M${wall} ${middle - radius * 0.42}V${middle + radius * 0.42}`}
          strokeWidth="3.5"
        />
      </g>
      {ignored ? (
        <g fill="none" stroke={BAD} strokeWidth="2" strokeLinecap="round">
          <path
            d={`M${at(1) + 52} ${bottom + 52}H${rename - 18}Q${rename} ${bottom + 52} ${rename} ${bottom + 34}V${bottom + 8}m-6 7l6 -7l6 7`}
            strokeLinejoin="round"
          />
          <text
            x={rename}
            y={bottom + 74}
            textAnchor="middle"
            stroke="none"
            fill={BAD}
            className="text-[13px]"
          >
            not checked
          </text>
        </g>
      ) : (
        <text
          x={rename}
          y={bottom + 24}
          textAnchor="middle"
          fill={wallColor}
          className="text-[13px]"
        >
          {checked ? "checked" : "not checked"}
        </text>
      )}
    </svg>
  );
}
