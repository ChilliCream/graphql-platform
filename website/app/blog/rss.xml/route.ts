import { BLOG_FEED_PATH, listBlogFeedPosts } from "@/src/helpers/blogPosts";
import { toAbsoluteUrl } from "@/src/helpers/siteUrl";
import { DEFAULT_LOCALE } from "@/src/i18n/config.mjs";
import { LANGUAGE_TAG, LOCALE } from "@/src/i18n/locale";
import { getShareImageSrc } from "@/src/image-optimization/manifest";
import strings from "./route.strings";

export const dynamic = "force-static";

// The English feed keeps the value it has always declared.
const FEED_LANGUAGE = LOCALE === DEFAULT_LOCALE ? "en-us" : LANGUAGE_TAG;

function escape(text: string): string {
  return text
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;")
    .replace(/'/g, "&apos;");
}

function imageMimeType(src: string): string {
  if (/\.jpe?g$/i.test(src)) {
    return "image/jpeg";
  }
  if (/\.webp$/i.test(src)) {
    return "image/webp";
  }
  return "image/png";
}

function asRfc822(iso: string): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) {
    return new Date().toUTCString();
  }
  return d.toUTCString();
}

export function GET() {
  const posts = listBlogFeedPosts();
  const buildDate = posts[0]?.date ?? new Date().toISOString();

  const items = posts
    .map((post) => {
      const url = toAbsoluteUrl(post.href);
      const description = post.description ?? "";
      const shareImage = post.featuredImage
        ? getShareImageSrc(post.featuredImage)
        : null;
      const enclosure = shareImage
        ? `<enclosure url="${escape(toAbsoluteUrl(shareImage))}" type="${imageMimeType(shareImage)}" />`
        : "";
      const categories = post.tags
        .map((tag) => `<category>${escape(tag)}</category>`)
        .join("");
      return `    <item>
      <title>${escape(post.title)}</title>
      <link>${escape(url)}</link>
      <guid isPermaLink="true">${escape(url)}</guid>
      <pubDate>${asRfc822(post.date)}</pubDate>
      ${post.author ? `<author>${escape(post.author)}</author>` : ""}
      ${categories}
      ${enclosure}
      <description>${escape(description)}</description>
    </item>`;
    })
    .join("\n");

  const body = `<?xml version="1.0" encoding="UTF-8"?>
<rss version="2.0" xmlns:atom="http://www.w3.org/2005/Atom">
  <channel>
    <title>${escape(strings.title)}</title>
    <link>${escape(toAbsoluteUrl("/blog"))}</link>
    <atom:link href="${escape(toAbsoluteUrl(BLOG_FEED_PATH))}" rel="self" type="application/rss+xml" />
    <description>${escape(strings.description)}</description>
    <language>${FEED_LANGUAGE}</language>
    <lastBuildDate>${asRfc822(buildDate)}</lastBuildDate>
${items}
  </channel>
</rss>
`;

  return new Response(body, {
    headers: {
      "Content-Type": "application/rss+xml; charset=utf-8",
    },
  });
}
