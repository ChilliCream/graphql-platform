import { LABEL } from "@/src/components/mocha/labels";
import { AMBER, CORAL, CYAN, GREEN } from "@/src/components/mocha/palette";
import type { SeqRow } from "@/src/components/mocha/SequenceBoard";
import type { Tone } from "@/src/components/mocha/controlStyles";

export type Failure = "request-lost" | "response-lost";
export type Recovery = "retry" | "reconcile" | "release";

const SAGA = 0;
const BILLING = 1;
const DB = 2;
const PROVIDER = 3;

interface World {
  readonly saga: string;
  readonly inventory: string;
  /** Charges that exist at the provider, whatever billing believes. */
  readonly charges: number;
  readonly billing: string;
  readonly billingTone: Tone;
}

export interface PaymentFrame extends World {
  readonly rows: readonly SeqRow[];
  readonly ms: number;
  readonly narration: string;
  readonly outcome?: { readonly text: string; readonly tone: Tone };
}

const CHARGE = "POST /charges · key pay-42";

/**
 * Every step of one run: the payment request, the timeout and, once the
 * reader picks one, the recovery. Pure, so the charge count of each path can
 * be checked without a browser.
 */
export function buildPaymentScript(
  failure: Failure,
  keyExpired: boolean,
  recovery: Recovery | null,
): readonly PaymentFrame[] {
  const frames: PaymentFrame[] = [];
  let rows: SeqRow[] = [];
  let world: World = {
    saga: "AwaitingPayment",
    inventory: "reserved",
    charges: 0,
    billing: "nothing yet",
    billingTone: "neutral",
  };

  const step = (
    row: SeqRow | null,
    narration: string,
    patch: Partial<World> = {},
    outcome?: PaymentFrame["outcome"],
  ) => {
    if (row) {
      rows = [...rows, row];
    }
    world = { ...world, ...patch };
    frames.push({ ...world, rows, narration, ms: 1600, outcome });
  };

  const msg = (
    from: number,
    to: number,
    label: string,
    color: string,
    more: { dashed?: boolean; lost?: boolean } = {},
  ): SeqRow => ({ kind: "msg", from, to, label, color, ...more });

  const note = (at: number, label: string, color: string): SeqRow => ({
    kind: "note",
    at,
    label,
    color,
  });

  step(
    null,
    "The lamp is reserved and the order saga waits for payment. No charge exists yet.",
  );
  step(
    msg(SAGA, BILLING, "ChargePayment order-7", CORAL),
    "The saga sends ChargePayment to the billing service.",
    { billing: "charging", billingTone: "info" },
  );
  step(
    msg(BILLING, DB, "INSERT pay-42 · COMMIT", CYAN),
    "Before calling the provider, billing commits an operation ID, pay-42. It doubles as the idempotency key.",
  );

  if (failure === "request-lost") {
    step(
      msg(BILLING, PROVIDER, CHARGE, CORAL, { lost: true }),
      "The request is lost on the way. The provider never sees it.",
    );
  } else {
    step(
      msg(BILLING, PROVIDER, CHARGE, CORAL),
      "The request reaches the provider.",
    );
    step(
      note(PROVIDER, "creates charge ch_1", AMBER),
      "The provider charges the customer: ch_1.",
      { charges: 1 },
    );
    step(
      msg(PROVIDER, BILLING, "200 OK ch_1", GREEN, {
        dashed: true,
        lost: true,
      }),
      "The response is lost on the way back.",
    );
  }

  step(
    note(BILLING, "timeout · outcome unknown", AMBER),
    "Billing times out. From where billing stands, a lost request and a lost response look exactly the same.",
    { billing: "timed out, unknown", billingTone: "warn" },
  );

  if (keyExpired) {
    step(
      failure === "response-lost"
        ? note(PROVIDER, "key pay-42 expired", LABEL)
        : note(PROVIDER, "days pass", LABEL),
      failure === "response-lost"
        ? "Days pass before billing recovers. The provider no longer remembers pay-42."
        : "Days pass before billing recovers. Had the provider seen pay-42, it would no longer remember it.",
    );
  }

  if (recovery === null) {
    const last = frames[frames.length - 1];
    frames[frames.length - 1] = {
      ...last,
      narration: `${last.narration} How should billing recover?`,
    };
    return frames;
  }

  const succeed = (outcome: PaymentFrame["outcome"]) => {
    step(
      msg(BILLING, DB, "UPDATE pay-42 succeeded", CYAN),
      "Billing records the charge against pay-42.",
      {
        billing: `succeeded, ${world.charges > 1 ? "ch_2" : "ch_1"}`,
        billingTone: "good",
      },
    );
    step(
      msg(BILLING, SAGA, "PaymentSucceeded", GREEN, { dashed: true }),
      "Billing reports success, and the saga moves the order to Paid.",
      { saga: "Paid" },
      outcome,
    );
  };

  const chargeNow = (narration: string) => {
    step(msg(BILLING, PROVIDER, CHARGE, CORAL), narration);
    step(
      note(PROVIDER, "creates charge ch_1", AMBER),
      "The provider has no charge for pay-42 yet, so it creates ch_1.",
      { charges: 1 },
    );
    step(
      msg(PROVIDER, BILLING, "200 OK ch_1", GREEN, { dashed: true }),
      "This time the response arrives.",
    );
  };

  if (recovery === "retry") {
    if (failure === "request-lost") {
      chargeNow(
        "Billing retries with the same idempotency key and the same parameters.",
      );
      succeed(
        keyExpired
          ? {
              text: "One charge, but only because the first request never arrived. Billing could not have known that.",
              tone: "warn",
            }
          : { text: "One charge, and the order is paid.", tone: "good" },
      );
      return frames;
    }
    step(
      msg(BILLING, PROVIDER, CHARGE, CORAL),
      "Billing retries with the same idempotency key and the same parameters.",
    );
    if (keyExpired) {
      step(
        note(PROVIDER, "unknown key · creates ch_2", CORAL),
        "The provider no longer knows pay-42, so it treats the retry as a new payment.",
        { charges: 2 },
      );
      step(
        msg(PROVIDER, BILLING, "200 OK ch_2", GREEN, { dashed: true }),
        "The response arrives, for a second charge.",
      );
      succeed({
        text: "The customer is charged twice. With the key gone, billing had to reconcile before charging again.",
        tone: "bad",
      });
      return frames;
    }
    step(
      note(PROVIDER, "key pay-42 seen · returns ch_1", GREEN),
      "The provider recognizes pay-42 and returns the original charge instead of creating another.",
    );
    step(
      msg(PROVIDER, BILLING, "200 OK ch_1", GREEN, { dashed: true }),
      "The response for ch_1 arrives.",
    );
    succeed({
      text: "One charge: the provider replayed ch_1 instead of charging again.",
      tone: "good",
    });
    return frames;
  }

  if (recovery === "reconcile") {
    step(
      msg(BILLING, PROVIDER, "GET charges for pay-42", CYAN),
      "Billing asks the provider for any charge tagged with pay-42 before it charges again.",
    );
    if (failure === "request-lost") {
      step(
        msg(PROVIDER, BILLING, "none found", GREEN, { dashed: true }),
        "No charge exists, so another attempt cannot double-charge.",
        { billing: "no charge found", billingTone: "info" },
      );
      chargeNow("Billing charges again with pay-42.");
    } else {
      step(
        msg(PROVIDER, BILLING, "found ch_1 · succeeded", GREEN, {
          dashed: true,
        }),
        "The charge exists. Billing adopts ch_1 instead of charging again.",
      );
    }
    succeed({
      text: "One charge, and the order is paid. Reconciling works even after the key expires.",
      tone: "good",
    });
    return frames;
  }

  step(
    msg(BILLING, DB, "UPDATE pay-42 failed", CYAN),
    "Billing records a failure it never confirmed.",
    { billing: "failed (assumed)", billingTone: "bad" },
  );
  step(
    msg(BILLING, SAGA, "PaymentFailed", CORAL, { dashed: true }),
    "Billing reports PaymentFailed to the saga.",
  );
  step(
    note(SAGA, "Cancelled · ReleaseStock", CORAL),
    "The saga cancels the order and sends ReleaseStock to inventory.",
    { saga: "Cancelled", inventory: "released" },
    failure === "request-lost"
      ? {
          text: "No charge and the stock is released, which happens to be right. Billing guessed.",
          tone: "warn",
        }
      : {
          text: "The customer paid for an order that is now cancelled, and its stock was released.",
          tone: "bad",
        },
  );
  return frames;
}
