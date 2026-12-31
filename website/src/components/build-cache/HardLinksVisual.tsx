import { Headline } from "./Headline";

const PATHS = [
  "agent-1/Api/bin/Core.dll",
  "agent-1/Data/bin/Core.dll",
  "agent-1/Tests/bin/Core.dll",
  "agent-2/Api/bin/Core.dll",
  "agent-2/Data/bin/Core.dll",
  "agent-2/Tests/bin/Core.dll",
] as const;

const WIDTH = 340;
const ROW = 30;
const TOP = 16;
const HEIGHT = TOP * 2 + ROW * (PATHS.length - 1) + 8;
const PATH_END = 196;
const BLOCK_X = 286;
const BLOCK = 22;

function rowY(index: number): number {
  return TOP + index * ROW + 4;
}

interface DiskPanelProps {
  readonly linked: boolean;
}

function DiskPanel({ linked }: DiskPanelProps) {
  const sharedY = (rowY(0) + rowY(PATHS.length - 1)) / 2;

  return (
    <svg viewBox={`0 0 ${WIDTH} ${HEIGHT}`} className="mt-4 w-full">
      {PATHS.map((path, index) => {
        const y = rowY(index);
        const targetY = linked ? sharedY : y;
        const midX = (PATH_END + BLOCK_X) / 2;
        return (
          <g key={path}>
            <text
              x={0}
              y={y}
              dominantBaseline="central"
              fontSize={12}
              className="fill-cc-prose font-mono"
            >
              {path}
            </text>
            <path
              d={`M${PATH_END},${y} C${midX},${y} ${midX},${targetY} ${BLOCK_X},${targetY}`}
              fill="none"
              strokeWidth={1.5}
              className={linked ? "stroke-cc-success" : "stroke-cc-danger/70"}
            />
            {linked ? null : (
              <rect
                x={BLOCK_X}
                y={y - BLOCK / 2}
                width={BLOCK}
                height={BLOCK}
                rx={4}
                className="fill-cc-danger"
              />
            )}
          </g>
        );
      })}
      {linked ? (
        <rect
          x={BLOCK_X}
          y={sharedY - BLOCK / 2}
          width={BLOCK}
          height={BLOCK}
          rx={4}
          className="fill-cc-success"
        />
      ) : null}
    </svg>
  );
}

const PANEL_TITLE = "text-cc-heading text-sm font-semibold";

export function HardLinksVisual() {
  return (
    <div>
      <Headline>Six paths, one file on disk.</Headline>
      <div className="grid gap-8 md:grid-cols-2">
        <div>
          <p className={PANEL_TITLE}>
            Without the cache:{" "}
            <span className="text-cc-danger">{PATHS.length} copies</span>
          </p>
          <DiskPanel linked={false} />
        </div>
        <div>
          <p className={PANEL_TITLE}>
            With the cache:{" "}
            <span className="text-cc-success">
              {PATHS.length} hard links, 1 file
            </span>
          </p>
          <DiskPanel linked />
        </div>
      </div>
      <p className="text-cc-ink-dim border-cc-card-border mt-5 border-t pt-4 text-center text-xs">
        The content-addressable cache keeps its own original of the file,
        separate from the shared writable copy.
      </p>
    </div>
  );
}
