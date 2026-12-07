import { AMBER, CORAL, CYAN, GREEN } from "@/src/components/mocha/palette";
import type { Tone } from "@/src/components/mocha/controlStyles";

/** Where the workflow is interrupted; 0 runs without a failure. */
export type FailurePoint = 0 | 1 | 2 | 3 | 4;

export type RecState =
  "pending" | "durable" | "rolledback" | "deleted" | "skip";
export type TxState = "none" | "open" | "committed" | "rolledback";

export interface Rec {
  readonly key: string;
  readonly text: string;
  readonly state: RecState;
  /** Shown dimmed after the text where the column is wide enough. */
  readonly detail?: string;
}

export interface QueueMsg {
  readonly key: string;
  readonly text: string;
  readonly state: "ready" | "unacked" | "requeued";
}

export interface Service {
  readonly up: boolean;
  readonly activity: string;
}

export interface Board {
  readonly orderSvc: Service;
  readonly orders: readonly Rec[];
  readonly orderOutbox: readonly Rec[];
  readonly orderTx: TxState;
  readonly queue: readonly QueueMsg[];
  readonly invSvc: Service;
  readonly inbox: readonly Rec[];
  readonly reservations: readonly Rec[];
  /** Durable stock. */
  readonly stock: number;
  /** Stock written by the open transaction, if any. */
  readonly stockPending: number | null;
  readonly invOutbox: readonly Rec[];
  readonly invTx: TxState;
  readonly skipped: number;
}

export const ORDER_SVC = 0;
export const ORDER_DB = 1;
export const RABBIT = 2;
export const INV_SVC = 3;
export const INV_DB = 4;

export interface Move {
  readonly from: number;
  readonly to: number;
  readonly label: string;
  readonly color: string;
}

export interface WorkflowFrame {
  readonly board: Board;
  readonly move: Move | null;
  /** Columns a step without a message is about, such as a crashed service. */
  readonly focus?: readonly number[];
  readonly narration: string;
  readonly ms: number;
  readonly gate?: string;
  readonly outcome?: { readonly text: string; readonly tone: Tone };
}

type Draft = { -readonly [K in keyof Board]: Board[K] };

const COMMAND = "ReserveStock msg-101";

/**
 * Every step of the order-to-inventory workflow with one failure point.
 * Pure, so "stock goes from 10 to 9 exactly once" can be checked for every
 * failure point without a browser.
 */
