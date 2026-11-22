// Where translations live and which ones exist. Plain ESM on node built-ins,
// shared by the app (server code only) and the node scripts.
// docs/website-i18n.md describes the rules this module implements.
import { createHash } from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { DEFAULT_LOCALE, LOCALES, pageUrl } from "./config.mjs";

/** @typedef {import("./config.mjs").Locale} Locale */
/** @typedef {import("./config.mjs").SiteUrls} SiteUrls */

/**
 * @typedef {object} CanonicalTarget
 * @property {Locale} locale The locale whose site holds the canonical page.
 * @property {string} path Path of the canonical page without base path.
 */

/**
 * @typedef {object} RouteSource
 * @property {"document" | "page"} kind A Markdown document or a TSX page.
 * @property {string} file The English source that decides the translation
 *   status, relative to the project root: the Markdown file of a document, the
 *   `page.strings.ts` next to the `page.tsx` of a page.
 */

/** Directories that hold components, relative to the project root. */
const SOURCE_ROOTS = ["app", "src"];

/** Directory of the English Markdown content, relative to the project root. */
export const CONTENT_DIRECTORY = "content";

/**
 * Routes whose page only redirects. They are exported in every locale, are
 * in no sitemap and have no translation status.
 */
export const REDIRECT_ROUTES = Object.freeze([
  "/platform/continuous-integration",
]);

/**
 * The frontmatter keys a translated Markdown file supplies. Every other key
 * is read from the English file.
 */
export const TRANSLATED_FRONTMATTER_KEYS = Object.freeze([
  "title",
  "metaTitle",
  "description",
]);

