import path from "node:path";
import matter from "gray-matter";
import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { DocPageMeta } from "@/src/components/DocPageMeta";
import { EditOnGitHub } from "@/src/components/EditOnGitHub";
import { HeadingTags } from "@/src/components/HeadingTags";
import { PageStructuredData } from "@/src/components/PageStructuredData";
import { TableOfContents } from "@/src/components/TableOfContents";
import { Typography } from "@/src/design-system/Typography";
import { NotFoundContent } from "@/src/components/NotFoundContent";
import notFoundStrings from "@/src/components/NotFoundContent.strings";
import { docBreadcrumbs } from "@/src/helpers/buildContentTree";
import { compileDoc } from "@/src/helpers/compileDoc";
import {
  CONTENT_ROOT,
  encodeDocId,
  listDocProducts,
  listDocSlugs,
  NOT_FOUND_SEGMENT,
  resolveFile,
} from "@/src/helpers/docsParams";
import {
  getGitMetadata,
  getLastModifiedFromGit,
} from "@/src/helpers/gitMetadata";
import { githubEditUrl } from "@/src/helpers/githubEditUrl";
import {
  routeAlternates,
  routeOpenGraphLocale,
} from "@/src/helpers/pageMetadata";
import { SITE_NAME, TWITTER_HANDLE } from "@/src/helpers/site";
import { readFrontmatter } from "@/src/helpers/readFrontmatter";
import { toAbsoluteUrl } from "@/src/helpers/siteUrl";
import { RouteBody } from "@/src/i18n/RouteBody";
import { DEFAULT_LOCALE } from "@/src/i18n/config.mjs";
import { LOCALE } from "@/src/i18n/locale";
import {
  canonicalUrl,
  routeLanguageTag,
  translatedFile,
} from "@/src/i18n/translated";
import {
  ORGANIZATION_ID,
  schemaId,
  schemaRef,
  type JsonLdNode,
} from "@/src/helpers/structuredData";

type Params = {
  slug: string[];
};

type PageProps = {
  params: Promise<Params>;
};

export const dynamicParams = false;

export function generateStaticParams(): Params[] {
  const docs = listDocSlugs().map((slug) => ({ slug }));

  // Static 404 pages: one per product plus a docs-level fallback. nginx serves
  // the closest one for unmatched docs URLs so the secondary link is in the HTML.
  const notFound: Params[] = [
    { slug: [NOT_FOUND_SEGMENT] },
    ...listDocProducts().map((product) => ({
      slug: [product, NOT_FOUND_SEGMENT],
    })),
  ];

  return [...docs, ...notFound];
}

/** Builds the secondary link for a 404 slug, or `null` if it is not one. */
function notFoundSecondary(
  slug: string[],
): { href: string; label: "docs" | "productDocs" } | null {
  if (slug[slug.length - 1] !== NOT_FOUND_SEGMENT) {
    return null;
  }
  if (slug.length > 1) {
    const product = slug[0];
    return { href: `/docs/${product}`, label: "productDocs" };
  }
  return { href: "/docs", label: "docs" };
}

function isHumanContributor(author: string): boolean {
  return (
    author !== "Unknown" &&
    !/(?:\[bot\]|\bbot\b|automation|github actions|dependabot|renovate)/i.test(
      author,
    )
  );
}

export async function generateMetadata({
  params,
}: PageProps): Promise<Metadata> {
  const { slug } = await params;
  if (notFoundSecondary(slug) !== null) {
    return {
      title: notFoundStrings.pageTitle,
      robots: { index: false, follow: false },
    };
  }
  const rel = resolveFile(slug);
  if (rel === null) {
    return {};
  }
  const { title, metaTitle, description, tags } = readFrontmatter(
    path.join(CONTENT_ROOT, rel),
  );
  const docTags = Array.isArray(tags)
    ? tags.filter((t): t is string => typeof t === "string" && t.length > 0)
    : [];
  const lastModified = await getLastModifiedFromGit(
    path.join(CONTENT_ROOT, rel),
  );

  // Surface the product in the title tag ("OpenAPI Adapter - Hot Chocolate"),
  // since searches almost always include the product name. Skip the suffix on
  // product index pages, where the title already is the product name. A page
  // may set `metaTitle` to override the tag verbatim (no product suffix) while
  // keeping a terse on-page heading.
  const product = docBreadcrumbs(slug.slice(0, 1))[0]?.name;
  const pageTitle =
    metaTitle ??
    (title && product && title !== product ? `${title} - ${product}` : title);

  const route = `/docs/${slug.join("/")}`;
  const alternates = routeAlternates(route);

  const id = encodeDocId(slug);
  const ogImage = {
    url: toAbsoluteUrl(`/docs-og/${id}/opengraph-image`),
    width: 1200,
    height: 630,
    type: "image/png",
    alt: title ? `${title} documentation` : "ChilliCream documentation",
  };

  return {
    // `absolute` bypasses the layout's "%s - ChilliCream" template; the
    // product suffix replaces it.
    title: pageTitle ? { absolute: pageTitle } : undefined,
    description,
    alternates,
    openGraph: {
      type: "article",
      siteName: SITE_NAME,
      ...routeOpenGraphLocale(route),
      title: pageTitle,
      description,
      images: [ogImage],
      url: alternates.canonical,
      modifiedTime: lastModified?.toISOString(),
      tags: docTags.length > 0 ? docTags : undefined,
    },
    twitter: {
      card: "summary_large_image",
      site: TWITTER_HANDLE,
      title: pageTitle,
      description,
      images: [ogImage],
    },
  };
}

