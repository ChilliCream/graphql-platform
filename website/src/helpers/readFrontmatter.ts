import fs from "node:fs";
import matter from "gray-matter";

export type DocFrontmatter = {
  title?: string;
  /**
   * Overrides the browser tab / SEO `<title>` (and Open Graph title) without
   * changing the on-page `<h1>`, which still uses `title`. Use for terse
   * headings that need a richer, keyword-bearing title tag.
   */
  metaTitle?: string;
  description?: string;
  /**
   * `wide` gives a docs page the full width next to the sidebar. Its sections
   * move from the rail on the right to a bar at the top.
   */
  layout?: "wide";
  [key: string]: unknown;
};

export function readFrontmatter(absPath: string): DocFrontmatter {
  const raw = fs.readFileSync(absPath, "utf-8");
  const { data } = matter(raw);
  return data as DocFrontmatter;
}
