// The glossary of a locale (`content-<locale>/GLOSSARY.md`) as data. The file
// that translators read is the only source of the terms: the lint and the
// term collection parse its tables and never keep a copy.
import fs from "node:fs";
import path from "node:path";

/**
 * @typedef {object} DerivedTerm A term a note defines, `English: 中文`.
 * @property {string} english
 * @property {string} chinese
 */

/**
 * @typedef {object} GlossaryEntry A row of a term table.
 * @property {string} section The line that introduces the table.
 * @property {number} line Line of the row in the glossary.
 * @property {string} term The English cell as it is written.
 * @property {string[]} english The English terms of the row, without the
 *   qualifier in parentheses: `release (verb), ship` is `release` and `ship`.
 * @property {string} chinese The rendering as it is written.
 * @property {string[]} renderings The renderings of the row, one per term
 *   where the cell lists several (`第一方、第三方`).
 * @property {string[]} not Renderings the glossary bans for the terms.
 * @property {string} note
 * @property {DerivedTerm[]} derived
 */

/**
 * @typedef {object} Glossary
 * @property {string[]} names The names that stay in English.
 * @property {GlossaryEntry[]} entries
 */

/** The columns of a term table. The second one is the rendering. */
const TABLE_HEADERS = [
  ["English", "Chinese", "Not", "Note"],
  ["English", "Write", "Not", "Note"],
];
const NAMES_HEADING = "## Names that stay in English";
const HAN = /\p{Script=Han}/u;

/** Path of the glossary of the Chinese translations, below the project. */
export const GLOSSARY_FILE = "content-zh-cn/GLOSSARY.md";

/**
 * The cells of a table row, or `null` for a line that is no row.
 *
 * @param {string} line
 * @returns {string[] | null}
 */
function tableCells(line) {
  const row = line.trim();
  if (!row.startsWith("|") || !row.endsWith("|") || row.length < 2) {
    return null;
  }
  return row
    .slice(1, -1)
    .split(/(?<!\\)\|/)
    .map((cell) => cell.trim().replaceAll("\\|", "|"));
}

/**
 * The terms a note defines. A note is a row of sentences, and a sentence of
 * the form `English: 中文` is a term that derives from the term of the row.
 *
 * @param {string} note
 * @returns {DerivedTerm[]}
 */
function derivedTerms(note) {
  return note
    .split(/\.\s+/)
    .map((sentence) => /^([^:]+): (.+?)\.?$/.exec(sentence.trim()))
    .filter((match) => match && !HAN.test(match[1]) && HAN.test(match[2]))
    .map(([, english, chinese]) => ({
      english: english.replace(/^(?:An?|The|To) /, "").trim(),
      chinese: chinese.trim(),
    }));
}

/**
 * Parses the text of a glossary. Throws for a table that is not a term
 * table in the fixed column shape, with the line that breaks it, because a
 * table the tools cannot read would switch their checks off without notice.
 *
 * @param {string} text
 * @returns {Glossary}
 */
export function parseGlossary(text) {
  const lines = text.split(/\r?\n/);
  const fail = (index, message) => {
    throw new Error(`GLOSSARY.md:${index + 1}: ${message}`);
  };

  const namesStart = lines.indexOf(NAMES_HEADING);
  if (namesStart === -1) {
    throw new Error(`GLOSSARY.md has no section "${NAMES_HEADING}".`);
  }
  const names = [];
  for (let index = namesStart + 1; index < lines.length; index++) {
    const line = lines[index];
    if (line.startsWith("## ")) {
      break;
    }
    if (!line.startsWith("- ")) {
      continue;
    }
    const list = /^- [^:]+: (.+?)\.?$/.exec(line)?.[1];
    if (list === undefined) {
      fail(index, "A list of names is `- <kind>: Name, Name, Name.`");
    }
    names.push(...list.split(", ").map((name) => name.trim()));
  }
  if (names.length === 0) {
    fail(namesStart, "The section lists no name.");
  }

  /** @type {GlossaryEntry[]} */
  const entries = [];
  let section = "";
  for (let index = 0; index < lines.length; index++) {
    const header = tableCells(lines[index]);
    if (header === null) {
      if (lines[index].trim() !== "") {
        section = lines[index].replace(/^#+\s*/, "").replace(/:$/, "");
      }
      continue;
    }
    if (
      !TABLE_HEADERS.some((columns) => columns.join("|") === header.join("|"))
    ) {
      fail(
        index,
        `The columns of a term table are ${TABLE_HEADERS.map((columns) => `"${columns.join(" | ")}"`).join(" or ")}, not "${header.join(" | ")}".`,
      );
    }
    if (!/^[\s|:-]+$/.test(lines[index + 1] ?? "")) {
      fail(index + 1, "A table header is followed by its delimiter row.");
    }
    for (index += 2; index < lines.length; index++) {
      const cells = tableCells(lines[index]);
      if (cells === null) {
        break;
      }
      if (cells.length !== header.length) {
        fail(index, `The row has ${cells.length} cells, not ${header.length}.`);
      }
      const [english, chinese, not, note] = cells;
      if (english === "" || chinese === "") {
        fail(index, "A row names the English term and its rendering.");
      }
      entries.push({
        section,
        line: index + 1,
        term: english,
        english: english
          .split(", ")
          .map((term) =>
            term
              .replace(/\s*\([^)]*\)/g, "")
              .replace(/^the /, "")
              .trim(),
          )
          .filter((term) => term !== ""),
        chinese,
        renderings: chinese.split("、").map((rendering) => rendering.trim()),
        not: not === "" ? [] : not.split("、").map((banned) => banned.trim()),
        note,
        derived: derivedTerms(note),
      });
    }
    index--;
  }
  if (entries.length === 0) {
    throw new Error("GLOSSARY.md has no term table.");
  }
  return { names, entries };
}

