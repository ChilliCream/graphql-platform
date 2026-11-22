import fs from "node:fs";
import path from "node:path";
import { RESTRICTED_NETWORK } from "@/src/i18n/locale";

export interface OptimizedVariant {
  w: number;
  path: string;
}
export interface OptimizedImage {
  width: number;
  height: number;
  formats: Partial<Record<"avif" | "webp", OptimizedVariant[]>>;
  /** Tiny base64 placeholder shown (blurred) until the full image loads. */
  blurDataURL?: string;
  /** Intrinsic dimensions of the blur placeholder image (for the blur SVG). */
  blurWidth?: number;
  blurHeight?: number;
  /** Self-hosted URL to render as the `<img>` src for remote (external) images. */
  fallbackSrc?: string;
  /** Dedicated 1200x630 JPEG share-card variant (og:image, RSS enclosures). */
  shareSrc?: string;
  /** Hash of the share encode settings used to produce `shareSrc` (cache key). */
  shareHash?: string;
}

let cache: Record<string, OptimizedImage> | null | undefined;

function load(): Record<string, OptimizedImage> | null {
  // In development, always render the original image from public/ so new or
  // changed images show up without running `optimize-images` first.
  if (process.env.NODE_ENV === "development") {
    return null;
  }
  if (cache !== undefined) {
    return cache;
  }
  try {
    const raw = fs.readFileSync(
      path.join(process.cwd(), "public/_optimized/manifest.json"),
      "utf8",
    );
    cache = JSON.parse(raw);
  } catch {
    cache = null; // dev / unoptimized / not generated yet
  }
  return cache ?? null;
}

/**
 * Resolves the image URL to embed in share-card metadata (og:image /
 * twitter:image, RSS enclosures). Returns the dedicated 1200x630 JPEG share
 * variant when the optimization pipeline generated one, or the original `src`
 * otherwise (development, external URLs, or image not in the manifest).
 */
export function getShareImageSrc(src: string): string {
  return getOptimizedImage(src)?.shareSrc ?? src;
}

export function getOptimizedImage(src: string): OptimizedImage | null {
  const m = load();
  if (!m || !src) {
    return null;
  }
  // Absolute URLs match the manifest key exactly (query strings are part of the
  // key, e.g. avatar `?v=4`); local paths still strip query/hash.
  const clean = /^https?:\/\//i.test(src) ? src : src.split(/[?#]/)[0];
  return m[clean] ?? selfHostedCopies(m).get(clean) ?? null;
}

let selfHosted: Map<string, OptimizedImage> | undefined;

/**
 * The remote images by the path of their self-hosted copy, which is how a
 * site on a restricted network names them (see `reachableImageSrc`).
 */
function selfHostedCopies(
  images: Record<string, OptimizedImage>,
): Map<string, OptimizedImage> {
  selfHosted ??= new Map(
    Object.values(images).flatMap((image) =>
      image.fallbackSrc ? [[image.fallbackSrc, image] as const] : [],
    ),
  );
  return selfHosted;
}

/**
 * `src` of the image that stands in for a remote image without a self-hosted
 * copy on a site on a restricted network: a neutral fill that scales to the
 * box of the image it replaces.
 */
export const IMAGE_PLACEHOLDER_SRC =
  "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 1 1' preserveAspectRatio='none'%3E%3Crect width='1' height='1' fill='%23f5f1ea' fill-opacity='.08'/%3E%3C/svg%3E";

/**
 * `src` of an image as this build's site names it, in markup and in data. A
 * remote image is its self-hosted copy on a site on a restricted network, or
 * `IMAGE_PLACEHOLDER_SRC` there when the image pipeline produced none. Every
 * other image is `src` itself.
 */
export function reachableImageSrc(src: string): string {
  if (!RESTRICTED_NETWORK || !/^https?:\/\//i.test(src)) {
    return src;
  }
  return getOptimizedImage(src)?.fallbackSrc ?? IMAGE_PLACEHOLDER_SRC;
}
