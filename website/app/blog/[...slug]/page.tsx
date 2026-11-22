import path from "node:path";
import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { BlogIndexShell } from "@/src/components/BlogIndexShell";
import { BlogMetadata } from "@/src/components/BlogMetadata";
import { BlogShareBar } from "@/src/components/BlogShareBar";
import { BlogSidebar } from "@/src/components/BlogSidebar";
import { BlogTags } from "@/src/components/BlogTags";
import { DocsToolbar } from "@/src/components/DocsToolbar";
import toolbarStrings from "@/src/components/DocsToolbar.strings";
import { NotFoundContent } from "@/src/components/NotFoundContent";
import notFoundStrings from "@/src/components/NotFoundContent.strings";
import { PageStructuredData } from "@/src/components/PageStructuredData";
import { SidebarDrawer } from "@/src/components/SidebarDrawer";
import drawerStrings from "@/src/components/SidebarDrawer.strings";
import { TableOfContents } from "@/src/components/TableOfContents";
import { Picture } from "@/src/design-system/Picture";
import { SimilarPosts } from "@/src/components/SimilarPosts";
import { Typography } from "@/src/design-system/Typography";
import { YouTubeVideo } from "@/src/components/YouTubeVideo";
import {
  authorPageUrl,
  authorPersonId,
  createAuthorPersonNode,
} from "@/src/data/authors";
import { paginate, POSTS_PER_PAGE } from "@/src/helpers/blogPaging";
import {
  BLOG_ROOT,
  listBlogPosts,
  resolveBlogFile,
} from "@/src/helpers/blogPaths";
import {
  findSimilarPosts,
  listBlogPostSummaries,
} from "@/src/helpers/blogPosts";
import {
  BLOG_DESCRIPTION,
  BLOG_ID,
  createBlogItemListNode,
  createBlogNode,
} from "@/src/helpers/blogStructuredData";
import { compileDoc } from "@/src/helpers/compileDoc";
import { getLastModifiedFromGit } from "@/src/helpers/gitMetadata";
import {
  pageMetadata,
  routeAlternates,
  routeOpenGraphLocale,
} from "@/src/helpers/pageMetadata";
import { readFrontmatter } from "@/src/helpers/readFrontmatter";
import { estimateReadingTime } from "@/src/helpers/readingTime";
import { SITE_NAME, TWITTER_HANDLE } from "@/src/helpers/site";
import {
  getShareImageSrc,
  IMAGE_PLACEHOLDER_SRC,
} from "@/src/image-optimization/manifest";
import { toAbsoluteUrl } from "@/src/helpers/siteUrl";
import { shareCardSize } from "@/src/og/pageShareCardImage";
import {
  ORGANIZATION_ID,
  schemaId,
  schemaRef,
  type JsonLdNode,
} from "@/src/helpers/structuredData";
import { RouteBody } from "@/src/i18n/RouteBody";
import { routeLanguageTag, translatedFile } from "@/src/i18n/translated";

type BlogFrontmatter = {
  title?: string;
  description?: string;
  author?: string;
  authorUrl?: string;
  authorImageUrl?: string;
  date?: string;
  updated?: string;
  category?: string;
  tags?: string[];
  featuredVideoId?: string;
};

type Params = { slug: string[] };
type PageProps = { params: Promise<Params> };

export const dynamicParams = false;

/**
 * Synthetic slug that prerenders the static blog 404 page (`/blog/404`). nginx
 * serves it for unmatched blog URLs so the "browse the blog" link is in the HTML.
 */
const NOT_FOUND_SEGMENT = "404";

export function generateStaticParams(): Params[] {
  const postParams = listBlogPosts().map<Params>(({ stem }) => ({
    slug: [stem],
  }));

  const summaries = listBlogPostSummaries();
  const totalPages = Math.max(1, Math.ceil(summaries.length / POSTS_PER_PAGE));
  const pageParams: Params[] = [];
  for (let p = 2; p <= totalPages; p++) {
    pageParams.push({ slug: [String(p)] });
  }

  const params = [...postParams, ...pageParams, { slug: [NOT_FOUND_SEGMENT] }];
  // output: export requires at least one prerendered path; placeholder
  // renders 404 via notFound() when no content is present.
  return params.length > 0 ? params : [{ slug: ["__empty__"] }];
}

