# Website internationalization

<!-- spell-checker:ignore hreflang indexnow Josefin llms noindex opengraph prerendered sidecar sidecars Turbopack -->

The website in `website/` is built once per locale. English is the source locale and stays at the root of the site. Simplified Chinese is the second locale. This document is the contract for maintainers, for the engineers who implement the remaining slices, and for translators.

## Status

| Part                                                                                                                        | State   |
| --------------------------------------------------------------------------------------------------------------------------- | ------- |
| Locale selection, site URLs, base path, one output directory per origin, the switch                                         | Built   |
| String sets: picking the translation, `format`, `Rich`, required chrome sets, `i18n:start`                                  | Built   |
| String sets of the 404 body, docs page actions, admonition labels, web manifest, author biographies, support thank-you page | Built   |
| Translated Markdown: body, frontmatter, links and images of a document                                                      | Built   |
| `isTranslated`, canonical URL in `pageMetadata` and on docs pages                                                           | Built   |
| Link resolution (`resolveLink`), dev server per locale, English output comparison                                           | Built   |
| `structure.yaml` titles, heading ids, share cards, `i18n:check`                                                             | Slice 1 |
| `RouteBody`, notice, `routeAlternates`, Chinese sitemap, `i18n:check-output`                                                | Slice 2 |
| `i18n:sync`, string sets of the remaining chrome, language switcher                                                         | Slice 3 |
| `hreflang`, `og:locale`, `inLanguage`, robots, RSS                                                                          | Slice 4 |
| Chinese typography, third parties, search                                                                                   | Slice 5 |
| nginx, Dockerfile, workflows, README, glossary                                                                              | Slice 6 |

A slice that lands sets its rows to Built and corrects the sections it implements where the result differs.

## Locales

| Locale id | URL segment | Language tag | `og:locale` | Site in production              |
| --------- | ----------- | ------------ | ----------- | ------------------------------- |
| `en`      | none        | `en`         | `en_US`     | `https://chillicream.com`       |
| `zh-cn`   | `zh-cn`     | `zh-CN`      | `zh_CN`     | `https://chillicream.com/zh-cn` |

- The locale id is lower case and is what file names, directories, URLs, environment variables and code use.
- The language tag is what `lang`, `hreflang` and `inLanguage` use. Read it from `LANGUAGE_TAG` or `LOCALES[locale].languageTag`, never write `zh-CN` by hand.
- `LOCALES` in `website/src/i18n/config.mjs` is the registry.

## How a build selects its locale

The locale is a constant of the build. One `next build` renders one locale. The route tree in `app/` exists once and is built again for each locale. Nothing passes a locale through props, params or context, and no route file is duplicated per locale.

| Variable                     | Meaning                                                                | Default                        |
| ---------------------------- | ---------------------------------------------------------------------- | ------------------------------ |
| `NEXT_PUBLIC_SITE_LOCALE`    | Locale this build renders. Set by the build script, not by hand.       | `en`                           |
| `NEXT_PUBLIC_SITE_URL`       | Origin of the English site.                                            | `https://chillicream.com`      |
| `NEXT_PUBLIC_SITE_URL_ZH_CN` | Base URL of the Chinese site.                                          | `<NEXT_PUBLIC_SITE_URL>/zh-cn` |
| `NEXT_PUBLIC_PUBLISH_ZH_CN`  | `true` publishes the Chinese locale. This is the only switch for that. | not published                  |

- The variables come from the shell or from the `.env` files Next.js reads. A variable of the shell wins. `scripts/i18n/locale.mjs` loads the `.env` files before it resolves the site, and every other script that resolves the site calls `loadEnvironment()` from `scripts/i18n/outputs.mjs` first.
- `resolveSite()` in `src/i18n/config.mjs` turns the variables into a `Site`: `locale`, `urls` (base URL per locale, `null` for a locale that is not published), `url`, `origin`, `basePath` and `outputDirectory`. `config.mjs` has no imports, so `next.config.ts`, client code and node scripts can load it.
- App code reads `SITE`, `LOCALE` and `LANGUAGE_TAG` from `@/src/i18n/locale`, and `SITE_URL`, `SITE_ORIGIN` and `toAbsoluteUrl()` from `@/src/helpers/siteUrl`.
- Builds and dev servers start through `scripts/i18n/locale.mjs` (`npm run build`, `build:en`, `build:zh-cn`, `dev:zh-cn`). Do not run `next build` for another locale by hand.
- There is no middleware, no server runtime and no redirect by geography or `Accept-Language`. A visitor changes language through the language switcher.

