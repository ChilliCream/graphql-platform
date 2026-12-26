import { type Bubble, outlineOf } from "./bubbles";
import { paintBubble } from "./paint";

/** Space around a bubble for the glow of its film. */
const MARGIN = 5;
/** How much one second of age counts, compared to one pixel of movement. */
const AGE_WEIGHT = 4;

interface Sprite {
  readonly ctx: CanvasRenderingContext2D;
  /** Half the width of the picture, in CSS pixels. */
  readonly half: number;
  /** Where the bubble was, and when, as it was drawn. */
  x: number;
  y: number;
  time: number;
}

/**
 * Pictures of the bubbles that hardly move. Drawing a picture is much cheaper
 * than drawing a bubble, so only the most outdated ones are drawn anew.
 */
export class BubbleSprites {
  private readonly sprites: readonly Sprite[];

  /** Takes the leading bubbles of the foam that get a picture. */
  constructor(bubbles: readonly Bubble[], ratio: number) {
    this.sprites = bubbles.flatMap((b) => {
      const canvas = document.createElement("canvas");
      const half = b.size + MARGIN;
      canvas.width = canvas.height = Math.ceil(half * 2 * ratio);
      const ctx = canvas.getContext("2d");
      return ctx ? [{ ctx, half, x: b.x, y: b.y, time: -Infinity }] : [];
    });
  }

  /** Draws the `count` most outdated pictures anew. */
  refresh(foam: readonly Bubble[], time: number, count: number): void {
    this.sprites
      .map((sprite, index) => ({
        sprite,
        index,
        age:
          Math.hypot(foam[index].x - sprite.x, foam[index].y - sprite.y) +
          (time - sprite.time) * AGE_WEIGHT,
      }))
      .sort((a, b) => b.age - a.age)
      .slice(0, count)
      .forEach(({ sprite, index }) => this.draw(sprite, foam, index, time));
  }

  paint(ctx: CanvasRenderingContext2D, b: Bubble, index: number): void {
    const { ctx: picture, half } = this.sprites[index];
    // Pictures show a fully lit bubble. This follows its film as it dims.
    ctx.globalAlpha = Math.min(1, (0.3 + 0.62 * b.level) / 0.92);
    ctx.drawImage(picture.canvas, b.x - half, b.y - half, half * 2, half * 2);
    ctx.globalAlpha = 1;
  }

  private draw(
    sprite: Sprite,
    foam: readonly Bubble[],
    index: number,
    time: number,
  ): void {
    const { ctx, half } = sprite;
    const b = foam[index];
    const scale = ctx.canvas.width / (half * 2);
    ctx.setTransform(1, 0, 0, 1, 0, 0);
    ctx.clearRect(0, 0, ctx.canvas.width, ctx.canvas.height);
    ctx.setTransform(
      scale,
      0,
      0,
      scale,
      (half - b.x) * scale,
      (half - b.y) * scale,
    );
    ctx.globalCompositeOperation = "lighter";
    paintBubble(ctx, { ...b, level: 1 }, outlineOf(foam, index, 3), time);
    sprite.x = b.x;
    sprite.y = b.y;
    sprite.time = time;
  }
}
