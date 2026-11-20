// Which translations a build uses. Plain ESM on node:fs and node:path, shared
// by next.config.ts, the app and the node scripts. docs/website-i18n.md
// describes the rules.
import fs from "node:fs";
import path from "node:path";

/** Directories that hold components, relative to the project root. */
const SOURCE_ROOTS = ["app", "src"];

const STRING_SET = /\.strings\.ts$/;

/**
 * The English string sets under the project root, as paths relative to it
 * with `/` separators, sorted.
 *
 * @param {string} projectRoot
 */
export function listStringSets(projectRoot) {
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
      } else if (STRING_SET.test(entry.name)) {
        files.push(
          path.relative(projectRoot, absolute).split(path.sep).join("/"),
        );
      }
    }
  }
  return files.sort();
}

/**
 * Path of a string set's translation, next to the English file.
 *
 * @param {string} stringSet Path of the English string set.
 * @param {import("./config.mjs").Locale} locale
 */
export function translatedStringSet(stringSet, locale) {
  return stringSet.replace(STRING_SET, `.strings.${locale}.ts`);
}

/**
 * The English string sets a build of `locale` replaces with their
 * translation. A build never uses a translation that is not in this list.
 *
 * @param {import("./config.mjs").Locale} locale
 * @param {string} projectRoot
 */
export function liveStringSets(locale, projectRoot) {
  return listStringSets(projectRoot).filter((stringSet) =>
    fs.existsSync(
      path.join(projectRoot, translatedStringSet(stringSet, locale)),
    ),
  );
}