/**
 * The glossary of the Chinese translations of a project.
 *
 * @param {string} projectRoot
 * @returns {Glossary}
 */
export function readGlossary(projectRoot) {
  return parseGlossary(
    fs.readFileSync(path.join(projectRoot, GLOSSARY_FILE), "utf8"),
  );
}

/**
 * Every English term the glossary has an answer for: the terms of the rows,
 * the terms their notes define and the names that stay in English.
 *
 * @param {Glossary} glossary
 * @returns {string[]}
 */
export function coveredTerms({ names, entries }) {
  return [
    ...names,
    ...entries.flatMap(({ english, derived }) => [
      ...english,
      ...derived.map((term) => term.english),
    ]),
  ];
}

/**
 * The form under which an English word is counted, so that a term covers
 * its inflections: lower case, without a plural ending, `-ing`, `-ed`, a
 * final `e` and a doubled final consonant. `caching`, `cached` and `caches`
 * are all `cach`. It is a key,
 * not a word, and two different words can share one.
 *
 * @param {string} word
 */
export function wordKey(word) {
  let key = word.toLowerCase().replace(/['’]s$/, "");
  if (key.length > 4 && key.endsWith("ies")) {
    key = `${key.slice(0, -3)}y`;
  } else if (/(?:ss|sh|ch|x|z)es$/.test(key)) {
    key = key.slice(0, -2);
  } else if (
    key.length > 2 &&
    key.endsWith("s") &&
    !/(?:ss|us|sis|xis)$/.test(key)
  ) {
    key = key.slice(0, -1);
  }
  const stem = /^(.{3,}?)(?:ing|ed)$/.exec(key)?.[1];
  if (stem !== undefined && /[aeiouy]/.test(stem)) {
    key = stem;
  }
  if (key.length > 3 && key.endsWith("e")) {
    key = key.slice(0, -1);
  }
  // `mapping` and `mapped` are `map`, and so that `calling` and `call` stay
  // one key, every word loses a doubled final consonant. `cookies` and
  // `cookie` meet in `cooky`.
  key = key.replace(/([b-df-hj-np-tv-z])\1$/, "$1");
  return key.length > 3 && key.endsWith("i") ? `${key.slice(0, -1)}y` : key;
}

/**
 * The words of an English text, split where a sentence or a phrase ends, so
 * that no phrase is read across a punctuation mark. A hyphen joins two words
 * of one phrase, and so does a slash: `real-time` is `real` and `time`.
 *
 * @param {string} text
 * @returns {string[][]} The words of each stretch of text, as written.
 */
export function phrases(text) {
  return text
    .split(/[^A-Za-z0-9'’+#./\s-]+|\.(?=\s|$)|\s-+\s|\s*\n\s*\n\s*/)
    .map((stretch) => stretch.match(/[A-Za-z][A-Za-z'’]*[A-Za-z]|[A-Za-z]/g))
    .filter((words) => words !== null);
}

/**
 * The key of a term of one or more words, see {@link wordKey}.
 *
 * @param {string} term
 */
export function termKey(term) {
  return phrases(term).flat().map(wordKey).join(" ");
}

/**
 * The longest glossary term a row of words starts with at `index`, as its
 * number of words, or 0 when none starts there.
 *
 * @param {string[]} keys The keys of the words.
 * @param {number} index
 * @param {Set<string>} terms Keys of the terms, see {@link termKey}.
 * @param {number} longest Number of words of the longest term.
 */
export function termLength(keys, index, terms, longest) {
  for (
    let length = Math.min(longest, keys.length - index);
    length > 0;
    length--
  ) {
    if (terms.has(keys.slice(index, index + length).join(" "))) {
      return length;
    }
  }
  return 0;
}

/**
 * How often an English text uses each of the terms, by the key of the term.
 * Every use counts, also inside a longer term: `source schema` is a use of
 * `schema` and one of `source schema`.
 *
 * @param {string} text
 * @param {Set<string>} terms Keys of the terms, see {@link termKey}.
 * @returns {Map<string, number>}
 */
export function countUses(text, terms) {
  const longest = Math.max(
    1,
    ...[...terms].map((term) => term.split(" ").length),
  );
  const counts = new Map();
  for (const words of phrases(text)) {
    const keys = words.map(wordKey);
    for (let index = 0; index < keys.length; index++) {
      for (let length = 1; length <= longest; length++) {
        const term = keys.slice(index, index + length).join(" ");
        if (index + length <= keys.length && terms.has(term)) {
          counts.set(term, (counts.get(term) ?? 0) + 1);
        }
      }
    }
  }
  return counts;
}
