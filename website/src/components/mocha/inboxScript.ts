import { AMBER, CORAL, CYAN, GREEN } from "@/src/components/mocha/palette";
import type { SeqRow } from "@/src/components/mocha/SequenceBoard";
import type { Tone } from "@/src/components/mocha/controlStyles";

/** Where inventory fails: after COMMIT, before the ack, or before COMMIT. */
export type InboxFailure = "after-commit" | "before-commit";

const RABBIT = 0;
const INVENTORY = 1;
const POSTGRES = 2;

interface World {
  readonly inbox: "empty" | "uncommitted" | "committed";
  readonly stock: number;
  /** Stock written in the open transaction, or null when none is open. */
  readonly pendingStock: number | null;
  readonly reservations: number;
  readonly queue: string;
  readonly queueTone: Tone;
}

export interface InboxFrame extends World {
  readonly rows: readonly SeqRow[];
  readonly ms: number;
  readonly gate?: string;
  readonly narration: string;
  readonly outcome?: { readonly text: string; readonly tone: Tone };
}

/**
 * Every step of one ReserveStock delivery that inventory handles with the
 * transactional inbox, from the first delivery to the outcome. Pure, so the
 * stock arithmetic can be checked without a browser.
 */
export function buildInboxScript(failure: InboxFailure): readonly InboxFrame[] {
  const frames: InboxFrame[] = [];
  let rows: SeqRow[] = [];
  let world: World = {
    inbox: "empty",
    stock: 10,
    pendingStock: null,
    reservations: 0,
    queue: "msg-101 ready",
    queueTone: "neutral",
  };

  const step = (
    row: SeqRow | null,
    narration: string,
    patch: Partial<World>,
    extra: Partial<Pick<InboxFrame, "gate" | "outcome">> = {},
  ) => {
    if (row) {
      rows = [...rows, row];
    }
    world = { ...world, ...patch };
    frames.push({ ...world, rows, narration, ms: 1500, ...extra });
  };

  const deliver = (
    again: boolean,
    narration: string,
    extra: Partial<Pick<InboxFrame, "gate">> = {},
  ) =>
    step(
      {
        kind: "msg",
        from: RABBIT,
        to: INVENTORY,
        label: again ? "redeliver msg-101" : "deliver ReserveStock msg-101",
        color: CORAL,
      },
      narration,
      { queue: "msg-101 unacked", queueTone: "info" },
      extra,
    );

  const record = (narration: string) =>
    step(
      {
        kind: "msg",
        from: INVENTORY,
        to: POSTGRES,
        label: "BEGIN · inbox record msg-101",
        color: CYAN,
      },
      narration,
      { inbox: "uncommitted" },
    );

  const reserve = () =>
    step(
      {
        kind: "msg",
        from: INVENTORY,
        to: POSTGRES,
        label: "reservation-42 · stock 10→9",
        color: CYAN,
      },
      "The handler creates reservation-42 and writes stock 9 in the same transaction.",
      { pendingStock: 9 },
    );

  const commit = () =>
    step(
      {
        kind: "msg",
        from: INVENTORY,
        to: POSTGRES,
        label: "COMMIT",
        color: CYAN,
      },
      "The inbox record, the reservation and the stock update commit together.",
      {
        inbox: "committed",
        stock: 9,
        pendingStock: null,
        reservations: 1,
      },
    );

  const ack = (narration: string, text: string) =>
    step(
      {
        kind: "msg",
        from: INVENTORY,
        to: RABBIT,
        label: "ack msg-101",
        color: GREEN,
        dashed: true,
      },
      narration,
      { queue: "empty, acked", queueTone: "good" },
      { outcome: { text, tone: "good" } },
    );

  frames.push({
    ...world,
    rows,
    ms: 900,
    narration:
      "RabbitMQ holds ReserveStock (msg-101) for one lamp. Inventory has 10 lamps in stock and an empty inbox.",
  });

  deliver(false, "RabbitMQ delivers msg-101 to the inventory service.");
  record(
    "Mocha begins a transaction. Before the handler runs, the inbox inserts a record keyed by msg-101 and the consumer type.",
  );
  reserve();

  if (failure === "after-commit") {
    commit();
    step(
      {
        kind: "msg",
        from: INVENTORY,
        to: RABBIT,
        label: "ack msg-101",
        color: GREEN,
        dashed: true,
        lost: true,
      },
      "Before inventory can acknowledge msg-101, the connection to RabbitMQ drops.",
      {},
    );
    step(
      { kind: "note", at: RABBIT, label: "requeue msg-101", color: AMBER },
      "RabbitMQ doesn't know that inventory already processed msg-101, so it requeues it for redelivery.",
      { queue: "msg-101 requeued", queueTone: "warn" },
    );
    deliver(
      true,
      "Inventory reconnects, and RabbitMQ delivers msg-101 again.",
      {
        gate: "Redeliver msg-101",
      },
    );
    step(
      {
        kind: "msg",
        from: INVENTORY,
        to: POSTGRES,
        label: "msg-101 already in inbox",
        color: AMBER,
      },
      "In a new transaction, the inbox tries to insert the record again. A record for msg-101 and this consumer type already exists.",
      {},
    );
    step(
      { kind: "note", at: INVENTORY, label: "handler skipped", color: AMBER },
      "Mocha skips the handler. Nothing reserves a second lamp, and stock stays at 9.",
      {},
    );
    ack(
      "This time the acknowledgement reaches RabbitMQ, and it removes msg-101.",
      "RabbitMQ delivered msg-101 twice, but its database changes were applied once: one reservation and 9 lamps.",
    );
    return frames;
  }

  // The inbox record and the reservation are the rows rolled back.
  rows = rows.map((r, i) =>
    i >= rows.length - 2 && r.kind === "msg" ? { ...r, struck: true } : r,
  );
  step(
    { kind: "crash", at: INVENTORY, label: "crashes before COMMIT" },
    "Inventory crashes before COMMIT. PostgreSQL rolls back the transaction, inbox record included, and RabbitMQ requeues msg-101.",
    {
      inbox: "empty",
      pendingStock: null,
      queue: "msg-101 requeued",
      queueTone: "warn",
    },
  );
  step(
    { kind: "restart", at: INVENTORY, label: "service restarts" },
    "The inventory service restarts and consumes from the queue again.",
    {},
    { gate: "Restart inventory service" },
  );
  deliver(
    true,
    "RabbitMQ delivers msg-101 again. No inbox record survived the rollback.",
  );
  record(
    "In a new transaction, the inbox inserts the record for msg-101. Nothing is in the way, so the handler runs.",
  );
  reserve();
  commit();
  ack(
    "Inventory acknowledges msg-101, and RabbitMQ removes it.",
    "The inbox record rolled back with the reservation, so the redelivery could try again: one reservation and 9 lamps.",
  );
  return frames;
}