### The switch

While `NEXT_PUBLIC_PUBLISH_ZH_CN` is not `true`:

- `npm run build` skips the Chinese build and removes Chinese output of an earlier build.
- `SITE.urls["zh-cn"]` is `null`. Everything that advertises Chinese (language switcher, `hreflang`, `og:locale`, the second sitemap line in `robots.txt`) is rendered only when that URL is not `null`, so the English output is the same as before this work.

`npm run dev:zh-cn` turns the switch on for its own process.

## Site layouts

The Chinese site URL is either `/zh-cn` of the English origin or an origin of its own without a path. `resolveSite()` rejects every other URL.

| Layout     | Example                         | `basePath` | Output directory | `public/` files                | Sitemap              |
| ---------- | ------------------------------- | ---------- | ---------------- | ------------------------------ | -------------------- |
| Root       | `https://chillicream.com`       | none       | `out/`           | In `out/`                      | `/sitemap.xml`       |
| Prefixed   | `https://chillicream.com/zh-cn` | `/zh-cn`   | `out/zh-cn/`     | Shared, served from the origin | `/sitemap-zh-cn.xml` |
| Standalone | `https://chillicream.cn`        | none       | `out-zh-cn/`     | In `out-zh-cn/`                | `/sitemap.xml`       |

- Every origin has one output directory, and one directory holds one origin.
- After the build of a prefixed site, `finishPrefixedSite()` removes every top-level entry of `public/` and `robots.txt` from `out/zh-cn/` and moves its sitemap to `out/sitemap-zh-cn.xml`. `sitemapUrl()` returns the public URL.
- `removeObsoleteOutput()` deletes the output of a layout that is no longer configured.
- A new top-level directory in `public/` is added to `SHARED_PUBLIC_DIRECTORIES` in `config.mjs`. The Chinese build and `npm run test:i18n` fail until it is.

What gets the prefix in a prefixed build:

| Reference                                             | Prefixed     | Rule                                                             |
| ----------------------------------------------------- | ------------ | ---------------------------------------------------------------- |
| `next/link`, `useRouter()`                            | Yes, by Next | Use these for every link to a page.                              |
| `/_next/static/...` scripts, styles and fonts         | Yes, by Next | Each locale has its own `_next/` directory.                      |
| File-convention routes (`opengraph-image`, `icon`)    | Yes          | Exported per locale.                                             |
| Files of `public/` (`/images/...`, `/_optimized/...`) | No           | Write the path as it is in `src`, `srcSet` and plain `<a href>`. |
| A raw `<a href="/pricing">`                           | No           | Not allowed for pages. It leaves the Chinese site.               |
| `fetch("/docs/x.md")` in client code                  | No           | Not allowed in a build of another locale.                        |

### Links and absolute URLs

Content and data are written for the English site. `resolveLink(href, SITE)` classifies a link target for a site in another locale: a root-relative path or a URL on the English origin is a `page` (rendered with `next/link`, inside the site), a path into `public/` is a `file` (plain `<a>` at the origin root), anything else is `external`.

- The design-system `Link` applies it in every build of a locale other than English. Markdown links render through `Link`. A raw `<a>` written in MDX does not, so content links use Markdown syntax.
- A component that renders a link from data uses the design-system `Link`, `next/link` or `resolveLink`.
- Canonical, `og:url`, `hreflang`, sitemap and structured-data URLs are absolute and come from `toAbsoluteUrl(path)`. It resolves a page path against `SITE_URL` and a `public/` path against `SITE_ORIGIN`. `toAbsoluteUrl(path, SITE.urls.en)` addresses the English page.
- The root page of a prefixed site is `https://chillicream.com/zh-cn`, without a trailing slash.

## Translations

A translation is used when its file exists. Nothing registers it and no file lists translations.

| Source                               | Translation                                |
| ------------------------------------ | ------------------------------------------ |
| `src/components/Footer.strings.ts`   | `src/components/Footer.strings.zh-cn.ts`   |
| `content/docs/fusion/v16/index.md`   | `content-zh-cn/docs/fusion/v16/index.md`   |
| `content/docs/fusion/structure.yaml` | `content-zh-cn/docs/fusion/structure.yaml` |

