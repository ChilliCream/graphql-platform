"use client";

import { type RefCallback, useState } from "react";

export interface ElementRegistry<T extends Element = SVGElement> {
  readonly els: Map<string, T | null>;
  readonly set: (key: string) => RefCallback<T>;
}

function createRegistry<T extends Element>(): ElementRegistry<T> {
  const els = new Map<string, T | null>();
  const callbacks = new Map<string, RefCallback<T>>();
  return {
    els,
    set: (key) => {
      let cb = callbacks.get(key);
      if (!cb) {
        cb = (node) => {
          els.set(key, node);
        };
        callbacks.set(key, cb);
      }
      return cb;
    },
  };
}

export function useElementRegistry<
  T extends Element = SVGElement,
>(): ElementRegistry<T> {
  const [registry] = useState(createRegistry<T>);
  return registry;
}
