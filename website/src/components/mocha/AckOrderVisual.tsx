"use client";

import { useMemo, useRef, useState } from "react";

import {
  buildAckScript,
  type Strategy,
} from "@/src/components/mocha/ackOrderScript";
import { SequenceBoard } from "@/src/components/mocha/SequenceBoard";
import { useStepPlayer } from "@/src/components/mocha/useStepPlayer";
import { ChoiceGroup } from "@/src/components/mocha/ChoiceGroup";
import { InteractiveCard } from "@/src/components/mocha/InteractiveCard";
import { ToggleChip } from "@/src/components/mocha/ToggleChip";
import { TransportBar } from "@/src/components/mocha/TransportBar";
import { type Status, StatusRow } from "@/src/components/mocha/StatusRow";

const PARTICIPANTS = ["RabbitMQ", "Inventory service", "PostgreSQL"];

/**
 * Acknowledge before or after committing: RabbitMQ, the inventory service
 * and PostgreSQL, with a crash between the two operations. Acknowledging
 * first loses the reservation; committing first reserves the lamp twice.
 */
export function AckOrderVisual() {
  const rootRef = useRef<HTMLDivElement>(null);
  const [strategy, setStrategy] = useState<Strategy>("ack-first");
  const [crash, setCrash] = useState(true);
  const frames = useMemo(
    () => buildAckScript(strategy, crash),
    [strategy, crash],
  );
  const player = useStepPlayer(rootRef, frames);
  const f = frames[player.index];

  const status: Status[] = [
    {
      label: "stock (durable)",
      value: f.pending ? `${f.stock} (${f.pending})` : String(f.stock),
      tone: f.stock < 9 ? "bad" : f.pending ? "info" : "neutral",
    },
    {
      label: "reservations",
      value: String(f.reservations),
      tone:
        f.reservations > 1 ? "bad" : f.reservations === 1 ? "good" : "neutral",
    },
    { label: "queue", value: f.queue, tone: f.queueTone },
    {
      label: "worker",
      value: f.workerUp ? "running" : "down",
      tone: f.workerUp ? "good" : "bad",
    },
  ];

  return (
    <div ref={rootRef}>
      <InteractiveCard
        controls={
          <>
            <ChoiceGroup
              label="Processing strategy"
              value={strategy}
              onChange={(v) => {
                setStrategy(v);
                player.restart();
              }}
              options={[
                { value: "ack-first", label: "Acknowledge, then commit" },
                { value: "commit-first", label: "Commit, then acknowledge" },
              ]}
            />
            <ToggleChip
              label="Crash between the two"
              pressed={crash}
              onToggle={() => {
                setCrash((c) => !c);
                player.restart();
              }}
            />
          </>
        }
        status={<StatusRow items={status} />}
        footer={
          <TransportBar
            player={player}
            total={frames.length - 1}
            narration={f.narration}
            outcome={player.atEnd ? f.outcome : null}
          />
        }
      >
        <SequenceBoard
          id="ack-order"
          participants={PARTICIPANTS}
          rows={f.rows}
          capacity={frames[frames.length - 1].rows.length}
          minWidth={600}
        />
      </InteractiveCard>
    </div>
  );
}
