import { BubbleSprites } from "./BubbleSprites";
import { mulberry32 } from "@/src/components/mocha/board";

import {
  type Bubble,
  type Droplet,
  type Wall,
  burst,
  createBubble,
  outlineOf,
  stepBubbles,
  stepDroplets,
  wallBetween,
} from "./bubbles";
import { paintBubble, paintDroplets, paintSpark, paintWall } from "./paint";
import { OK, toRgb } from "./palette";
import type { ProofVariant } from "./proof";
import type { FoamScene } from "./useFoamCanvas";

export type StepId = "get" | "check" | "copy" | "rename";

interface Placement {
  readonly x: number;
  readonly y: number;
  readonly r: number;
}

/** Where each step sits, in units of the step radius around the center. */
const PLACEMENTS: Record<
  ProofVariant,
  Partial<Record<StepId, Placement>> & Record<"get" | "rename", Placement>
> = {
  written: {
    get: { x: -1.66, y: 0.3, r: 1 },
    check: { x: 0, y: -0.24, r: 1 },
    rename: { x: 1.66, y: 0.3, r: 1 },
  },
  removed: {
    get: { x: -1.1, y: 0.56, r: 1 },
    rename: { x: 0.64, y: -0.2, r: 1.14 },
  },
  swapped: {
    get: { x: -2.13, y: 0.3, r: 0.86 },
    check: { x: -0.72, y: -0.2, r: 0.86 },
    copy: { x: 0.72, y: 0.3, r: 0.86 },
    rename: { x: 2.13, y: -0.2, r: 0.86 },
  },
  ignored: {
    get: { x: -1.66, y: 0.3, r: 1 },
    check: { x: 0, y: -0.24, r: 1 },
    rename: { x: 1.66, y: 0.3, r: 1 },
  },
};

/** Where the popped check waits to be put back, and its smallest size in pixels. */
const POPPED: Placement = { x: -0.88, y: -1.12, r: 0.55 };
const POPPED_MIN_RADIUS = 42;

/** The step that hands the project to `rename`, per variant. */
const BEFORE_RENAME: Record<ProofVariant, StepId> = {
  written: "check",
  removed: "get",
  swapped: "copy",
  ignored: "check",
};

const STEP_IDS: readonly StepId[] = ["get", "check", "copy", "rename"];
const STEP_SEEDS: Record<StepId, number> = {
  get: 0.08,
  check: 0.3,
  copy: 0.72,
  rename: 0.58,
};

/** Seconds the value takes from one step to the next, and between two runs. */
const HOP = 0.85;
const REST = 1.7;
/** Speed of the light after a run, in pixels per second, and its duration. */
const RIPPLE_SPEED = 430;
const RIPPLE_TIME = 2.1;
/** Pictures of small bubbles to draw anew in every frame. */
const REFRESHED = 12;
const SPARK = toRgb(OK);

export interface HeroSceneHost {
  /** The area the steps are centered in, in canvas pixels. */
  readonly slot: () => {
    readonly x: number;
    readonly y: number;
    readonly width: number;
    readonly height: number;
  };
  /** The words in a bubble, the state of the wall, or the button on the check. */
  readonly label: (id: StepId | "contract" | "pop") => HTMLElement | null;
  /** Canvas behind the foam for what does not move. */
  readonly backdrop: () => HTMLCanvasElement | null;
}

function smoothstep(from: number, to: number, value: number): number {
  const t = Math.min(1, Math.max(0, (value - from) / (to - from)));
  return t * t * (3 - 2 * t);
}

/** The foam behind the product hero, with one bubble per step of the code. */
export class HeroScene implements FoamScene {
  private readonly host: HeroSceneHost;
  private variant: ProofVariant = "written";
  private bubbles: Bubble[] = [];
  private filler: Bubble[] = [];
  private fillerHomes: { x: number; y: number }[] = [];
  private droplets: Droplet[] = [];
  private sprites = new BubbleSprites([], 1);
  /** Whether all pictures of small bubbles are out of date. */
  private stale = true;
  private random = mulberry32(0x2f6e2b1);
  private width = 0;
  private height = 0;
  private unit = 100;
  private centerX = 0;
  private centerY = 0;
  private time = 0;
  private cycle = 0;
  private pointer: { x: number; y: number } | null = null;

  constructor(host: HeroSceneHost) {
    this.host = host;
  }

  setPointer(point: { x: number; y: number } | null): void {
    this.pointer = point;
  }