- English is the source. Change the English text first.
- A translation records the hash of the English source it was made from (`sourceHash`: the first 16 hexadecimal digits of the SHA-256, line endings normalized to LF). The hash is for reporting. It decides nothing in a build.
- A Chinese page may show English parts while translation is incomplete: an untranslated component inside a translated page, English posts next to Chinese ones in a list.
- One agent works on one file at a time. No translation task edits a file shared with another task.

| State     | Meaning                                          | Build            | `i18n:check`   |
| --------- | ------------------------------------------------ | ---------------- | -------------- |
| Current   | The recorded hash is the one of the English file | Used             | Exit 0         |
| Stale     | The recorded hash differs                        | Used             | Listed, exit 0 |
| Missing   | No translation                                   | English is shown | Listed, exit 0 |
| Malformed | The translation breaks a rule below              | Fails            | Exit 1         |
| Orphaned  | The English source is gone                       | Fails            | Exit 1         |

`npm run build` runs `i18n:check` first, so a malformed or orphaned translation never reaches a build. Malformed is:

- a string set without a `// sourceHash: <hash>` first line, with keys that differ from its source, or with a string whose placeholders and tags differ from the English string,
- a Markdown translation without `sourceHash`, with a frontmatter key other than `title`, `metaTitle`, `description` and `sourceHash`, with a body equal to the English body, or, when it is current, with another number of headings than its source,
- a `structure.yaml` translation without `sourceHash`, or, when it is current, with a `path` its source does not have,
- a file with the locale suffix that is not a string set (`Name.zh-cn.ts`). The Chinese build would load it in place of `Name.ts`.

### Starting and updating a translation

`npm run i18n:start -- <English source>...` is the only command that records a hash, and it records it before the translator reads the source.

- For a source without a translation it creates the translation from the English text, ready to be translated in place: a string set with every string marked `// untranslated`, a Markdown file with the translated frontmatter keys and the English body, a `structure.yaml` as a copy.
- For an existing translation it replaces the recorded hash with the one of the current English file. The translator runs it first and then brings the translation in line.
- Never write or change a `sourceHash` by hand, and never run `i18n:start` on a translation that is finished. A translation made from an older English text then stays stale, which is what the report must say.

## UI strings

A string set is a module that exports one object of strings and sits next to the module that uses it.

```ts
// Footer.strings.ts
export default {
  company: "Company",
  rights: "© {year} ChilliCream, Inc. ・ All Rights Reserved",
  terms: "By using this site you accept our <link>Terms of Service</link>.",
};
```

```ts
// Footer.strings.zh-cn.ts, created by i18n:start
// sourceHash: 3f1c9a0b7d2e4856
import type source from "./Footer.strings";

export default {
  company: "...",
  rights: "© {year} ChilliCream, Inc. ...",
  terms: "...<link>...</link>...",
} satisfies typeof source;
```

```tsx
// Footer.tsx, a server or a client component
import { Rich } from "@/src/i18n/Rich";
import { format } from "@/src/i18n/richText";
import strings from "./Footer.strings";

<h3>{strings.company}</h3>
<p aria-label={format(strings.rights, { year })}>
  <Rich text={strings.rights} values={{ year }} />
</p>
<Rich
  text={strings.terms}
  tags={{ link: (children) => <Link href="/legal/terms-of-service">{children}</Link> }}
/>
```

| Syntax             | Meaning                                    | Rendered by                               |
| ------------------ | ------------------------------------------ | ----------------------------------------- |
| `{name}`           | Placeholder                                | `format(text, values)` or `<Rich values>` |
| `<name>...</name>` | Part of the sentence wrapped in an element | `<Rich tags>`                             |
| `<br/>`            | Line break                                 | `<Rich>`, built in                        |

`format` returns a string and is for attributes and metadata. `Rich` returns React nodes and is for element content. Both throw when a string names a placeholder or tag that has no value, which fails the static export.

Where copy lives:

| Copy                                                               | String set                                                                                    |
| ------------------------------------------------------------------ | --------------------------------------------------------------------------------------------- |
| A component                                                        | `Name.strings.ts` next to `Name.tsx`                                                          |
| A page: its metadata and the copy written in `page.tsx`            | `page.strings.ts` next to it. Its translation makes the route translated                      |
| A layout, `app/manifest.ts`, `src/helpers/site.ts`                 | A string set next to the module, like any other                                               |
| A component that Markdown renders (`Admonition`)                   | `Admonition.strings.ts` next to the component                                                 |
| A data module (`src/data/authors.ts`, `components/header/navData`) | A string set next to the module with one key per record, read as `strings["<record id>"].bio` |