export default async function DocPage({ params }: PageProps) {
  const { slug } = await params;

  const secondary = notFoundSecondary(slug);
  if (secondary !== null) {
    return <NotFoundContent secondary={secondary} />;
  }

  const rel = resolveFile(slug);

  if (rel === null) {
    notFound();
  }

  const absolutePath = path.join(CONTENT_ROOT, rel);
  const {
    content,
    source,
    frontmatter,
    toc,
    tags: pageTags,
  } = await compileDoc(absolutePath);
  // A site in another locale has no Markdown sidecar to fetch, so the page
  // carries the Markdown it renders.
  const fallbackMarkdownBody =
    process.env.NODE_ENV === "development" || LOCALE !== DEFAULT_LOCALE
      ? matter(source).content.trim()
      : undefined;
  const gitMeta = await getGitMetadata(absolutePath);
  const lastModified = await getLastModifiedFromGit(absolutePath);

  const pageHref = `/docs/${slug.join("/")}`;
  const crumbs = [
    { name: "Docs", href: "/docs" },
    ...docBreadcrumbs(slug),
  ].filter((c, i, all) => c.href !== null || i === all.length - 1);
  // Pages that exist on disk but are not (yet) referenced in the navigation
  // tree still get a leaf crumb, named by their frontmatter title.
  if (crumbs[crumbs.length - 1]?.href !== pageHref) {
    crumbs.push({
      name: frontmatter.title ?? slug[slug.length - 1],
      href: pageHref,
    });
  }
  const title = frontmatter.title ?? slug[slug.length - 1];
  const fallbackMarkdown =
    fallbackMarkdownBody === undefined
      ? undefined
      : `# ${title}\n\n${fallbackMarkdownBody}`.trim();
  const description = frontmatter.description;
  const articleId = schemaId(pageHref, "article");
  const imageId = schemaId(pageHref, "primary-image");
  const imageUrl = toAbsoluteUrl(
    `/docs-og/${encodeDocId(slug)}/opengraph-image`,
  );
  const article: JsonLdNode = {
    "@type": ["TechArticle", "Article"],
    "@id": articleId,
    url: canonicalUrl(pageHref),
    headline: title,
    ...(description ? { description } : {}),
    ...(lastModified ? { dateModified: lastModified.toISOString() } : {}),
    image: schemaRef(imageId),
    author: schemaRef(ORGANIZATION_ID),
    ...(gitMeta && isHumanContributor(gitMeta.author)
      ? {
          contributor: {
            "@type": "Person",
            name: gitMeta.author,
          },
        }
      : {}),
    publisher: schemaRef(ORGANIZATION_ID),
    mainEntityOfPage: schemaRef(schemaId(pageHref, "webpage")),
    inLanguage: routeLanguageTag(pageHref),
    isAccessibleForFree: true,
  };
  const image: JsonLdNode = {
    "@type": "ImageObject",
    "@id": imageId,
    url: imageUrl,
    contentUrl: imageUrl,
    width: 1200,
    height: 630,
    caption: `${title} documentation`,
  };
  const structuredBreadcrumbs = [
    { name: "Home", path: "/" },
    ...crumbs.map((crumb, index) => ({
      name: crumb.name,
      ...(crumb.href && index < crumbs.length - 1 ? { path: crumb.href } : {}),
    })),
  ];

  return (
    <div className="grid grid-cols-1 2xl:grid-cols-[1fr_20rem]">
      <main className="min-w-0 px-5 py-8 sm:px-12">
        <PageStructuredData
          title={title}
          description={description}
          dateModified={lastModified?.toISOString()}
          path={pageHref}
          breadcrumbs={structuredBreadcrumbs}
          mainEntity={schemaRef(articleId)}
          additionalNodes={[article, image]}
        />
        <RouteBody path={pageHref} belowToolbar>
          <article className="mx-auto max-w-5xl">
            {frontmatter.title ? (
              <Typography
                variant="h1"
                className={
                  (pageTags.since ?? pageTags.requiresNitro)
                    ? "flex flex-wrap items-center"
                    : ""
                }
                adornment={<HeadingTags {...pageTags} />}
              >
                {frontmatter.title}
              </Typography>
            ) : null}

            {content}

            <EditOnGitHub
              href={githubEditUrl(
                path.relative(
                  process.cwd(),
                  translatedFile(absolutePath) ?? absolutePath,
                ),
              )}
            />

            {gitMeta ? (
              <DocPageMeta
                isoDate={gitMeta.isoDate}
                displayDate={gitMeta.displayDate}
                author={gitMeta.author}
              />
            ) : null}
          </article>
        </RouteBody>
      </main>
      <TableOfContents
        fallbackMarkdown={fallbackMarkdown}
        items={toc}
        {...(LOCALE === DEFAULT_LOCALE
          ? { markdownUrl: `${pageHref}.md` }
          : {})}
        title={title}
      />
    </div>
  );
}