  /** Shows the steps of another version of the code. */
  setVariant(variant: ProofVariant): void {
    if (variant === this.variant) {
      return;
    }
    const before = PLACEMENTS[this.variant];
    const after = PLACEMENTS[variant];
    for (const b of this.steps()) {
      const id = b.id as StepId;
      if (before[id] && !after[id]) {
        this.droplets.push(...burst(b, this.random));
        b.r = 0;
        b.vr = 0;
      }
    }
    this.variant = variant;
    this.cycle = -0.4;
    this.place();
  }

  resize(width: number, height: number, ratio: number): number {
    const slot = this.host.slot();
    if (slot.width === 0 || slot.height === 0) {
      return height;
    }
    this.width = width;
    this.height = height;
    this.unit = Math.min(slot.width / 6, slot.height / 2.5, 112);
    this.centerX = slot.x + slot.width / 2;
    this.centerY = slot.y + slot.height / 2;
    this.random = mulberry32(0x2f6e2b1);

    const steps = STEP_IDS.map((id) => {
      const p = PLACEMENTS[this.variant][id];
      return createBubble({
        id,
        x: this.centerX + (p?.x ?? 0) * this.unit,
        y: this.centerY + (p?.y ?? 0) * this.unit,
        r: (p?.r ?? 0) * this.unit,
        seed: STEP_SEEDS[id],
        fixed: true,
        level: 0.5,
      });
    });
    const beside = slot.width < width * 0.8;
    const reachY = this.unit * (beside ? 3.5 : 2.7);
    this.filler = this.grow(steps, slot.x, beside, reachY);
    this.fillerHomes = this.filler.map(({ x, y }) => ({ x, y }));
    this.bubbles = [...this.filler, ...steps];
    this.sprites = new BubbleSprites(this.filler, ratio);
    this.stale = true;
    this.paintBackdrop();
    this.place();
    return Math.min(height, this.centerY + reachY + this.unit);
  }

  settle(): void {
    for (let i = 0; i < 160; i++) {
      stepBubbles(this.bubbles, 1 / 60);
    }
    this.droplets = [];
    this.cycle = HOP * 1.5;
    this.stale = true;
  }

  step(dt: number): void {
    this.time += dt;
    this.cycle += dt;
    for (const b of this.bubbles) {
      const sway = b.fixed ? 5 : 11;
      b.vx += Math.cos(this.time * 0.7 + b.seed * 23) * sway * dt;
      b.vy += Math.sin(this.time * 0.6 + b.seed * 31) * sway * dt;
    }
    stepBubbles(this.bubbles, dt);
    this.droplets = stepDroplets(this.droplets, dt);
    const present = this.present();
    if (this.cycle > HOP * (present.length + 0.6) + REST) {
      this.cycle = 0;
    }
  }

  paint(ctx: CanvasRenderingContext2D): void {
    const { bubbles, filler, sprites, time } = this;
    sprites.refresh(bubbles, time, this.stale ? filler.length : REFRESHED);
    this.stale = false;
    ctx.globalCompositeOperation = "lighter";

    const holds = this.variant === "written";
    const spark = holds ? this.sparkAt() : null;
    bubbles.forEach((b, i) => {
      const base = b.level;
      b.level = base + this.extraLight(b, spark);
      if (i < filler.length) {
        sprites.paint(ctx, b, i);
      } else {
        paintBubble(ctx, b, outlineOf(bubbles, i, 3), time);
      }
      b.level = base;
    });

    const step = (id: StepId) => bubbles.find((b) => b.id === id);
    const before = step(BEFORE_RENAME[this.variant]);
    const rename = step("rename");
    const wall = before && rename ? wallBetween(before, rename) : null;
    if (wall) {
      const throb = holds ? 0.78 : 0.82 + 0.18 * Math.sin(time * 4.2);
      ctx.globalCompositeOperation = "source-over";
      paintWall(ctx, wall, holds ? "ok" : "bad", throb);
      ctx.globalCompositeOperation = "lighter";
    }
    if (spark && spark.alpha > 0) {
      paintSpark(ctx, spark.x, spark.y, 3.4, SPARK, spark.alpha);
    }
    paintDroplets(ctx, this.droplets);
    ctx.globalCompositeOperation = "source-over";

    this.moveLabels(wall);
  }

  private steps(): Bubble[] {
    return this.bubbles.filter((b) => b.fixed);
  }

  private present(): Bubble[] {
    return this.steps().filter(
      (b) => PLACEMENTS[this.variant][b.id as StepId] !== undefined,
    );
  }

