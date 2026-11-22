import type { MetadataRoute } from "next";
import { getLastModifiedFromGit } from "@/src/helpers/gitMetadata";
import {
  listIndexableRoutes,
  type IndexableRoute,
} from "@/src/helpers/indexableRoutes";
import { readFrontmatter } from "@/src/helpers/readFrontmatter";
import { toAbsoluteUrl } from "@/src/helpers/siteUrl";
import { isTranslated, translatedFile } from "@/src/i18n/translated";

export const dynamic = "force-static";

/**
 * The indexable routes this build renders in its own language. A route that
 * is not translated consolidates to the English page and is listed in the
 * English sitemap only.
 */
export default async function sitemap(): Promise<MetadataRoute.Sitemap> {
  const entries = await Promise.all(
    listIndexableRoutes()
      .filter((route) => isTranslated(route.path))
      .map(sitemapEntry),
  );

  return entries.sort((left, right) => left.url.localeCompare(right.url));
}

async function sitemapEntry(
  route: IndexableRoute,
): Promise<MetadataRoute.Sitemap[number]> {
  // A page that renders a Markdown document has a date only as a
  // translation: the last change of that file. The English sitemap gives
  // these pages no date, as before the site had translations.
  const lastModified = route.file
    ? await lastModifiedOf(route.file)
    : route.document && translatedFile(route.document) !== null
      ? await getLastModifiedFromGit(route.document)
      : undefined;
  return {
    url: toAbsoluteUrl(route.path),
    ...(lastModified ? { lastModified } : {}),
  };
}

// An explicit `updated` frontmatter field wins; otherwise the last git commit
// touching the file. Filesystem mtimes are deliberately not used: checkout
// and container-copy times change without the document changing. A route
// without a file has no `<lastmod>`, which is more useful than an
// unverifiable timestamp. A translated document is the page of its
// translation, which changes when that file changes and not with its source.
async function lastModifiedOf(file: string): Promise<Date | undefined> {
  if (translatedFile(file) !== null) {
    return getLastModifiedFromGit(file);
  }
  const { updated } = readFrontmatter(file);
  const explicit =
    typeof updated === "string" && updated.length > 0
      ? validDate(updated)
      : undefined;
  return explicit ?? (await getLastModifiedFromGit(file));
}

function validDate(value: string): Date | undefined {
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? undefined : date;
}
