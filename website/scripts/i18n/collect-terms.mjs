#!/usr/bin/env node
// Lists the frequent words and two-word phrases of the English content that
// the glossary does not cover (`content-zh-cn/GLOSSARY.md`):
//
//   node scripts/i18n/collect-terms.mjs [--json] [--min <count>] [<file or directory>...]
//
// A file is an English Markdown file or `structure.yaml` below `content/`
// or an English string set (`Name.strings.ts`). Without a file all of them
// are read. The owner of the glossary runs it before a wave of translations
// and adds an entry for each term of the list that needs one rendering.
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { fileURLToPath, pathToFileURL } from "node:url";
import {
  CONTENT_DIRECTORY,
  TRANSLATED_FRONTMATTER_KEYS,
  listStringSets,
} from "../../src/i18n/translations.mjs";
import { FUNCTION_WORDS, ORDINARY_WORDS } from "./common-words.mjs";
import {
  coveredTerms,
  phrases,
  readGlossary,
  termKey,
  termLength,
  wordKey,
} from "./glossary.mjs";
import {
  markdownFile,
  stringSetBlocks,
  structureBlocks,
  translatableText,
} from "./translatable-text.mjs";

/** @typedef {import("./glossary.mjs").Glossary} Glossary */

/**
 * @typedef {object} TermCount
 * @property {string} term The word or phrase in its most frequent spelling.
 * @property {number} count
 */

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);
const DEFAULT_MINIMUM = 20;
const STRING_SET = /\.strings\.ts$/;

/**
 * The English sources of the project that have text to translate, as paths
 * relative to its root, sorted: the Markdown files and `structure.yaml`
 * files of the content and the string sets.
 *
 * @param {string} projectRoot
 * @returns {string[]}
 */
export function listSources(projectRoot) {
  const content = path.join(projectRoot, CONTENT_DIRECTORY);
  const documents = fs.existsSync(content)
    ? fs
        .readdirSync(content, { recursive: true, withFileTypes: true })
        .filter((entry) => entry.isFile())
        .map((entry) =>
          path
            .relative(projectRoot, path.join(entry.parentPath, entry.name))
            .split(path.sep)
            .join("/"),
        )
        .filter((file) => /\.md$|(?:^|\/)structure\.yaml$/.test(file))
    : [];
  return [...documents, ...listStringSets(projectRoot)].sort();
}

/**
 * The text of an English source that a translator translates.
 *
 * @param {string} file Path relative to the project root.
 * @param {string} projectRoot
 */
async function sourceText(file, projectRoot) {
  const text = fs.readFileSync(path.join(projectRoot, file), "utf8");
  if (STRING_SET.test(file)) {
    return translatableText(stringSetBlocks(text, file));
  }
  if (path.posix.basename(file) === "structure.yaml") {
    return translatableText(structureBlocks(text));
  }
  return translatableText(
    (await markdownFile(text, TRANSLATED_FRONTMATTER_KEYS)).blocks,
  );
}

/**
 * The words and two-word phrases of English texts that the glossary does
 * not cover, each with the number of its uses, most frequent first.
 *
 * - A use of a glossary term (a row of a term table, a term a note defines,
 *   a name that stays in English) is covered, in every inflection
 *   (`wordKey`). A word counts for the longest term it is part of, so
 *   `source` in `data source` is counted and in `source schema` it is not.
 * - A function word (`the`, `of`, `can`) is never counted and ends a phrase.
 * - A word of `ORDINARY_WORDS` needs no entry and is not listed. A phrase is
 *   listed unless both of its words are such words.
 *
 * @param {string[]} texts
 * @param {Glossary} glossary
 * @param {{ minimum?: number }} [options] The fewest uses that are listed.
 * @returns {{ words: TermCount[], phrases: TermCount[] }}
 */