  /** Sends every bubble to its place for the current code. */
  private place(): void {
    const { unit, centerX, centerY } = this;
    const placements = PLACEMENTS[this.variant];
    const holds = this.variant === "written";
    const shifts: { x: number; y: number; dx: number; dy: number }[] = [];

    for (const b of this.steps()) {
      const id = b.id as StepId;
      const p = placements[id];
      if (!p) {
        b.size = 0;
        continue;
      }
      const x = centerX + p.x * unit;
      const y = centerY + p.y * unit;
      if (b.r < 1) {
        b.x = x;
        b.y = y;
      }
      b.homeX = x;
      b.homeY = y;
      b.size = p.r * unit;
      b.glow = holds ? 0.52 : 0.3;
      b.tone =
        this.variant === "ignored" && id === "check" ? "stopped" : "film";
      const origin = PLACEMENTS.written[id];
      if (!origin) {
        continue;
      }
      const ox = centerX + origin.x * unit;
      const oy = centerY + origin.y * unit;
      shifts.push({ x: ox, y: oy, dx: x - ox, dy: y - oy });
    }

    this.filler.forEach((b, i) => {
      const home = this.fillerHomes[i];
      let dx = 0;
      let dy = 0;
      for (const s of shifts) {
        const d = Math.hypot(home.x - s.x, home.y - s.y) / (unit * 1.7);
        const weight = Math.exp(-d * d);
        dx += s.dx * weight;
        dy += s.dy * weight;
      }
      b.homeX = home.x + dx;
      b.homeY = home.y + dy;
      b.glow = holds ? 0.17 : 0.05;
    });
  }

  /** Packs small bubbles around the steps, thinning out toward the edges. */
  private grow(
    steps: readonly Bubble[],
    slotX: number,
    beside: boolean,
    reachY: number,
  ): Bubble[] {
    const { random, unit, centerX, centerY, width } = this;
    const reachX = beside ? width * 0.4 : width * 0.62;
    const grown: Bubble[] = [];
    for (let i = 0; i < 9000 && grown.length < 210; i++) {
      const x = centerX + (random() * 2 - 1) * reachX;
      const y = centerY + unit * 0.45 + (random() * 2 - 1) * reachY;
      const u = (x - centerX) / reachX;
      const v = (y - centerY - unit * 0.45) / reachY;
      const edge = Math.sqrt(u * u + v * v) + (random() - 0.5) * 0.16;
      if (edge > 1) {
        continue;
      }
      const r =
        unit * (0.09 + 0.5 * Math.pow(1 - edge, 0.7)) * (0.6 + random() * 0.65);
      const near = (list: readonly Bubble[], overlap: number) =>
        list.some((o) => Math.hypot(o.x - x, o.y - y) < (o.r + r) * overlap);
      if (near(steps, 0.8) || near(grown, 0.68)) {
        continue;
      }
      const fade = beside
        ? smoothstep(slotX - unit * 1.5, slotX + unit * 0.5, x)
        : smoothstep(centerY - reachY, centerY - unit * 1.1, y);
      if (fade < 0.02) {
        continue;
      }
      grown.push(
        createBubble({
          id: `f${i}`,
          x,
          y,
          r,
          seed: random(),
          opacity: (0.34 + 0.5 * (1 - edge)) * fade,
        }),
      );
    }
    return grown;
  }

  /** Large out-of-focus bubbles. Drawn tiny and scaled up, which blurs them. */
  private paintBackdrop(): void {
    const scale = 1 / 9;
    const canvas = this.host.backdrop();
    if (!canvas) {
      return;
    }
    canvas.width = Math.max(1, Math.round(this.width * scale));
    canvas.height = Math.max(1, Math.round(this.height * scale));
    const ctx = canvas.getContext("2d");
    if (!ctx) {
      return;
    }
    ctx.scale(scale, scale);
    ctx.globalCompositeOperation = "lighter";
    const glow = ctx.createRadialGradient(
      this.centerX,
      this.centerY,
      0,
      this.centerX,
      this.centerY,
      this.unit * 5.4,
    );
    glow.addColorStop(0, "rgba(56,120,190,0.26)");
    glow.addColorStop(0.45, "rgba(66,86,170,0.12)");
    glow.addColorStop(1, "rgba(40,50,120,0)");
    ctx.fillStyle = glow;
    ctx.fillRect(0, 0, this.width, this.height);
    for (let i = 0; i < 16; i++) {
      const angle = this.random() * Math.PI * 2;
      const far = Math.sqrt(this.random());
      const b = createBubble({
        id: `b${i}`,
        x: this.centerX + Math.cos(angle) * far * this.unit * 5,
        y: this.centerY + Math.sin(angle) * far * this.unit * 3.4,
        r: this.unit * (0.7 + this.random() * 1.2),
        seed: this.random(),
        level: 0.4,
        opacity: 0.22,
      });
      paintBubble(ctx, b, outlineOf([b], 0, 0), 0);
    }
  }

