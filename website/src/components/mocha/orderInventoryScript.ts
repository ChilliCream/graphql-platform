import { AMBER, CORAL, CYAN, GREEN } from "@/src/components/mocha/palette";
import type { Tone } from "@/src/components/mocha/controlStyles";

/** Where the workflow is interrupted; 0 runs without a failure. */
export type FailurePoint = 0 | 1 | 2 | 3 | 4;

/** The protections a run uses and the steps it includes. */
export interface WorkflowOptions {
  /**
   * The order service stores ReserveStock in its outbox. Without it, checkout
   * sends the command after the commit, and failure point 2 does not exist.
   */
  readonly outbox: boolean;
  /** The inventory service claims each message in its inbox before handling it. */
  readonly inbox: boolean;
  /** The handler records StockReserved in inventory's outbox, published last. */
  readonly stockReserved: boolean;
}

export type RecState =
  "pending" | "durable" | "rolled-back" | "deleted" | "skip";
export type TxState = "none" | "open" | "committed" | "rolled-back";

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
type Outcome = NonNullable<WorkflowFrame["outcome"]>;

const COMMAND = "ReserveStock msg-101";

/** Joins phrases as "a, b and c". */
function joinPhrases(parts: readonly string[]): string {
  return parts.length < 2
    ? parts.join("")
    : `${parts.slice(0, -1).join(", ")} and ${parts[parts.length - 1]}`;
}

/**
 * Every step of the order-to-inventory workflow with one failure point.
 * Pure, so the final stock can be checked for every failure point and option
 * without a browser.
 */
