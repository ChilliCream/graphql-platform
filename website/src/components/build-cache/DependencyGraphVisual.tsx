import { Headline } from "./Headline";

interface GraphNode {
  readonly id: string;
  readonly layer: number;
  readonly row: number;
  readonly dependsOn: readonly string[];
}

const MODIFIED = "Types";

const NODES: readonly GraphNode[] = [
  { id: "Abstractions", layer: 0, row: 0.5, dependsOn: [] },
  { id: "Utilities", layer: 0, row: 1.5, dependsOn: [] },
  { id: "Types", layer: 1, row: 0, dependsOn: ["Abstractions"] },
  { id: "Language", layer: 1, row: 1, dependsOn: ["Utilities"] },
  { id: "Serialization", layer: 1, row: 2, dependsOn: ["Utilities"] },
  { id: "Data", layer: 2, row: 0, dependsOn: ["Types"] },
  { id: "Execution", layer: 2, row: 1, dependsOn: ["Types", "Language"] },
  {
    id: "Validation",
    layer: 2,
    row: 2,
    dependsOn: ["Language", "Serialization"],
  },
  { id: "AspNetCore", layer: 3, row: 0.5, dependsOn: ["Data", "Execution"] },
  { id: "Client", layer: 3, row: 1.5, dependsOn: ["Validation"] },
  { id: "Gateway", layer: 4, row: 0.5, dependsOn: ["AspNetCore"] },
  { id: "Client.Tests", layer: 4, row: 1.5, dependsOn: ["Client"] },
];

const NODE_WIDTH = 116;
const NODE_HEIGHT = 34;
const LAYER_GAP = 152;
const ROW_GAP = 64;
const PADDING = 12;
const WIDTH = PADDING * 2 + LAYER_GAP * 4 + NODE_WIDTH;
const HEIGHT = PADDING * 2 + ROW_GAP * 2 + NODE_HEIGHT;

const BY_ID = new Map(NODES.map((node) => [node.id, node]));

function isInvalidated(node: GraphNode): boolean {
  return (
    node.id === MODIFIED ||
    node.dependsOn.some((id) => isInvalidated(BY_ID.get(id)!))
  );
}

const INVALIDATED_COUNT = NODES.filter(isInvalidated).length;

function x(node: GraphNode): number {
  return PADDING + node.layer * LAYER_GAP;
}

function y(node: GraphNode): number {
  return PADDING + node.row * ROW_GAP;
}

export function DependencyGraphVisual() {
  return (
    <div>
      <Headline>
        Change one library: {INVALIDATED_COUNT} projects compile,{" "}
        {NODES.length - INVALIDATED_COUNT} are restored from the cache.
      </Headline>
      <div className="overflow-x-auto">
        <svg
          viewBox={`0 0 ${WIDTH} ${HEIGHT}`}
          className="mx-auto w-full max-w-3xl min-w-[36rem]"
        >
          {NODES.flatMap((node) =>
            node.dependsOn.map((id) => {
              const dependency = BY_ID.get(id)!;
              const fromX = x(dependency) + NODE_WIDTH;
              const fromY = y(dependency) + NODE_HEIGHT / 2;
              const toX = x(node);
              const toY = y(node) + NODE_HEIGHT / 2;
              const midX = (fromX + toX) / 2;
              const active = isInvalidated(dependency) && isInvalidated(node);
              return (
                <path
                  key={`${id}-${node.id}`}
                  d={`M${fromX},${fromY} C${midX},${fromY} ${midX},${toY} ${toX},${toY}`}
                  fill="none"
                  strokeWidth={active ? 2 : 1.25}
                  className={`${
                    active ? "stroke-cc-amber" : "stroke-cc-ink-dim/40"
                  }`}
                />
              );
            }),
          )}
          {NODES.map((node) => {
            const compiled = isInvalidated(node);
            const modified = compiled && node.id === MODIFIED;
            return (
              <g key={node.id}>
                <rect
                  x={x(node)}
                  y={y(node)}
                  width={NODE_WIDTH}
                  height={NODE_HEIGHT}
                  rx={8}
                  strokeWidth={1.5}
                  className={`${
                    modified
                      ? "fill-cc-amber stroke-cc-amber"
                      : compiled
                        ? "fill-cc-amber/20 stroke-cc-amber"
                        : "fill-cc-success/10 stroke-cc-success"
                  }`}
                />
                <text
                  x={x(node) + NODE_WIDTH / 2}
                  y={y(node) + NODE_HEIGHT / 2}
                  textAnchor="middle"
                  dominantBaseline="central"
                  fontSize={12}
                  fontWeight={modified ? 700 : 500}
                  className={modified ? "fill-cc-bg" : "fill-cc-heading"}
                >
                  {compiled ? "" : "✓ "}
                  {node.id}
                </text>
              </g>
            );
          })}
        </svg>
      </div>
      <p className="text-cc-ink-dim mt-4 text-center text-xs">
        <span className="text-cc-heading font-semibold">{MODIFIED}</span> was
        modified. ✓ marks a project restored from the cache.
      </p>
    </div>
  );
}
