"use client";

import { useSyncExternalStore } from "react";

/** The two ways to write a Foam composition. */
export type Syntax = "linq" | "fluent";

let current: Syntax = "linq";
const listeners = new Set<() => void>();

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

/** Switches every Foam example on the page, and on the pages visited next. */
export function setSyntax(syntax: Syntax): void {
  current = syntax;
  listeners.forEach((listener) => listener());
}

export function useSyntax(): Syntax {
  return useSyncExternalStore(
    subscribe,
    () => current,
    () => "linq",
  );
}
