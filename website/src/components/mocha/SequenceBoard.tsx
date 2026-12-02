"use client";

import { useEffect, useRef, useState } from "react";

import {
  CAPS_SIZE,
  LABEL,
  LABEL_CHAR_W,
  LABEL_DIM,
  LABEL_SIZE,
} from "@/src/components/mocha/labels";
import { FollowScroller } from "@/src/components/mocha/FollowScroller";
import { CORAL, GREEN, MONO_FONT } from "@/src/components/mocha/palette";
import { TravelToken } from "@/src/components/mocha/TravelToken";

/** A message from one participant to another. */
interface MessageRow {
  readonly kind: "msg";
  readonly from: number;
  readonly to: number;
  readonly label: string;
  readonly color: string;
  /** Replies and acknowledgements draw dashed. */
  readonly dashed?: boolean;
  /** The message never arrives: the arrow stops halfway at a cross. */
  readonly lost?: boolean;
  /** Its effect was rolled back by a later step. */
  readonly struck?: boolean;
}

/** Something that happens at one participant, in a box on its lifeline. */
interface NoteRow {
  readonly kind: "note";
  readonly at: number;
  readonly label: string;
  readonly color: string;
  readonly struck?: boolean;
}

/** A participant stops (`crash`) or comes back (`restart`). */
interface LifeRow {
  readonly kind: "crash" | "restart";
  readonly at: number;
  readonly label: string;
}

export type SeqRow = MessageRow | NoteRow | LifeRow;

interface SequenceBoardProps {
  /** Prefix for the SVG ids, unique on the page. */
  readonly id: string;
  readonly participants: readonly string[];
  /** The rows that have happened, oldest first; the last one is current. */
  readonly rows: readonly SeqRow[];
  /** Rows to reserve height for, so the card does not grow while playing. */
  readonly capacity: number;
  /** Narrowest layout; below it the diagram scrolls sideways. */
  readonly minWidth: number;
}

const SURFACE = "#0c1322";
const GRID_DOT = "rgba(150,166,194,0.10)";
const PANEL_STROKE = "rgba(158,176,204,0.44)";
const LANE_STROKE = "rgba(139,160,188,0.55)";
const LIFELINE = "rgba(139,160,188,0.28)";

const PAD_X = 6;
const HEAD_Y = 4;
const HEAD_H = 34;
const ROW_TOP = 58;
const ROW_H = 34;
const CAPS_TRACKING = 0.1;
/**
 * Where a lost message stops, as a fraction of its arrow: short of halfway,
 * so the cross does not land on a lifeline between the two participants.
 */
const LOST_AT = 0.62;

/**
 * A sequence diagram that grows one row per step: participants across the
 * top, lifelines down, and the newest message travelling as a dot. A crashed
 * participant's lifeline turns into a dotted red line until it restarts.
 */
