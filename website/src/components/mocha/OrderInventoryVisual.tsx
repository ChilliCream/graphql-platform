"use client";

import { useEffect, useMemo, useRef, useState } from "react";

import {
  CAPS_SIZE,
  LABEL,
  LABEL_CHAR_W,
  LABEL_DIM,
  LABEL_SIZE,
} from "@/src/components/mocha/labels";
import {
  AMBER,
  CORAL,
  CYAN,
  GREEN,
  MONO_FONT,
} from "@/src/components/mocha/palette";
import {
  type Board,
  buildWorkflowScript,
  type FailurePoint,
  INV_DB,
  INV_SVC,
  ORDER_DB,
  ORDER_SVC,
  RABBIT,
  type QueueMsg,
  type Rec,
  type RecState,
  type Service,
  type TxState,
  type WorkflowOptions,
} from "@/src/components/mocha/orderInventoryScript";
import { FollowScroller } from "@/src/components/mocha/FollowScroller";
import { TravelToken } from "@/src/components/mocha/TravelToken";
import { useStepPlayer } from "@/src/components/mocha/useStepPlayer";
import { ChoiceGroup } from "@/src/components/mocha/ChoiceGroup";
import { InteractiveCard } from "@/src/components/mocha/InteractiveCard";
import { ToggleChip } from "@/src/components/mocha/ToggleChip";
import { TransportBar } from "@/src/components/mocha/TransportBar";
import { type Status, StatusRow } from "@/src/components/mocha/StatusRow";

// ── Drawing ────────────────────────────────────────────────────────────────

const SURFACE = "#0c1322";
const GRID_DOT = "rgba(150,166,194,0.10)";
const PANEL_STROKE = "rgba(158,176,204,0.44)";
const LANE_STROKE = "rgba(139,160,188,0.4)";
const HAIR = "rgba(139,160,188,0.3)";

const MIN_W = 820;
const GAP = 14;
const HEAD_H = 32;
const LANE_Y = 58;
const BODY_Y = 74;
const SECTION_LABEL_H = 18;
const REC_H = 22;
const REC_GAP = 4;
const PAD = 8;

const COLUMNS = [
  { title: "Order service", weight: 1.1 },
  { title: "Order PostgreSQL", weight: 1.26 },
  { title: "RabbitMQ", weight: 1.12 },
  { title: "Inventory service", weight: 1.16 },
  { title: "Inventory PostgreSQL", weight: 1.36 },
] as const;

interface Col {
  readonly x: number;
  readonly w: number;
  readonly cx: number;
}

function columns(w: number): readonly Col[] {
  const total = COLUMNS.reduce((n, c) => n + c.weight, 0);
  const unit = (w - GAP * (COLUMNS.length - 1)) / total;
  let x = 0;
  return COLUMNS.map((c) => {
    const cw = c.weight * unit;
    const col = { x, w: cw, cx: x + cw / 2 };
    x += cw + GAP;
    return col;
  });
}

function sectionH(rows: number): number {
  return SECTION_LABEL_H + Math.max(rows, 1) * (REC_H + REC_GAP);
}

const QUEUE_SLOTS = 3;
const QUEUE_H = PAD * 2 + SECTION_LABEL_H + QUEUE_SLOTS * (REC_H + REC_GAP);

interface Section {
  readonly name: string;
  readonly rows: readonly Rec[];
}

function orderSections(b: Board, options: WorkflowOptions): Section[] {
  return [
    { name: "Orders", rows: b.orders },
    ...(options.outbox ? [{ name: "Outbox", rows: b.orderOutbox }] : []),
  ];
}

