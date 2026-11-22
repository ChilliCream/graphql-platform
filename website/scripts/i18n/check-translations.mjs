#!/usr/bin/env node
// Reports the state of every translation and fails for the ones a build
// must not use:
//
//   node scripts/i18n/check-translations.mjs [--json] [<file>...]
//
// Missing and stale translations are listed and do not fail: English is
// shown for a missing one, and a stale one stays in use. A malformed or
// orphaned translation exits 1. docs/website-i18n.md defines both.
//
// With files, English sources or translations, the report and the exit code
// cover those files only, which is what a task checks in a checkout that it
// shares with other tasks. `--json` prints the report as JSON, with the
// number of words of each source, for tools that split the work.
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { fileURLToPath, pathToFileURL } from "node:url";
import matter from "gray-matter";
import { load } from "js-yaml";
import { DEFAULT_LOCALE, LOCALES } from "../../src/i18n/config.mjs";
import { estimateReadingTime } from "../../src/helpers/readingTime.ts";
import { richTextProblem } from "../../src/i18n/richText.ts";
import { pageRoutes } from "../../src/i18n/routes.mjs";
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
  withoutHeadingIds,
} from "../../src/i18n/translations.mjs";
import { npmCommand } from "./commands.mjs";
import {
  headingAnchors,
  listAnchors,
  listHeadings,
  listStructure,
  resolveLinks,
} from "./headings.mjs";
import {
  flatten,
  isNested,
  isTypedAgainstSource,
  loadStrings,
  stringSetProblem,
} from "./string-set.mjs";

/** @typedef {import("../../src/i18n/config.mjs").Locale} Locale */

/**
 * @typedef {object} Translation
 * @property {"stringSet" | "document" | "structure"} kind
 * @property {string} source The English file, relative to the project root.
 * @property {string} translation Path of its translation.
 * @property {"current" | "stale" | "missing"} state
 * @property {number} words Number of words of the English source that a
 *   translator reads: the body of a document without its code, the strings
 *   of a string set, the titles of a `structure.yaml`.
 * @property {number} untranslated For a string set, the number of strings
 *   marked `// untranslated`.
 * @property {string[]} missingAnchors For a stale document, the anchors of
 *   its source that it lacks.
 * @property {string[]} lostAnchors For a stale document, the anchors it
 *   carries that its source does not have: ids the English page lost, or
 *   aliases an earlier update kept.
 */

/**
 * @typedef {object} TranslationReport
 * @property {Translation[]} translations Every English source with the state
 *   of its translation.
 * @property {number} untranslated Number of strings marked `// untranslated`.
 * @property {string[]} pagesWithoutStrings The `page.tsx` files of TSX routes
 *   that have no `page.strings.ts` yet.
 * @property {{ file: string, message: string }[]} warnings Links whose
 *   fragment a stale translation does not have yet. They open the page at
 *   its top and take no translation out of use.
 * @property {{ file: string, message: string }[]} errors What is malformed or
 *   orphaned. Empty when every translation can be used.
 */

/**
 * @typedef {object} PageAnchors The anchors of the document a link leads to.
 * @property {string} file The English file.
 * @property {string[]} rendered Anchors of the file a build of the locale
 *   renders: the translation when there is one, the English file otherwise.
 * @property {string[]} english Anchors of the English file.
 * @property {boolean} stale Whether the rendered file is a stale translation.
 */

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

