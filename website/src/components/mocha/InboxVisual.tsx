"use client";

import { useMemo, useRef, useState } from "react";

import {
  buildInboxScript,
  type InboxFailure,
} from "@/src/components/mocha/inboxScript";
import { SequenceBoard } from "@/src/components/mocha/SequenceBoard";
import { useStepPlayer } from "@/src/components/mocha/useStepPlayer";
import { ChoiceGroup } from "@/src/components/mocha/ChoiceGroup";
import { InteractiveCard } from "@/src/components/mocha/InteractiveCard";
import { TransportBar } from "@/src/components/mocha/TransportBar";
import { type Status, StatusRow } from "@/src/components/mocha/StatusRow";

const PARTICIPANTS = ["RabbitMQ", "Inventory service", "PostgreSQL"];

/**
 * One ReserveStock delivery handled with the transactional inbox: RabbitMQ,
 * the inventory service and PostgreSQL, failing after COMMIT or before it.
 * A committed inbox record skips the redelivery; a rolled-back one lets it run.
 */
export function InboxVisual() {
  const rootRef = useRef<HTMLDivElement>(null);
  const [failure, setFailure] = useState<InboxFailure>("after-commit");
  const frames = useMemo(() => buildInboxScript(failure), [failure]);
  const player = useStepPlayer(rootRef, frames);
  const f = frames[player.index];

  const status: Status[] = [
    {
      label: "inbox",
      value:
        f.inbox === "empty"
          ? "empty"
          : f.inbox === "uncommitted"
            ? "msg-101 (uncommitted)"
            : "msg-101",
      tone:
        f.inbox === "committed"
          ? "good"
          : f.inbox === "uncommitted"
            ? "info"
            : "neutral",
    },
    {
      label: "reservations",
      value: String(f.reservations),
      tone: f.reservations === 1 ? "good" : "neutral",
    },
    {
      label: "stock (durable)",
      value:
        f.pendingStock === null
          ? String(f.stock)
          : `${f.stock} (${f.pendingStock} uncommitted)`,
      tone: f.pendingStock === null ? "neutral" : "info",
    },
    { label: "queue", value: f.queue, tone: f.queueTone },
  ];

  return (
    <div ref={rootRef}>
      <InteractiveCard
        controls={
          <ChoiceGroup
            label="Failure"
            value={failure}
            onChange={(v) => {
              setFailure(v);
              player.restart();
            }}
            options={[
              {
                value: "after-commit",
                label: "Connection drops after COMMIT",
              },
              { value: "before-commit", label: "Crash before COMMIT" },
            ]}
          />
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
          id="inbox"
          participants={PARTICIPANTS}
          rows={f.rows}
          capacity={frames[frames.length - 1].rows.length}
          minWidth={600}
        />
      </InteractiveCard>
    </div>
  );
}