export function SequenceBoard({
  id,
  participants,
  rows,
  capacity,
  minWidth,
}: SequenceBoardProps) {
  const wrapRef = useRef<HTMLDivElement>(null);
  const [cw, setCw] = useState(minWidth);

  useEffect(() => {
    const node = wrapRef.current;
    if (!node) {
      return;
    }
    const ro = new ResizeObserver((entries) => {
      const width = entries[0]?.contentRect.width;
      if (width && width > 80) {
        setCw(Math.round(width));
      }
    });
    ro.observe(node);
    return () => ro.disconnect();
  }, []);

  const w = Math.max(cw, minWidth);
  const h = ROW_TOP + Math.max(capacity, rows.length) * ROW_H + 8;
  const colW = (w - PAD_X * 2) / participants.length;
  const cx = (i: number) => PAD_X + colW * (i + 0.5);
  const rowY = (i: number) => ROW_TOP + i * ROW_H + ROW_H / 2;
  const current = rows.length - 1;
  const glow = `${id}-glow`;

  // Where each participant is down: from its crash row to its restart row.
  const downSpans: { at: number; from: number; to: number }[] = [];
  rows.forEach((r, i) => {
    if (r.kind === "crash") {
      const back = rows.findIndex(
        (q, j) => j > i && q.kind === "restart" && q.at === r.at,
      );
      downSpans.push({ at: r.at, from: i, to: back === -1 ? -1 : back });
    }
  });
  const isDown = (p: number) =>
    downSpans.some((s) => s.at === p && s.to === -1);

  const active = rows[current];
  const involved = new Set<number>();
  if (active) {
    if (active.kind === "msg") {
      involved.add(active.from);
      involved.add(active.to);
    } else {
      involved.add(active.at);
    }
  }

  const focus = active ? rowRange(active, cx, w) : null;

  return (
    <FollowScroller focus={focus}>
      <div ref={wrapRef} className="w-full">
        <svg
          viewBox={`0 0 ${w} ${h}`}
          width={w}
          height={h}
          className="block"
          aria-hidden="true"
        >
          <defs>
            <filter id={glow} x="-60%" y="-60%" width="220%" height="220%">
              <feGaussianBlur stdDeviation="2.4" />
            </filter>
            <pattern
              id={`${id}-grid`}
              width={28}
              height={28}
              patternUnits="userSpaceOnUse"
            >
              <circle cx={14} cy={14} r={0.8} fill={GRID_DOT} />
            </pattern>
            <style>{`
            @keyframes ${id}-in { from { opacity: 0 } to { opacity: 1 } }
            .${id}-in { animation: ${id}-in 380ms ease-out both }
            @media (prefers-reduced-motion: reduce) {
              .${id}-in { animation: none }
            }
          `}</style>
          </defs>

          <rect x={0} y={0} width={w} height={h} fill={`url(#${id}-grid)`} />

          {participants.map((name, i) => {
            const down = isDown(i);
            const on = involved.has(i);
            const boxW = Math.min(colW - 14, 176);
            const x = cx(i) - boxW / 2;
            const tone = down ? CORAL : on ? LABEL : LABEL;
            return (
              <g key={name}>
                <line
                  x1={cx(i)}
                  x2={cx(i)}
                  y1={HEAD_Y + HEAD_H}
                  y2={h - 4}
                  stroke={LIFELINE}
                  strokeWidth={1}
                  strokeDasharray="2 4"
                />
                <rect
                  x={x}
                  y={HEAD_Y}
                  width={boxW}
                  height={HEAD_H}
                  rx={4}
                  fill={SURFACE}
                  stroke={
                    down ? CORAL : on ? "rgba(203,213,225,0.7)" : PANEL_STROKE
                  }
                  strokeWidth={down || on ? 1.3 : 1}
                />
                <circle cx={x + 6} cy={HEAD_Y + 6} r={1.2} fill={LABEL_DIM} />
                <circle
                  cx={x + boxW - 9}
                  cy={HEAD_Y + 9}
                  r={2.2}
                  fill={down ? CORAL : GREEN}
                  opacity={down ? 1 : 0.75}
                />
                <text
                  x={cx(i)}
                  y={HEAD_Y + HEAD_H / 2 + 4}
                  textAnchor="middle"
                  fontFamily={MONO_FONT}
                  fontSize={CAPS_SIZE}
                  letterSpacing={`${CAPS_TRACKING}em`}
                  fill={tone}
                >
                  {name.toUpperCase()}
                </text>
              </g>
            );
          })}

          {downSpans.map((s) => {
            const y1 = rowY(s.from);
            const y2 = s.to === -1 ? h - 4 : rowY(s.to);
            return (
              <line
                key={`down-${s.at}-${s.from}`}
                x1={cx(s.at)}
                x2={cx(s.at)}
                y1={y1}
                y2={y2}
                stroke={CORAL}
                strokeWidth={1.6}
                strokeDasharray="1 5"
                strokeLinecap="round"
                opacity={0.8}
              />
            );
          })}

          {rows.map((r, i) => (
            <g
              key={`${i}-${r.kind}-${r.label}`}
              className={i === current ? `${id}-in` : undefined}
            >
              {renderRow(r, rowY(i), cx, w, i === current)}
            </g>
          ))}

          {active && active.kind === "msg" ? (
            <TravelToken
              key={`tok-${current}`}
              pts={[
                [cx(active.from), rowY(current) + 6],
                [cx(active.to), rowY(current) + 6],
              ]}
              stopAt={active.lost ? LOST_AT : 1}
              color={active.color}
              glowFilter={glow}
            />
          ) : null}
        </svg>
      </div>
    </FollowScroller>
  );
}

/** The horizontal extent of a row, label included, for the scroller. */
function rowRange(
  r: SeqRow,
  cx: (i: number) => number,
  w: number,
): readonly [number, number] {
  const textW = r.label.length * LABEL_CHAR_W;
  if (r.kind === "msg") {
    const a = Math.min(cx(r.from), cx(r.to));
    const b = Math.max(cx(r.from), cx(r.to));
    const mid = (a + b) / 2;
    return [Math.min(a, mid - textW / 2) - 8, Math.max(b, mid + textW / 2) + 8];
  }
  if (r.kind === "note") {
    const boxW = textW + 18;
    const x = Math.max(2, Math.min(cx(r.at) - boxW / 2, w - 2 - boxW));
    return [x - 8, x + boxW + 8];
  }
  const x = cx(r.at);
  return x + 14 + textW <= w - 4
    ? [x - 12, x + 14 + textW + 4]
    : [x - 14 - textW - 4, x + 12];
}

