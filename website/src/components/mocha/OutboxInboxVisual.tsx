"use client";

import { OrderInventoryVisual } from "@/src/components/mocha/OrderInventoryVisual";

/**
 * The order-to-inventory workflow with switches for the outbox and the inbox,
 * so a run can lose the command or reserve the lamp twice. Inventory commits
 * the reservation without publishing an event.
 */
export function OutboxInboxVisual() {
  return <OrderInventoryVisual toggles stockReserved={false} />;
}