export function buildWorkflowScript(
  failure: FailurePoint,
): readonly WorkflowFrame[] {
  const frames: WorkflowFrame[] = [];
  let board: Board = {
    orderSvc: { up: true, activity: "checkout" },
    orders: [],
    orderOutbox: [],
    orderTx: "none",
    queue: [],
    invSvc: { up: true, activity: "idle" },
    inbox: [],
    reservations: [],
    stock: 10,
    stockPending: null,
    invOutbox: [],
    invTx: "none",
    skipped: 0,
  };

  // Rows deleted or rolled back in one step are gone in the next, and a
  // finished transaction's tag clears.
  const settle = (d: Draft) => {
    const keep = (rows: readonly Rec[]) =>
      rows
        .filter((r) => r.state !== "deleted" && r.state !== "rolledback")
        .map((r) =>
          r.state === "skip" ? { ...r, state: "durable" as const } : r,
        );
    d.orders = keep(d.orders);
    d.orderOutbox = keep(d.orderOutbox);
    d.inbox = keep(d.inbox);
    d.reservations = keep(d.reservations);
    d.invOutbox = keep(d.invOutbox);
    if (d.orderTx !== "open") {
      d.orderTx = "none";
    }
    if (d.invTx !== "open") {
      d.invTx = "none";
    }
  };

  const step = (
    mutate: (d: Draft) => void,
    move: Move | null,
    narration: string,
    extra: Partial<
      Pick<WorkflowFrame, "gate" | "outcome" | "ms" | "focus">
    > = {},
  ) => {
    const d: Draft = { ...board };
    settle(d);
    mutate(d);
    board = d;
    frames.push({ board, move, narration, ms: 1700, ...extra });
  };

  const commitRows = (rows: readonly Rec[]) =>
    rows.map((r) =>
      r.state === "pending" ? { ...r, state: "durable" as const } : r,
    );
  const rollbackRows = (rows: readonly Rec[]) =>
    rows.map((r) =>
      r.state === "pending" ? { ...r, state: "rolledback" as const } : r,
    );

  frames.push({
    board,
    move: null,
    ms: 900,
    narration:
      failure === 0
        ? "A customer checks out one lamp, and inventory has 10 in stock. This run has no failure."
        : `A customer checks out one lamp, and inventory has 10 in stock. This run fails at point ${failure}; pick another above.`,
  });

  step(
    (d) => {
      d.orderTx = "open";
      d.orders = [{ key: "order-7", text: "order-7", state: "pending" }];
      d.orderOutbox = [
        {
          key: "msg-101",
          text: "msg-101",
          detail: "ReserveStock",
          state: "pending",
        },
      ];
    },
    {
      from: ORDER_SVC,
      to: ORDER_DB,
      label: "INSERT order + outbox",
      color: CYAN,
    },
    "Checkout writes order-7 and the ReserveStock command, msg-101, to the outbox in one transaction.",
  );
  step(
    (d) => {
      d.orderTx = "committed";
      d.orders = commitRows(d.orders);
      d.orderOutbox = commitRows(d.orderOutbox);
    },
    { from: ORDER_SVC, to: ORDER_DB, label: "COMMIT", color: CYAN },
    "Both rows commit together.",
  );

  const crashOrder = (narration: string) =>
    step(
      (d) => {
        d.orderSvc = { up: false, activity: "down" };
      },
      null,
      narration,
      { focus: [ORDER_SVC, ORDER_DB] },
    );
  const restartOrder = (narration: string) =>
    step(
      (d) => {
        d.orderSvc = { up: true, activity: "outbox worker" };
      },
      null,
      narration,
      { gate: "Restart order service", focus: [ORDER_SVC, ORDER_DB] },
    );

  if (failure === 1) {
    crashOrder(
      "Failure 1: the order service stops before the outbox dispatches msg-101. The order and the pending command are both durable.",
    );
    restartOrder(
      "The order service restarts. Its outbox worker finds msg-101 still waiting.",
    );
  }

  const dispatch = (again: boolean) =>
    step(
      (d) => {
        d.orderSvc = { up: true, activity: "outbox worker" };
        d.queue = [
          ...d.queue,
          {
            key: again ? "msg-101 copy" : "msg-101",
            text: "msg-101",
            state: "ready",
          },
        ];
      },
      {
        from: ORDER_DB,
        to: RABBIT,
        label: again ? `${COMMAND} again` : COMMAND,
        color: CORAL,
      },
      again
        ? "It publishes msg-101 again, with the same message ID. RabbitMQ now holds two copies."
        : "The outbox worker publishes msg-101, and RabbitMQ confirms it.",
    );

  dispatch(false);

  if (failure === 2) {
    crashOrder(
      "Failure 2: RabbitMQ accepted msg-101, but the order service stops before deleting the outbox row.",
    );
    restartOrder(
      "The order service restarts and finds msg-101 still in the outbox.",
    );
    dispatch(true);
  }

  step(
    (d) => {
      d.orderOutbox = d.orderOutbox.map((r) => ({ ...r, state: "deleted" }));
    },
    { from: ORDER_SVC, to: ORDER_DB, label: "DELETE outbox row", color: CYAN },
    "With the dispatch confirmed, the outbox row is deleted.",
  );

  const deliver = (narration: string, label = "deliver msg-101") =>
    step(
      (d) => {
        d.invSvc = { up: true, activity: "consuming" };
        d.queue = d.queue.map((m, i) =>
          i === 0 ? { ...m, state: "unacked" } : m,
        );
      },
      { from: RABBIT, to: INV_SVC, label, color: CORAL },
      narration,
    );

  const claim = (narration: string) =>
    step(
      (d) => {
        d.invTx = "open";
        d.invSvc = { up: true, activity: "inbox claim" };
        d.inbox = [
          ...d.inbox,
          { key: "msg-101", text: "msg-101", state: "pending" },
        ];
      },
      { from: INV_SVC, to: INV_DB, label: "claim msg-101", color: CYAN },
      narration,
    );

  const handle = () =>
    step(
      (d) => {
        d.invSvc = { up: true, activity: "handler" };
        d.reservations = [
          { key: "reservation-42", text: "reservation-42", state: "pending" },
        ];
        d.stockPending = d.stock - 1;
        d.invOutbox = [
          { key: "StockReserved", text: "StockReserved", state: "pending" },
        ];
      },
      {
        from: INV_SVC,
        to: INV_DB,
        label: "reserve · stock 10→9 · StockReserved",
        color: CYAN,
      },
      "The handler reserves the lamp, writes stock 9 and records StockReserved in the outbox, all in the same transaction.",
    );

  const skip = (narration: string) =>
    step(
      (d) => {
        d.invSvc = { up: true, activity: "handler skipped" };
        d.inbox = d.inbox.map((r) => ({ ...r, state: "skip" }));
        d.skipped += 1;
      },
      { from: INV_SVC, to: INV_DB, label: "claim msg-101", color: AMBER },
      narration,
    );

  const ack = (narration: string) =>
    step(
      (d) => {
        d.invSvc = { up: true, activity: "idle" };
        d.queue = d.queue.slice(1);
      },
      { from: INV_SVC, to: RABBIT, label: "ack msg-101", color: GREEN },
      narration,
    );

  const crashInventory = (narration: string, rollback: boolean) =>
    step(
      (d) => {
        d.invSvc = { up: false, activity: "down" };
        d.queue = d.queue.map((m, i) =>
          i === 0 ? { ...m, state: "requeued" } : m,
        );
        if (rollback) {
          d.invTx = "rolledback";
          d.inbox = rollbackRows(d.inbox);
          d.reservations = rollbackRows(d.reservations);
          d.invOutbox = rollbackRows(d.invOutbox);
          d.stockPending = null;
        }
      },
      null,
      narration,
      { focus: rollback ? [INV_SVC, INV_DB] : [RABBIT, INV_SVC] },
    );

  const restartInventory = () =>
    step(
      (d) => {
        d.invSvc = { up: true, activity: "idle" };
      },
      null,
      "The inventory service restarts and consumes from the queue again.",
      { gate: "Restart inventory service", focus: [INV_SVC] },
    );

  deliver("RabbitMQ delivers msg-101 to the inventory service.");
  claim(
    "Mocha opens a transaction, and the inbox claims msg-101 for ReserveStockHandler.",
  );
  handle();

  if (failure === 3) {
    crashInventory(
      "Failure 3: the inventory worker crashes before COMMIT. PostgreSQL rolls everything back, the inbox claim included, and RabbitMQ requeues msg-101.",
      true,
    );
    restartInventory();
    deliver(
      "RabbitMQ redelivers msg-101. No claim survived, so this attempt runs the handler.",
      "redeliver msg-101",
    );
    claim("The inbox claims msg-101 again, in a fresh transaction.");
    handle();
  }

  step(
    (d) => {
      d.invTx = "committed";
      d.inbox = commitRows(d.inbox);
      d.reservations = commitRows(d.reservations);
      d.invOutbox = commitRows(d.invOutbox);
      d.stock = d.stockPending ?? d.stock;
      d.stockPending = null;
    },
    { from: INV_SVC, to: INV_DB, label: "COMMIT", color: CYAN },
    "The claim, the reservation, stock 9 and StockReserved commit together.",
  );

  if (failure === 4) {
    crashInventory(
      "Failure 4: the inventory worker crashes after COMMIT, before RabbitMQ receives the acknowledgement. RabbitMQ requeues msg-101.",
      false,
    );
    restartInventory();
    deliver(
      "RabbitMQ redelivers msg-101 to the inventory service.",
      "redeliver msg-101",
    );
    skip(
      "The inbox already holds msg-101, so the claim fails and Mocha skips the handler. Stock stays at 9.",
    );
  }

  ack("The inventory service acknowledges msg-101, and RabbitMQ removes it.");

  if (failure === 2) {
    deliver(
      "RabbitMQ delivers the second copy of msg-101.",
      "deliver msg-101 copy",
    );
    skip(
      "The inbox already holds msg-101, so the claim fails and Mocha skips the handler. Stock stays at 9.",
    );
    ack("The copy is acknowledged as well.");
  }

  const outcomes: Record<FailurePoint, string> = {
    0: "Stock went from 10 to 9 exactly once.",
    1: "Stock went from 10 to 9 exactly once. Nothing was lost while the order service was down.",
    2: "Stock went from 10 to 9 exactly once. The inbox skipped the duplicate publish.",
    3: "Stock went from 10 to 9 exactly once. The rolled-back attempt left nothing behind.",
    4: "Stock went from 10 to 9 exactly once. The inbox skipped the redelivery.",
  };

  step(
    (d) => {
      d.invSvc = { up: true, activity: "outbox worker" };
      d.invOutbox = d.invOutbox.map((r) => ({ ...r, state: "deleted" }));
      d.queue = [
        ...d.queue,
        { key: "StockReserved", text: "StockReserved", state: "ready" },
      ];
    },
    { from: INV_DB, to: RABBIT, label: "StockReserved", color: CORAL },
    "Inventory's outbox publishes StockReserved for the order service.",
    { outcome: { text: outcomes[failure], tone: "good" } },
  );

  return frames;
}
