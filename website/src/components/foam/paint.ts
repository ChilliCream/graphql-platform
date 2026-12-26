import type { Bubble, BubbleTone, Droplet, Wall } from "./bubbles";
import {
  BAD,
  OK,
  type Rgb,
  STOPPED,
  filmColor,
  mix,
  rgba,
  toRgb,
} from "./palette";

const WHITE: Rgb = [255, 255, 255];
const TONE: Record<Exclude<BubbleTone, "film">, Rgb> = {
  ok: toRgb(OK),
  bad: toRgb(BAD),
  stopped: toRgb(STOPPED),
};

function toneColor(b: Bubble, phase: number): Rgb {
  const film = filmColor(phase);
  return b.tone === "film" ? film : mix(film, TONE[b.tone], 0.8);
}

function traceOutline(
  ctx: CanvasRenderingContext2D,
  outline: readonly number[],
): void {
  const count = outline.length / 2;
  ctx.beginPath();
  for (let i = 0; i <= count; i++) {
    const a = (i % count) * 2;
    const b = ((i + 1) % count) * 2;
    const x = (outline[a] + outline[b]) / 2;
    const y = (outline[a + 1] + outline[b + 1]) / 2;
    if (i === 0) {
      ctx.moveTo(x, y);
    } else {
      ctx.quadraticCurveTo(outline[a], outline[a + 1], x, y);
    }
  }
  ctx.closePath();
}

/** Paints one bubble: tinted body, glowing film, and the light it reflects. */
export function paintBubble(
  ctx: CanvasRenderingContext2D,
  b: Bubble,
  outline: readonly number[],
  time: number,
): void {
  if (b.r < 2) {
    return;
  }
  const { x, y, r, opacity } = b;
  const level = Math.min(1.4, b.level);
  const phase = b.seed + time * 0.045 + x * 0.0007 - y * 0.0004;
  const near = toneColor(b, phase);
  const far = toneColor(b, phase + 0.34);

  traceOutline(ctx, outline);

  const body = ctx.createRadialGradient(
    x - r * 0.2,
    y - r * 0.26,
    r * 0.12,
    x,
    y,
    r * 1.04,
  );
  body.addColorStop(0, rgba(near, (0.012 + 0.1 * level) * opacity));
  body.addColorStop(0.62, rgba(near, (0.03 + 0.09 * level) * opacity));
  body.addColorStop(1, rgba(far, (0.09 + 0.26 * level) * opacity));
  ctx.fillStyle = body;
  ctx.fill();

  const film = ctx.createLinearGradient(x - r, y - r, x + r * 0.7, y + r);
  const line = (0.3 + 0.62 * level) * opacity;
  film.addColorStop(0, rgba(mix(near, WHITE, 0.35), line));
  film.addColorStop(0.45, rgba(far, line * 0.55));
  film.addColorStop(1, rgba(toneColor(b, phase + 0.62), line * 0.95));
  ctx.lineJoin = "round";
  ctx.strokeStyle = film;
  if (r > 16) {
    ctx.globalAlpha = 0.13 + 0.1 * level;
    ctx.lineWidth = 7;
    ctx.stroke();
    ctx.globalAlpha = 1;
  }
  ctx.lineWidth = r > 60 ? 1.6 : 1.1;
  ctx.stroke();

  if (r > 13) {
    paintReflections(ctx, b, level);
  }
}

function paintReflections(
  ctx: CanvasRenderingContext2D,
  { x, y, r, opacity }: Bubble,
  level: number,
): void {
  ctx.lineCap = "round";
  ctx.strokeStyle = rgba(WHITE, (0.14 + 0.24 * level) * opacity);
  ctx.lineWidth = Math.max(1, r * 0.032);
  ctx.beginPath();
  ctx.arc(x, y, r * 0.74, -2.62, -2.02);
  ctx.stroke();
  ctx.beginPath();
  ctx.arc(x, y, r * 0.74, -1.86, -1.78);
  ctx.stroke();
  ctx.strokeStyle = rgba(WHITE, (0.05 + 0.1 * level) * opacity);
  ctx.beginPath();
  ctx.arc(x, y, r * 0.76, 0.62, 1.05);
  ctx.stroke();
}

/** Highlights the wall between two bubbles: the contract they share. */
export function paintWall(
  ctx: CanvasRenderingContext2D,
  [ax, ay, bx, by]: Wall,
  tone: "ok" | "bad",
  strength: number,
): void {
  const color = TONE[tone];
  const x = (ax + bx) / 2;
  const y = (ay + by) / 2;
  const reach = Math.hypot(bx - ax, by - ay) * 1.5;
  const spill = ctx.createRadialGradient(x, y, 0, x, y, reach);
  spill.addColorStop(0, rgba(color, 0.22 * strength));
  spill.addColorStop(1, rgba(color, 0));
  ctx.fillStyle = spill;
  ctx.fillRect(x - reach, y - reach, reach * 2, reach * 2);

  const inset = 0.08;
  ctx.lineCap = "round";
  for (const [width, alpha] of [
    [14, 0.14],
    [7, 0.3],
    [3.4, 1],
  ]) {
    ctx.strokeStyle = rgba(color, alpha * strength);
    ctx.lineWidth = width;
    ctx.beginPath();
    ctx.moveTo(ax + (bx - ax) * inset, ay + (by - ay) * inset);
    ctx.lineTo(bx + (ax - bx) * inset, by + (ay - by) * inset);
    ctx.stroke();
  }
}

export function paintDroplets(
  ctx: CanvasRenderingContext2D,
  droplets: readonly Droplet[],
): void {
  for (const d of droplets) {
    const color = filmColor(d.phase);
    ctx.fillStyle = rgba(mix(color, WHITE, 0.25), d.life * 0.9);
    ctx.beginPath();
    ctx.arc(d.x, d.y, d.r * (0.4 + 0.6 * d.life), 0, Math.PI * 2);
    ctx.fill();
  }
}

/** The value travelling through the steps. */
export function paintSpark(
  ctx: CanvasRenderingContext2D,
  x: number,
  y: number,
  size: number,
  color: Rgb,
  alpha: number,
): void {
  const halo = ctx.createRadialGradient(x, y, 0, x, y, size * 9);
  halo.addColorStop(0, rgba(color, 0.5 * alpha));
  halo.addColorStop(0.3, rgba(color, 0.14 * alpha));
  halo.addColorStop(1, rgba(color, 0));
  ctx.fillStyle = halo;
  ctx.beginPath();
  ctx.arc(x, y, size * 9, 0, Math.PI * 2);
  ctx.fill();
  ctx.fillStyle = rgba(mix(color, WHITE, 0.8), alpha);
  ctx.beginPath();
  ctx.arc(x, y, size, 0, Math.PI * 2);
  ctx.fill();
}
