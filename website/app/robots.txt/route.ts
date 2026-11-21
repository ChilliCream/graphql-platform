import { SITE_ORIGIN } from "@/src/helpers/siteUrl";
import { originSitemapUrls } from "@/src/i18n/config.mjs";
import { SITE } from "@/src/i18n/locale";

export const dynamic = "force-static";

export function GET(): Response {
  // Preview/staging deployments opt out of indexing entirely.
  const body =
    process.env.NEXT_PUBLIC_NOINDEX === "true"
      ? "User-Agent: *\nDisallow: /\n\n"
      : "User-Agent: *\n" +
        "Allow: /\n" +
        "Content-Signal: ai-train=yes, search=yes, ai-input=yes\n" +
        "\n" +
        originSitemapUrls(SITE_ORIGIN, SITE.urls)
          .map((url) => `Sitemap: ${url}\n`)
          .join("");

  return new Response(body, {
    headers: { "Content-Type": "text/plain" },
  });
}