/** True when the slug is the synthetic blog 404 page. */
function isNotFoundSlug(slug: string[]): boolean {
  return slug.length === 1 && slug[0] === NOT_FOUND_SEGMENT;
}

export async function generateMetadata({
  params,
}: PageProps): Promise<Metadata> {
  const { slug } = await params;
  if (isNotFoundSlug(slug)) {
    return {
      title: notFoundStrings.pageTitle,
      robots: { index: false, follow: false },
    };
  }
  if (isPaginationSlug(slug)) {
    const pageNum = Number(slug[0]);
    const metadata = pageMetadata({
      title: `Blog, Page ${pageNum}`,
      description: `${BLOG_DESCRIPTION} Page ${pageNum}.`,
      path: `/blog/${pageNum}`,
    });
    const images = [
      {
        url: toAbsoluteUrl("/blog/opengraph-image"),
        ...shareCardSize,
        alt: "ChilliCream blog",
      },
    ];
    return {
      ...metadata,
      openGraph: { ...metadata.openGraph, images },
      twitter: { ...metadata.twitter, images },
    };
  }
  const rel = resolveBlogFile(slug);
  if (rel === null) {
    return {};
  }
  const { title, metaTitle, description } = readFrontmatter(
    path.join(BLOG_ROOT, rel),
  );
  const searchTitle = metaTitle ?? title;

  const stem = stemForSlug(slug);
  const summary = listBlogPostSummaries().find((s) => s.stem === stem);
  const featuredImageAbs = summary?.featuredImage
    ? toAbsoluteUrl(getShareImageSrc(summary.featuredImage))
    : undefined;
  const images = featuredImageAbs ? [featuredImageAbs] : undefined;
  const alternates = summary ? routeAlternates(summary.href) : undefined;

  return {
    title: searchTitle,
    description,
    ...(summary?.author
      ? {
          authors: [
            {
              name: summary.author,
              url: summary.authorProfile
                ? toAbsoluteUrl(authorPageUrl(summary.authorProfile))
                : (summary.authorUrl ?? undefined),
            },
          ],
        }
      : {}),
    ...(alternates ? { alternates } : {}),
    openGraph: {
      type: "article",
      siteName: SITE_NAME,
      ...(summary ? routeOpenGraphLocale(summary.href) : {}),
      title: searchTitle,
      description,
      images,
      url: alternates?.canonical,
      publishedTime: summary?.date,
      authors:
        summary?.authorProfile || summary?.authorUrl
          ? [
              summary.authorProfile
                ? toAbsoluteUrl(authorPageUrl(summary.authorProfile))
                : summary.authorUrl!,
            ]
          : summary?.author
            ? [summary.author]
            : undefined,
      tags: summary && summary.tags.length > 0 ? summary.tags : undefined,
    },
    twitter: {
      card: "summary_large_image",
      site: TWITTER_HANDLE,
      title: searchTitle,
      description,
      images,
    },
  };
}

