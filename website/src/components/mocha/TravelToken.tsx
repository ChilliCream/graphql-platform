"use client";

import { useEffect, useRef } from "react";

import {
  type Pt,
  easeInOutCubic,
  measure,
  pointAt,
  ramp,
} from "@/src/components/mocha/geometry";
import { useReducedMotionPreference } from "@/src/nitro/lib/motion";

interface TravelTokenProps {
  /** The path the message travels, start to end. */
  readonly pts: readonly Pt[];
  readonly color: string;
  /** Id of the blur filter defined by the diagram the token rides in. */
  readonly glowFilter: string;
  /** Travel time in milliseconds. */
  readonly ms?: number;
  /** Fraction of the path where the token stops, for a message that is lost. */
  readonly stopAt?: number;
}

/**
 * A message dot that travels a path once when it mounts, then fades out.
 * Remount it with a new `key` to send the next message. Under reduced motion
 * it renders nothing; the diagram's arrows carry the same information.
 */
export function TravelToken({
  pts,
  color,
  glowFilter,
  ms = 820,
  stopAt = 1,
}: TravelTokenProps) {
  const ref = useRef<SVGGElement>(null);
  const reducedMotion = useReducedMotionPreference();
  // Callers build the points on every render; travel restarts only when the
  // path itself changes.
  const route = JSON.stringify(pts);

  useEffect(() => {
    const node = ref.current;
    if (!node || reducedMotion) {
      return;
    }
    const path = measure(JSON.parse(route) as Pt[]);
    const fadeMs = 260;
    let raf = 0;
    const start = performance.now();
    const step = (now: number) => {
      const t = now - start;
      const u = easeInOutCubic(ramp(t, 0, ms)) * stopAt;
      const [x, y] = pointAt(path, u);
      const opacity = Math.min(ramp(t, 0, 120), 1 - ramp(t, ms, ms + fadeMs));
      node.setAttribute(
        "transform",
        `translate(${x.toFixed(2)} ${y.toFixed(2)})`,
      );
      node.setAttribute("opacity", opacity.toFixed(3));
      if (t < ms + fadeMs) {
        raf = requestAnimationFrame(step);
      }
    };
    raf = requestAnimationFrame(step);
    return () => cancelAnimationFrame(raf);
  }, [route, ms, stopAt, reducedMotion]);

  if (reducedMotion) {
    return null;
  }

  return (
    <g ref={ref} opacity={0}>
      <circle
        r={7}
        fill={color}
        opacity={0.28}
        filter={`url(#${glowFilter})`}
      />
      <circle r={3} fill={color} />
    </g>
  );
}