const STRING_SET = /\.strings\.ts$/;
const HEADING_MARKER = /[ \t]*\{\/\*(?:\s*#[\w-]+)+\s*\*\/\}[ \t]*(?=\r?$)/gm;

/**
 * A Markdown text without the markers that carry the ids of its headings
 * (`## Setup {/* #setup *\/}`). Two texts that are equal without them render
 * the same page.
 *
 * @param {string} text
 */
export function withoutHeadingIds(text) {
  return text.replace(HEADING_MARKER, "");
}

/**
 * The string sets of the chrome every page shares. A build of a published
 * locale fails when one of them has no translation, so the chrome of that
 * locale is never English by accident.
 */
export const CHROME_STRING_SETS = Object.freeze([
  "app/layout.strings.ts",
  "app/manifest.strings.ts",
  "src/components/BlogSidebar.strings.ts",
  "src/components/DocPageMeta.strings.ts",
  "src/components/DocsPageActions.strings.ts",
  "src/components/DocsToolbar.strings.ts",
  "src/components/EditOnGitHub.strings.ts",
  "src/components/Footer.strings.ts",
  "src/components/GitHubStarButton.strings.ts",
  "src/components/Header.strings.ts",
  "src/components/HeadingTags.strings.ts",
  "src/components/InputChoiceTabs.strings.ts",
  "src/components/MobileDrawer.strings.ts",
  "src/components/MobileNav.strings.ts",
  "src/components/NotFoundContent.strings.ts",
  "src/components/PackageInstallation.strings.ts",
  "src/components/ProductSelector.strings.ts",
  "src/components/Search.strings.ts",
  "src/components/SidebarDrawer.strings.ts",
  "src/components/TableOfContents.strings.ts",
  "src/components/TocDrawer.strings.ts",
  "src/components/YouTubeVideo.strings.ts",
  "src/components/header/HeaderNav.strings.ts",
  "src/components/header/navData.strings.ts",
  "src/design-system/Admonition.strings.ts",
  "src/design-system/CodeBlock.strings.ts",
  "src/design-system/Typography.strings.ts",
  "src/helpers/site.strings.ts",
  "src/i18n/TranslationNotice.strings.ts",
]);

/**
 * Hash that a translation records of its English source: the first 16
 * hexadecimal digits of the SHA-256, with line endings normalized to LF.
 *
 * @param {string} text
 */
export function sourceHash(text) {
  return createHash("sha256")
    .update(text.replace(/\r\n/g, "\n"))
    .digest("hex")
    .slice(0, 16);
}

/**
 * Path of a string set's translation, next to the English file.
 *
 * @param {string} stringSet Path of the English string set.
 * @param {Locale} locale
 */
export function translatedStringSet(stringSet, locale) {
  return stringSet.replace(STRING_SET, `.strings.${locale}.ts`);
}

/**
 * Path of a content file's translation: the same relative path in the
 * `content-<locale>` tree. `null` for a file outside the content directory.
 *
 * @param {string} file Path of the English file, relative to the project root.
 * @param {Locale} locale
 */
export function translatedContentFile(file, locale) {
  const relative = path.posix.relative(CONTENT_DIRECTORY, file);
  return relative === "" || relative.startsWith("..")
    ? null
    : path.posix.join(`${CONTENT_DIRECTORY}-${locale}`, relative);
}

/**
 * A `structure.yaml` with the titles of its translation: the title of the
 * directory and the titles of the items, matched by `path`. A title the
 * translation does not have stays English, and a path the source does not
 * have is ignored.
 *
 * @template {{ title: string, items?: { path: string, title: string }[] }} T
 * @param {T} source The parsed English file.
 * @param {unknown} translation The parsed translation.
 * @returns {T}
 */
export function withTranslatedTitles(source, translation) {
  const isTitle = (value) => typeof value === "string" && value.trim() !== "";
  const items = Array.isArray(translation?.items) ? translation.items : [];
  const titles = new Map(
    items
      .filter((item) => isTitle(item?.title))
      .map((item) => [item.path, item.title]),
  );
  return {
    ...source,
    ...(isTitle(translation?.title) ? { title: translation.title } : {}),
    ...(source.items
      ? {
          items: source.items.map((item) =>
            titles.has(item.path)
              ? { ...item, title: titles.get(item.path) }
              : item,
          ),
        }
      : {}),
  };
}

/**
 * The files of the directories that hold components, as paths relative to
 * the project root with `/` separators, sorted.
 *
 * @param {string} projectRoot
 */
export function listSourceFiles(projectRoot) {
  const files = [];
  const pending = SOURCE_ROOTS.map((root) =>
    path.join(projectRoot, root),
  ).filter((root) => fs.existsSync(root));
  while (pending.length > 0) {
    const directory = pending.pop();
    for (const entry of fs.readdirSync(directory, { withFileTypes: true })) {
      const absolute = path.join(directory, entry.name);
      if (entry.isDirectory()) {
        pending.push(absolute);
      } else {
        files.push(
          path.relative(projectRoot, absolute).split(path.sep).join("/"),
        );
      }
    }
  }
  return files.sort();
}

/**
 * The English string sets under the project root, as paths relative to it
 * with `/` separators, sorted.
 *
 * @param {string} projectRoot
 */
export function listStringSets(projectRoot) {
  return listSourceFiles(projectRoot).filter((file) => STRING_SET.test(file));
}

/**
 * The chrome string sets that have no translation in `locale`. English is
 * the source and misses none.
 *
 * @param {Locale} locale
 * @param {string} projectRoot
 */
export function missingChromeStringSets(locale, projectRoot) {
  if (locale === DEFAULT_LOCALE) {
    return [];
  }
  return CHROME_STRING_SETS.filter(
    (stringSet) =>
      !fs.existsSync(
        path.join(projectRoot, translatedStringSet(stringSet, locale)),
      ),
  );
}

/**
 * The English source of a route: its Markdown document when the content tree
 * has one for the path, the string set of its `page.tsx` otherwise. `null`
 * when nothing renders the path.
 *
 * @param {string} routePath Path of the route without base path, e.g. `/pricing`.
 * @param {string} projectRoot
 * @returns {RouteSource | null}
 */
export function routeSource(routePath, projectRoot) {
  const segments = routePath.split("/").filter(Boolean);
  const exists = (file) =>
    fs.statSync(path.join(projectRoot, file), { throwIfNoEntry: false });

  if (segments.length > 0) {
    // A document is a file named after the route, the index of a directory
    // (docs), or a file named after its own directory (blog, comparison).
    const base = [CONTENT_DIRECTORY, ...segments].join("/");
    const document = [
      `${base}.md`,
      `${base}.mdx`,
      `${base}/index.md`,
      `${base}/index.mdx`,
      `${base}/${segments.at(-1)}.md`,
      `${base}/${segments.at(-1)}.mdx`,
    ].find((file) => exists(file)?.isFile());
    if (document) {
      return { kind: "document", file: document };
    }
  }

  const page = findPage(projectRoot, "app", segments);
  return page === null
    ? null
    : {
        kind: "page",
        file: `${path.posix.dirname(page)}/page.strings.ts`,
      };
}

/**
 * The `page.tsx` that renders the segments below a directory of `app/`.
 * Literal directories win over route groups, dynamic segments and catch-all
 * segments, in that order.
 *
 * @param {string} projectRoot
 * @param {string} directory
 * @param {string[]} segments
 * @returns {string | null}
 */
function findPage(projectRoot, directory, segments) {
  const entries = fs
    .readdirSync(path.join(projectRoot, directory), { withFileTypes: true })
    .filter((entry) => entry.isDirectory())
    .map((entry) => entry.name);
  const within = (names, rest) => {
    for (const name of names) {
      const page = findPage(projectRoot, `${directory}/${name}`, rest);
      if (page !== null) {
        return page;
      }
    }
    return null;
  };
  const groups = entries.filter((name) => /^\(.+\)$/.test(name));

  if (segments.length === 0) {
    const page = `${directory}/page.tsx`;
    return fs.existsSync(path.join(projectRoot, page))
      ? page
      : within(groups, segments);
  }

  const [head, ...rest] = segments;
  const catchAll = entries.find((name) => /^\[\.\.\..+\]$/.test(name));
  return (
    within(
      entries.filter((name) => name === head),
      rest,
    ) ??
    within(groups, segments) ??
    within(
      entries.filter((name) => /^\[[^.].*\]$/.test(name)),
      rest,
    ) ??
    (catchAll ? within([catchAll], []) : null)
  );
}

/**
 * Whether a build of `locale` renders the route in that language. English is
 * the source, so every route is translated there. In another locale a
 * document is translated when its file exists in the translated content tree,
 * and a page when the translation of its `page.strings.ts` exists.
 *
 * @param {string} routePath Path of the route without base path.
 * @param {Locale} locale
 * @param {string} projectRoot
 */
export function isTranslatedRoute(routePath, locale, projectRoot) {
  if (locale === DEFAULT_LOCALE) {
    return true;
  }
  const source = routeSource(routePath, projectRoot);
  if (source === null) {
    throw new Error(`No document or page renders the route "${routePath}".`);
  }
  const translation =
    source.kind === "document"
      ? translatedContentFile(source.file, locale)
      : translatedStringSet(source.file, locale);
  return fs.existsSync(path.join(projectRoot, translation));
}

/**
 * The page a route consolidates to in a build of `locale`. A route that is
 * not translated consolidates to the English page of its canonical target. A
 * translated route consolidates to its canonical target in its own locale
 * when that target is translated as well, and to itself otherwise.
 *
 * @param {string} routePath Path of the rendered route without base path.
 * @param {string} canonicalPath Path of the route the page consolidates to
 *   in the English site. It is `routePath` for a page that is its own
 *   canonical target.
 * @param {Locale} locale
 * @param {string} projectRoot
 * @returns {CanonicalTarget}
 */
export function canonicalTarget(routePath, canonicalPath, locale, projectRoot) {
  if (!isTranslatedRoute(routePath, locale, projectRoot)) {
    return { locale: DEFAULT_LOCALE, path: canonicalPath };
  }
  return {
    locale,
    path: isTranslatedRoute(canonicalPath, locale, projectRoot)
      ? canonicalPath
      : routePath,
  };
}

/**
 * The alternate-language links of a route, as absolute URLs by `hreflang`
 * value: one per locale and `x-default`, which is the English page. `null`
 * for a route that has none. A route has them when it is indexable and its
 * own canonical target, the deployment is indexed, and more than one
 * published locale renders it in its own language. Every site emits the same
 * links for a route.
 *
 * @param {string} routePath Path of the rendered route without base path.
 * @param {object} options
 * @param {SiteUrls} options.urls Base URL of each locale's site.
 * @param {boolean} options.noindex Whether the deployment opts out of
 *   indexing (`NEXT_PUBLIC_NOINDEX`).
 * @param {(routePath: string) => boolean} options.isIndexable Whether the
 *   inventory of indexable routes has the route.
 * @param {string} options.projectRoot
 * @returns {Record<string, string> | null}
 */
export function languageAlternates(
  routePath,
  { urls, noindex, isIndexable, projectRoot },
) {
  if (noindex) {
    return null;
  }
  const published = Object.keys(LOCALES).filter(
    (locale) => urls[locale] !== null,
  );
  if (published.length < 2) {
    return null;
  }
  const locales = published.filter((locale) =>
    isTranslatedRoute(routePath, locale, projectRoot),
  );
  if (locales.length < 2 || !isIndexable(routePath)) {
    return null;
  }
  return {
    ...Object.fromEntries(
      locales.map((locale) => [
        LOCALES[locale].languageTag,
        pageUrl(routePath, urls[locale]),
      ]),
    ),
    "x-default": pageUrl(routePath, urls[DEFAULT_LOCALE]),
  };
}
