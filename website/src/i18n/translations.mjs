// Which translations a build uses. Plain ESM on node built-ins, shared by
// next.config.ts, the app and the node scripts. docs/website-i18n.md describes
// the rules this module implements.
import { createHash } from "node:crypto";
import fs from "node:fs";
import path from "node:path";

/** @typedef {import("./config.mjs").Locale} Locale */

/**
 * @typedef {object} StringSetStatus
 * @property {string} file Path of the English string set.
 * @property {string[]} owners `"chrome"` and the page routes that reach the
 *   set. A set has one owner, more than one is a conflict.
 * @property {boolean} fresh Whether its translation exists and records the
 *   hash of the current English file.
 */

/**
 * @typedef {object} PageRouteStatus
 * @property {string} file Path of the route's `page.tsx`.
 * @property {string[]} stringSets The string sets the route reaches.
 * @property {boolean} translated Whether the route's body is translated.
 * @property {string[]} blockers What keeps the route from being translated.
 */

/**
 * @typedef {object} StringSetAnalysis
 * @property {StringSetStatus[]} stringSets
 * @property {PageRouteStatus[]} routes
 * @property {string[]} live The string sets a build replaces with their
 *   translation.
 */

/** Directories that hold components, relative to the project root. */
const SOURCE_ROOTS = ["app", "src"];

const STRING_SET = /\.strings\.ts$/;
const SOURCE_HASH = /^\/\/ sourceHash: ([0-9a-f]{16})\r?\n/;
const MODULE_SUFFIXES = [
  "",
  ".ts",
  ".tsx",
  ".mjs",
  ".js",
  "/index.ts",
  "/index.tsx",
];
const IMPORT_FROM =
  /\b(?:import|export)\s+(type\s+)?[^;'"]*?\bfrom\s*["']([^"']+)["']/g;
const IMPORT_ONLY = /\bimport\s*\(?\s*["']([^"']+)["']/g;

/** Owner of the copy every page shares: layouts, 404 and templates. */
export const CHROME = "chrome";

/**
 * Route files that render a document or a list of documents. Their own copy
 * is the template around that body, which is chrome.
 */
export const TEMPLATE_ROUTE_FILES = Object.freeze([
  /^app\/docs\/\[\.\.\.slug\]\/page\.tsx$/,
  /^app\/(?:blog|comparison)\/(?:\[\.\.\.slug\]\/)?page\.tsx$/,
  /^app\/blog\/tags\/\[tag\]\/(?:\[page\]\/)?page\.tsx$/,
  /^app\/videos\/(?:\[slug\]\/)?page\.tsx$/,
  /^app\/\(content\)\/(?:legal|licensing)\/[^/]+\/page\.tsx$/,
]);

/**
 * Page routes that are translated together with another page route, because
 * they render its body or its data. The key is a member, the value the route
 * that owns the group's string sets and decides its translation status.
 */
export const ROUTE_GROUPS = Object.freeze({
  "app/(content)/benchmarks/graphql-federation/burst-traffic/page.tsx":
    "app/(content)/benchmarks/graphql-federation/page.tsx",
  "app/(content)/benchmarks/graphql-federation/synthetic/page.tsx":
    "app/(content)/benchmarks/graphql-federation/page.tsx",
});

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
 * The files under the source roots that match, as paths relative to the
 * project root with `/` separators, sorted.
 *
 * @param {string} projectRoot
 * @param {(name: string) => boolean} matches
 */
function listSourceFiles(projectRoot, matches) {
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
      } else if (matches(entry.name)) {
        files.push(
          path.relative(projectRoot, absolute).split(path.sep).join("/"),
        );
      }
    }
  }
  return files.sort();
}

/**
 * The English string sets under the project root.
 *
 * @param {string} projectRoot
 */
export function listStringSets(projectRoot) {
  return listSourceFiles(projectRoot, (name) => STRING_SET.test(name));
}

/**
 * Whether the translation of a string set exists and its first line,
 * `// sourceHash: <hash>`, records the hash of the current English file.
 *
 * @param {string} stringSet
 * @param {Locale} locale
 * @param {string} projectRoot
 */
export function isFreshStringSet(stringSet, locale, projectRoot) {
  const translation = path.join(
    projectRoot,
    translatedStringSet(stringSet, locale),
  );
  if (!fs.existsSync(translation)) {
    return false;
  }
  const recorded = SOURCE_HASH.exec(fs.readFileSync(translation, "utf8"));
  const source = fs.readFileSync(path.join(projectRoot, stringSet), "utf8");
  return recorded !== null && recorded[1] === sourceHash(source);
}

/**
 * The modules a file imports at runtime, as project-relative paths. Type
 * imports and packages are left out.
 *
 * @param {string} projectRoot
 * @param {string} file
 */