export default async function BlogSlugPage({ params }: PageProps) {
  const { slug } = await params;

  if (isNotFoundSlug(slug)) {
    return <NotFoundContent secondary={{ href: "/blog", label: "blog" }} />;
  }

  if (isPaginationSlug(slug)) {
    return renderPagination(Number(slug[0]));
  }

  const rel = resolveBlogFile(slug);
  if (rel === null) {
    notFound();
  }

  const absPath = path.join(BLOG_ROOT, rel);
  const [{ content, source, frontmatter, toc }, lastModified] =
    await Promise.all([
      compileDoc<BlogFrontmatter>(absPath),
      getLastModifiedFromGit(absPath),
    ]);
  const readingTime = estimateReadingTime(source);

  const summaries = listBlogPostSummaries();
  const stem = stemForSlug(slug);
  const current = summaries.find((s) => s.stem === stem);
  if (!current) {
    notFound();
  }
  const similar = findSimilarPosts(current, summaries);
  const featuredImage = current.featuredImage;

  const sidebarPosts = summaries.slice(0, 10);
  const currentHref = current.href;
  // An `updated` date is the one of the English text. A translation has the
  // date of its own last change.
  const dateModified =
    (translatedFile(absPath) === null
      ? normalizeStructuredDate(frontmatter.updated)
      : undefined) ?? lastModified?.toISOString();
  const articleId = schemaId(currentHref, "article");
  const authorId = current.authorProfile
    ? authorPersonId(current.authorProfile)
    : schemaId(currentHref, "author");
  const imageId = schemaId(currentHref, "primary-image");
  const article: JsonLdNode = {
    "@type": "BlogPosting",
    "@id": articleId,
    url: toAbsoluteUrl(currentHref),
    headline: current.title,
    ...(current.description ? { description: current.description } : {}),
    datePublished: current.date,
    ...(dateModified ? { dateModified } : {}),
    ...(featuredImage ? { image: schemaRef(imageId) } : {}),
    ...(current.author ? { author: schemaRef(authorId) } : {}),
    publisher: schemaRef(ORGANIZATION_ID),
    mainEntityOfPage: schemaRef(schemaId(currentHref, "webpage")),
    isPartOf: schemaRef(BLOG_ID),
    ...(current.category ? { articleSection: current.category } : {}),
    ...(current.tags.length > 0 ? { keywords: current.tags } : {}),
    wordCount: readingTime.words,
    timeRequired: `PT${readingTime.minutes}M`,
    inLanguage: routeLanguageTag(currentHref),
    isAccessibleForFree: true,
  };
  const author: JsonLdNode | null = current.authorProfile
    ? createAuthorPersonNode(current.authorProfile)
    : current.author
      ? {
          "@type": "Person",
          "@id": authorId,
          name: current.author,
          ...(current.authorUrl
            ? { url: current.authorUrl, sameAs: [current.authorUrl] }
            : {}),
          ...(current.authorImageUrl &&
          current.authorImageUrl !== IMAGE_PLACEHOLDER_SRC
            ? { image: toAbsoluteUrl(current.authorImageUrl) }
            : {}),
        }
      : null;
  const image: JsonLdNode | null = featuredImage
    ? {
        "@type": "ImageObject",
        "@id": imageId,
        url: toAbsoluteUrl(getShareImageSrc(featuredImage)),
        contentUrl: toAbsoluteUrl(getShareImageSrc(featuredImage)),
        caption: current.title,
      }
    : null;
  const additionalNodes: JsonLdNode[] = [article, createBlogNode()];
  if (author) {
    additionalNodes.push(author);
  }
  if (image) {
    additionalNodes.push(image);
  }
  return (
    <div
      data-docs-layout
      className="cc-content-dark grid h-full grid-cols-1 lg:grid-cols-[20rem_1fr]"
    >
      <SidebarDrawer closeLabel={drawerStrings.closeLatestPosts}>
        <BlogSidebar posts={sidebarPosts} currentHref={currentHref} />
      </SidebarDrawer>
      <div className="min-w-0">
        <DocsToolbar
          menuLabel={toolbarStrings.openLatestPosts}
          menuPillLabel={toolbarStrings.latestPosts}
        />
        <div className="grid grid-cols-1 2xl:grid-cols-[1fr_20rem]">
          <main className="min-w-0 px-5 pt-16 pb-8 sm:px-12 2xl:pt-8">
            <PageStructuredData
              title={current.title}
              description={current.description ?? undefined}
              dateModified={dateModified}
              path={currentHref}
              pageType="ItemPage"
              breadcrumbs={[
                { name: "Home", path: "/" },
                { name: "Blog", path: "/blog" },
                { name: current.title },
              ]}
              mainEntity={schemaRef(articleId)}
              about={schemaRef(BLOG_ID)}
              additionalNodes={additionalNodes}
            />
            <RouteBody path={currentHref}>
              <article className="mx-auto max-w-5xl">
                {frontmatter.featuredVideoId ? (
                  <YouTubeVideo
                    videoId={frontmatter.featuredVideoId}
                    playlabel={`Play ${current.title}`}
                  />
                ) : featuredImage ? (
                  <Picture
                    src={featuredImage}
                    alt=""
                    priority
                    // Mirrors the layout: a max-w-5xl (1024px) column inside px-5
                    // (sm:px-12) page padding, so the browser picks the smallest
                    // sufficient variant instead of rounding the slot up to 100vw.
                    sizes="(max-width: 639px) calc(100vw - 2.5rem), (max-width: 1119px) calc(100vw - 6rem), 1024px"
                    className="mb-6 aspect-video w-full rounded-lg object-cover"
                  />
                ) : null}
                {frontmatter.title ? (
                  <Typography variant="h1">{frontmatter.title}</Typography>
                ) : null}
                <div className="flex flex-wrap items-center justify-between gap-4">
                  <BlogMetadata
                    author={current.author ?? undefined}
                    authorUrl={current.authorUrl ?? undefined}
                    authorProfileHref={
                      current.authorProfile
                        ? authorPageUrl(current.authorProfile)
                        : undefined
                    }
                    authorImageUrl={current.authorImageUrl ?? undefined}
                    date={frontmatter.date}
                    readingTime={readingTime.text}
                  />
                  <BlogShareBar
                    url={toAbsoluteUrl(current.href)}
                    title={frontmatter.title ?? ""}
                  />
                </div>
                <BlogTags tags={frontmatter.tags} />
                {content}
                <SimilarPosts posts={similar} />
              </article>
            </RouteBody>
          </main>
          <TableOfContents items={toc} />
        </div>
      </div>
    </div>
  );
}