How a build picks the file:

- A module always imports `./Name.strings`. The English build uses that file.
- A build of another locale lists `.zh-cn.ts` first in the resolve extensions of Turbopack (`next.config.ts`). The import resolves to `Name.strings.zh-cn.ts` when that file exists and to `Name.strings.ts` otherwise. This holds for every importer: pages, layouts, client components, data modules, `manifest.ts`.
- A build holds one locale's file of a set, so a page's client JavaScript carries the strings it renders and not the other locale's.
- TypeScript, Storybook, node tests and editors resolve the English file. A dev server picks up a translation that is added or removed without a restart.

Keeping a Chinese string set valid:

- `satisfies typeof source` makes the type check fail when a Chinese set misses a key or has one the source does not have. `next build` runs that type check.
- An English change that only edits text needs nothing else. The Chinese set is stale and stays in use.
- An English change that adds, removes or renames a key, or changes the placeholders or tags of a string, runs `npm run i18n:sync -- <English file>`. It removes dropped keys and writes the English text with the comment `// untranslated` for new keys and for strings whose placeholders or tags no longer match. It does not touch the hash. Nobody has to translate to make an English change.
- A translator removes `// untranslated` from a string when it is translated. `i18n:check` counts the marked strings.

Chrome string sets: `CHROME_STRING_SETS` in `src/i18n/translations.mjs` lists the string sets of the chrome every page shares. `scripts/i18n/locale.mjs` fails the build of a locale that misses the translation of one of them. A slice that converts chrome adds its sets to the list.

Rules:

- One string set per module, named after it. There is no shared catalog. A data module that several translators would work on at once is split into modules first.
- A string set has no imports except the type import in the Chinese file, and no logic. Values are strings or nested objects of strings. Do not use arrays.
- A sentence is one string. Do not build a sentence from several keys or by concatenation.
- Render interpolated element content with `Rich`. It produces the same text nodes as the JSX expression it replaces, so the English HTML does not change.
- Behavior that differs by locale branches on `LOCALE` or on a property of `LOCALES[LOCALE]`.

## Translated content

Translated Markdown lives in `website/content-zh-cn/`, a sibling of `website/content/` with the same relative paths and file names. It covers `docs` (with `structure.yaml`), `blog`, `comparison`, `legal`, `licensing` and `videos`. The loaders read only those collection directories, so `content-zh-cn/GLOSSARY.md`, the glossary and style guide, is not content.

- The English tree defines the routes, slugs, order, tags and sidebar structure. The translated tree never adds, removes or renames a route.
- `readFrontmatter()` and `compileDoc()` take the English path and are the only places that read a translation. Every loader goes through them.
- Frontmatter: a translation carries `title`, `metaTitle` and `description` where its source has them, and `sourceHash`. Every other key is read from the English file, also for a stale translation.
- `readSourceFrontmatter()` reads the English file in every locale. The share-card routes (`opengraph-image`) use it, because the share-card fonts have no Chinese glyphs.
- A translated `structure.yaml` supplies titles only. The loader matches its items to the English items by `path` and keeps the English title where the translation has none.
- Links and images are resolved as if the translation sat at its English path. Keep every link target and image path as it is in the source. An image resolves to the same file the English page uses, and a link to the same route inside the Chinese site.
- Heading ids are never derived from translated text. The n-th heading of a translation gets the id of the n-th heading of the current English file. A current translation has the same number of headings as its source, so its anchors are the English anchors. A stale translation whose source gained or lost a heading has shifted ids until it is updated.

## Translation status

`isTranslated(routePath)` in `@/src/i18n/translated` (server only) answers whether this build renders a route in its own language. It is the single source for the notice, the canonical URL, `hreflang`, structured data and sitemap membership. `isTranslatedRoute(routePath, locale, projectRoot)` in `translations.mjs` is the same function for scripts and for asking about another locale.

