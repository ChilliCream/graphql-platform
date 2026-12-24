"use client";

import { type RefObject, useCallback, useEffect, useRef } from "react";

import { useReducedMotionPreference } from "@/src/nitro/lib/motion";

export interface FoamScene {
  /**
   * Lays the scene out for an area of this size in CSS pixels, drawn with
   * `ratio` canvas pixels each. Returns how much of the height it needs.
   */
  resize(width: number, height: number, ratio: number): number;
  /** Advances the animation by `dt` seconds. */
  step(dt: number): void;
  /** Jumps to the state the animation would come to rest in. */
  settle(): void;
  paint(ctx: CanvasRenderingContext2D): void;
}

/** Foam is soft, so more pixels cost time and show no more detail. */
const MAX_RATIO = 1.5;
/** The longest step that keeps the movement stable, in seconds. */
const MAX_STEP = 0.034;
/** The longest pause between two frames the animation makes up for. */
const MAX_LAG = 0.25;

/**
 * Drives a scene on a canvas as wide as its parent. The loop runs while the
 * canvas is on screen; under reduced motion the scene is drawn at rest instead.
 * Returns a function that draws the current state right away.
 */
export function useFoamCanvas(
  canvasRef: RefObject<HTMLCanvasElement | null>,
  sceneRef: RefObject<FoamScene | null>,
): () => void {
  const reducedMotion = useReducedMotionPreference();
  const drawRef = useRef<() => void>(() => {});

  useEffect(() => {
    const canvas = canvasRef.current;
    const host = canvas?.parentElement;
    const ctx = canvas?.getContext("2d");
    if (!canvas || !host || !ctx) {
      return;
    }

    let raf = 0;
    let last = 0;
    let visible = false;
    let ratio = 0;

    const paint = () => {
      const scene = sceneRef.current;
      if (!scene || ratio === 0) {
        return;
      }
      ctx.setTransform(1, 0, 0, 1, 0, 0);
      ctx.clearRect(0, 0, canvas.width, canvas.height);
      ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
      scene.paint(ctx);
    };
    const draw = () => {
      if (reducedMotion) {
        sceneRef.current?.settle();
      }
      paint();
    };
    const loop = (now: number) => {
      let lag = Math.min((now - last) / 1000, MAX_LAG);
      last = now;
      while (lag > 0) {
        const dt = Math.min(lag, MAX_STEP);
        sceneRef.current?.step(dt);
        lag -= dt;
      }
      paint();
      raf = requestAnimationFrame(loop);
    };
    const sync = () => {
      const run = visible && !document.hidden && !reducedMotion;
      if (run && raf === 0) {
        last = performance.now();
        raf = requestAnimationFrame(loop);
      } else if (!run && raf !== 0) {
        cancelAnimationFrame(raf);
        raf = 0;
      }
    };
    const measure = () => {
      const width = host.clientWidth;
      const height = host.clientHeight;
      const scene = sceneRef.current;
      if (!scene || width === 0 || height === 0) {
        return;
      }
      ratio = Math.min(window.devicePixelRatio || 1, MAX_RATIO);
      const used = Math.ceil(scene.resize(width, height, ratio));
      canvas.width = Math.round(width * ratio);
      canvas.height = Math.round(used * ratio);
      canvas.style.height = `${used}px`;
      draw();
    };

    drawRef.current = draw;
    const resizeObserver = new ResizeObserver(measure);
    resizeObserver.observe(host);
    const viewObserver = new IntersectionObserver((entries) => {
      visible = entries[entries.length - 1]?.isIntersecting ?? false;
      sync();
    });
    viewObserver.observe(canvas);
    document.addEventListener("visibilitychange", sync);

    return () => {
      drawRef.current = () => {};
      resizeObserver.disconnect();
      viewObserver.disconnect();
      document.removeEventListener("visibilitychange", sync);
      cancelAnimationFrame(raf);
    };
  }, [canvasRef, sceneRef, reducedMotion]);

  return useCallback(() => drawRef.current(), []);
}