  private sparkAt(): { x: number; y: number; alpha: number } | null {
    const path = this.present();
    const t = this.cycle / HOP;
    if (t < 0 || t > path.length || path.length === 0) {
      return null;
    }
    const first = path[0];
    const at = (i: number) =>
      i < 0
        ? { x: first.x - first.r * 1.25, y: first.y + first.r * 0.35 }
        : path[Math.min(i, path.length - 1)];
    const hop = Math.floor(t);
    const from = at(hop - 1);
    const to = at(hop);
    const p = smoothstep(0.12, 0.88, t - hop);
    return {
      x: from.x + (to.x - from.x) * p,
      y: from.y + (to.y - from.y) * p - Math.sin(p * Math.PI) * 5,
      alpha:
        smoothstep(0, 0.35, t) *
        (1 - smoothstep(path.length - 0.12, path.length, t)),
    };
  }

  /** Light a bubble picks up from the value, the finished run, and the pointer. */
  private extraLight(
    b: Bubble,
    spark: { x: number; y: number; alpha: number } | null,
  ): number {
    let light = 0;
    if (spark) {
      const d = Math.hypot(b.x - spark.x, b.y - spark.y) / (this.unit * 0.9);
      light += 0.5 * spark.alpha * Math.exp(-d * d);
    }
    if (this.variant === "written") {
      const path = this.present();
      const age = this.cycle - HOP * path.length;
      const last = path[path.length - 1];
      if (age > 0 && last) {
        const front = age * RIPPLE_SPEED;
        const d = (Math.hypot(b.x - last.x, b.y - last.y) - front) / 70;
        light += 0.85 * Math.exp(-d * d) * Math.max(0, 1 - age / RIPPLE_TIME);
      }
    }
    if (this.pointer) {
      const d =
        Math.hypot(b.x - this.pointer.x, b.y - this.pointer.y) / this.unit;
      light += 0.4 * Math.exp(-d * d);
    }
    return light;
  }

  private moveLabels(wall: Wall | null): void {
    for (const b of this.steps()) {
      const label = this.host.label(b.id as StepId);
      if (!label) {
        continue;
      }
      const shown = b.size > 0 ? smoothstep(0.55, 0.95, b.r / b.size) : 0;
      label.style.transform = `translate(${b.x.toFixed(1)}px, ${b.y.toFixed(1)}px) translate(-50%, -50%)`;
      label.style.opacity = shown.toFixed(2);
      label.style.visibility = shown > 0.02 ? "visible" : "hidden";
    }
    this.movePop();
    const contract = this.host.label("contract");
    if (!contract) {
      return;
    }
    if (!wall) {
      contract.style.opacity = "0";
      return;
    }
    const [ax, ay, bx, by] = wall;
    const [x, y] = ay > by ? [ax, ay] : [bx, by];
    contract.style.transform = `translate(${x.toFixed(1)}px, ${(y + 20).toFixed(1)}px) translateX(-50%)`;
    contract.style.opacity = "1";
  }

  /** Keeps the button on the check, or where the check can be put back. */
  private movePop(): void {
    const pop = this.host.label("pop");
    const check = this.steps().find((b) => b.id === "check");
    if (!pop || !check) {
      return;
    }
    const present = check.size > 0;
    const x = present ? check.x : this.centerX + POPPED.x * this.unit;
    const y = present ? check.y : this.centerY + POPPED.y * this.unit;
    const r = present
      ? check.r
      : Math.max(POPPED.r * this.unit, POPPED_MIN_RADIUS);
    pop.style.transform = `translate(${(x - r).toFixed(1)}px, ${(y - r).toFixed(1)}px)`;
    pop.style.width = pop.style.height = `${(2 * r).toFixed(1)}px`;
    pop.style.opacity = present
      ? smoothstep(0.55, 0.95, check.r / check.size).toFixed(2)
      : "1";
    pop.style.visibility = "visible";
  }
}