const HASH = /^[0-9a-f]{16}$/;
const HASH_LINE = /^\/\/ sourceHash: ([0-9a-f]{16})\r?\n/;
const UNTRANSLATED = /\/\/ untranslated[ \t]*$/gm;
const PAGE_STRING_SET = /(?:^|\/)page\.strings\.ts$/;
const SHARE_CARD_OF_PAGE = /\bcreatePageShareCardImage\(/;
const SHARE_CARD = /(?:^|\/)opengraph-image\.tsx$/;
const LOCALE_STRINGS_IMPORT = /\bfrom\s+["']([^"']+\.strings)["']/;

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
    warnings: [],
    errors: [],
  };
  const read = (file) => fs.readFileSync(path.join(projectRoot, file), "utf8");
  const exists = (file) => fs.existsSync(path.join(projectRoot, file));
  const fail = (file, message) => report.errors.push({ file, message });
  const warn = (file, message) => report.warnings.push({ file, message });
  const sourceFiles = listSourceFiles(projectRoot);
  /** @type {Map<string, Promise<PageAnchors | null>>} */
  const documentAnchors = new Map();

  for (const source of listStringSets(projectRoot)) {
    // The source is checked whether it has a translation or not, so a set
    // that cannot be translated is found when it is extracted.
    const english = read(source);
    const sourceProblem = stringSetProblem(english, source);
    if (sourceProblem !== null) {
      fail(source, sourceProblem);
    }
    let strings = null;
    if (sourceProblem === null) {
      try {
        strings = await loadStrings(path.join(projectRoot, source), english);
      } catch (error) {
        fail(source, `The string set cannot be loaded: ${error.message}`);
      }
    }
    const words =
      strings === null
        ? 0
        : flatten(strings).reduce(
            (sum, [, value]) => sum + countWords(String(value)),
            0,
          );
    const translation = translatedStringSet(source, locale);
    if (!exists(translation)) {
      report.translations.push({
        ...status("stringSet", source, "missing"),
        words,
      });
      continue;
    }
    const text = read(translation);
    const recorded = HASH_LINE.exec(text)?.[1];
    if (recorded === undefined) {
      fail(
        translation,
        "The first line is not `// sourceHash: <hash>`. npm run i18n:start writes it, never write it by hand.",
      );
    }
    const current = recorded === sourceHash(english);
    const untranslated = text.match(UNTRANSLATED)?.length ?? 0;
    report.translations.push({
      ...status("stringSet", source, current ? "current" : "stale"),
      words,
      untranslated,
    });
    report.untranslated += untranslated;

    if (!isTypedAgainstSource(text, translation)) {
      fail(
        translation,
        `Is not typed against its source with \`satisfies typeof source\`, so the type check does not cover it. Run ${npmCommand("i18n:sync", source)}`,
      );
    }

    const problem = stringSetProblem(text, translation);
    if (problem !== null) {
      fail(translation, problem);
    }
    if (strings === null || problem !== null) {
      continue;
    }

    let translated;
    try {
      translated = await loadStrings(path.join(projectRoot, translation), text);
    } catch (error) {
      fail(translation, `The string set cannot be loaded: ${error.message}`);
      continue;
    }
    checkStrings(strings, translated, [], (message) =>
      fail(translation, `${message} Run ${npmCommand("i18n:sync", source)}`),
    );
    // The translation of a page's set states that its routes are translated.
    // A stale one is left alone: i18n:sync marks strings for an English
    // change, and nobody has to translate to make that change.
    const count = flatten(translated).length;
    if (
      PAGE_STRING_SET.test(source) &&
      current &&
      count > 0 &&
      untranslated >= count
    ) {
      fail(
        translation,
        "Every string is still marked `// untranslated`, and this file states that the routes of its page are translated. Translate it or remove the file.",
      );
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
        'Reads the title of ./page, which comes from a string set and is not English in every build. Import the English file with its extension (import strings from "./page.strings.ts") and pass its title to createSectionShareCardImage.',
      );
    }
  }

  // A share card carries English text in every build, so it reads a string
  // set from the English file and never through the resolution of the locale.
  for (const card of sourceFiles.filter((file) => SHARE_CARD.test(file))) {
    const imported = LOCALE_STRINGS_IMPORT.exec(read(card))?.[1];
    if (imported !== undefined) {
      fail(
        card,
        `Imports "${imported}", which is the translation in a build of another locale, and the share-card fonts have no glyphs for it. Import the English file with its extension: "${imported}.ts".`,
      );
    }
  }

  const content = listFiles(projectRoot, CONTENT_DIRECTORY);
  for (const source of content.filter((file) => /\.mdx?$/.test(file))) {
    await checkSourceFragments(source);
    const translation = translatedContentFile(source, locale);
    const words = estimateReadingTime(read(source)).words;
    if (!exists(translation)) {
      report.translations.push({
        ...status("document", source, "missing"),
        words,
      });
      continue;
    }
    report.translations.push({
      ...(await checkDocument(source, translation, {
        projectRoot,
        english: read(source),
        text: read(translation),
        fail,
        warn,
        anchorsOf,
      })),
      words,
    });
  }

  for (const source of content.filter(
    (file) => path.posix.basename(file) === "structure.yaml",
  )) {
    const translation = translatedContentFile(source, locale);
    const english = read(source);
    const outline = load(english);
    const words = [
      outline?.title,
      ...(outline?.items ?? []).map((item) => item?.title),
    ].reduce((sum, title) => sum + countWords(String(title ?? "")), 0);
    if (!exists(translation)) {
      report.translations.push({
        ...status("structure", source, "missing"),
        words,
      });
      continue;
    }
    let translated;
    try {
      const parsed = load(read(translation));
      // Anything but a mapping is a translation without any key.
      translated = parsed !== null && typeof parsed === "object" ? parsed : {};
    } catch (error) {
      fail(translation, `The file cannot be read: ${error.message}`);
    }
    const current = translated?.sourceHash === sourceHash(english);
    report.translations.push({
      ...status("structure", source, current ? "current" : "stale"),
      words,
    });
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
    if (translated.items !== undefined && !Array.isArray(translated.items)) {
      fail(translation, '"items" is not a list.');
      continue;
    }
    // A path the source no longer has is ignored by the sidebar. Only a
    // current translation has to be free of them.
    const paths = (outline?.items ?? []).map((item) => item.path);
    const listed = new Set();
    for (const [index, item] of (translated.items ?? []).entries()) {
      if (!isText(item?.path) || !isText(item.title)) {
        fail(
          translation,
          `Item ${index + 1} needs a "path" and a "title" that are non-empty strings.`,
        );
        continue;
      }
      if (listed.has(item.path)) {
        fail(translation, `Lists the path "${item.path}" twice.`);
      }
      listed.add(item.path);
      if (current && !paths.includes(item.path)) {
        fail(
          translation,
          `Has the path "${item.path}" that its source does not have.`,
        );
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

  /**
   * A link of an English document names an anchor the English page it leads
   * to has. A translation keeps the links of its source, so a fragment that
   * is broken here would be found again by every translator.
   *
   * @param {string} source
   */
  async function checkSourceFragments(source) {
    const { content: body } = matter(read(source));
    let links;
    try {
      links = await resolveLinks(body, {
        sourcePath: path.join(projectRoot, source),
        projectRoot,
      });
    } catch (error) {
      fail(source, error.message);
      return;
    }
    for (const { url, target, image, destination } of links) {
      const [, route, fragment] =
        /^(\/[^?#]*)?(?:\?[^#]*)?#(.+)$/.exec(destination ?? target) ?? [];
      if (image || fragment === undefined) {
        continue;
      }
      const page =
        route === undefined
          ? { file: source, english: await listAnchors(body) }
          : await anchorsOf(route);
      if (page !== null && !page.english.includes(decodeFragment(fragment))) {
        fail(
          source,
          `The link "${url}" names the anchor #${fragment}, which ${page.file} does not have.`,
        );
      }
    }
  }

  /**
   * The anchors of the document a route renders. `null` for a route that no
   * document renders, and for a document that cannot be read, which is
   * reported for the file itself.
   *
   * @param {string} route
   * @returns {Promise<PageAnchors | null>}
   */
  function anchorsOf(route) {
    if (!documentAnchors.has(route)) {
      documentAnchors.set(
        route,
        readAnchors(route).catch(() => null),
      );
    }
    return documentAnchors.get(route);
  }

  async function readAnchors(route) {
    const source = routeSource(route, projectRoot);
    if (source?.kind !== "document") {
      return null;
    }
    const translation = translatedContentFile(source.file, locale);
    const text = read(source.file);
    const english = await listAnchors(matter(text).content);
    if (!exists(translation)) {
      return { file: source.file, rendered: english, english, stale: false };
    }
    const translated = matter(read(translation));
    return {
      file: source.file,
      rendered: await listAnchors(translated.content, { translation: true }),
      english,
      stale: translated.data.sourceHash !== sourceHash(text),
    };
  }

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
      words: 0,
      untranslated: 0,
      missingAnchors: [],
      lostAnchors: [],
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
 * @param {(file: string, message: string) => void} context.warn
 * @param {(route: string) => Promise<PageAnchors | null>} context.anchorsOf
 *   The anchors of the document a route renders.
 * @returns {Promise<Translation>}
 */
async function checkDocument(
  source,
  translation,
  { projectRoot, english, text, fail: report, warn, anchorsOf },
) {
  let problems = 0;
  const fail = (file, message) => {
    problems += 1;
    report(file, message);
  };
  /** @type {Translation} */
  const result = {
    kind: "document",
    source,
    translation,
    state: "stale",
    words: 0,
    untranslated: 0,
    missingAnchors: [],
    lostAnchors: [],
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
  // A stale translation stays valid when its source gains a key. The title
  // is the one key a page cannot do without.
  for (const key of TRANSLATED_FRONTMATTER_KEYS) {
    if (
      key in englishFile.data &&
      !(key in frontmatter) &&
      (key === "title" || result.state === "current")
    ) {
      fail(translation, `Lacks the "${key}" its source has.`);
    }
  }

  const withoutMarkers = (body) =>
    withoutHeadingIds(body.replace(/\r\n/g, "\n")).trim();
  const body = withoutMarkers(file.content);
  const englishBody = withoutMarkers(englishFile.content);
  if (body === "" && englishBody !== "") {
    fail(
      translation,
      "The body is empty, and its source has one. Translate it or remove the file.",
    );
  } else if (body !== "" && body === englishBody) {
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

  let translatedHeadings = null;
  try {
    translatedHeadings = await listHeadings(file.content, {
      translation: true,
    });
  } catch (error) {
    failOnce(error.message);
  }
  const anchors =
    translatedHeadings === null ? null : headingAnchors(translatedHeadings);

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
        `Has a translation, and these headings have no id: ${unpinned.map((heading) => (heading.text ? `"${heading.text}"` : "a heading without text")).join(", ")}. Run ${npmCommand("i18n:pin", source)}`,
      );
    }
    if (anchors !== null) {
      const missing = headingAnchors(headings).filter(
        (anchor) => !anchors.includes(anchor),
      );
      if (result.state === "stale") {
        result.missingAnchors = missing;
        const english = headingAnchors(headings);
        result.lostAnchors = anchors.filter(
          (anchor) => !english.includes(anchor),
        );
      } else if (missing.length > 0) {
        fail(
          translation,
          `Lacks the anchors ${missing.map((anchor) => `#${anchor}`).join(" ")} of its source. A translated heading ends with the marker of its English heading.`,
        );
      }
    }
  }

  const repair = `Paths are the same in both trees: repair this one in ${source} and in ${translation}.`;
  let links = [];
  try {
    links = await resolveLinks(file.content, {
      sourcePath: path.join(projectRoot, source),
      projectRoot,
      translation: true,
    });
  } catch (error) {
    if (!reported.has(error.message)) {
      fail(translation, `${error.message}. ${repair}`);
    }
  }

  // A fragment names an anchor of the page the link leads to, as a build of
  // the locale renders it: this translation for a link that is a fragment
  // alone, the document of the route otherwise.
  /** @type {PageAnchors | null} */
  const own =
    anchors === null || headings === null
      ? null
      : {
          file: source,
          rendered: anchors,
          english: headingAnchors(headings),
          stale: result.state === "stale",
        };
  for (const { url, target, image, destination } of links) {
    // A link into the site that is written as an absolute URL is rendered
    // as a link to the page of this locale and is checked like one, at the
    // page the redirects of nginx lead to.
    const [, route, fragment] =
      /^(\/[^?#]*)?(?:\?[^#]*)?#(.+)$/.exec(destination ?? target) ?? [];
    if (image || fragment === undefined) {
      continue;
    }
    const page = route === undefined ? own : await anchorsOf(route);
    const anchor = decodeFragment(fragment);
    if (page === null || page.rendered.includes(anchor)) {
      continue;
    }
    if (page.stale && page.english.includes(anchor)) {
      warn(
        translation,
        `The link "${url}" names the anchor #${fragment}, which the stale translation of ${page.file} does not have yet. The link opens that page at its top until the translation is updated.`,
      );
    } else {
      fail(
        translation,
        `The link "${url}" names the anchor #${fragment}, which the page of ${page.file} does not have. ${repair}`,
      );
    }
  }

  // A translation that is in line with its source has the structure of its
  // source. A stale one is behind its source and is not compared, and one
  // with another problem is compared once that problem is solved.
  if (
    problems === 0 &&
    result.state === "current" &&
    headings !== null &&
    translatedHeadings !== null
  ) {
    try {
      for (const message of structureProblems(
        await listStructure(englishFile.content),
        await listStructure(file.content),
        {
          headings,
          translatedHeadings,
          // Lines are those of the files, which start with their frontmatter.
          sourceOffset: lineOffset(english, englishFile.content),
          offset: lineOffset(text, file.content),
        },
      )) {
        fail(translation, message);
      }
    } catch (error) {
      failOnce(error.message);
    }
  }

  return result;
}

/**
 * Checks the strings of a translation against those of its source, object
 * by object: the same keys, an object where the source has one, and a
 * string that fits its source everywhere else.
 *
 * @param {Record<string, unknown>} source
 * @param {Record<string, unknown>} translated
 * @param {string[]} keys Path of the object that is checked.
 * @param {(message: string) => void} fail
 */
function checkStrings(source, translated, keys, fail) {
  const name = (key) => `"${[...keys, key].join(".")}"`;
  for (const key of Object.keys(source)) {
    if (!Object.hasOwn(translated, key)) {
      fail(`Lacks the key ${name(key)} of its source.`);
    }
  }
  for (const [key, value] of Object.entries(translated)) {
    if (!Object.hasOwn(source, key)) {
      fail(`Has the key ${name(key)} that its source does not have.`);
    } else if (isNested(source[key])) {
      if (isNested(value)) {
        checkStrings(source[key], value, [...keys, key], fail);
      } else {
        fail(
          `${name(key)} is not an object of strings, as it is in its source.`,
        );
      }
    } else if (typeof value !== "string") {
      fail(`${name(key)} is not a string.`);
    } else if (typeof source[key] === "string") {
      const problem = richTextProblem(source[key], value);
      if (problem !== null) {
        fail(`${name(key)}: ${problem}.`);
      }
    }
  }
}

/**
 * Number of lines of a Markdown file before its body.
 *
 * @param {string} text The file.
 * @param {string} body Its body, as gray-matter returns it.
 */
function lineOffset(text, body) {
  return text.endsWith(body)
    ? text.slice(0, text.length - body.length).split("\n").length - 1
    : 0;
}

/**
 * What a current translation does not keep of the structure of its source:
 * the blocks in their order, the id of each heading, the code blocks, the
 * targets of links and images, and the MDX components with their attributes.
 * At most one message for each.
 *
 * @param {import("./headings.mjs").Structure} source
 * @param {import("./headings.mjs").Structure} translated
 * @param {object} context
 * @param {{ id: string, text: string }[]} context.headings
 * @param {{ id: string, aliases: string[], text: string }[]} context.translatedHeadings
 * @param {number} context.sourceOffset Lines before the body of the source.
 * @param {number} context.offset Lines before the body of the translation.
 * @returns {string[]}
 */
export function structureProblems(
  source,
  translated,
  { headings, translatedHeadings, sourceOffset, offset },
) {
  const problems = [];
  const same = (left, right) =>
    left !== undefined &&
    right !== undefined &&
    left.label === right.label &&
    left.depth === right.depth;
  const length = Math.max(source.blocks.length, translated.blocks.length);
  const index = Array.from({ length }, (_, position) => position).find(
    (position) => !same(source.blocks[position], translated.blocks[position]),
  );
  if (index !== undefined) {
    const describe = (block, lines) =>
      block === undefined
        ? "nothing"
        : `${block.label} (line ${block.line + lines})`;
    problems.push(
      `Block ${index + 1} is ${describe(translated.blocks[index], offset)}, where its source has ${describe(source.blocks[index], sourceOffset)}. A translation keeps the paragraphs, headings, list items, tables, admonitions, components and code blocks of its source in their order.`,
    );
    // Without the same blocks, what follows cannot be paired.
    return problems;
  }

  const heading = headings.findIndex(
    ({ id }, position) =>
      ![
        translatedHeadings[position]?.id,
        ...(translatedHeadings[position]?.aliases ?? []),
      ].includes(id),
  );
  if (heading !== -1) {
    problems.push(
      `Heading ${heading + 1} ("${translatedHeadings[heading]?.text}") carries #${translatedHeadings[heading]?.id}, where its source has #${headings[heading].id} ("${headings[heading].text}"). An id stays on its section.`,
    );
  }

  const code = source.code.findIndex(
    ({ text }, position) => translated.code[position]?.text !== text,
  );
  if (code !== -1) {
    problems.push(
      `The code block at line ${translated.code[code].line + offset} differs from the one at line ${source.code[code].line + sourceOffset} of its source. Code is not translated: copy the block as it is, with its info string, comments and output.`,
    );
  }

  for (const [name, expected, actual] of [
    ["link targets and image paths", source.targets, translated.targets],
    ["MDX components", source.components, translated.components],
  ]) {
    const { added, removed } = difference(expected, actual);
    if (added.length > 0 || removed.length > 0) {
      problems.push(
        `Does not have the ${name} of its source: ${[
          removed.length > 0 ? `lacks ${removed.join(", ")}` : "",
          added.length > 0 ? `has ${added.join(", ")} in addition` : "",
        ]
          .filter(Boolean)
          .join(", ")}. They are kept as they are written in the source.`,
      );
    }
  }
  return problems;
}

/**
 * What two lists do not share, with repeats.
 *
 * @param {string[]} expected
 * @param {string[]} actual
 */
function difference(expected, actual) {
  const rest = [...actual];
  const removed = [];
  for (const value of expected) {
    const position = rest.indexOf(value);
    if (position === -1) {
      removed.push(value);
    } else {
      rest.splice(position, 1);
    }
  }
  return { added: rest, removed };
}

/**
 * Number of words of a text of the user interface, without its placeholders
 * and tags. Each Han character counts as a word.
 *
 * @param {string} text
 */
function countWords(text) {
  return estimateReadingTime(text.replace(/\{\w+\}/g, " ")).words;
}

function decodeFragment(fragment) {
  try {
    return decodeURIComponent(fragment);
  } catch {
    return fragment;
  }
}

/**
 * Whether a `page.tsx` renders a route that is not a Markdown document and
 * does not only redirect. A page with a dynamic segment counts for the
 * routes it is exported for besides its documents and 404 documents.
 *
 * @param {string} page Path of the `page.tsx`, relative to the project root.
 * @param {string} projectRoot
 */
function rendersTsxRoute(page, projectRoot) {
  return pageRoutes(page, projectRoot).some(
    (route) =>
      !REDIRECT_ROUTES.includes(route) &&
      routeSource(route, projectRoot)?.kind !== "document",
  );
}

function hashProblem(value) {
  return `"sourceHash" is ${value === undefined ? "missing" : `${JSON.stringify(value)}, not the 16-digit hash of the source`}. npm run i18n:start writes it, never write it by hand.`;
}

/**
 * The part of a report that concerns the given files: the state of those
 * sources, and the warnings and problems of those files. A translation
 * stands for its source and the reverse.
 *
 * @param {TranslationReport} report
 * @param {string[]} files English sources or translations, relative to the
 *   project root.
 * @returns {{ report: TranslationReport, unknown: string[] }} `unknown` are
 *   the files that are neither.
 */
export function selectFiles(report, files) {
  const translations = report.translations.filter(
    ({ source, translation }) =>
      files.includes(source) || files.includes(translation),
  );
  const selected = new Set(
    translations.flatMap(({ source, translation }) => [source, translation]),
  );
  const own = ({ file }) => selected.has(file);
  return {
    report: {
      translations,
      untranslated: translations.reduce(
        (sum, { untranslated }) => sum + untranslated,
        0,
      ),
      pagesWithoutStrings: [],
      warnings: report.warnings.filter(own),
      errors: report.errors.filter(own),
    },
    unknown: files.filter((file) => !selected.has(file)),
  };
}

/**
 * The report as the lines the command prints.
 *
 * @param {TranslationReport} report
 * @param {Locale} locale
 * @param {{ scoped?: boolean }} [options] `scoped` for a report of
 *   {@link selectFiles}, which has no list of pages.
 * @returns {string[]}
 */
export function formatReport(report, locale, { scoped = false } = {}) {
  const lines = [];
  const count = (kind, state) =>
    report.translations.filter(
      (entry) => entry.kind === kind && entry.state === state,
    ).length;
  const summary = (kind) =>
    `${count(kind, "current")} current, ${count(kind, "stale")} stale, ${count(kind, "missing")} missing`;

  lines.push(
    `[i18n] Translations for ${locale}${scoped ? `, ${report.translations.length} file(s)` : ""}`,
    `  String sets:     ${summary("stringSet")}, ${report.untranslated} strings marked untranslated`,
    `  Markdown files:  ${summary("document")}`,
    `  structure.yaml:  ${summary("structure")}`,
    ...(scoped
      ? []
      : [
          `  Pages without page.strings.ts: ${report.pagesWithoutStrings.length}`,
        ]),
  );

  const stale = report.translations.filter((entry) => entry.state === "stale");
  if (stale.length > 0) {
    lines.push(
      "",
      "Stale: the source changed. The translation stays in use, npm run i18n:start -- <source> starts its update.",
      ...stale.map(({ source, missingAnchors, lostAnchors }) => {
        const anchors = (list) => list.map((anchor) => `#${anchor}`).join(" ");
        const notes = [
          missingAnchors.length > 0
            ? `lacks the anchors ${anchors(missingAnchors)}`
            : "",
          lostAnchors.length > 0
            ? `still answers ${anchors(lostAnchors)}, which the source does not have: an id the English page lost breaks the links to it, so restore it or keep it as an alias`
            : "",
        ].filter(Boolean);
        return `  ${source}${notes.length > 0 ? ` (${notes.join("; ")})` : ""}`;
      }),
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
  if (report.warnings.length > 0) {
    lines.push(
      "",
      "Broken links: the translation they lead to is stale. Both stay in use.",
      ...report.warnings.map(({ file, message }) => `  ${file}: ${message}`),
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
  const json = process.argv.includes("--json");
  const files = process.argv
    .slice(2)
    .filter((argument) => argument !== "--json")
    .map((file) =>
      path.relative(PROJECT_ROOT, path.resolve(file)).split(path.sep).join("/"),
    );
  const reports = [];
  for (const locale of Object.keys(LOCALES)) {
    if (locale === DEFAULT_LOCALE) {
      continue;
    }
    const whole = await checkTranslations(PROJECT_ROOT, locale);
    const { report, unknown } =
      files.length > 0
        ? selectFiles(whole, files)
        : { report: whole, unknown: [] };
    reports.push({ locale, ...report });
    if (!json) {
      console.log(
        formatReport(report, locale, { scoped: files.length > 0 }).join("\n"),
      );
    }
    for (const file of unknown) {
      console.error(
        `[i18n] ${file} is neither an English source (a string set, a Markdown file or a structure.yaml below ${CONTENT_DIRECTORY}/) nor a translation for ${locale}.`,
      );
      process.exitCode = 1;
    }
    if (report.errors.length > 0) {
      console.error(
        `[i18n] ${report.errors.length} problem(s) in the translations for ${locale}.`,
      );
      process.exitCode = 1;
    }
  }
  if (json) {
    console.log(JSON.stringify(reports, null, 2));
  }
}
