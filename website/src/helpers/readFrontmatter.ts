import fs from "node:fs";
import matter from "gray-matter";
import { translatedFile } from "@/src/i18n/translated";
import { TRANSLATED_FRONTMATTER_KEYS } from "@/src/i18n/translations.mjs";

export type DocFrontmatter = {
  title?: string;
  /**
   * Overrides the browser tab / SEO `<title>` (and Open Graph title) without
   * changing the on-page `<h1>`, which still uses `title`. Use for terse
   * headings that need a richer, keyword-bearing title tag.
   */
  metaTitle?: string;
  description?: string;
  [key: string]: unknown;
};

/**
 * Frontmatter of a content file in the language of this build. The English
 * file supplies every key, and its translation replaces the translated ones.
 */
export function readFrontmatter(absPath: string): DocFrontmatter {
  const source = readSourceFrontmatter(absPath);
  const translation = translatedFile(absPath);
  if (translation === null) {
    return source;
  }
  const translated = readSourceFrontmatter(translation);
  return {
    ...source,
    ...Object.fromEntries(
      TRANSLATED_FRONTMATTER_KEYS.filter((key) => key in translated).map(
        (key) => [key, translated[key]],
      ),
    ),
  };
}

/** Frontmatter of the file itself, whatever the language of this build. */
export function readSourceFrontmatter(absPath: string): DocFrontmatter {
  const raw = fs.readFileSync(absPath, "utf-8");
  const { data } = matter(raw);
  return data as DocFrontmatter;
}