export function buildWorkflowScript(
  failure: FailurePoint,
  options: WorkflowOptions,
): readonly WorkflowFrame[] {
  const { outbox, inbox, stockReserved } = options;
  if (failure === 2 && !outbox) {
    throw new Error("Failure point 2 needs the outbox.");
  }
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
        .filter((r) => r.state !== "deleted" && r.state !== "rolled-back")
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
      r.state === "pending" ? { ...r, state: "rolled-back" as const } : r,
    );

  const setup =
    !outbox && !inbox
      ? " The order service has no outbox, and inventory has no inbox."
      : !outbox
        ? " The order service has no outbox."
        : !inbox
          ? " Inventory has no inbox."
          : "";
  frames.push({
    board,
    move: null,
    ms: 900,
    narration:
      failure === 0
        ? `A customer checks out one lamp, and inventory has 10 in stock.${setup} This run has no failure.`
        : `A customer checks out one lamp, and inventory has 10 in stock.${setup} This run fails at point ${failure}; pick another above.`,
  });

  step(
    (d) => {
      d.orderTx = "open";
      d.orders = [{ key: "order-7", text: "order-7", state: "pending" }];
      if (outbox) {
        d.orderOutbox = [
          {
            key: "msg-101",
            text: "msg-101",
            detail: "ReserveStock",
            state: "pending",
          },
        ];
      }
    },
    {
      from: ORDER_SVC,
      to: ORDER_DB,
      label: outbox ? "INSERT order + outbox" : "INSERT order",
      color: CYAN,
    },
    outbox
      ? "Checkout writes order-7 and the ReserveStock command, msg-101, to the outbox in one transaction."
      : "SaveChangesAsync writes order-7. Without an outbox, the command is not stored anywhere.",
  );
  step(
    (d) => {
      d.orderTx = "committed";
      d.orders = commitRows(d.orders);
      d.orderOutbox = commitRows(d.orderOutbox);
    },
    { from: ORDER_SVC, to: ORDER_DB, label: "COMMIT", color: CYAN },
    outbox
      ? "Both rows commit together."
      : "With no enclosing transaction, the order commits right away. ReserveStock has not been sent yet.",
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
  const restartOrder = (narration: string, outcome?: Outcome) =>
    step(
      (d) => {
        d.orderSvc = { up: true, activity: outbox ? "outbox worker" : "idle" };
      },
      null,
      narration,
      {
        gate: "Restart order service",
        focus: [ORDER_SVC, ORDER_DB],
        ...(outcome ? { outcome } : {}),
      },
    );

  if (failure === 1 && !outbox) {
    crashOrder(
      "Failure 1: the order service stops after the commit, before it sends ReserveStock. Only the order is durable.",
    );
    restartOrder(
      "The order service restarts. Nothing records that ReserveStock still has to be sent.",
      {
        text: "The order is saved, but ReserveStock was never sent. Stock stays at 10, and nothing will reserve the lamp.",
        tone: "bad",
      },
    );
    return frames;
  }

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
        d.orderSvc = {
          up: true,
          activity: outbox ? "outbox worker" : "checkout",
        };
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
        from: outbox ? ORDER_DB : ORDER_SVC,
        to: RABBIT,
        label: again ? `${COMMAND} again` : COMMAND,
        color: CORAL,
      },
      again
        ? "It publishes msg-101 again, with the same message ID. RabbitMQ now holds two copies."
        : outbox
          ? "The outbox worker publishes msg-101, and RabbitMQ confirms it."
          : "Checkout sends msg-101 to RabbitMQ, and RabbitMQ confirms it.",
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

  if (outbox) {
    step(
      (d) => {
        d.orderOutbox = d.orderOutbox.map((r) => ({
          ...r,
          state: "deleted",
        }));
      },
      {
        from: ORDER_SVC,
        to: ORDER_DB,
        label: "DELETE outbox row",
        color: CYAN,
      },
      "With the dispatch confirmed, the outbox row is deleted.",
    );
  }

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

  // Without the inbox, a repeated delivery reserves the lamp a second time.
  const handle = () => {
    const again = board.reservations.some((r) => r.state === "durable");
    const next = board.stock - 1;
    step(
      (d) => {
        if (!inbox) {
          d.invTx = "open";
        }
        d.invSvc = { up: true, activity: "handler" };
        d.reservations = [
          ...d.reservations,
          again
            ? {
                key: "reservation-42 again",
                text: "reservation-42",
                detail: "duplicate",
                state: "pending",
              }
            : {
                key: "reservation-42",
                text: "reservation-42",
                state: "pending",
              },
        ];
        d.stockPending = next;
        if (stockReserved) {
          d.invOutbox = [
            { key: "StockReserved", text: "StockReserved", state: "pending" },
          ];
        }
      },
      {
        from: INV_SVC,
        to: INV_DB,
        label: `reserve · stock ${board.stock}→${next}${stockReserved ? " · StockReserved" : ""}`,
        color: CYAN,
      },
      again
        ? `Without an inbox, nothing tells the handler that msg-101 was already processed. It reserves the lamp again and writes stock ${next}.`
        : !inbox
          ? `Mocha opens a transaction, and the handler reserves the lamp and writes stock ${next}.`
          : stockReserved
            ? `The handler reserves the lamp, writes stock ${next} and records StockReserved in the outbox, all in the same transaction.`
            : `The handler reserves the lamp and writes stock ${next} in the same transaction.`,
    );
  };

  const commit = () => {
    const again = board.reservations.some((r) => r.state === "durable");
    const written = joinPhrases([
      ...(inbox ? ["the claim"] : []),
      again ? "the second reservation" : "the reservation",
      `stock ${board.stockPending}`,
      ...(stockReserved ? ["StockReserved"] : []),
    ]);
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
      `${written[0].toUpperCase()}${written.slice(1)} commit together.`,
    );
  };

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
          d.invTx = "rolled-back";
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

  // A delivery of a message inventory has already committed.
  const repeat = () => {
    if (inbox) {
      skip(
        "The inbox already holds msg-101, so the claim fails and Mocha skips the handler. Stock stays at 9.",
      );
    } else {
      handle();
      commit();
    }
  };

  deliver("RabbitMQ delivers msg-101 to the inventory service.");
  if (inbox) {
    claim(
      "Mocha opens a transaction, and the inbox claims msg-101 for ReserveStockHandler.",
    );
  }
  handle();

  if (failure === 3) {
    crashInventory(
      inbox
        ? "Failure 3: the inventory worker crashes before COMMIT. PostgreSQL rolls everything back, the inbox claim included, and RabbitMQ requeues msg-101."
        : "Failure 3: the inventory worker crashes before COMMIT. PostgreSQL rolls everything back, and RabbitMQ requeues msg-101.",
      true,
    );
    restartInventory();
    deliver(
      inbox
        ? "RabbitMQ redelivers msg-101. No claim survived, so this attempt runs the handler."
        : "RabbitMQ redelivers msg-101. Nothing was committed, so this attempt reserves the lamp.",
      "redeliver msg-101",
    );
    if (inbox) {
      claim("The inbox claims msg-101 again, in a fresh transaction.");
    }
    handle();
  }

  commit();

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
    repeat();
  }

  ack("The inventory service acknowledges msg-101, and RabbitMQ removes it.");

  if (failure === 2) {
    deliver(
      "RabbitMQ delivers the second copy of msg-101.",
      "deliver msg-101 copy",
    );
    repeat();
    ack("The copy is acknowledged as well.");
  }

  const outcomes: Record<FailurePoint, string> = {
    0: "Stock went from 10 to 9 exactly once.",
    1: "Stock went from 10 to 9 exactly once. Nothing was lost while the order service was down.",
    2: "Stock went from 10 to 9 exactly once. The inbox skipped the duplicate publish.",
    3: "Stock went from 10 to 9 exactly once. The rolled-back attempt left nothing behind.",
    4: "Stock went from 10 to 9 exactly once. The inbox skipped the redelivery.",
  };

  const outcome: Outcome =
    !inbox && failure === 2
      ? {
          text: "Stock went from 10 to 8. Without an inbox, the second copy of msg-101 reserved the lamp again.",
          tone: "bad",
        }
      : !inbox && failure === 4
        ? {
            text: "Stock went from 10 to 8. Without an inbox, the redelivery reserved the lamp again.",
            tone: "bad",
          }
        : { text: outcomes[failure], tone: "good" };

  if (!stockReserved) {
    const last = frames[frames.length - 1];
    frames[frames.length - 1] = { ...last, outcome };
    return frames;
  }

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
    { outcome },
  );

  return frames;
}
