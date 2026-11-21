import type { Metadata } from "next";
import { BlogIndexShell } from "@/src/components/BlogIndexShell";
import { PageStructuredData } from "@/src/components/PageStructuredData";
import { paginate } from "@/src/helpers/blogPaging";
import {
  BLOG_FEED_PATH,
  listBlogFeedPosts,
  listBlogPostSummaries,
} from "@/src/helpers/blogPosts";
import {
  BLOG_ID,
  createBlogItemListNode,
  createBlogNode,
} from "@/src/helpers/blogStructuredData";
import { pageMetadata } from "@/src/helpers/pageMetadata";
import { toAbsoluteUrl } from "@/src/helpers/siteUrl";
import { schemaRef } from "@/src/helpers/structuredData";
import { DEFAULT_LOCALE } from "@/src/i18n/config.mjs";
import { LOCALE } from "@/src/i18n/locale";
import { RouteBody } from "@/src/i18n/RouteBody";
import strings from "./page.strings";
import feedStrings from "./rss.xml/route.strings";

const PAGE = {
  title: strings.title,
  description: strings.description,
  path: "/blog",
} as const;

const PAGE_METADATA = pageMetadata(PAGE);

// The root layout advertises the English feed. A site in another locale
// advertises its own feed here, on the page that lists its posts, once the
// feed has an item.
export const metadata: Metadata =
  LOCALE !== DEFAULT_LOCALE && listBlogFeedPosts().length > 0
    ? {
        ...PAGE_METADATA,
        alternates: {
          ...PAGE_METADATA.alternates,
          types: {
            "application/rss+xml": [
              { url: toAbsoluteUrl(BLOG_FEED_PATH), title: feedStrings.title },
            ],
          },
        },
      }
    : PAGE_METADATA;

export default function BlogsIndex() {
  const posts = listBlogPostSummaries();
  const slice = paginate(posts, 1);
  if (slice === null) {
    return (
      <RouteBody path={PAGE.path}>
        <BlogIndexShell title={strings.heading} posts={[]} />
      </RouteBody>
    );
  }

  const postList = createBlogItemListNode(
    PAGE.path,
    strings.listName,
    slice.posts,
  );

  return (
    <RouteBody path={PAGE.path}>
      <PageStructuredData
        {...PAGE}
        pageType="CollectionPage"
        breadcrumbs={[
          { name: strings.breadcrumbs.home, path: "/" },
          { name: strings.breadcrumbs.blog },
        ]}
        mainEntity={schemaRef(postList["@id"]!)}
        about={schemaRef(BLOG_ID)}
        additionalNodes={[createBlogNode(PAGE.description), postList]}
      />
      <BlogIndexShell
        title={strings.heading}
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