| Route                                                                            | Translated when                                                       |
| -------------------------------------------------------------------------------- | --------------------------------------------------------------------- |
| Any route of the English build                                                   | Always                                                                |
| A Markdown document: docs page, blog post, comparison article, video, legal page | Its file exists in `content-zh-cn/`                                   |
| A TSX page, including list pages (`/blog`, `/blog/2`, `/blog/tags/x`, `/videos`) | `page.strings.zh-cn.ts` exists next to the `page.tsx` that renders it |

- A route is a document when the content tree has a Markdown file for its path (`routeSource()`). Every other route belongs to the `page.tsx` that matches it in `app/`.
- A list page renders each item in the item's own language, whatever the status of the list page.
- A path that no document or page renders throws.
- The 404 documents and routes that redirect have no status. They are not in a sitemap and nothing asks about them.

### Pages that are not translated

Every English route exists in the Chinese site. `RouteBody` in `src/i18n/RouteBody.tsx` wraps the body of every page and takes the route path. For a route that is not translated it renders:

- the notice in Chinese that the page is not translated yet, with a link to the English page, marked `data-translation-notice`, in the static HTML,
- the body inside an element with `lang="en"`.

The notice comes from the page and not from a layout, so a 404 document shows none. `contentLanguage(routePath)` returns the language tag an element with content of that route carries in a build of another locale: `en` for an item of a list whose document is not translated, `zh-CN` for a translated one. In the English build it returns `undefined` and no attribute is rendered.

## SEO

`routeAlternates(routePath)` builds `alternates` for the metadata of every page from the translation status. Pages do not write canonical URLs or `hreflang` themselves.

| Signal               | English page                         | Translated Chinese page    | Chinese page that is not translated |
| -------------------- | ------------------------------------ | -------------------------- | ----------------------------------- |
| `<html lang>`        | `en`                                 | `zh-CN`                    | `zh-CN`, body in `lang="en"`        |
| Canonical            | Own URL                              | Own URL                    | URL of the English page             |
| `hreflang`           | When the Chinese route is translated | Yes                        | None                                |
| `og:locale`          | `en_US` while Chinese is published   | `zh_CN`, alternate `en_US` | `en_US`                             |
| JSON-LD `inLanguage` | `en`                                 | `zh-CN`                    | `en`                                |
| Sitemap              | `/sitemap.xml`                       | The Chinese sitemap        | Not listed                          |

- `hreflang` is `en`, `zh-CN` and `x-default` (the English URL), the same three absolute URLs on both locales. It is emitted while Chinese is published, for a route that is translated in Chinese and whose canonical URL is its own.
- `robots.txt` exists once per origin and lists the sitemap URLs from `sitemapUrl()`.
- The Chinese blog feed is `/zh-cn/blog/rss.xml`. It lists translated posts only and declares `zh-CN`. The Chinese site links to it only while it has an item.
- `llms.txt`, `llms-full.txt` and the Markdown sidecars are English and exist only in the English output. The Chinese site has none.
- The IndexNow manifest lists the English sitemap. Chinese pages are not submitted.
- The docs action that copies a page as Markdown copies the Markdown embedded in the page in a build of another locale. It does not fetch a sidecar there.

## 404 documents and the language switcher

nginx serves a prerendered 404 document (`/404`, `/docs/404`, `/docs/<product>/404`, `/blog/404`, `/comparison/404`) at URLs other than the one it was rendered for.

- `usePathname()` returns the prerendered path on the server and the path of the address bar during hydration. Rendering anything from it in the chrome is a hydration error on a 404 document.
- `useSelectedLayoutSegments()` and `useParams()` return the route tree of the prerendered document on the server and during hydration.
- The language switcher is a client component in the header and the footer. It builds the path of the page from `useSelectedLayoutSegments()` (route groups dropped, catch-all values split) and links to that path on the other locale's site with a plain `<a>`, marked `data-language-switcher`. On a 404 document the target is the parent section: the `404` segment is dropped, and the root 404 links to the home page.
- The switcher is rendered only when the other locale is published.

## Routes that redirect

A page that only redirects (`app/(content)/platform/continuous-integration/page.tsx`) is exported in both locales. nginx answers before the file is served. A redirect of a route in `app/` is written once for both sites, `rewrite ^(/zh-cn)?/platform/continuous-integration/?$ $1/platform/release-safety permanent;`. Redirects of legacy English URLs stay English only. A route that redirects is in `EXCLUDED_PATHS` of `app/sitemap.ts`, does not use `RouteBody` and has no translation status.

