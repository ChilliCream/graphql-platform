import "server-only";
import fs from "node:fs";
import path from "node:path";
import { toAbsoluteUrl } from "@/src/helpers/siteUrl";
import { DEFAULT_LOCALE } from "./config.mjs";
import { LOCALE, SITE } from "./locale";
import { isTranslatedRoute, translatedContentFile } from "./translations.mjs";

/**
 * Whether this build renders the route in its own language. Always true in
 * the English build. `routePath` is the path without base path, e.g.
 * `/pricing`. Throws for a path that no document or page renders.
 */
export function isTranslated(routePath: string): boolean {
  return isTranslatedRoute(routePath, LOCALE, process.cwd());
}

/**
 * Canonical URL of a route: its own URL when it is translated, the URL of the
 * English page otherwise.
 */
export function canonicalUrl(routePath: string): string {
  return isTranslated(routePath)
    ? toAbsoluteUrl(routePath)
    : toAbsoluteUrl(routePath, SITE.urls.en);
}

/**
 * Absolute path of the translation of an English content file in this
 * build's locale, or `null` when there is none.
 */
export function translatedFile(absolutePath: string): string | null {
  if (LOCALE === DEFAULT_LOCALE) {
    return null;
  }
  const translation = translatedContentFile(
    path.relative(process.cwd(), absolutePath).split(path.sep).join("/"),
    LOCALE,
  );
  if (translation === null) {
    return null;
  }
  const file = path.join(process.cwd(), translation);
  return fs.existsSync(file) ? file : null;
}
