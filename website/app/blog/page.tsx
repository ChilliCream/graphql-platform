import { BlogIndexShell } from "@/src/components/BlogIndexShell";
import { PageStructuredData } from "@/src/components/PageStructuredData";
import { paginate } from "@/src/helpers/blogPaging";
import { listBlogPostSummaries } from "@/src/helpers/blogPosts";
import {
  BLOG_ID,
  createBlogItemListNode,
  createBlogNode,
} from "@/src/helpers/blogStructuredData";
import { pageMetadata } from "@/src/helpers/pageMetadata";
import { schemaRef } from "@/src/helpers/structuredData";
import { RouteBody } from "@/src/i18n/RouteBody";
import strings from "./page.strings";

const PAGE = {
  title: strings.title,
  description: strings.description,
  path: "/blog",
} as const;

export const metadata = pageMetadata(PAGE);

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