## Typography

- Chinese rules are scoped with `:lang(zh-CN)` in `app/globals.css`. Rules without that scope are English and do not change.
- Chinese text uses a system font stack for Simplified Chinese. No font is requested from a third party at runtime. Josefin Sans stays self-hosted by `next/font` for the English site and for content inside `lang="en"`.

## Third parties and search on the Chinese site

The Chinese site does not wait for a host that is blocked or unreliable in mainland China, and no layout depends on its response. Components branch on `LOCALES[LOCALE].restrictedNetwork`.

- Cookiebot and Google Tag Manager are not loaded, and their preconnect hints are not rendered.
- A YouTube video renders a poster served by this site and a link to the video. The player and images from YouTube are not loaded.
- The GitHub star count and the Nitro release manifest are not fetched in the browser.
- Search uses a separate Algolia index, named by `NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN`. The search control is rendered on the Chinese site only when that variable is set. A result is followed only when its URL is inside the Chinese site. English search drops results under `/zh-cn/`.

## Build

One sequence builds everything, run from `website/`:

```bash
npm ci
npx playwright install chromium
npm run optimize-images
npm run generate-git-metadata
npm run generate-agent-skills
NEXT_PUBLIC_SITE_URL=https://chillicream.com NEXT_PUBLIC_PUBLISH_ZH_CN=true npm run build
```

| Step of `npm run build`      | Result                                                                          |
| ---------------------------- | ------------------------------------------------------------------------------- |
| `validate:benchmarks`        | Unchanged.                                                                      |
| `i18n:check`                 | Fails on a malformed or orphaned translation (Slice 1).                         |
| `build:en`                   | English site in `out/`. Recreates `out/`.                                       |
| `generate:llms`              | English catalogs and sidecars.                                                  |
| `validate:llms`              | Unchanged.                                                                      |
| `build:zh-cn`                | Chinese site in the output directory of its origin. Skipped when not published. |
| `generate:indexnow-manifest` | Manifest of the English origin.                                                 |

- The English build always runs first, because it recreates `out/`. `build:zh-cn` fails for a prefixed site when `out/index.html` is missing, and for a missing chrome string set.
- Both builds use `.next/` for build artifacts and cannot run at the same time.
- With `NEXT_PUBLIC_SITE_URL_ZH_CN=https://chillicream.cn` the same command writes `out/` for the English origin and `out-zh-cn/` for the Chinese origin, each a complete site.
- `node scripts/i18n/compare-english-output.mjs <baseline out> [<out>] [--additions]` compares the English pages of `out/` with an earlier build. Without `--additions` (switch off) a page must be the same page. With `--additions` (switch on) the markup in `ALLOWED_ADDITIONS` is removed first.
- `npm run i18n:check-output` reads the built `out/` and verifies what this document states about the Chinese pages (Slice 2 and later).

### Development

```bash
npm run dev          # English, http://localhost:3002
npm run dev:zh-cn    # Chinese, http://localhost:3003, PORT=<n> moves it
```

The Chinese dev server serves a standalone site at the root of its port, so `public/` files resolve. It keeps its state in `.next-zh-cn/`, so both servers can run at once.

### Tests and CI

`npm run test:i18n` runs the node tests in `tests/i18n/`. CI runs them, `i18n:check` and, with the switch on, `i18n:check-output` in the website job. CI also builds with the switch off and verifies that no Chinese output and no reference to it remains.

## nginx and Docker

The image serves one output directory, which is one origin. The Dockerfile takes the directory and the origin as build arguments (`OUTPUT_DIRECTORY`, default `out`, and `SITE_ORIGIN`, default `https://chillicream.com`), and the canonical `Link` headers use that origin. For the prefixed site the configuration repeats, under `/zh-cn/`, what it does at the root:

- immutable caching for `/zh-cn/_next/static/` and revalidation for pages,
- the prerendered 404 documents: `/zh-cn/docs/<product>/404.html`, `/zh-cn/docs/404.html`, `/zh-cn/blog/404.html`, `/zh-cn/comparison/404.html` and `/zh-cn/404.html` for every other path under `/zh-cn/`,
- the root page `/zh-cn`, served from `/zh-cn/index.html` without a redirect.

Markdown content negotiation and its canonical `Link` header apply to English paths only, because the Chinese site has no sidecars.