function inventorySections(b: Board, options: WorkflowOptions): Section[] {
  return [
    ...(options.inbox ? [{ name: "Inbox", rows: b.inbox }] : []),
    { name: "Reservations", rows: b.reservations },
    {
      name: "Stock",
      rows: [
        {
          key: `stock-${b.stock}-${b.stockPending}`,
          text:
            b.stockPending !== null
              ? `lamp ${b.stock} → ${b.stockPending}`
              : `lamp ${b.stock}`,
          state: b.stockPending !== null ? "pending" : "durable",
        },
      ],
    },
    ...(options.stockReserved ? [{ name: "Outbox", rows: b.invOutbox }] : []),
  ];
}

function panelH(sections: readonly Section[]): number {
  return (
    PAD * 2 +
    sections.reduce((n, s) => n + sectionH(s.rows.length), 0) +
    6 * (sections.length - 1)
  );
}

/**
 * The tallest panel across every run the reader can pick, so the card keeps
 * its height when the failure point or a switch changes.
 */
function bodyHeight(toggles: boolean, stockReserved: boolean): number {
  const flags = toggles ? [true, false] : [true];
  let h = QUEUE_H;
  for (const outbox of flags) {
    for (const inbox of flags) {
      const options = { outbox, inbox, stockReserved };
      for (const failure of [0, 1, 2, 3, 4] as const) {
        if (failure === 2 && !outbox) {
          continue;
        }
        for (const { board } of buildWorkflowScript(failure, options)) {
          h = Math.max(
            h,
            panelH(orderSections(board, options)),
            panelH(inventorySections(board, options)),
          );
        }
      }
    }
  }
  return h;
}

interface OrderInventoryVisualProps {
  /** Shows switches that turn the order service's outbox and inventory's inbox off. */
  readonly toggles?: boolean;
  /** Inventory records StockReserved in its outbox and publishes it last. */
  readonly stockReserved?: boolean;
}

/**
 * The order-to-inventory workflow: the order service and its
 * outbox, RabbitMQ, and the inventory service with its inbox. The reader picks
 * a failure point, restarts the affected worker and sees which rows survive.
 */
