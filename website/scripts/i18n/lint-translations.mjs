#!/usr/bin/env node
// Checks Chinese translations against the rules of the glossary that a
// script can decide (`content-zh-cn/GLOSSARY.md`):
//
//   node scripts/i18n/lint-translations.mjs [<file or directory>...]
//
// A file is a translated Markdown file or `structure.yaml` below
// `content-zh-cn/`, a Chinese string set (`Name.strings.zh-cn.ts`), or the
// English source of one of them. Without a file every translation is
// checked. A violation is printed as `file:line: rule: message` and exits 1.
// A warning is printed as `file:line: warning: rule: message` and exits 0:
// it names text that a reader has to judge.
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { fileURLToPath, pathToFileURL } from "node:url";
import {
  CONTENT_DIRECTORY,
  TRANSLATED_FRONTMATTER_KEYS,
  listStringSets,
  translatedContentFile,
  translatedStringSet,
} from "../../src/i18n/translations.mjs";
import {
  countUses,
  phrases,
  readGlossary,
  termKey,
  wordKey,
} from "./glossary.mjs";
import {
  OBJECT,
  TEXT,
  markdownFile,
  stringSetBlocks,
  structureBlocks,
  translatableText,
} from "./translatable-text.mjs";

/** @typedef {import("./glossary.mjs").Glossary} Glossary */
/** @typedef {import("./translatable-text.mjs").TextBlock} TextBlock */

/**
 * @typedef {object} Finding
 * @property {string} file Path relative to the project root.
 * @property {number} line
 * @property {string} rule
 * @property {string} message
 * @property {"error" | "warning"} severity
 */

/**
 * @typedef {Omit<Finding, "file"> & { excerpt?: string }} BlockFinding A
 *   finding in one file. The excerpt is the text around it. The findings of
 *   one rule in one line are printed as one, with all their excerpts.
 */

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);
const LOCALE = "zh-cn";
const TRANSLATED_CONTENT = `${CONTENT_DIRECTORY}-${LOCALE}`;
const TRANSLATED_STRING_SET = new RegExp(`\\.strings\\.${LOCALE}\\.ts$`);

const HAN = /\p{Script=Han}/u;
const HAN_ALL = /\p{Script=Han}/gu;
/** The marks of a Chinese sentence that never stand in English text. */
const FULL_WIDTH = "，。：；？！（）、";
/** The quotation marks of Chinese text, which English text uses as well. */
const QUOTES = "“”‘’";
const UNITS =
  /\d(?:ms|ns|[μµ]s|KB|MB|GB|TB|KiB|MiB|GiB|kB|Hz|kHz|MHz|GHz|px|fps|rps|RPS)(?![A-Za-z])/g;

const isHan = (character) => character !== undefined && HAN.test(character);
const isFullWidth = (character) =>
  character !== undefined && FULL_WIDTH.includes(character);
/** A Chinese character or a full-width mark. */
const isChinese = (character) => isHan(character) || isFullWidth(character);
/** What a half-width mark must not follow: Chinese text or its quotation. */
const closesChinese = (character) =>
  isChinese(character) || character === "”" || character === "’";
const isLatin = (character) =>
  character !== undefined && /[A-Za-z0-9]/.test(character);
const isDigit = (character) =>
  character !== undefined && /[0-9]/.test(character);

/**
 * The matches of a pattern in the text of a block that a translator wrote.
 *
 * @param {TextBlock} block
 * @param {RegExp} pattern A global pattern.
 */
const matchesOf = ({ text, kinds }, pattern) =>
  [...text.matchAll(pattern)].filter(({ index }) => kinds[index] === TEXT);

/**
 * Checks one block of translated text against the rules that the text alone
 * decides. A block without a Chinese character is English and passes.
 *
 * @param {TextBlock} block
 * @param {Glossary} glossary
 * @returns {BlockFinding[]}
 */
