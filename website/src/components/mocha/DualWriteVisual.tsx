"use client";

import { useMemo, useRef, useState } from "react";

import {
  buildDualWriteScript,
  type WriteOrder,
} from "@/src/components/mocha/dualWriteScript";
import { SequenceBoard } from "@/src/components/mocha/SequenceBoard";
import { useStepPlayer } from "@/src/components/mocha/useStepPlayer";
import { ChoiceGroup } from "@/src/components/mocha/ChoiceGroup";
import { InteractiveCard } from "@/src/components/mocha/InteractiveCard";
import { ToggleChip } from "@/src/components/mocha/ToggleChip";
import { TransportBar } from "@/src/components/mocha/TransportBar";
import { type Status, StatusRow } from "@/src/components/mocha/StatusRow";

const PARTICIPANTS = ["PostgreSQL", "Order service", "RabbitMQ"];

/**
 * Save the order, then send the command, or the other way round: PostgreSQL,
 * the order service and RabbitMQ, with a crash between the two operations.
 * Saving first loses the command; sending first loses the order.
 */
export function DualWriteVisual() {
  const rootRef = useRef<HTMLDivElement>(null);
  const [order, setOrder] = useState<WriteOrder>("save-first");
  const [crash, setCrash] = useState(true);
  const frames = useMemo(
    () => buildDualWriteScript(order, crash),
    [order, crash],
  );
  const player = useStepPlayer(rootRef, frames);
  const f = frames[player.index];

  const status: Status[] = [
    { label: "order-7", value: f.order, tone: f.orderTone },
    { label: "ReserveStock", value: f.command, tone: f.commandTone },
    {
      label: "order service",
      value: f.serviceUp ? "running" : "down",
      tone: f.serviceUp ? "good" : "bad",
    },
  ];

  return (
    <div ref={rootRef}>
      <InteractiveCard
        controls={
          <>
            <ChoiceGroup
              label="Write order"
              value={order}
              onChange={(v) => {
                setOrder(v);
                player.restart();
              }}
              options={[
                { value: "save-first", label: "Save, then send" },
                { value: "send-first", label: "Send, then save" },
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
            steps={frames}
            outcome={player.atEnd ? f.outcome : null}
          />
        }
      >
        <SequenceBoard
          id="dual-write"
          participants={PARTICIPANTS}
          rows={f.rows}
          capacity={frames[frames.length - 1].rows.length}
          minWidth={600}
        />
      </InteractiveCard>
    </div>
  );
}