function importedModules(projectRoot, file) {
  const text = fs.readFileSync(path.join(projectRoot, file), "utf8");
  const specifiers = [
    ...[...text.matchAll(IMPORT_FROM)]
      .filter((match) => match[1] === undefined)
      .map((match) => match[2]),
    ...[...text.matchAll(IMPORT_ONLY)].map((match) => match[1]),
  ];

  const modules = [];
  for (const specifier of specifiers) {
    const base = specifier.startsWith("@/")
      ? specifier.slice(2)
      : specifier.startsWith(".")
        ? path.posix.join(path.posix.dirname(file), specifier)
        : null;
    const resolved =
      base === null
        ? undefined
        : MODULE_SUFFIXES.map((suffix) => `${base}${suffix}`).find(
            (candidate) =>
              fs
                .statSync(path.join(projectRoot, candidate), {
                  throwIfNoEntry: false,
                })
                ?.isFile(),
          );
    if (resolved) {
      modules.push(resolved);
    }
  }
  return modules;
}

/**
 * Who owns each string set, which translations are fresh and which page
 * routes are translated.
 *
 * Owners are the chrome (every `layout.tsx`, `not-found.tsx` and template
 * route file) and each page route or route group (every other `page.tsx`).
 * An owner reaches a string set through the static imports of its files. A
 * string set has one owner: a component that is rendered by several owners
 * takes its copy as props instead of importing a string set.
 *
 * A chrome set is live when it is fresh. A page route is translated when
 * `page.strings.ts` sits next to its `page.tsx` and every string set it
 * reaches is its own and fresh. Its sets are live exactly then, so a route's
 * body is rendered from one language.
 *
 * @param {Locale} locale
 * @param {string} projectRoot
 * @returns {StringSetAnalysis}
 */
export function analyzeStringSets(locale, projectRoot) {
  const imports = new Map();
  const reach = (root) => {
    const found = new Set();
    const seen = new Set([root]);
    const pending = [root];
    while (pending.length > 0) {
      const file = pending.pop();
      if (!imports.has(file)) {
        imports.set(file, importedModules(projectRoot, file));
      }
      for (const imported of imports.get(file)) {
        if (STRING_SET.test(imported)) {
          found.add(imported);
        } else if (
          !seen.has(imported) &&
          !/\.strings\.[^/]+\.ts$/.test(imported)
        ) {
          seen.add(imported);
          pending.push(imported);
        }
      }
    }
    return found;
  };

  const routeFiles = listSourceFiles(
    projectRoot,
    (name) => name === "page.tsx",
  ).filter((file) => file.startsWith("app/"));
  const isTemplate = (file) =>
    TEMPLATE_ROUTE_FILES.some((pattern) => pattern.test(file));
  const chromeRoots = [
    ...listSourceFiles(
      projectRoot,
      (name) => name === "layout.tsx" || name === "not-found.tsx",
    ).filter((file) => file.startsWith("app/")),
    ...routeFiles.filter(isTemplate),
  ];

  /** @type {Map<string, Set<string>>} */
  const owners = new Map(
    listStringSets(projectRoot).map((stringSet) => [stringSet, new Set()]),
  );
  const own = (stringSet, owner) => {
    owners.set(stringSet, (owners.get(stringSet) ?? new Set()).add(owner));
  };
  for (const root of chromeRoots) {
    for (const stringSet of reach(root)) {
      own(stringSet, CHROME);
    }
  }
  /** @type {Map<string, Set<string>>} */
  const routeSets = new Map();
  for (const file of routeFiles.filter((route) => !isTemplate(route))) {
    const owner = ROUTE_GROUPS[file] ?? file;
    const sets = routeSets.get(owner) ?? new Set();
    for (const stringSet of reach(file)) {
      sets.add(stringSet);
      own(stringSet, owner);
    }
    routeSets.set(owner, sets);
  }

  const fresh = new Map(
    [...owners.keys()].map((stringSet) => [
      stringSet,
      isFreshStringSet(stringSet, locale, projectRoot),
    ]),
  );

  const routes = [...routeSets].map(([file, sets]) => {
    const marker = `${path.posix.dirname(file)}/page.strings.ts`;
    const blockers = [
      ...(sets.has(marker) ? [] : [`${marker} does not exist`]),
      ...[...sets].flatMap((stringSet) => {
        const others = [...owners.get(stringSet)].filter(
          (owner) => owner !== file,
        );
        if (others.length > 0) {
          return [`${stringSet} is also used by ${others.join(", ")}`];
        }
        return fresh.get(stringSet)
          ? []
          : [`${stringSet} has no fresh translation`];
      }),
    ];
    return {
      file,
      stringSets: [...sets].sort(),
      translated: blockers.length === 0,
      blockers,
    };
  });
  const translatedRoutes = new Set(
    routes.filter((route) => route.translated).map((route) => route.file),
  );

  const stringSets = [...owners].map(([file, setOwners]) => ({
    file,
    owners: [...setOwners].sort(),
    fresh: fresh.get(file),
  }));

  return {
    stringSets,
    routes: routes.sort((left, right) => left.file.localeCompare(right.file)),
    live: stringSets
      .filter(
        (stringSet) =>
          stringSet.fresh &&
          (stringSet.owners.includes(CHROME) ||
            (stringSet.owners.length === 1 &&
              translatedRoutes.has(stringSet.owners[0]))),
      )
      .map((stringSet) => stringSet.file),
  };
}

/**
 * The English string sets a build of `locale` replaces with their
 * translation. A build never uses a translation that is not in this list.
 *
 * @param {Locale} locale
 * @param {string} projectRoot
 */
export function liveStringSets(locale, projectRoot) {
  return analyzeStringSets(locale, projectRoot).live;
}
