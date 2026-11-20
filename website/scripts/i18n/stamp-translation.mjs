#!/usr/bin/env node
// Records the hash of the current English source in a translation, which
// makes the translation fresh:
//
//   node scripts/i18n/stamp-translation.mjs <translation>...
//
// Handles Chinese string sets (`*.strings.zh-cn.ts`). A string set is stamped
// only when it has the keys, placeholders and tags of its source and no key
// is marked `// untranslated`.
import fs from "node:fs";
import path from "node:path";
import process from "node:process";
import { pathToFileURL } from "node:url";
import { richTextNames } from "../../src/i18n/richText.ts";
import { sourceHash } from "../../src/i18n/translations.mjs";

const TRANSLATED_STRING_SET = /\.strings\.[a-z]{2}(?:-[a-z]{2})?\.ts$/;
const SOURCE_HASH_LINE = /^\/\/ sourceHash: .*\r?\n/;
const UNTRANSLATED = /\/\/ untranslated\b/;

/** Every string of a string set with its key path, e.g. `nav.docs`. */
function entries(strings, prefix = "") {
  return Object.entries(strings).flatMap(([key, value]) =>
    typeof value === "string"
      ? [[`${prefix}${key}`, value]]
      : entries(value, `${prefix}${key}.`),
  );
}

/**
 * What keeps a translated string set from matching its source. Empty when
 * the set can be stamped.
 *
 * @param {Record<string, unknown>} source
 * @param {Record<string, unknown>} translation
 */
export function stringSetProblems(source, translation) {
  const translated = new Map(entries(translation));
  const problems = [];
  for (const [key, text] of entries(source)) {
    if (!translated.has(key)) {
      problems.push(`${key}: missing`);
    } else if (
      richTextNames(text).join() !== richTextNames(translated.get(key)).join()
    ) {
      problems.push(
        `${key}: placeholders and tags differ from the source (${richTextNames(text).join(" ") || "none"})`,
      );
    }
    translated.delete(key);
  }
  for (const key of translated.keys()) {
    problems.push(`${key}: not in the source`);
  }
  return problems;
}

/**
 * Validates a translated string set against its source and writes the
 * `// sourceHash:` line. Returns the problems that prevent it.
 *
 * @param {string} file Path of the translated string set.
 */
export async function stampStringSet(file) {
  const sourceFile = file.replace(TRANSLATED_STRING_SET, ".strings.ts");
  if (!fs.existsSync(sourceFile)) {
    return [`the source ${sourceFile} does not exist`];
  }
  const text = fs.readFileSync(file, "utf8");
  if (UNTRANSLATED.test(text)) {
    return ["a key is still marked // untranslated"];
  }

  const load = async (target) =>
    (await import(`${pathToFileURL(path.resolve(target)).href}?${Date.now()}`))
      .default;
  const problems = stringSetProblems(await load(sourceFile), await load(file));
  if (problems.length === 0) {
    const hash = sourceHash(fs.readFileSync(sourceFile, "utf8"));
    fs.writeFileSync(
      file,
      `// sourceHash: ${hash}\n${text.replace(SOURCE_HASH_LINE, "")}`,
    );
  }
  return problems;
}

if (
  process.argv[1] &&
  import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href
) {
  const files = process.argv.slice(2);
  if (
    files.length === 0 ||
    files.some((file) => !TRANSLATED_STRING_SET.test(file))
  ) {
    console.error(
      "Usage: node scripts/i18n/stamp-translation.mjs <*.strings.zh-cn.ts>...",
    );
    process.exit(1);
  }
  let failed = false;
  for (const file of files) {
    const problems = await stampStringSet(file);
    if (problems.length > 0) {
      failed = true;
      console.error(
        `[i18n] ${file} was not stamped:\n  ${problems.join("\n  ")}`,
      );
    } else {
      console.log(`[i18n] Stamped ${file}.`);
    }
  }
  process.exit(failed ? 1 : 0);
}