export function OrderInventoryVisual({
  toggles = false,
  stockReserved = true,
}: OrderInventoryVisualProps) {
  const rootRef = useRef<HTMLDivElement>(null);
  const wrapRef = useRef<HTMLDivElement>(null);
  const [failure, setFailure] = useState<FailurePoint>(4);
  const [outbox, setOutbox] = useState(true);
  const [inbox, setInbox] = useState(true);
  const options = useMemo(
    () => ({ outbox, inbox, stockReserved }),
    [outbox, inbox, stockReserved],
  );
  const frames = useMemo(
    () => buildWorkflowScript(failure, options),
    [failure, options],
  );
  const bodyH = useMemo(
    () => bodyHeight(toggles, stockReserved),
    [toggles, stockReserved],
  );
  const player = useStepPlayer(rootRef, frames);
  const f = frames[player.index];
  const b = f.board;
  const [cw, setCw] = useState(MIN_W);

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

  const w = Math.max(cw, MIN_W);
  const h = BODY_Y + bodyH + 4;
  const cols = columns(w);
  const id = "order-inventory";
  const glow = `${id}-glow`;

  const status: Status[] = [
    {
      label: "inventory stock",
      value:
        b.stockPending !== null
          ? `${b.stock} (${b.stockPending} uncommitted)`
          : String(b.stock),
      tone: b.stock < 9 ? "bad" : b.stockPending !== null ? "info" : "neutral",
    },
    {
      label: "reservations",
      value: (() => {
        const durable = b.reservations.filter(
          (r) => r.state === "durable",
        ).length;
        const pending = b.reservations.filter(
          (r) => r.state === "pending",
        ).length;
        return pending > 0
          ? `${durable} (${pending} uncommitted)`
          : String(durable);
      })(),
      tone:
        b.reservations.filter((r) => r.state === "durable").length > 1
          ? "bad"
          : b.reservations.some((r) => r.state === "pending")
            ? "info"
            : "neutral",
    },
    {
      label: "msg-101 in queue",
      value: String(b.queue.filter((m) => m.text === "msg-101").length),
      tone:
        b.queue.filter((m) => m.text === "msg-101").length > 1
          ? "warn"
          : "neutral",
    },
    {
      label: "handler skipped",
      value: String(b.skipped),
      tone: b.skipped > 0 ? "warn" : "neutral",
    },
  ];

  const move = f.move;
  const focusCols = move ? [move.from, move.to] : (f.focus ?? []);
  const focus: readonly [number, number] | null =
    focusCols.length === 0
      ? null
      : [
          Math.min(...focusCols.map((i) => cols[i].x)),
          Math.max(...focusCols.map((i) => cols[i].x + cols[i].w)),
        ];
  const movePts =
    move === null
      ? null
      : ([
          [cols[move.from].cx, LANE_Y],
          [cols[move.to].cx, LANE_Y],
        ] as const);

  return (
    <div ref={rootRef}>
      <InteractiveCard
        controls={
          <>
            <ChoiceGroup
              label="Failure point"
              value={String(failure) as `${FailurePoint}`}
              onChange={(v) => {
                setFailure(Number(v) as FailurePoint);
                player.restart();
              }}
              options={[
                { value: "0", label: "No failure" },
                { value: "1", label: "1 · Before dispatch" },
                {
                  value: "2",
                  label: "2 · Before outbox delete",
                  disabled: !outbox,
                },
                { value: "3", label: "3 · Before inventory commit" },
                { value: "4", label: "4 · Before ack" },
              ]}
            />
            {toggles ? (
              <div className="flex gap-2">
                <ToggleChip
                  label="Outbox"
                  pressed={outbox}
                  onToggle={() => {
                    // Failure point 2 needs an outbox row to leave behind.
                    if (outbox && failure === 2) {
                      setFailure(1);
                    }
                    setOutbox(!outbox);
                    player.restart();
                  }}
                />
                <ToggleChip
                  label="Inbox"
                  pressed={inbox}
                  onToggle={() => {
                    setInbox(!inbox);
                    player.restart();
                  }}
                />
              </div>
            ) : null}
          </>
        }
        status={<StatusRow items={status} />}
        footer={
          <TransportBar
            player={player}
            steps={frames}
            outcome={player.atEnd ? f.outcome : null}
          />
        }
      >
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
                .${id}-in { animation: ${id}-in 420ms ease-out both }
                @media (prefers-reduced-motion: reduce) {
                  .${id}-in { animation: none }
                }
              `}</style>
              </defs>

              <rect
                x={0}
                y={0}
                width={w}
                height={h}
                fill={`url(#${id}-grid)`}
              />

              {/* The bus every message travels along. */}
              <line
                x1={cols[0].cx}
                x2={cols[cols.length - 1].cx}
                y1={LANE_Y}
                y2={LANE_Y}
                stroke={LANE_STROKE}
                strokeWidth={1.2}
              />

              {cols.map((c, i) => {
                const down =
                  (i === ORDER_SVC && !b.orderSvc.up) ||
                  (i === INV_SVC && !b.invSvc.up);
                const on = move !== null && (move.from === i || move.to === i);
                return (
                  <g key={COLUMNS[i].title}>
                    <line
                      x1={c.cx}
                      x2={c.cx}
                      y1={HEAD_H}
                      y2={BODY_Y}
                      stroke={HAIR}
                      strokeWidth={1}
                    />
                    <circle
                      cx={c.cx}
                      cy={LANE_Y}
                      r={3}
                      fill={SURFACE}
                      stroke={on && move ? move.color : LANE_STROKE}
                      strokeWidth={1.3}
                    />
                    <rect
                      x={c.x + 1}
                      y={1}
                      width={c.w - 2}
                      height={HEAD_H - 2}
                      rx={4}
                      fill={SURFACE}
                      stroke={
                        down
                          ? CORAL
                          : on
                            ? "rgba(203,213,225,0.7)"
                            : PANEL_STROKE
                      }
                      strokeWidth={down || on ? 1.3 : 1}
                    />
                    <text
                      x={c.cx}
                      y={HEAD_H / 2 + 5}
                      textAnchor="middle"
                      fontFamily={MONO_FONT}
                      fontSize={CAPS_SIZE}
                      letterSpacing="0.06em"
                      fill={down ? CORAL : LABEL}
                    >
                      {COLUMNS[i].title.toUpperCase()}
                    </text>
                  </g>
                );
              })}

              <ServicePanel col={cols[ORDER_SVC]} svc={b.orderSvc} />
              <DatabasePanel
                id={id}
                col={cols[ORDER_DB]}
                tx={b.orderTx}
                sections={orderSections(b, options)}
              />
              <QueuePanel id={id} col={cols[RABBIT]} queue={b.queue} />
              <ServicePanel col={cols[INV_SVC]} svc={b.invSvc} />
              <DatabasePanel
                id={id}
                col={cols[INV_DB]}
                tx={b.invTx}
                sections={inventorySections(b, options)}
              />

              {move !== null && movePts !== null ? (
                <g key={`move-${player.index}`} className={`${id}-in`}>
                  <MoveLabel
                    x={(movePts[0][0] + movePts[1][0]) / 2}
                    text={move.label}
                    color={move.color}
                    w={w}
                  />
                </g>
              ) : null}
              {move !== null && movePts !== null ? (
                <TravelToken
                  key={`tok-${player.index}`}
                  pts={movePts}
                  color={move.color}
                  glowFilter={glow}
                />
              ) : null}
            </svg>
          </div>
        </FollowScroller>
      </InteractiveCard>
    </div>
  );
}

interface MoveLabelProps {
  readonly x: number;
  readonly text: string;
  readonly color: string;
  readonly w: number;
}

function MoveLabel({ x, text, color, w }: MoveLabelProps) {
  const tw = text.length * LABEL_CHAR_W;
  const cx = Math.max(tw / 2 + 6, Math.min(x, w - tw / 2 - 6));
  return (
    <>
      <rect
        x={cx - tw / 2 - 5}
        y={LANE_Y - 21}
        width={tw + 10}
        height={17}
        rx={3}
        fill={SURFACE}
        stroke={color}
        strokeOpacity={0.35}
      />
      <text
        x={cx}
        y={LANE_Y - 8.5}
        textAnchor="middle"
        fontFamily={MONO_FONT}
        fontSize={LABEL_SIZE}
        fill={color}
      >
        {text}
      </text>
    </>
  );
}

interface ServicePanelProps {
  readonly col: Col;
  readonly svc: Service;
}

function ServicePanel({ col, svc }: ServicePanelProps) {
  const x = col.x + 1;
  const pw = col.w - 2;
  return (
    <g>
      <rect
        x={x}
        y={BODY_Y}
        width={pw}
        height={64}
        rx={4}
        fill={SURFACE}
        stroke={svc.up ? PANEL_STROKE : CORAL}
        strokeWidth={svc.up ? 1 : 1.3}
        strokeDasharray={svc.up ? undefined : "4 3"}
      />
      <circle
        cx={x + 12}
        cy={BODY_Y + 20}
        r={3}
        fill={svc.up ? GREEN : CORAL}
      />
      <text
        x={x + 22}
        y={BODY_Y + 24}
        fontFamily={MONO_FONT}
        fontSize={LABEL_SIZE}
        fill={svc.up ? GREEN : CORAL}
      >
        {svc.up ? "running" : "crashed"}
      </text>
      <text
        x={x + 12}
        y={BODY_Y + 48}
        fontFamily={MONO_FONT}
        fontSize={LABEL_SIZE}
        fill={LABEL_DIM}
      >
        {svc.up ? svc.activity : "restart pending"}
      </text>
    </g>
  );
}

const TX_TAG: Record<
  Exclude<TxState, "none">,
  { text: string; color: string }
> = {
  open: { text: "TX OPEN", color: CYAN },
  committed: { text: "COMMITTED", color: GREEN },
  rolledback: { text: "ROLLED BACK", color: CORAL },
};

interface DatabasePanelProps {
  readonly id: string;
  readonly col: Col;
  readonly tx: TxState;
  readonly sections: readonly Section[];
}

function DatabasePanel({ id, col, tx, sections }: DatabasePanelProps) {
  const x = col.x + 1;
  const pw = col.w - 2;
  const height = panelH(sections);
  const tag = tx === "none" ? null : TX_TAG[tx];
  // Top of each section, stacked from the panel's top edge.
  const tops = sections.map(
    (_, i) =>
      BODY_Y +
      PAD +
      sections
        .slice(0, i)
        .reduce((n, prev) => n + sectionH(prev.rows.length) + 6, 0),
  );
  return (
    <g>
      <rect
        x={x}
        y={BODY_Y}
        width={pw}
        height={height}
        rx={4}
        fill={SURFACE}
        stroke={tag ? tag.color : PANEL_STROKE}
        strokeOpacity={tag ? 0.75 : 1}
        strokeWidth={tag ? 1.3 : 1}
        strokeDasharray={tx === "open" ? "5 3" : undefined}
      />
      {tag ? (
        <g key={`${tx}`} className={`${id}-in`}>
          <rect
            x={x + pw - tag.text.length * 7.2 - 14}
            y={BODY_Y - 8}
            width={tag.text.length * 7.2 + 10}
            height={16}
            rx={3}
            fill={SURFACE}
            stroke={tag.color}
            strokeOpacity={0.6}
          />
          <text
            x={x + pw - 9}
            y={BODY_Y + 4}
            textAnchor="end"
            fontFamily={MONO_FONT}
            fontSize={10.5}
            letterSpacing="0.08em"
            fill={tag.color}
          >
            {tag.text}
          </text>
        </g>
      ) : null}
      {sections.map((s, si) => {
        const top = tops[si];
        return (
          <g key={s.name}>
            <text
              x={x + PAD + 2}
              y={top + 12}
              fontFamily={MONO_FONT}
              fontSize={CAPS_SIZE}
              letterSpacing="0.06em"
              fill={LABEL_DIM}
            >
              {s.name.toUpperCase()}
            </text>
            {s.rows.length === 0 ? (
              <rect
                x={x + PAD}
                y={top + SECTION_LABEL_H}
                width={pw - PAD * 2}
                height={REC_H}
                rx={3}
                fill="none"
                stroke={HAIR}
                strokeDasharray="2 3"
              />
            ) : (
              s.rows.map((r, i) => (
                <RecChip
                  key={`${r.key}-${r.state}`}
                  id={id}
                  x={x + PAD}
                  y={top + SECTION_LABEL_H + i * (REC_H + REC_GAP)}
                  w={pw - PAD * 2}
                  rec={r}
                />
              ))
            )}
          </g>
        );
      })}
    </g>
  );
}

const REC_STYLE: Record<
  RecState,
  { stroke: string; text: string; dash?: string; fill: number; note?: string }
> = {
  pending: { stroke: CYAN, text: CYAN, dash: "4 3", fill: 0.06 },
  durable: { stroke: "rgba(203,213,225,0.45)", text: LABEL, fill: 0 },
  rolledback: { stroke: CORAL, text: LABEL_DIM, dash: "3 3", fill: 0 },
  deleted: { stroke: HAIR, text: LABEL_DIM, dash: "3 3", fill: 0 },
  skip: { stroke: AMBER, text: AMBER, fill: 0.08, note: "seen, skip" },
};

interface RecChipProps {
  readonly id: string;
  readonly x: number;
  readonly y: number;
  readonly w: number;
  readonly rec: Rec;
}

function RecChip({ id, x, y, w, rec }: RecChipProps) {
  const s = REC_STYLE[rec.state];
  const struck = rec.state === "rolledback" || rec.state === "deleted";
  const note = s.note ?? rec.detail;
  const noteFits =
    note !== undefined &&
    rec.text.length * LABEL_CHAR_W + note.length * 6.4 + 22 <= w;
  return (
    <g className={`${id}-in`}>
      <rect
        x={x}
        y={y}
        width={w}
        height={REC_H}
        rx={3}
        fill={s.stroke}
        fillOpacity={s.fill}
        stroke={s.stroke}
        strokeWidth={1.1}
        strokeDasharray={s.dash}
      />
      <text
        x={x + 8}
        y={y + 15}
        fontFamily={MONO_FONT}
        fontSize={LABEL_SIZE}
        fill={s.text}
        textDecoration={struck ? "line-through" : undefined}
      >
        {rec.text}
      </text>
      {noteFits ? (
        <text
          x={x + w - 6}
          y={y + 15}
          textAnchor="end"
          fontFamily={MONO_FONT}
          fontSize={10.5}
          fill={s.note ? AMBER : LABEL_DIM}
          textDecoration={struck ? "line-through" : undefined}
        >
          {note}
        </text>
      ) : null}
    </g>
  );
}

const QUEUE_STATE_COLOR: Record<QueueMsg["state"], string> = {
  ready: LABEL,
  unacked: CYAN,
  requeued: AMBER,
};

interface QueuePanelProps {
  readonly id: string;
  readonly col: Col;
  readonly queue: readonly QueueMsg[];
}

function QueuePanel({ id, col, queue }: QueuePanelProps) {
  const x = col.x + 1;
  const pw = col.w - 2;
  return (
    <g>
      <rect
        x={x}
        y={BODY_Y}
        width={pw}
        height={QUEUE_H}
        rx={4}
        fill={SURFACE}
        stroke={PANEL_STROKE}
      />
      <text
        x={x + PAD + 2}
        y={BODY_Y + PAD + 12}
        fontFamily={MONO_FONT}
        fontSize={CAPS_SIZE}
        letterSpacing="0.06em"
        fill={LABEL_DIM}
      >
        QUEUE
      </text>
      {Array.from({ length: QUEUE_SLOTS }, (_, i) => {
        const m = queue[i];
        const y = BODY_Y + PAD + SECTION_LABEL_H + i * (REC_H + REC_GAP);
        if (!m) {
          return (
            <rect
              key={`empty-${i}`}
              x={x + PAD}
              y={y}
              width={pw - PAD * 2}
              height={REC_H}
              rx={3}
              fill="none"
              stroke={HAIR}
              strokeDasharray="2 3"
            />
          );
        }
        const color = QUEUE_STATE_COLOR[m.state];
        // The state goes where it fits; the border color carries it otherwise.
        const fits =
          m.text.length * LABEL_CHAR_W + m.state.length * 6.4 + 22 <=
          pw - PAD * 2;
        return (
          <g key={`${m.key}-${m.state}`} className={`${id}-in`}>
            <rect
              x={x + PAD}
              y={y}
              width={pw - PAD * 2}
              height={REC_H}
              rx={3}
              fill={color}
              fillOpacity={0.06}
              stroke={color}
              strokeOpacity={0.7}
              strokeWidth={1.1}
            />
            <text
              x={x + PAD + 8}
              y={y + 15}
              fontFamily={MONO_FONT}
              fontSize={LABEL_SIZE}
              fill={m.text === "msg-101" ? CORAL : LABEL}
            >
              {m.text}
            </text>
            {fits ? (
              <text
                x={x + pw - PAD - 6}
                y={y + 15}
                textAnchor="end"
                fontFamily={MONO_FONT}
                fontSize={10.5}
                fill={color}
              >
                {m.state}
              </text>
            ) : null}
          </g>
        );
      })}
    </g>
  );
}
