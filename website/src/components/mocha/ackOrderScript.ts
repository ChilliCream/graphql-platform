import { CORAL, CYAN, GREEN } from "@/src/components/mocha/palette";
import type { SeqRow } from "@/src/components/mocha/SequenceBoard";
import type { Tone } from "@/src/components/mocha/controlStyles";

export type Strategy = "ack-first" | "commit-first";

const RABBIT = 0;
const INVENTORY = 1;
const POSTGRES = 2;

interface World {
  readonly stock: number;
  readonly reservations: number;
  /** Uncommitted writes, shown next to the durable values. */
  readonly pending: string | null;
  readonly queue: string;
  readonly queueTone: Tone;
  readonly workerUp: boolean;
}

export interface AckFrame extends World {
  readonly rows: readonly SeqRow[];
  readonly ms: number;
  readonly gate?: string;
  readonly narration: string;
  readonly outcome?: { readonly text: string; readonly tone: Tone };
}

const DELIVERY = "ReserveStock msg-101";

/**
 * Every step of one run, from the message waiting in the queue to the
 * outcome. Pure, so the stock arithmetic can be checked without a browser.
 */
export function buildAckScript(
  strategy: Strategy,
  crash: boolean,
): readonly AckFrame[] {
  const frames: AckFrame[] = [];
  let rows: SeqRow[] = [];
  let world: World = {
    stock: 10,
    reservations: 0,
    pending: null,
    queue: "msg-101 ready",
    queueTone: "neutral",
    workerUp: true,
  };

  const step = (
    row: SeqRow | null,
    narration: string,
    patch: Partial<World>,
    extra: Partial<Pick<AckFrame, "gate" | "outcome" | "ms">> = {},
  ) => {
    if (row) {
      rows = [...rows, row];
    }
    world = { ...world, ...patch };
    frames.push({ ...world, rows, narration, ms: 1500, ...extra });
  };

  const deliver = (again: boolean) =>
    step(
      {
        kind: "msg",
        from: RABBIT,
        to: INVENTORY,
        label: again ? `redeliver ${DELIVERY}` : `deliver ${DELIVERY}`,
        color: CORAL,
      },
      again
        ? "RabbitMQ delivers msg-101 again. The handler has no record that it already reserved the lamp."
        : "RabbitMQ delivers ReserveStock (msg-101) for one lamp to the inventory service.",
      { queue: "msg-101 unacked", queueTone: "info" },
    );

  const write = () => {
    const next = world.stock - 1;
    step(
      {
        kind: "msg",
        from: INVENTORY,
        to: POSTGRES,
        label: `reserve lamp · stock ${world.stock}→${next}`,
        color: CYAN,
      },
      "The handler creates a reservation and decrements the stock inside a transaction. Nothing is durable yet.",
      { pending: `${next} uncommitted` },
    );
  };

  const commit = (narration: string) =>
    step(
      {
        kind: "msg",
        from: INVENTORY,
        to: POSTGRES,
        label: "COMMIT",
        color: CYAN,
      },
      narration,
      {
        stock: world.stock - 1,
        reservations: world.reservations + 1,
        pending: null,
      },
    );

  const ack = (
    narration: string,
    extra: Partial<Pick<AckFrame, "outcome">> = {},
  ) =>
    step(
      {
        kind: "msg",
        from: INVENTORY,
        to: RABBIT,
        label: "ack",
        color: GREEN,
        dashed: true,
      },
      narration,
      { queue: "empty, acked", queueTone: "good" },
      extra,
    );

  frames.push({
    ...world,
    rows,
    ms: 900,
    narration:
      "A customer ordered one lamp. RabbitMQ holds the ReserveStock command, and 10 lamps are in stock.",
  });

  deliver(false);

  if (strategy === "ack-first") {
    ack("The service acknowledges first. RabbitMQ removes msg-101 for good.");
    write();
    if (crash) {
      // The reservation row is the one rolled back.
      const writeRow = rows.length - 1;
      rows = rows.map((r, i) =>
        i === writeRow && r.kind === "msg" ? { ...r, struck: true } : r,
      );
      step(
        { kind: "crash", at: INVENTORY, label: "worker crashes before COMMIT" },
        "The worker crashes before COMMIT. PostgreSQL rolls the transaction back.",
        {
          pending: null,
          workerUp: false,
          queue: "empty, no redelivery",
          queueTone: "bad",
        },
      );
      step(
        { kind: "restart", at: INVENTORY, label: "worker restarts" },
        "The worker comes back, but the queue is empty: RabbitMQ considers msg-101 delivered.",
        { workerUp: true },
        {
          gate: "Restart worker",
          outcome: {
            text: "Reservation lost. Stock is still 10 and no reservation exists, although the order waits for one.",
            tone: "bad",
          },
        },
      );
    } else {
      commit("The transaction commits: one reservation, 9 lamps left.");
      const last = frames[frames.length - 1];
      frames[frames.length - 1] = {
        ...last,
        outcome: {
          text: "Without a crash, either order reserves the lamp once.",
          tone: "good",
        },
      };
    }
    return frames;
  }

  write();
  commit("The transaction commits: the reservation and stock 9 are durable.");
  if (crash) {
    step(
      { kind: "crash", at: INVENTORY, label: "worker crashes before ack" },
      "The worker crashes before acknowledging. The channel closes and RabbitMQ requeues msg-101.",
      {
        workerUp: false,
        queue: "msg-101 requeued",
        queueTone: "warn",
      },
    );
    step(
      { kind: "restart", at: INVENTORY, label: "worker restarts" },
      "The worker comes back and consumes from the queue again.",
      { workerUp: true },
      { gate: "Restart worker" },
    );
    deliver(true);
    write();
    commit("The second transaction commits as well.");
    ack("This time the acknowledgement reaches RabbitMQ.", {
      outcome: {
        text: "Stock decremented twice: two reservations and 8 lamps left for a customer who ordered one.",
        tone: "bad",
      },
    });
  } else {
    ack("The service acknowledges, and RabbitMQ removes msg-101.", {
      outcome: {
        text: "Without a crash, either order reserves the lamp once.",
        tone: "good",
      },
    });
  }
  return frames;
}
