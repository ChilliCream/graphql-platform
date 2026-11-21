import "server-only";
import fs from "node:fs";
import path from "node:path";
import { toAbsoluteUrl } from "@/src/helpers/siteUrl";
import { DEFAULT_LOCALE, LOCALES } from "./config.mjs";
import { LANGUAGE_TAG, languageAttribute, LOCALE, SITE } from "./locale";
import {
  canonicalTarget,
  isTranslatedRoute,
  translatedContentFile,
} from "./translations.mjs";

interface RouteAlternatesOptions {
  /**
   * Path of the route the page consolidates to in the English site. Defaults
   * to the rendered route.
   */
  readonly canonicalPath?: string;
}

/**
 * Whether this build renders the route in its own language. Always true in
 * the English build. `routePath` is the path without base path, e.g.
 * `/pricing`. Throws for a path that no document or page renders.
 */
export function isTranslated(routePath: string): boolean {
  return isTranslatedRoute(routePath, LOCALE, process.cwd());
}

/**
 * The `alternates` metadata of a page. `routePath` is the rendered route and
 * decides the status. A route that is not translated consolidates to the
 * English page, a translated one to the page of this build's site.
 */
export function routeAlternates(
  routePath: string,
  { canonicalPath = routePath }: RouteAlternatesOptions = {},
): { canonical: string } {
  const target = canonicalTarget(
    routePath,
    canonicalPath,
    LOCALE,
    process.cwd(),
  );
  return {
    canonical: toAbsoluteUrl(
      target.path,
      target.locale === LOCALE ? SITE.url : SITE.urls.en,
    ),
  };
}

/**
 * Language tag of the document or page a route renders in this build: the
 * tag of the build's locale when the route is translated, the English tag
 * otherwise.
 */
export function routeLanguageTag(routePath: string): string {
  return isTranslated(routePath)
    ? LANGUAGE_TAG
    : LOCALES[DEFAULT_LOCALE].languageTag;
}

/**
 * The `lang` attribute of an element that renders an item of a list, to
 * spread onto it: the language of the route the item links to. Empty in the
 * English build, where no attribute is rendered.
 */
export function routeLanguage(routePath: string): { lang?: string } {
  return languageAttribute(
    LOCALE === DEFAULT_LOCALE ? undefined : routeLanguageTag(routePath),
  );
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
