#!/usr/bin/env node
// Brings the translation of a string set in line with the keys of its
// English source, without translating anything:
//
//   node scripts/i18n/sync-strings.mjs <English string set>...
//
// Run it after an English change that adds, removes or renames a key, or
// that changes the placeholders or tags of a string. A key the source no
// longer has is removed. A key that is new, and a string whose placeholders
// or tags do not fit its source, gets the English text and the marker
// `// untranslated`. Every other string and the recorded hash stay as they
// are, so the translation is valid again and still stale.
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { fileURLToPath, pathToFileURL } from "node:url";
import ts from "typescript";
import { richTextProblem } from "../../src/i18n/richText.ts";
import { translatedStringSet } from "../../src/i18n/translations.mjs";
import {
  flatten,
  isNested,
  loadStrings,
  printStringSet,
  stringSetProblem,
} from "./string-set.mjs";

const PROJECT_ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
);

/** The locale translations are written for. English is the source. */
const LOCALE = "zh-cn";

const STRING_SET = /\.strings\.ts$/;
const HASH_LINE = /^\/\/ sourceHash: (\S+)\r?\n/;
const MARKER = /^\/\/\s*untranslated\s*$/;

/**
 * @typedef {object} SyncedStringSet
 * @property {string} translation The translation, relative to the project
 *   root.
 * @property {boolean} exists Whether the translation exists. A string set
 *   without one needs no sync.
 * @property {boolean} changed Whether the translation was written.
 * @property {string[]} added Keys of the source the translation lacked.
 * @property {string[]} removed Keys the source no longer has.
 * @property {{ key: string, problem: string }[]} reset Strings whose
 *   placeholders or tags did not fit the source.
 */

/** One key of a path of keys, for a set of such paths. */
const pathId = (keys) => JSON.stringify(keys);

/**
 * The paths of the strings of a translation that carry `// untranslated`
 * after their value.
 *
 * @param {string} text Text of the translation.
 * @returns {Set<string>} The paths as {@link pathId}.
 */
function markedStrings(text) {
  const file = ts.createSourceFile(
    "strings.ts",
    text,
    ts.ScriptTarget.Latest,
    true,
  );
  const marked = new Set();
  const visit = (object, keys) => {
    for (const property of object.properties) {
      if (!ts.isPropertyAssignment(property)) {
        continue;
      }
      const keyPath = [...keys, property.name.text];
      if (ts.isObjectLiteralExpression(property.initializer)) {
        visit(property.initializer, keyPath);
        continue;
      }
      // The marker follows the comma that ends the property.
      const end = text[property.end] === "," ? property.end + 1 : property.end;
      const comments = ts.getTrailingCommentRanges(text, end) ?? [];
      if (
        comments.some((comment) =>
          MARKER.test(text.slice(comment.pos, comment.end)),
        )
      ) {
        marked.add(pathId(keyPath));
      }
    }
  };

  for (const statement of file.statements) {
    if (!ts.isExportAssignment(statement)) {
      continue;
    }
    let expression = statement.expression;
    while (
      ts.isSatisfiesExpression(expression) ||
      ts.isAsExpression(expression) ||
      ts.isParenthesizedExpression(expression)
    ) {
      expression = expression.expression;
    }
    if (ts.isObjectLiteralExpression(expression)) {
      visit(expression, []);
    }
  }
  return marked;
}

/**
 * Brings the translation of an English string set in line with its keys.
 *
 * @param {string} source Path of the English string set.
 * @param {string} projectRoot
 * @returns {Promise<SyncedStringSet>}
 */
export async function syncStrings(source, projectRoot = PROJECT_ROOT) {
  const file = path
    .relative(projectRoot, path.resolve(source))
    .split(path.sep)
    .join("/");
  if (!STRING_SET.test(file)) {
    throw new Error(`${source} is not an English string set (*.strings.ts).`);
  }
  const translation = translatedStringSet(file, LOCALE);
  const target = path.join(projectRoot, translation);
  /** @type {SyncedStringSet} */
  const result = {
    translation,
    exists: fs.existsSync(target),
    changed: false,
    added: [],
    removed: [],
    reset: [],
  };
  if (!result.exists) {
    return result;
  }

  const english = fs.readFileSync(path.join(projectRoot, file), "utf8");
  const text = fs.readFileSync(target, "utf8");
  const hash = HASH_LINE.exec(text)?.[1];
  if (hash === undefined) {
    throw new Error(
      `The first line of ${translation} is not \`// sourceHash: <hash>\`. npm run i18n:start writes it.`,
    );
  }
  // Neither file is printed again unless both are trees of string literals.
  for (const [name, content] of [
    [file, english],
    [translation, text],
  ]) {
    const problem = stringSetProblem(content, name);
    if (problem !== null) {
      throw new Error(`${name} is no string set. ${problem}`);
    }
  }
  const strings = await loadStrings(path.join(projectRoot, file), english);
  const translated = await loadStrings(target, text);
  const marked = markedStrings(text);

  /**
   * The strings of the source with the translation of each one that has a
   * translation that fits it.
   */
  const merge = (sourceStrings, translatedStrings, keys) =>
    Object.fromEntries(
      Object.entries(sourceStrings).map(([key, value]) => {
        const keyPath = [...keys, key];
        const existing = Object.hasOwn(translatedStrings, key)
          ? translatedStrings[key]
          : undefined;
        if (isNested(value)) {
          return [
            key,
            merge(value, isNested(existing) ? existing : {}, keyPath),
          ];
        }
        if (typeof value !== "string") {
          throw new Error(
            `"${keyPath.join(".")}" of ${file} is not a string or an object of strings.`,
          );
        }
        if (typeof existing !== "string") {
          result.added.push(keyPath.join("."));
        } else {
          const problem = richTextProblem(value, existing);
          if (problem === null) {
            return [key, existing];
          }
          result.reset.push({ key: keyPath.join("."), problem });
        }
        marked.add(pathId(keyPath));
        return [key, value];
      }),
    );
  const merged = merge(strings, translated, []);

  const kept = new Set(flatten(strings).map(([key]) => key));
  result.removed = flatten(translated)
    .map(([key]) => key)
    .filter((key) => !kept.has(key));

  const content = await printStringSet({
    target,
    hash,
    strings: merged,
    untranslated: (keys) => marked.has(pathId(keys)),
  });
  if (content !== text) {
    fs.writeFileSync(target, content);
    result.changed = true;
  }
  return result;
}

if (
  process.argv[1] &&
  import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href
) {
  const sources = process.argv.slice(2);
  if (sources.length === 0) {
    console.error(
      "Usage: node scripts/i18n/sync-strings.mjs <English string set>...",
    );
    process.exit(1);
  }
  for (const source of sources) {
    try {
      const synced = await syncStrings(source);
      if (!synced.exists) {
        console.log(`[i18n] ${source} has no translation. Nothing to sync.`);
        continue;
      }
      if (!synced.changed) {
        console.log(`[i18n] ${synced.translation} has the keys of its source.`);
        continue;
      }
      console.log(`[i18n] Synced ${synced.translation}.`);
      if (synced.added.length > 0) {
        console.log(`  Added in English: ${synced.added.join(", ")}`);
      }
      if (synced.removed.length > 0) {
        console.log(`  Removed: ${synced.removed.join(", ")}`);
      }
      for (const { key, problem } of synced.reset) {
        console.log(`  Reset to English: ${key} (${problem})`);
      }
    } catch (error) {
      console.error(`[i18n] ${error.message}`);
      process.exitCode = 1;
    }
  }
}