function isPaginationSlug(slug: string[]): boolean {
  return slug.length === 1 && /^\d+$/.test(slug[0]);
}

function stemForSlug(slug: string[]): string {
  return slug[0];
}

function normalizeStructuredDate(value: string | undefined) {
  if (!value) {
    return undefined;
  }
  if (/^\d{4}-\d{2}-\d{2}$/.test(value)) {
    return value;
  }
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? undefined : date.toISOString();
}

function renderPagination(pageNum: number) {
  if (!Number.isInteger(pageNum) || pageNum < 2) {
    notFound();
  }
  const slice = paginate(listBlogPostSummaries(), pageNum);
  if (slice === null) {
    notFound();
  }

  const path = `/blog/${pageNum}`;
  const title = `Blog, Page ${pageNum}`;
  const description = `${BLOG_DESCRIPTION} Page ${pageNum}.`;
  const postList = createBlogItemListNode(
    path,
    `ChilliCream blog posts, page ${pageNum}`,
    slice.posts,
    (pageNum - 1) * POSTS_PER_PAGE + 1,
  );

  return (
    <RouteBody path={path}>
      <PageStructuredData
        title={title}
        description={description}
        path={path}
        pageType="CollectionPage"
        breadcrumbs={[
          { name: "Home", path: "/" },
          { name: "Blog", path: "/blog" },
          { name: `Page ${pageNum}` },
        ]}
        mainEntity={schemaRef(postList["@id"]!)}
        about={schemaRef(BLOG_ID)}
        additionalNodes={[createBlogNode(), postList]}
      />
      <BlogIndexShell
        title="Blog"
        posts={slice.posts}
        pagination={{
          currentPage: slice.currentPage,
          totalPages: slice.totalPages,
          hrefForPage: (p) => (p === 1 ? "/blog" : `/blog/${p}`),
        }}
      />
    </RouteBody>
  );
}
