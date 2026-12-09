import { CORAL, CYAN, GREEN } from "@/src/components/mocha/palette";
import type { SeqRow } from "@/src/components/mocha/SequenceBoard";
import type { Tone } from "@/src/components/mocha/controlStyles";

/** Which of the two writes checkout makes first. */
export type WriteOrder = "save-first" | "send-first";

const POSTGRES = 0;
const ORDER = 1;
const RABBIT = 2;

interface World {
  readonly order: string;
  readonly orderTone: Tone;
  readonly command: string;
  readonly commandTone: Tone;
  readonly serviceUp: boolean;
}

export interface DualWriteFrame extends World {
  readonly rows: readonly SeqRow[];
  readonly ms: number;
  readonly gate?: string;
  readonly narration: string;
  readonly outcome?: { readonly text: string; readonly tone: Tone };
}

const COMMAND = "ReserveStock msg-101";

const NO_CRASH = {
  text: "Without a crash, either order saves order-7 and sends ReserveStock.",
  tone: "good",
} as const;

/**
 * Every step of one checkout that saves the order and sends the command as
 * two operations, from the first write to the outcome. Pure, so what survives
 * a crash can be checked without a browser.
 */
export function buildDualWriteScript(
  order: WriteOrder,
  crash: boolean,
): readonly DualWriteFrame[] {
  const frames: DualWriteFrame[] = [];
  let rows: SeqRow[] = [];
  let world: World = {
    order: "not saved",
    orderTone: "neutral",
    command: "not sent",
    commandTone: "neutral",
    serviceUp: true,
  };

  const step = (
    row: SeqRow | null,
    narration: string,
    patch: Partial<World>,
    extra: Partial<Pick<DualWriteFrame, "gate" | "outcome" | "ms">> = {},
  ) => {
    if (row) {
      rows = [...rows, row];
    }
    world = { ...world, ...patch };
    frames.push({ ...world, rows, narration, ms: 1500, ...extra });
  };

  const save = (extra: Partial<Pick<DualWriteFrame, "outcome">> = {}) =>
    step(
      {
        kind: "msg",
        from: ORDER,
        to: POSTGRES,
        label: "INSERT order-7 · COMMIT",
        color: CYAN,
      },
      "SaveChangesAsync writes order-7. Without an enclosing transaction, it commits right away.",
      { order: "saved", orderTone: "good" },
      extra,
    );

  const send = (extra: Partial<Pick<DualWriteFrame, "outcome">> = {}) => {
    step(
      {
        kind: "msg",
        from: ORDER,
        to: RABBIT,
        label: `send ${COMMAND}`,
        color: CORAL,
      },
      "SendAsync hands ReserveStock (msg-101) to RabbitMQ.",
      { command: "in RabbitMQ", commandTone: "good" },
    );
    step(
      {
        kind: "msg",
        from: RABBIT,
        to: ORDER,
        label: "confirm",
        color: GREEN,
        dashed: true,
      },
      "RabbitMQ confirms the command. Inventory will consume it from the queue.",
      {},
      extra,
    );
  };

  const restart = (narration: string, text: string) =>
    step(
      { kind: "restart", at: ORDER, label: "service restarts" },
      narration,
      { serviceUp: true },
      { gate: "Restart order service", outcome: { text, tone: "bad" } },
    );

  frames.push({
    ...world,
    rows,
    ms: 900,
    narration:
      "A customer checks out one lamp. The order service saves order-7 and sends ReserveStock as two separate operations.",
  });

  if (order === "save-first") {
    if (!crash) {
      save();
      send({ outcome: NO_CRASH });
      return frames;
    }
    save();
    step(
      { kind: "crash", at: ORDER, label: "service crashes before SendAsync" },
      "The order service crashes before it calls SendAsync. The command only existed in memory.",
      { serviceUp: false, command: "lost", commandTone: "bad" },
    );
    restart(
      "The order service comes back. Nothing in PostgreSQL records that ReserveStock still has to be sent.",
      "The order is saved, but ReserveStock was never sent. Stock stays at 10, and nothing will reserve the lamp.",
    );
    return frames;
  }

  if (!crash) {
    send();
    save({ outcome: NO_CRASH });
    return frames;
  }
  send();
  step(
    {
      kind: "crash",
      at: ORDER,
      label: "service crashes before SaveChangesAsync",
    },
    "The order service crashes before SaveChangesAsync, so order-7 never reaches PostgreSQL.",
    {
      serviceUp: false,
      orderTone: "bad",
      commandTone: "warn",
    },
  );
  restart(
    "The order service comes back without order-7. RabbitMQ still holds the command.",
    "RabbitMQ holds ReserveStock for order-7, but order-7 was never saved. Inventory will reserve a lamp for an order that doesn't exist.",
  );
  return frames;
}