export function lintBlock(block, glossary) {
  const { text, kinds, lines } = block;
  const written = (index) => kinds[index] === TEXT;
  if (matchesOf(block, HAN_ALL).length === 0) {
    return [];
  }

  /** @type {BlockFinding[]} */
  const findings = [];
  const report = (severity, rule, index, message, excerpt) =>
    findings.push({ line: lines[index], rule, message, severity, excerpt });
  const error = (rule, index, ...message) =>
    report("error", rule, index, ...message);
  const warning = (rule, index, ...message) =>
    report("warning", rule, index, ...message);
  const matches = (pattern) => matchesOf(block, pattern);
  /** Index of the character before `index` that is no white space. */
  const before = (index) => {
    do {
      index--;
    } while (index >= 0 && /\s/.test(text[index]));
    return index;
  };
  /** Index of the character after `index` that is no white space. */
  const after = (index) => {
    do {
      index++;
    } while (index < text.length && /\s/.test(text[index]));
    return index;
  };
  /** Whether nothing that is read follows the character at `index`. */
  const endsBlock = (index) =>
    [...text.slice(index + 1)].every(
      (character) => /\s/.test(character) || character === OBJECT,
    );
  const excerpt = (index, width = 6) =>
    text
      .slice(Math.max(0, index - width), index + width + 2)
      .replaceAll(OBJECT, "")
      .replace(/\s+/g, " ")
      .trim();

  for (const { index } of matches(/您/g)) {
    error("formal-you", index, "Address the reader as 你, never 您.");
  }

  for (const { index } of matches(/[「」『』]/g)) {
    error(
      "quotation-marks",
      index,
      "Quotation marks are “” and, inside them, ‘’. Do not use 「」 or 『』.",
    );
  }
  for (const { index } of matches(/"/g)) {
    if (closesChinese(text[before(index)]) || isChinese(text[after(index)])) {
      error(
        "quotation-marks",
        index,
        "A Chinese sentence quotes with “”, not with half-width marks",
        excerpt(index),
      );
    }
  }
  for (const { index } of matches(/'/g)) {
    if (isHan(text[index - 1]) || isHan(text[index + 1])) {
      error(
        "quotation-marks",
        index,
        "A Chinese sentence quotes with “” and ‘’, not with half-width marks",
        excerpt(index),
      );
    }
  }

  for (const { index, 0: dash } of matches(/[—―]+/g)) {
    if (
      dash.length > 1 ||
      closesChinese(text[before(index)]) ||
      isChinese(text[after(index + dash.length - 1)])
    ) {
      error(
        "dash",
        index,
        "No dash (——). Use a comma, a colon or two sentences.",
      );
    }
  }
  for (const { index, 0: dash } of matches(/–|(?<=[ \t])-+(?=[ \t])/g)) {
    if (
      closesChinese(text[before(index)]) ||
      isChinese(text[after(index + dash.length - 1)])
    ) {
      error(
        "dash",
        index,
        "A hyphen is no dash. Use a comma, a colon or two sentences",
        excerpt(index),
      );
    }
  }

  for (const { index, 0: mark } of matches(/[,;:?!.]/g)) {
    const previous = text[index - 1];
    const next = text[index + 1];
    const following = after(index);
    const message = `A Chinese sentence uses full-width punctuation (，。：；？！), not "${mark}".`;
    if (mark === ".") {
      if (previous === "." || next === ".") {
        continue;
      }
      if (closesChinese(previous) && !isLatin(next)) {
        error("half-width-punctuation", index, message, excerpt(index));
      } else if (
        isLatin(previous) &&
        endsBlock(index) &&
        block.kind !== "heading"
      ) {
        warning(
          "latin-punctuation",
          index,
          "The block is Chinese and ends with a half-width period. Write 。 unless the period belongs to a name or an abbreviation",
          excerpt(index),
        );
      }
    } else if (mark === "?" || mark === "!") {
      if (closesChinese(previous) || isChinese(next)) {
        error("half-width-punctuation", index, message, excerpt(index));
      } else if (
        isLatin(previous) &&
        (endsBlock(index) || isChinese(text[following]))
      ) {
        warning(
          "latin-punctuation",
          index,
          `"${mark}" ends Latin text inside a Chinese block. Write a full-width mark unless it belongs to an English phrase.`,
          excerpt(index),
        );
      }
    } else if (mark === ":" && isDigit(previous) && isDigit(next)) {
      continue;
    } else if (closesChinese(previous) || isChinese(text[following])) {
      error("half-width-punctuation", index, message, excerpt(index));
    }
  }

  const open = [];
  const parenthesis = (index) =>
    error(
      "half-width-punctuation",
      index,
      "Parentheses in a Chinese sentence are full-width, also around Latin text",
      excerpt(index),
    );
  for (const { index, 0: mark } of matches(/[()]/g)) {
    if (mark === "(") {
      open.push(index);
      continue;
    }
    const start = open.pop();
    if (start === undefined) {
      if (isHan(text[index - 1]) || isChinese(text[index + 1])) {
        parenthesis(index);
      }
    } else if (
      HAN.test(text.slice(start + 1, index)) ||
      closesChinese(text[before(start)]) ||
      // `f(x)` and `item(s)` are Latin text. A group that starts a word is
      // part of the sentence it stands in.
      ((start === 0 || /\s/.test(text[start - 1])) &&
        isChinese(text[after(index)]))
    ) {
      parenthesis(start);
    }
  }
  for (const start of open) {
    if (closesChinese(text[before(start)]) || isHan(text[start + 1])) {
      parenthesis(start);
    }
  }

  for (let index = 0; index + 1 < text.length; index++) {
    if (!written(index) && !written(index + 1)) {
      continue;
    }
    const [left, right, third] = [
      text[index],
      text[index + 1],
      text[index + 2],
    ];
    if (
      (isHan(left) && isLatin(right)) ||
      (isLatin(left) && isHan(right)) ||
      // `.NET` and `$20` start with a mark and are Latin text all the same.
      (isHan(left) && right === "." && /[A-Za-z]/.test(third ?? "")) ||
      (isHan(left) && right === "$" && isDigit(third))
    ) {
      error(
        "chinese-latin-space",
        index,
        "One space between a Chinese character and a Latin letter or a digit",
        excerpt(index, 3),
      );
    }
  }

  for (const { index, 0: space } of matches(/[ \t]+/g)) {
    const left = text[index - 1];
    const right = text[index + space.length];
    // A space at the end of a line is no space of the sentence, and neither
    // is the one before the id marker of a heading.
    if (
      [left, right].some(
        (side) => side === undefined || side === "\n" || side === OBJECT,
      )
    ) {
      continue;
    }
    if (
      isFullWidth(left) ||
      isFullWidth(right) ||
      // A quotation mark is the Chinese one when Chinese text touches it.
      (QUOTES.includes(left) &&
        (isChinese(text[index - 2]) || isChinese(right))) ||
      (QUOTES.includes(right) &&
        (isChinese(left) || isChinese(text[index + space.length + 1])))
    ) {
      error(
        "punctuation-space",
        index,
        "No space next to full-width punctuation",
        excerpt(index),
      );
    }
  }

  for (const { index } of matches(UNITS)) {
    error(
      "unit-space",
      index,
      "One space between a digit and a unit",
      excerpt(index),
    );
  }
  for (const { index } of matches(/\d[ \t]+%/g)) {
    error("unit-space", index, "No space before %", excerpt(index));
  }

  for (const { index, 0: dots } of matches(/\.{3,}|。{2,}/g)) {
    if (
      dots[0] === "。" ||
      closesChinese(text[before(index)]) ||
      isChinese(text[after(index + dots.length - 1)])
    ) {
      error(
        "ellipsis",
        index,
        "An ellipsis in a sentence is ……",
        excerpt(index),
      );
    }
  }
  if (block.kind !== "string") {
    for (const { index } of matches(/(?<!…)…(?!…)/g)) {
      if (isHan(text[index - 1]) || isHan(text[index + 1])) {
        error(
          "ellipsis",
          index,
          "An ellipsis in a sentence is ……, twice the character",
          excerpt(index),
        );
      }
    }
  }

  if (["paragraph", "heading", "cell"].includes(block.kind)) {
    for (const { index } of matches(/\*\*/g)) {
      if (closesChinese(text[index - 1]) || isChinese(text[index + 2])) {
        error(
          "bold-marker",
          index,
          "Markdown does not read the ** of this line as bold. Put the punctuation mark after the closing ** or let one follow it.",
        );
      }
    }
  }

  if (block.kind === "heading") {
    let last = text.length - 1;
    while (last >= 0 && (!written(last) || /\s/.test(text[last]))) {
      last--;
    }
    if (last >= 0 && "。，：；！、.,:;!".includes(text[last])) {
      error(
        "heading-punctuation",
        last,
        "A heading has no punctuation at its end, except ？ for a question.",
      );
    }
  }

  for (const { index } of matches(/\bschemas\b/g)) {
    error(
      "schema-form",
      index,
      "schema takes no plural s in a Chinese sentence",
      excerpt(index),
    );
  }
  for (const { index } of matches(/\bSchema\b/g)) {
    const previous = text[before(index)];
    if (
      (isHan(previous) || "，、：；（".includes(previous ?? "\n")) &&
      !/[A-Z]/.test(text[after(index + 5)] ?? "")
    ) {
      warning(
        "schema-form",
        index,
        "schema is lower case inside a sentence. Schema is the first word of a sentence, heading, title, label or table cell",
        excerpt(index),
      );
    }
  }

  if (block.admonition !== null) {
    const labels = glossary.entries
      .filter(({ section }) => section.startsWith("Admonition labels"))
      .map(({ chinese }) => chinese);
    const body = text.slice(text.indexOf("]") + 1).trimStart();
    const label = labels.find((candidate) =>
      new RegExp(`^${candidate}\\s*[：:]`).test(body),
    );
    if (label !== undefined) {
      error(
        "admonition-label",
        text.indexOf(label),
        `The site renders the label of an admonition. Do not write "${label}：" at the start of its body.`,
      );
    }
  }

  return findings;
}

/**
 * The lines on which a rendering stands in the text a translator wrote.
 *
 * @param {TextBlock[]} blocks
 * @param {string} rendering
 * @param {string[]} own Longer renderings that contain it and are correct.
 * @returns {number[]}
 */
function renderingLines(blocks, rendering, own) {
  const found = [];
  for (const { text, kinds, lines } of blocks) {
    // A correct rendering keeps its length, so every index stays a line.
    const masked = own.reduce(
      (masked, correct) =>
        masked.replaceAll(correct, " ".repeat(correct.length)),
      text,
    );
    for (const { index } of masked.matchAll(new RegExp(rendering, "g"))) {
      if (kinds[index] === TEXT) {
        found.push(lines[index]);
      }
    }
  }
  return found;
}

/**
 * Compares a translation with its English source for what the text of the
 * translation alone cannot decide. Every finding is a warning.
 *
 * - A rendering that the glossary bans for a term (`模式` for schema) is
 *   reported when the source uses the term and the translation has the
 *   rendering more often than the source uses the terms it is right for
 *   (`模式` for mode and pattern).
 * - An exclamation mark the source does not have.
 *
 * @param {TextBlock[]} english
 * @param {TextBlock[]} chinese
 * @param {Glossary} glossary
 * @returns {BlockFinding[]}
 */
export function lintAgainstSource(english, chinese, glossary) {
  /** @type {BlockFinding[]} */
  const findings = [];
  const everyRendering = (entry) => [
    ...entry.renderings,
    ...entry.derived.map((term) => term.chinese),
  ];
  const keys = new Set(
    glossary.entries.flatMap(({ english, derived }) =>
      [...english, ...derived.map((term) => term.english)].map(termKey),
    ),
  );
  const source = translatableText(english);
  const uses = countUses(source, keys);
  /** @type {Map<string, number>} The uses of every word, by its key. */
  const words = new Map();
  for (const word of phrases(source).flat()) {
    words.set(wordKey(word), (words.get(wordKey(word)) ?? 0) + 1);
  }
  /**
   * The uses of words that derive from a term of one word and have no row:
   * `architectural` for `architecture`. A banned rendering is right for
   * them as well.
   */
  const derivations = (terms) =>
    [...new Set(terms.map(termKey))]
      .filter((key) => key.length > 4 && !key.includes(" "))
      .reduce(
        (sum, key) =>
          sum +
          [...words]
            .filter(([word]) => word !== key && word.startsWith(key))
            .reduce((uses, [, count]) => uses + count, 0),
        0,
      );
  /** The uses of terms. A use of `design pattern` is one of `pattern`. */
  const count = (terms) => {
    const counted = [...new Set(terms.map(termKey))];
    return counted
      .filter(
        (key) =>
          !counted.some(
            (part) => part !== key && ` ${key} `.includes(` ${part} `),
          ),
      )
      .reduce((sum, key) => sum + (uses.get(key) ?? 0), 0);
  };

  for (const entry of glossary.entries) {
    const used = count(entry.english);
    if (used === 0) {
      continue;
    }
    for (const banned of entry.not) {
      const lines = renderingLines(
        chinese,
        banned,
        everyRendering(entry).filter(
          (rendering) => rendering !== banned && rendering.includes(banned),
        ),
      );
      // The terms that the banned rendering is right for.
      const rightFor = glossary.entries.flatMap((other) =>
        other === entry
          ? []
          : [
              ...(other.renderings.some((rendering) =>
                rendering.includes(banned),
              )
                ? other.english
                : []),
              ...other.derived
                .filter((term) => term.chinese.includes(banned))
                .map((term) => term.english),
            ],
      );
      const allowed = count(rightFor) + derivations(rightFor);
      if (lines.length > allowed) {
        findings.push({
          line: lines[0],
          rule: "banned-rendering",
          severity: "warning",
          message:
            `The source uses "${entry.english[0]}" ${used} time(s) and the translation has ${banned} ${lines.length} time(s) (line ${[...new Set(lines)].join(", ")}). ` +
            `The glossary bans ${banned} for "${entry.english[0]}": write ${entry.chinese}. ` +
            (rightFor.length > 0
              ? `${banned} is right for ${[...new Set(rightFor.map((term) => term.toLowerCase()))].join(", ")}, which the source uses ${allowed} time(s).`
              : `No term of the glossary is rendered ${banned}.`),
        });
      }
    }
  }

  const marks = (blocks, pattern) =>
    blocks.flatMap((block) =>
      matchesOf(block, pattern).map(({ index }) => block.lines[index]),
    );
  const exclamations = marks(chinese, /[！!]/g);
  const sourceExclamations = marks(english, /!/g).length;
  if (exclamations.length > sourceExclamations) {
    findings.push({
      line: exclamations[0],
      rule: "exclamation",
      severity: "warning",
      message: `The translation has ${exclamations.length} exclamation mark(s) (line ${[...new Set(exclamations)].join(", ")}) and its source ${sourceExclamations}. No exclamation mark the source does not have.`,
    });
  }
  return findings;
}

/**
 * Checks one translation.
 *
 * @param {string} file The translation, relative to the project root.
 * @param {object} options
 * @param {string} options.projectRoot
 * @param {Glossary} options.glossary
 * @returns {Promise<Finding[]>} In the order of the lines.
 */
export async function lintFile(file, { projectRoot, glossary }) {
  const read = (name) => fs.readFileSync(path.join(projectRoot, name), "utf8");
  const exists = (name) => fs.existsSync(path.join(projectRoot, name));
  const text = read(file);
  /** @type {BlockFinding[]} */
  const findings = [];
  /** @type {TextBlock[]} */
  let chinese;
  /** @type {TextBlock[] | null} */
  let english = null;

  if (TRANSLATED_STRING_SET.test(file)) {
    const source = file.replace(TRANSLATED_STRING_SET, ".strings.ts");
    chinese = stringSetBlocks(text, file, { translated: true });
    english = exists(source) ? stringSetBlocks(read(source), source) : null;
  } else {
    const source = path.posix.join(
      CONTENT_DIRECTORY,
      path.posix.relative(TRANSLATED_CONTENT, file),
    );
    if (path.posix.basename(file) === "structure.yaml") {
      chinese = structureBlocks(text);
      english = exists(source) ? structureBlocks(read(source)) : null;
    } else {
      let translation;
      try {
        translation = await markdownFile(text, TRANSLATED_FRONTMATTER_KEYS);
      } catch (error) {
        // `npm run i18n:check` explains a file that the site cannot read.
        return [
          {
            file,
            line: 1,
            rule: "markdown",
            severity: "error",
            message: `The file cannot be read as Markdown: ${String(error.message).split("\n")[0]}`,
          },
        ];
      }
      chinese = translation.blocks;
      english = exists(source)
        ? await markdownFile(read(source), TRANSLATED_FRONTMATTER_KEYS).then(
            ({ blocks }) => blocks,
            () => null,
          )
        : null;
      for (const { key, value, raw, line } of translation.frontmatter) {
        if (!/^".*"$/.test(raw)) {
          findings.push({
            line,
            rule: "frontmatter-quotes",
            severity: "error",
            message: `Put the value of ${key} in double quotes.`,
          });
        }
        if (
          key === "description" &&
          HAN.test(value) &&
          !value.trimEnd().endsWith("。")
        ) {
          findings.push({
            line,
            rule: "description-period",
            severity: "error",
            message:
              "A description is one or two full sentences that end with 。.",
          });
        }
      }
    }
  }

  findings.push(...chinese.flatMap((block) => lintBlock(block, glossary)));
  if (english !== null) {
    findings.push(...lintAgainstSource(english, chinese, glossary));
  }

  // One finding per rule and line, with the excerpts of all of them.
  const merged = Map.groupBy(findings, ({ line, rule, severity, message }) =>
    [line, rule, severity, message].join("\n"),
  );
  return [...merged.values()]
    .map((group) => {
      const [{ line, rule, severity, message }] = group;
      const excerpts = [
        ...new Set(group.map(({ excerpt }) => excerpt).filter(Boolean)),
      ];
      return {
        file,
        line,
        rule,
        severity,
        message:
          excerpts.length > 0
            ? `${message.replace(/\.$/, "")}: ${excerpts.join(" | ")}`
            : message,
      };
    })
    .sort(
      (left, right) =>
        left.line - right.line || left.rule.localeCompare(right.rule),
    );
}

/**
 * Every translation of the project, as paths relative to its root, sorted:
 * the Markdown files and `structure.yaml` files below the collections of
 * the translated content, and the Chinese string sets. A file at the top of
 * the translated content, such as the glossary, is no translation.
 *
 * @param {string} projectRoot
 * @returns {string[]}
 */
export function listTranslations(projectRoot) {
  const content = path.join(projectRoot, TRANSLATED_CONTENT);
  const documents = fs.existsSync(content)
    ? fs
        .readdirSync(content, { recursive: true, withFileTypes: true })
        .filter((entry) => entry.isFile() && entry.parentPath !== content)
        .map((entry) =>
          path
            .relative(projectRoot, path.join(entry.parentPath, entry.name))
            .split(path.sep)
            .join("/"),
        )
        .filter((file) => /\.md$|(?:^|\/)structure\.yaml$/.test(file))
    : [];
  const stringSets = listStringSets(projectRoot)
    .map((source) => translatedStringSet(source, LOCALE))
    .filter((file) => fs.existsSync(path.join(projectRoot, file)));
  return [...documents, ...stringSets].sort();
}

/**
 * The translations that the arguments of the command name. A directory
 * stands for the translations below it, and an English source for its
 * translation. Throws for a path that names no translation.
 *
 * @param {string[]} targets Paths, relative to the working directory.
 * @param {string} projectRoot
 * @returns {string[]}
 */
export function resolveTranslations(targets, projectRoot) {
  const all = listTranslations(projectRoot);
  if (targets.length === 0) {
    return all;
  }
  return [
    ...new Set(
      targets.flatMap((target) => {
        const file = path
          .relative(projectRoot, path.resolve(target))
          .split(path.sep)
          .join("/");
        const translation = /\.strings\.ts$/.test(file)
          ? translatedStringSet(file, LOCALE)
          : (translatedContentFile(file, LOCALE) ?? file);
        const found = all.filter(
          (candidate) =>
            candidate === translation ||
            candidate.startsWith(`${translation.replace(/\/$/, "")}/`),
        );
        if (found.length === 0) {
          throw new Error(
            `${target} names no translation. A translation is a Markdown file or a structure.yaml below ${TRANSLATED_CONTENT}/<collection>/, or a string set Name.strings.${LOCALE}.ts.`,
          );
        }
        return found;
      }),
    ),
  ];
}

/**
 * A finding as the line the command prints.
 *
 * @param {Finding} finding
 */
export function formatFinding({ file, line, rule, message, severity }) {
  return `${file}:${line}: ${severity === "warning" ? "warning: " : ""}${rule}: ${message}`;
}

if (
  process.argv[1] &&
  import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href
) {
  const targets = process.argv.slice(2);
  let files;
  try {
    if (targets.some((target) => target.startsWith("-"))) {
      throw new Error(
        "Usage: node scripts/i18n/lint-translations.mjs [<file or directory>...]",
      );
    }
    files = resolveTranslations(targets, PROJECT_ROOT);
  } catch (error) {
    console.error(`[i18n] ${error.message}`);
    process.exit(2);
  }

  const glossary = readGlossary(PROJECT_ROOT);
  const findings = [];
  for (const file of files) {
    findings.push(
      ...(await lintFile(file, { projectRoot: PROJECT_ROOT, glossary })),
    );
  }
  const errors = findings.filter(({ severity }) => severity === "error");
  const warnings = findings.filter(({ severity }) => severity === "warning");
  for (const finding of [...errors, ...warnings]) {
    console.log(formatFinding(finding));
  }
  console.error(
    `[i18n] ${files.length} translation(s) checked against the glossary: ${errors.length} violation(s), ${warnings.length} warning(s).`,
  );
  if (errors.length > 0) {
    process.exitCode = 1;
  }
}
