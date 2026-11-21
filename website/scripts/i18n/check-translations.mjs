#!/usr/bin/env node
// Reports the state of every translation and fails for the ones a build
// must not use:
//
//   node scripts/i18n/check-translations.mjs
//
// Missing and stale translations are listed and do not fail: English is
// shown for a missing one, and a stale one stays in use. A malformed or
// orphaned translation exits 1. docs/website-i18n.md defines both.
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { fileURLToPath, pathToFileURL } from "node:url";
import matter from "gray-matter";
import { load } from "js-yaml";
import { DEFAULT_LOCALE, LOCALES } from "../../src/i18n/config.mjs";
import { richTextProblem } from "../../src/i18n/richText.ts";
import {
  CONTENT_DIRECTORY,
  REDIRECT_ROUTES,
  TRANSLATED_FRONTMATTER_KEYS,
  listSourceFiles,
  listStringSets,
  routeSource,
  sourceHash,
  translatedContentFile,
  translatedStringSet,
} from "../../src/i18n/translations.mjs";
import { listAnchors, listHeadings, resolveLinks } from "./headings.mjs";

/** @typedef {import("../../src/i18n/config.mjs").Locale} Locale */

/**
 * @typedef {object} Translation
 * @property {"stringSet" | "document" | "structure"} kind
 * @property {string} source The English file, relative to the project root.
 * @property {string} translation Path of its translation.
 * @property {"current" | "stale" | "missing"} state
 * @property {string[]} missingAnchors For a stale document, the anchors of
 *   its source that it lacks.
 */

/**
 * @typedef {object} TranslationReport
 * @property {Translation[]} translations Every English source with the state
 *   of its translation.
 * @property {number} untranslated Number of strings marked `// untranslated`.
 * @property {string[]} pagesWithoutStrings The `page.tsx` files of TSX routes
 *   that have no `page.strings.ts` yet.
 * @property {{ file: string, message: string }[]} errors What is malformed or
 *   orphaned. Empty when every translation can be used.
 */

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