function renderRow(
  r: SeqRow,
  y: number,
  cx: (i: number) => number,
  w: number,
  current: boolean,
) {
  if (r.kind === "msg") {
    const x1 = cx(r.from);
    const x2 = cx(r.to);
    const dir = Math.sign(x2 - x1);
    const lineY = y + 6;
    const end = r.lost ? x1 + (x2 - x1) * LOST_AT : x2 - dir * 4;
    const labelX = (x1 + x2) / 2;
    const fill = r.struck ? LABEL_DIM : r.color;
    const textW = r.label.length * LABEL_CHAR_W;
    return (
      <>
        <line
          x1={x1 + dir * 3}
          x2={end}
          y1={lineY}
          y2={lineY}
          stroke={current ? r.color : LANE_STROKE}
          strokeOpacity={current ? 0.75 : 1}
          strokeWidth={1.3}
          strokeDasharray={r.dashed ? "4 3" : undefined}
        />
        {r.lost ? (
          <Cross x={end} y={lineY} />
        ) : (
          <path
            d={`M${end} ${lineY} l${-dir * 6} -3.5 v7 z`}
            fill={current ? r.color : LANE_STROKE}
          />
        )}
        <rect
          x={labelX - textW / 2 - 4}
          y={y - 15}
          width={textW + 8}
          height={16}
          rx={3}
          fill={SURFACE}
          opacity={0.92}
        />
        <text
          x={labelX}
          y={y - 3}
          textAnchor="middle"
          fontFamily={MONO_FONT}
          fontSize={LABEL_SIZE}
          fill={fill}
          opacity={current || r.struck ? 1 : 0.85}
          textDecoration={r.struck ? "line-through" : undefined}
        >
          {r.label}
        </text>
        {r.struck ? <RolledBack x={labelX + textW / 2 + 10} y={y - 3} /> : null}
      </>
    );
  }

  if (r.kind === "note") {
    const textW = r.label.length * LABEL_CHAR_W;
    const boxW = textW + 18;
    const x = Math.max(2, Math.min(cx(r.at) - boxW / 2, w - 2 - boxW));
    const fill = r.struck ? LABEL_DIM : r.color;
    return (
      <>
        <rect x={x} y={y - 11} width={boxW} height={22} rx={4} fill={SURFACE} />
        <rect
          x={x}
          y={y - 11}
          width={boxW}
          height={22}
          rx={4}
          fill={fill}
          fillOpacity={0.08}
          stroke={fill}
          strokeOpacity={current ? 0.8 : 0.45}
          strokeWidth={1.1}
          strokeDasharray={r.struck ? "3 3" : undefined}
        />
        <text
          x={x + boxW / 2}
          y={y + 4}
          textAnchor="middle"
          fontFamily={MONO_FONT}
          fontSize={LABEL_SIZE}
          fill={fill}
          textDecoration={r.struck ? "line-through" : undefined}
        >
          {r.label}
        </text>
        {r.struck ? <RolledBack x={x + boxW + 8} y={y + 4} /> : null}
      </>
    );
  }

  const x = cx(r.at);
  const color = r.kind === "crash" ? CORAL : GREEN;
  const textW = r.label.length * LABEL_CHAR_W;
  // Labels sit right of the lifeline unless that runs off the diagram.
  const right = x + 14 + textW <= w - 4;
  return (
    <>
      {r.kind === "crash" ? (
        <Cross x={x} y={y} size={6} />
      ) : (
        <>
          <circle
            cx={x}
            cy={y}
            r={6}
            fill={SURFACE}
            stroke={GREEN}
            strokeWidth={1.5}
          />
          <circle cx={x} cy={y} r={2.2} fill={GREEN} />
        </>
      )}
      <text
        x={right ? x + 14 : x - 14}
        y={y + 4}
        textAnchor={right ? "start" : "end"}
        fontFamily={MONO_FONT}
        fontSize={LABEL_SIZE}
        fill={color}
      >
        {r.label}
      </text>
    </>
  );
}

interface RolledBackProps {
  readonly x: number;
  readonly y: number;
}

function RolledBack({ x, y }: RolledBackProps) {
  const text = "rolled back";
  return (
    <>
      <rect
        x={x - 4}
        y={y - 12}
        width={text.length * LABEL_CHAR_W + 8}
        height={16}
        rx={3}
        fill={SURFACE}
        opacity={0.92}
      />
      <text
        x={x}
        y={y}
        fontFamily={MONO_FONT}
        fontSize={LABEL_SIZE}
        fill={CORAL}
      >
        {text}
      </text>
    </>
  );
}

interface CrossProps {
  readonly x: number;
  readonly y: number;
  readonly size?: number;
}

function Cross({ x, y, size = 5 }: CrossProps) {
  return (
    <g stroke={CORAL} strokeWidth={2} strokeLinecap="round">
      <circle cx={x} cy={y} r={size + 3} fill={SURFACE} stroke="none" />
      <line x1={x - size} y1={y - size} x2={x + size} y2={y + size} />
      <line x1={x - size} y1={y + size} x2={x + size} y2={y - size} />
    </g>
  );
}
