"use client";

import { useMemo, useRef, useState } from "react";

import {
  buildPaymentScript,
  type Failure,
  type Recovery,
} from "@/src/components/mocha/paymentScript";
import { SequenceBoard } from "@/src/components/mocha/SequenceBoard";
import { useStepPlayer } from "@/src/components/mocha/useStepPlayer";
import { ChoiceButton } from "@/src/components/mocha/ChoiceButton";
import { ChoiceGroup } from "@/src/components/mocha/ChoiceGroup";
import { InteractiveCard } from "@/src/components/mocha/InteractiveCard";
import { ToggleChip } from "@/src/components/mocha/ToggleChip";
import { TransportBar } from "@/src/components/mocha/TransportBar";
import { type Status, StatusRow } from "@/src/components/mocha/StatusRow";

const PARTICIPANTS = [
  "Order saga",
  "Billing service",
  "Billing PostgreSQL",
  "Payment provider",
];

/**
 * A payment request that times out: the order saga, billing, billing's
 * database and the payment provider. The reader picks the failure, whether
 * the provider still has the idempotency key, and how billing recovers.
 */
export function PaymentTimeoutVisual() {
  const rootRef = useRef<HTMLDivElement>(null);
  const [failure, setFailure] = useState<Failure>("response-lost");
  const [keyExpired, setKeyExpired] = useState(false);
  const [recovery, setRecovery] = useState<Recovery | null>(null);
  const frames = useMemo(
    () => buildPaymentScript(failure, keyExpired, recovery),
    [failure, keyExpired, recovery],
  );
  // Reserve the height of the longest recovery for this failure.
  const capacity = useMemo(
    () =>
      Math.max(
        ...(["retry", "reconcile", "release"] as const).map(
          (r) => buildPaymentScript(failure, keyExpired, r).at(-1)!.rows.length,
        ),
      ),
    [failure, keyExpired],
  );
  const player = useStepPlayer(rootRef, frames);
  const f = frames[player.index];
  const deciding = recovery === null && player.atEnd;

  const reset = () => {
    setRecovery(null);
    player.restart();
  };

  const choose = (r: Recovery) => {
    setRecovery(r);
    player.resume();
  };

  const status: Status[] = [
    {
      label: "order saga",
      value: f.saga,
      tone:
        f.saga === "Paid" ? "good" : f.saga === "Cancelled" ? "bad" : "info",
    },
    {
      label: "inventory",
      value: f.inventory,
      tone: f.inventory === "released" ? "warn" : "neutral",
    },
    {
      label: "charges at provider",
      value: String(f.charges),
      tone:
        f.charges > 1 || (f.charges === 1 && f.saga === "Cancelled")
          ? "bad"
          : f.charges === 1 && f.saga === "Paid"
            ? "good"
            : "neutral",
    },
    { label: "billing knows", value: f.billing, tone: f.billingTone },
  ];

  return (
    <div ref={rootRef}>
      <InteractiveCard
        controls={
          <>
            <ChoiceGroup
              label="What goes wrong"
              value={failure}
              onChange={(v) => {
                setFailure(v);
                reset();
              }}
              options={[
                { value: "request-lost", label: "Request is lost" },
                { value: "response-lost", label: "Response is lost" },
              ]}
            />
            <ToggleChip
              label="Provider has dropped the key"
              pressed={keyExpired}
              onToggle={() => {
                setKeyExpired((k) => !k);
                reset();
              }}
            />
          </>
        }
        status={<StatusRow items={status} />}
        footer={
          <TransportBar
            player={player}
            onRestart={reset}
            total={frames.length - 1}
            narration={f.narration}
            outcome={player.atEnd ? f.outcome : null}
            choices={
              deciding ? (
                <>
                  <ChoiceButton
                    label="Retry with the same key"
                    onClick={() => choose("retry")}
                  />
                  <ChoiceButton
                    label="Reconcile with the provider"
                    onClick={() => choose("reconcile")}
                  />
                  <ChoiceButton
                    label="Treat as failed, release stock"
                    onClick={() => choose("release")}
                  />
                </>
              ) : null
            }
          />
        }
      >
        <SequenceBoard
          id="payment-timeout"
          participants={PARTICIPANTS}
          rows={f.rows}
          capacity={capacity}
          minWidth={680}
        />
      </InteractiveCard>
    </div>
  );
}