export function collectTerms(
  texts,
  glossary,
  { minimum = DEFAULT_MINIMUM } = {},
) {
  const covered = new Set(coveredTerms(glossary).map(termKey));
  const longest = Math.max(
    ...[...covered].map((term) => term.split(" ").length),
  );
  const functionWords = new Set(FUNCTION_WORDS.map(wordKey));
  const ordinary = new Set(ORDINARY_WORDS.map(wordKey));

  /** @type {Map<string, Map<string, number>>} Spellings by key. */
  const words = new Map();
  /** @type {Map<string, Map<string, number>>} */
  const pairs = new Map();
  const count = (counts, key, spelling) => {
    const spellings = counts.get(key) ?? new Map();
    spellings.set(spelling, (spellings.get(spelling) ?? 0) + 1);
    counts.set(key, spellings);
  };

  for (const text of texts) {
    for (const stretch of phrases(text)) {
      const keys = stretch.map(wordKey);
      /** Index of the word before, when it can start a phrase. */
      let previous = -1;
      for (let index = 0; index < keys.length; index++) {
        const length = termLength(keys, index, covered, longest);
        if (length > 0) {
          index += length - 1;
          previous = -1;
          continue;
        }
        if (stretch[index].length < 2 || functionWords.has(keys[index])) {
          previous = -1;
          continue;
        }
        const spelling = stretch[index].toLowerCase();
        if (!ordinary.has(keys[index])) {
          count(words, keys[index], spelling);
        }
        if (
          previous >= 0 &&
          previous === index - 1 &&
          !(ordinary.has(keys[previous]) && ordinary.has(keys[index]))
        ) {
          count(
            pairs,
            `${keys[previous]} ${keys[index]}`,
            `${stretch[previous].toLowerCase()} ${spelling}`,
          );
        }
        previous = index;
      }
    }
  }

  const listed = (counts) =>
    [...counts.values()]
      .map((spellings) => {
        const sorted = [...spellings].sort(
          ([leftTerm, left], [rightTerm, right]) =>
            right - left || leftTerm.localeCompare(rightTerm),
        );
        return {
          term: sorted[0][0],
          count: sorted.reduce((sum, [, uses]) => sum + uses, 0),
        };
      })
      .filter((entry) => entry.count >= minimum)
      .sort(
        (left, right) =>
          right.count - left.count || left.term.localeCompare(right.term),
      );
  return { words: listed(words), phrases: listed(pairs) };
}

/**
 * The English sources that the arguments of the command name. A directory
 * stands for the sources below it. Throws for a path that names none.
 *
 * @param {string[]} targets Paths, relative to the working directory.
 * @param {string} projectRoot
 * @returns {string[]}
 */
export function resolveSources(targets, projectRoot) {
  const all = listSources(projectRoot);
  if (targets.length === 0) {
    return all;
  }
  return [
    ...new Set(
      targets.flatMap((target) => {
        const file = path
          .relative(projectRoot, path.resolve(target))
          .split(path.sep)
          .join("/")
          .replace(/\/$/, "");
        const found = all.filter(
          (candidate) => candidate === file || candidate.startsWith(`${file}/`),
        );
        if (found.length === 0) {
          throw new Error(
            `${target} names no English source. A source is a Markdown file or a structure.yaml below ${CONTENT_DIRECTORY}/, or a string set Name.strings.ts.`,
          );
        }
        return found;
      }),
    ),
  ];
}

if (
  process.argv[1] &&
  import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href
) {
  const targets = [];
  let json = false;
  let minimum = DEFAULT_MINIMUM;
  const args = process.argv.slice(2);
  for (let index = 0; index < args.length; index++) {
    if (args[index] === "--json") {
      json = true;
    } else if (args[index] === "--min") {
      minimum = Number(args[++index]);
    } else {
      targets.push(args[index]);
    }
  }
  if (!Number.isInteger(minimum) || minimum < 1) {
    console.error(
      "Usage: node scripts/i18n/collect-terms.mjs [--json] [--min <count>] [<file or directory>...]",
    );
    process.exit(2);
  }

  let files;
  try {
    files = resolveSources(targets, PROJECT_ROOT);
  } catch (error) {
    console.error(`[i18n] ${error.message}`);
    process.exit(2);
  }
  const texts = [];
  for (const file of files) {
    texts.push(await sourceText(file, PROJECT_ROOT));
  }
  const terms = collectTerms(texts, readGlossary(PROJECT_ROOT), { minimum });

  if (json) {
    console.log(JSON.stringify(terms, null, 2));
  } else {
    const width = String(
      Math.max(
        0,
        ...[...terms.words, ...terms.phrases].map(({ count }) => count),
      ),
    ).length;
    const print = (title, list) => {
      console.log(`${title} (${list.length})`);
      for (const { term, count } of list) {
        console.log(`  ${String(count).padStart(width)}  ${term}`);
      }
    };
    print("Words", terms.words);
    console.log("");
    print("Phrases", terms.phrases);
    console.error(
      `[i18n] ${files.length} English source(s) read. Listed: what the glossary does not cover and the sources use at least ${minimum} time(s).`,
    );
  }
}
