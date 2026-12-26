/** Soap-film hues, in the order the film cycles through them. */
export const FILM = ["#5eead4", "#4cc9ee", "#8fa8f8", "#cba1ec"] as const;

export const OK = "#5eead4";
export const BAD = "#ff6b74";
export const STOPPED = "#8ba0bc";

/** The film hues as a headline gradient. */
export const FILM_GRADIENT = `linear-gradient(95deg, ${FILM.join(", ")})`;

export type Rgb = readonly [number, number, number];

export function toRgb(hex: string): Rgb {
  const n = parseInt(hex.slice(1), 16);
  return [(n >> 16) & 255, (n >> 8) & 255, n & 255];
}

export function mix(a: Rgb, b: Rgb, t: number): Rgb {
  return [
    a[0] + (b[0] - a[0]) * t,
    a[1] + (b[1] - a[1]) * t,
    a[2] + (b[2] - a[2]) * t,
  ];
}

export function rgba([r, g, b]: Rgb, alpha: number): string {
  return `rgba(${r | 0},${g | 0},${b | 0},${alpha.toFixed(3)})`;
}

const FILM_RGB = FILM.map(toRgb);

/** Film color at `phase`; the hues repeat for every whole number. */
export function filmColor(phase: number): Rgb {
  const p = (phase - Math.floor(phase)) * FILM_RGB.length;
  const i = Math.floor(p);
  return mix(
    FILM_RGB[i % FILM_RGB.length],
    FILM_RGB[(i + 1) % FILM_RGB.length],
    p - i,
  );
}