const HASH = /^[0-9a-f]{16}$/;
const HASH_LINE = /^\/\/ sourceHash: ([0-9a-f]{16})\r?\n/;
const UNTRANSLATED = /\/\/ untranslated[ \t]*$/gm;
const HEADING_MARKER = /[ \t]*\{\/\*(?:\s*#[\w-]+)+\s*\*\/\}[ \t]*$/gm;
const SHARE_CARD_OF_PAGE = /\bcreatePageShareCardImage\(/;

const isText = (value) => typeof value === "string" && value.trim() !== "";

/**
 * The files below a directory of the project, as paths relative to the
 * project root with `/` separators, sorted. Empty when there is none.
 *
 * @param {string} projectRoot
 * @param {string} directory
 */
function listFiles(projectRoot, directory) {
  const absolute = path.join(projectRoot, directory);
  if (!fs.existsSync(absolute)) {
    return [];
  }
  return fs
    .readdirSync(absolute, { recursive: true, withFileTypes: true })
    .filter((entry) => entry.isFile())
    .map((entry) =>
      path
        .relative(projectRoot, path.join(entry.parentPath, entry.name))
        .split(path.sep)
        .join("/"),
    )
    .sort();
}

/**
 * The strings of a string set by the path of their keys, e.g. `links.terms`.
 *
 * @param {unknown} strings
 * @param {string} prefix
 * @returns {[string, unknown][]}
 */
function flatten(strings, prefix = "") {
  return Object.entries(strings).flatMap(([key, value]) =>
    value !== null && typeof value === "object" && !Array.isArray(value)
      ? flatten(value, `${prefix}${key}.`)
      : [[`${prefix}${key}`, value]],
  );
}

/**
 * The default export of a string set. The hash of the text is part of the
 * URL, so a file that changed is loaded again.
 *
 * @param {string} file Absolute path.
 * @param {string} text
 */
async function loadStrings(file, text) {
  const { default: strings } = await import(
    `${pathToFileURL(file).href}?${sourceHash(text)}`
  );
  return strings;
}

/**
 * Checks the translations of one locale.
 *
 * @param {string} projectRoot
 * @param {Locale} locale
 * @returns {Promise<TranslationReport>}
 */
export async function checkTranslations(projectRoot, locale) {
  /** @type {TranslationReport} */
  const report = {
    translations: [],
    untranslated: 0,
    pagesWithoutStrings: [],
    errors: [],
  };
  const read = (file) => fs.readFileSync(path.join(projectRoot, file), "utf8");
  const exists = (file) => fs.existsSync(path.join(projectRoot, file));
  const fail = (file, message) => report.errors.push({ file, message });
  const sourceFiles = listSourceFiles(projectRoot);

  for (const source of listStringSets(projectRoot)) {
    const translation = translatedStringSet(source, locale);
    if (!exists(translation)) {
      report.translations.push(status("stringSet", source, "missing"));
      continue;
    }
    const english = read(source);
    const text = read(translation);
    const recorded = HASH_LINE.exec(text)?.[1];
    if (recorded === undefined) {
      fail(
        translation,
        "The first line is not `// sourceHash: <hash>`. npm run i18n:start writes it, never write it by hand.",
      );
    }
    report.translations.push(
      status(
        "stringSet",
        source,
        recorded === sourceHash(english) ? "current" : "stale",
      ),
    );
    report.untranslated += text.match(UNTRANSLATED)?.length ?? 0;

    let strings;
    let translated;
    try {
      strings = new Map(
        flatten(await loadStrings(path.join(projectRoot, source), english)),
      );
      translated = new Map(
        flatten(await loadStrings(path.join(projectRoot, translation), text)),
      );
    } catch (error) {
      fail(translation, `The string set cannot be loaded: ${error.message}`);
      continue;
    }
    for (const key of strings.keys()) {
      if (!translated.has(key)) {
        fail(
          translation,
          `Lacks the key "${key}" of its source. Run npm run i18n:sync -- ${source}`,
        );
      }
    }
    for (const [key, value] of translated) {
      if (!strings.has(key)) {
        fail(
          translation,
          `Has the key "${key}" that its source does not have. Run npm run i18n:sync -- ${source}`,
        );
      } else if (typeof value !== "string") {
        fail(translation, `"${key}" is not a string.`);
      } else if (typeof strings.get(key) === "string") {
        const problem = richTextProblem(strings.get(key), value);
        if (problem !== null) {
          fail(translation, `"${key}": ${problem}.`);
        }
      }
    }
  }

  const suffix = `.${locale}.ts`;
  for (const file of sourceFiles.filter((name) => name.endsWith(suffix))) {
    const source = `${file.slice(0, -suffix.length)}.ts`;
    if (translatedStringSet(source, locale) !== file) {
      fail(
        file,
        `Only string sets carry the suffix ${suffix}. A build of ${locale} would load this file in place of ${path.posix.basename(source)}.`,
      );
    } else if (!exists(source)) {
      fail(
        file,
        `Orphaned: ${source} does not exist. Move the translation with its source or remove it.`,
      );
    }
  }

  for (const page of sourceFiles.filter((file) => /\/page\.tsx$/.test(file))) {
    const directory = path.posix.dirname(page);
    if (!exists(`${directory}/page.strings.ts`)) {
      if (rendersTsxRoute(page, projectRoot)) {
        report.pagesWithoutStrings.push(page);
      }
    } else if (
      exists(`${directory}/opengraph-image.tsx`) &&
      SHARE_CARD_OF_PAGE.test(read(`${directory}/opengraph-image.tsx`))
    ) {
      fail(
        `${directory}/opengraph-image.tsx`,
        "Reads the title of ./page, which comes from a string set and is not English in every build. Name the English title with createSectionShareCardImage.",
      );
    }
  }

  const content = listFiles(projectRoot, CONTENT_DIRECTORY);
  for (const source of content.filter((file) => /\.mdx?$/.test(file))) {
    const translation = translatedContentFile(source, locale);
    if (!exists(translation)) {
      report.translations.push(status("document", source, "missing"));
      continue;
    }
    report.translations.push(
      await checkDocument(source, translation, {
        projectRoot,
        english: read(source),
        text: read(translation),
        fail,
      }),
    );
  }

  for (const source of content.filter(
    (file) => path.posix.basename(file) === "structure.yaml",
  )) {
    const translation = translatedContentFile(source, locale);
    if (!exists(translation)) {
      report.translations.push(status("structure", source, "missing"));
      continue;
    }
    const english = read(source);
    let translated;
    try {
      const parsed = load(read(translation));
      // Anything but a mapping is a translation without any key.
      translated = parsed !== null && typeof parsed === "object" ? parsed : {};
    } catch (error) {
      fail(translation, `The file cannot be read: ${error.message}`);
    }
    const current = translated?.sourceHash === sourceHash(english);
    report.translations.push(
      status("structure", source, current ? "current" : "stale"),
    );
    if (translated === undefined) {
      continue;
    }
    if (
      typeof translated.sourceHash !== "string" ||
      !HASH.test(translated.sourceHash)
    ) {
      fail(translation, hashProblem(translated.sourceHash));
    }
    if (!isText(translated.title)) {
      fail(translation, '"title" is not a non-empty string.');
    }
    if (current) {
      const paths = (load(english)?.items ?? []).map((item) => item.path);
      const items = Array.isArray(translated.items) ? translated.items : [];
      for (const item of items) {
        if (!paths.includes(item?.path)) {
          fail(
            translation,
            `Has the path "${item?.path}" that its source does not have.`,
          );
        }
      }
    }
  }

  const translatedTree = `${CONTENT_DIRECTORY}-${locale}`;
  for (const file of listFiles(projectRoot, translatedTree)) {
    const relative = path.posix.relative(translatedTree, file);
    // Files at the top of the tree are not content: the glossary lives there.
    if (!relative.includes("/")) {
      continue;
    }
    const source = `${CONTENT_DIRECTORY}/${relative}`;
    if (!exists(source)) {
      fail(
        file,
        `Orphaned: ${source} does not exist. Move the translation with its source (git mv in both trees) or remove it.`,
      );
    }
  }

  return report;

  /** @returns {Translation} */
  function status(kind, source, state) {
    return {
      kind,
      source,
      translation:
        kind === "stringSet"
          ? translatedStringSet(source, locale)
          : translatedContentFile(source, locale),
      state,
      missingAnchors: [],
    };
  }
}

/**
 * Checks the translation of a Markdown file against its English source.
 *
 * @param {string} source
 * @param {string} translation
 * @param {object} context
 * @param {string} context.projectRoot
 * @param {string} context.english Text of the English file.
 * @param {string} context.text Text of the translation.
 * @param {(file: string, message: string) => void} context.fail
 * @returns {Promise<Translation>}
 */
async function checkDocument(
  source,
  translation,
  { projectRoot, english, text, fail },
) {
  /** @type {Translation} */
  const result = {
    kind: "document",
    source,
    translation,
    state: "stale",
    missingAnchors: [],
  };
  const englishFile = matter(english);
  let file;
  try {
    file = matter(text);
  } catch (error) {
    fail(translation, `The frontmatter cannot be read: ${error.message}`);
    return result;
  }

  const { sourceHash: recorded, ...frontmatter } = file.data;
  if (typeof recorded !== "string" || !HASH.test(recorded)) {
    fail(translation, hashProblem(recorded));
  }
  result.state = recorded === sourceHash(english) ? "current" : "stale";
  for (const [key, value] of Object.entries(frontmatter)) {
    if (!TRANSLATED_FRONTMATTER_KEYS.includes(key)) {
      fail(
        translation,
        `The frontmatter key "${key}" is read from the English file. A translation carries only ${TRANSLATED_FRONTMATTER_KEYS.join(", ")} and sourceHash.`,
      );
    } else if (!isText(value)) {
      fail(translation, `"${key}" is not a non-empty string.`);
    }
  }
  if ("title" in englishFile.data && !("title" in frontmatter)) {
    fail(translation, 'Lacks the "title" its source has.');
  }

  const withoutMarkers = (body) =>
    body.replace(/\r\n/g, "\n").replace(HEADING_MARKER, "").trim();
  if (
    withoutMarkers(file.content) !== "" &&
    withoutMarkers(file.content) === withoutMarkers(englishFile.content)
  ) {
    fail(
      translation,
      "The body is the English body. Translate it or remove the file.",
    );
  }

  // The same failure of the compiler reaches every reader of the body.
  const reported = new Set();
  const failOnce = (message) => {
    if (!reported.has(message)) {
      reported.add(message);
      fail(translation, message);
    }
  };

  let anchors = null;
  try {
    anchors = await listAnchors(file.content, { translation: true });
  } catch (error) {
    failOnce(error.message);
  }

  let headings = null;
  try {
    headings = await listHeadings(englishFile.content);
  } catch (error) {
    fail(source, error.message);
  }
  if (headings !== null) {
    const unpinned = headings.filter((heading) => !heading.explicit);
    if (unpinned.length > 0) {
      fail(
        source,
        `Has a translation, and these headings have no id: ${unpinned.map((heading) => `"${heading.text}"`).join(", ")}. Run npm run i18n:pin -- ${source}`,
      );
    }
    if (anchors !== null) {
      const missing = headings
        .flatMap(({ id, aliases }) => [id, ...aliases])
        .filter((anchor) => !anchors.includes(anchor));
      if (result.state === "stale") {
        result.missingAnchors = missing;
      } else if (missing.length > 0) {
        fail(
          translation,
          `Lacks the anchors ${missing.map((anchor) => `#${anchor}`).join(" ")} of its source. A translated heading ends with the marker of its English heading.`,
        );
      }
    }
  }

  try {
    await resolveLinks(file.content, {
      sourcePath: path.join(projectRoot, source),
      projectRoot,
      translation: true,
    });
  } catch (error) {
    if (!reported.has(error.message)) {
      fail(
        translation,
        `${error.message}. Paths are the same in both trees: repair this one in ${source} and in ${translation}.`,
      );
    }
  }

  return result;
}

/**
 * Whether a `page.tsx` renders a route that is not a Markdown document and
 * does not only redirect. A page with a dynamic segment counts, because it
 * can render both.
 *
 * @param {string} page Path of the `page.tsx`, relative to the project root.
 * @param {string} projectRoot
 */
function rendersTsxRoute(page, projectRoot) {
  const segments = page
    .split("/")
    .slice(1, -1)
    .filter((segment) => !/^\(.+\)$/.test(segment));
  if (segments.some((segment) => segment.startsWith("["))) {
    return true;
  }
  const route = `/${segments.join("/")}`;
  return (
    !REDIRECT_ROUTES.includes(route) &&
    routeSource(route, projectRoot)?.kind !== "document"
  );
}

function hashProblem(value) {
  return `"sourceHash" is ${value === undefined ? "missing" : `${JSON.stringify(value)}, not the 16-digit hash of the source`}. npm run i18n:start writes it, never write it by hand.`;
}

/**
 * The report as the lines the command prints.
 *
 * @param {TranslationReport} report
 * @param {Locale} locale
 * @returns {string[]}
 */
export function formatReport(report, locale) {
  const lines = [];
  const count = (kind, state) =>
    report.translations.filter(
      (entry) => entry.kind === kind && entry.state === state,
    ).length;
  const summary = (kind) =>
    `${count(kind, "current")} current, ${count(kind, "stale")} stale, ${count(kind, "missing")} missing`;

  lines.push(
    `[i18n] Translations for ${locale}`,
    `  String sets:     ${summary("stringSet")}, ${report.untranslated} strings marked untranslated`,
    `  Markdown files:  ${summary("document")}`,
    `  structure.yaml:  ${summary("structure")}`,
    `  Pages without page.strings.ts: ${report.pagesWithoutStrings.length}`,
  );

  const stale = report.translations.filter((entry) => entry.state === "stale");
  if (stale.length > 0) {
    lines.push(
      "",
      "Stale: the source changed. The translation stays in use, npm run i18n:start -- <source> starts its update.",
      ...stale.map(
        ({ source, missingAnchors }) =>
          `  ${source}${missingAnchors.length > 0 ? ` (lacks the anchors ${missingAnchors.map((anchor) => `#${anchor}`).join(" ")})` : ""}`,
      ),
    );
  }
  const missing = report.translations.filter(
    (entry) => entry.state === "missing",
  );
  if (missing.length > 0) {
    lines.push(
      "",
      "Missing: English is shown.",
      ...missing.map(({ source }) => `  ${source}`),
    );
  }
  if (report.pagesWithoutStrings.length > 0) {
    lines.push(
      "",
      "Pages without page.strings.ts: their copy is not extracted yet.",
      ...report.pagesWithoutStrings.map((page) => `  ${page}`),
    );
  }
  if (report.errors.length > 0) {
    lines.push(
      "",
      "Malformed or orphaned: a build must not use these.",
      ...report.errors.map(({ file, message }) => `  ${file}: ${message}`),
    );
  }
  return lines;
}

if (
  process.argv[1] &&
  import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href
) {
  for (const locale of Object.keys(LOCALES)) {
    if (locale === DEFAULT_LOCALE) {
      continue;
    }
    const report = await checkTranslations(PROJECT_ROOT, locale);
    console.log(formatReport(report, locale).join("\n"));
    if (report.errors.length > 0) {
      console.error(
        `[i18n] ${report.errors.length} problem(s) in the translations for ${locale}.`,
      );
      process.exitCode = 1;
    }
  }
}
