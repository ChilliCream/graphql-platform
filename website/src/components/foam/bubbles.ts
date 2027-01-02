/**
 * Two-dimensional foam. Every bubble is a circle, and overlapping circles meet
 * in the flat wall that two real bubbles of these sizes would share (the
 * radical line of the circles).
 */

export type BubbleTone = "film" | "ok" | "bad" | "stopped";

export interface Bubble {
  readonly id: string;
  /** Offset into the film hues, so neighbors differ in color. */
  readonly seed: number;
  x: number;
  y: number;
  r: number;
  vx: number;
  vy: number;
  vr: number;
  /** Where the bubble rests, and how large it wants to be. */
  homeX: number;
  homeY: number;
  size: number;
  /** Brightness from 0 to 1, easing toward `glow`. */
  level: number;
  glow: number;
  tone: BubbleTone;
  /** Fixed bubbles are pulled home hard and are not pushed by others. */
  readonly fixed: boolean;
  /** Overall opacity, for bubbles that recede behind copy. */
  readonly opacity: number;
}

export function createBubble(
  values: Pick<Bubble, "id" | "x" | "y" | "r"> & Partial<Bubble>,
): Bubble {
  return {
    seed: 0,
    vx: 0,
    vy: 0,
    vr: 0,
    homeX: values.x,
    homeY: values.y,
    size: values.r,
    level: 0,
    glow: 0,
    tone: "film",
    fixed: false,
    opacity: 1,
    ...values,
  };
}

const OUTLINE_POINTS = 56;
const DIRECTIONS = Array.from({ length: OUTLINE_POINTS }, (_, i) => {
  const angle = (i / OUTLINE_POINTS) * Math.PI * 2;
  return [Math.cos(angle), Math.sin(angle)] as const;
});

/** How sharply film turns where two walls meet; higher is sharper. */
const CORNER = 11;

/** Distance from the center of `a` to the wall it shares with `b`. */
function wallDistance(a: Bubble, b: Bubble, distance: number): number {
  return (distance * distance + a.r * a.r - b.r * b.r) / (2 * distance);
}

/**
 * Outline of `bubbles[index]` as x, y pairs, pressed flat where it meets its
 * neighbors. Each direction takes a smooth minimum of the distances to the
 * bubble's own film and to every wall, which rounds the corners.
 */
export function outlineOf(
  bubbles: readonly Bubble[],
  index: number,
  gap: number,
): readonly number[] {
  const b = bubbles[index];
  const walls: number[] = [];
  for (let j = 0; j < bubbles.length; j++) {
    const o = bubbles[j];
    if (j === index || o.r < 1) {
      continue;
    }
    const dx = o.x - b.x;
    const dy = o.y - b.y;
    const reach = b.r + o.r;
    const d2 = dx * dx + dy * dy;
    if (d2 >= reach * reach || d2 < 1) {
      continue;
    }
    const d = Math.sqrt(d2);
    const wall = Math.max(wallDistance(b, o, d) - gap / 2, b.r * 0.2);
    walls.push(dx / d / wall, dy / d / wall);
  }
  const film = Math.pow(1 / Math.max(b.r - gap / 2, 0.5), CORNER);
  const outline: number[] = [];
  for (const [cos, sin] of DIRECTIONS) {
    let sum = film;
    for (let k = 0; k < walls.length; k += 2) {
      const inverse = cos * walls[k] + sin * walls[k + 1];
      if (inverse > 0) {
        sum += Math.pow(inverse, CORNER);
      }
    }
    const reach = Math.pow(sum, -1 / CORNER);
    outline.push(b.x + cos * reach, b.y + sin * reach);
  }
  return outline;
}

export type Wall = readonly [number, number, number, number];

/** Both ends of the wall between two bubbles, or null when they part. */
export function wallBetween(a: Bubble, b: Bubble): Wall | null {
  const dx = b.x - a.x;
  const dy = b.y - a.y;
  const d = Math.hypot(dx, dy);
  if (a.r < 4 || b.r < 4 || d >= a.r + b.r || d < 1) {
    return null;
  }
  const at = wallDistance(a, b, d);
  const half = Math.sqrt(Math.max(0, a.r * a.r - at * at));
  const nx = dx / d;
  const ny = dy / d;
  const x = a.x + nx * at;
  const y = a.y + ny * at;
  return [x - ny * half, y + nx * half, x + ny * half, y - nx * half];
}

/** Overlap at which two bubbles rest against each other. */
const REST = 0.8;

/** Advances positions, sizes, and brightness by `dt` seconds. */
export function stepBubbles(bubbles: readonly Bubble[], dt: number): void {
  for (const b of bubbles) {
    const pull = b.fixed ? 70 : 26;
    b.vx += (b.homeX - b.x) * pull * dt;
    b.vy += (b.homeY - b.y) * pull * dt;
    b.vr += (b.size - b.r) * 150 * dt;
    b.level += (b.glow - b.level) * Math.min(1, dt * 7);
  }
  for (let i = 0; i < bubbles.length; i++) {
    const a = bubbles[i];
    for (let j = i + 1; j < bubbles.length; j++) {
      const b = bubbles[j];
      if (a.fixed && b.fixed) {
        continue;
      }
      const dx = b.x - a.x;
      const dy = b.y - a.y;
      const rest = (a.r + b.r) * REST;
      const d2 = dx * dx + dy * dy;
      if (d2 >= rest * rest || d2 < 0.01) {
        continue;
      }
      const d = Math.sqrt(d2);
      const push = ((rest - d) / d) * 60 * dt;
      if (!a.fixed) {
        a.vx -= dx * push;
        a.vy -= dy * push;
      }
      if (!b.fixed) {
        b.vx += dx * push;
        b.vy += dy * push;
      }
    }
  }
  const drag = Math.exp(-dt * 9);
  const dragR = Math.exp(-dt * 13);
  for (const b of bubbles) {
    b.vx *= drag;
    b.vy *= drag;
    b.vr *= dragR;
    b.x += b.vx * dt;
    b.y += b.vy * dt;
    b.r = Math.max(0, b.r + b.vr * dt);
  }
}

/** Droplets left behind by a popped bubble. */
export interface Droplet {
  x: number;
  y: number;
  vx: number;
  vy: number;
  r: number;
  life: number;
  readonly phase: number;
}

export function burst(b: Bubble, random: () => number): Droplet[] {
  const count = Math.round(16 + b.r / 4);
  return Array.from({ length: count }, (_, i) => {
    const angle = (i / count) * Math.PI * 2 + random() * 0.3;
    const speed = b.r * (0.7 + random() * 1.5);
    return {
      x: b.x + Math.cos(angle) * b.r * 0.92,
      y: b.y + Math.sin(angle) * b.r * 0.92,
      vx: Math.cos(angle) * speed,
      vy: Math.sin(angle) * speed,
      r: 1.1 + random() * Math.min(3, b.r / 26),
      life: 1,
      phase: b.seed + i / count,
    };
  });
}

/** Moves droplets and returns the ones still visible. */
export function stepDroplets(droplets: Droplet[], dt: number): Droplet[] {
  for (const d of droplets) {
    d.vx *= Math.exp(-dt * 4);
    d.vy = d.vy * Math.exp(-dt * 4) + 60 * dt;
    d.x += d.vx * dt;
    d.y += d.vy * dt;
    d.life -= dt * 1.5;
  }
  return droplets.filter((d) => d.life > 0);
}
