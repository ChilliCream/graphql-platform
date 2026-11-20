# Website internationalization

<!-- spell-checker:ignore hreflang indexnow Josefin llms noindex opengraph prerendered Shiki sidecar sidecars Turbopack -->

The website in `website/` is built once per locale. English is the source locale and stays at the root of the site. Simplified Chinese is the second locale. This document is the contract for both: how a build selects its locale, where strings and translated content live, how a route counts as translated, and how the build, nginx and SEO pieces fit.

## Status

The foundation is in the repository. The remaining parts are specified here, and the State column names the slice that delivers each of them. A slice that lands sets its rows to Built and corrects the sections it implements where the result differs.

| Part                                                                           | State   |
| ------------------------------------------------------------------------------ | ------- |
| Locale selection, site URLs, base path, one output directory per origin        | Built   |
| The switch that publishes Chinese                                              | Built   |
| String sets, `format`, `Rich`, the loader that swaps in live translations      | Built   |
| String sets of the 404 body and the docs page actions                          | Built   |
| Link resolution for authored links (`resolveLink`)                             | Built   |
| Dev server per locale, English output comparison                               | Built   |
| Translated content tree, loaders, heading ids, `sourceHash`, `i18n:check`      | Slice 1 |
| String sets of the remaining chrome, language switcher                         | Slice 2 |
| Translation status: live translations, route kinds, fallback bodies and notice | Slice 3 |
| Canonical, `hreflang`, sitemaps, robots, RSS, sidecars, IndexNow, per origin   | Slice 4 |
| Chinese typography, third parties on the Chinese site, Chinese search index    | Slice 5 |
| nginx, Dockerfile, workflows, output and navigation checks                     | Slice 6 |

Until slice 3 lands, `liveStringSets()` treats every Chinese string set that exists as live.

## Locales

| Locale id | URL segment | Language tag | `og:locale` | Site in production              |
| --------- | ----------- | ------------ | ----------- | ------------------------------- |
| `en`      | none        | `en`         | `en_US`     | `https://chillicream.com`       |
| `zh-cn`   | `zh-cn`     | `zh-CN`      | `zh_CN`     | `https://chillicream.com/zh-cn` |

- The locale id is lower case and is what file names, directories, URLs, environment variables and code use.
- The language tag is what `lang`, `hreflang` and `inLanguage` use. Read it from `LOCALES[locale].languageTag`, never write `zh-CN` by hand in components.
- `LOCALES` in `website/src/i18n/config.mjs` is the registry.

## How a build selects its locale

The locale is a constant of the build. One `next build` renders one locale. The route tree in `app/` exists once and is built again for each locale. Nothing passes a locale through props, params or context, and no route file is duplicated per locale.

`website/src/i18n/config.mjs` is the only module that reads the configuration. It is plain ESM without imports, and `next.config.ts`, the app and the node scripts all load it.

| Variable                     | Meaning                                                                | Default                        |
| ---------------------------- | ---------------------------------------------------------------------- | ------------------------------ |
| `NEXT_PUBLIC_SITE_LOCALE`    | Locale this build renders.                                             | `en`                           |
| `NEXT_PUBLIC_SITE_URL`       | Origin of the English site.                                            | `https://chillicream.com`      |
| `NEXT_PUBLIC_SITE_URL_ZH_CN` | Base URL of the Chinese site.                                          | `<NEXT_PUBLIC_SITE_URL>/zh-cn` |
| `NEXT_PUBLIC_PUBLISH_ZH_CN`  | `true` publishes the Chinese locale. This is the only switch for that. | not published                  |

`resolveSite()` turns these into a `Site`: `locale`, `urls` (base URL per locale, `null` for a locale that is not published), `url` (base URL of this build), `origin`, `basePath` and `outputDirectory`. The base path is the path of the build's own URL. Nothing else configures the Next.js `basePath`.

App code reads the result through two modules:

- `@/src/i18n/locale`: `SITE`, `LOCALE`, `LANGUAGE_TAG`.
- `@/src/helpers/siteUrl`: `SITE_URL` (base URL of this build's site), `SITE_ORIGIN`, `toAbsoluteUrl()`.

Rules:

- Scripts and the npm scripts set `NEXT_PUBLIC_SITE_LOCALE` through `scripts/i18n/locale.mjs`. Do not export it in a shell and run `next build` by hand.
- There is no middleware, no server runtime and no redirect by geography or `Accept-Language`. A visitor changes language through the language switcher.

### The switch

While `NEXT_PUBLIC_PUBLISH_ZH_CN` is not `true`:

- `npm run build` skips the Chinese build. The English build recreates `out/`, so a Chinese site from an earlier build is gone.
- `SITE.urls["zh-cn"]` is `null`. Everything that advertises Chinese (the language switcher, `hreflang`, the second sitemap line in `robots.txt`) is rendered only when that URL is not `null`, so the English output is the same as before this work.
- Building `zh-cn` directly fails with a message that names the switch.

`npm run dev:zh-cn` turns the switch on for its own process.

## Site layouts

The Chinese site URL is either `/zh-cn` of the English origin or an origin of its own without a path. `resolveSite()` rejects every other URL. The layout follows from the URL.

| Layout     | Example                         | `basePath` | Output directory | `public/` files                |
| ---------- | ------------------------------- | ---------- | ---------------- | ------------------------------ |
| Root       | `https://chillicream.com`       | none       | `out/`           | In `out/`                      |
| Prefixed   | `https://chillicream.com/zh-cn` | `/zh-cn`   | `out/zh-cn/`     | Shared, served from the origin |
| Standalone | `https://chillicream.cn`        | none       | `out-zh-cn/`     | In `out-zh-cn/`                |

Every origin has one output directory, and one directory holds one origin. A build never writes into the directory of another origin.

A prefixed site does not carry its own copy of `public/`. After the build, `scripts/i18n/locale.mjs` removes every top-level entry of `public/` and `robots.txt` from `out/zh-cn/`.

What gets the prefix in a prefixed build:

| Reference                                                 | Prefixed     | Rule                                                                                     |
| --------------------------------------------------------- | ------------ | ---------------------------------------------------------------------------------------- |
| `next/link`, `useRouter()`                                | Yes, by Next | Use these for every link to a page. `usePathname()` returns the path without the prefix. |
| `/_next/static/...` scripts, styles and fonts             | Yes, by Next | Each locale has its own `_next/` directory.                                              |
| Metadata URLs given as paths (canonical, icons, manifest) | Yes, by Next | `metadataBase` is `SITE_URL`, and Next joins its path with the given path.               |
| File-convention routes (`opengraph-image`, `sitemap.xml`) | Yes          | Exported per locale.                                                                     |
| Files of `public/` (`/images/...`, `/_optimized/...`)     | No           | Write the path as it is in `src`, `srcSet` and plain `<a href>`.                         |
| A raw `<a href="/pricing">`                               | No           | Not allowed for pages. It leaves the Chinese site.                                       |
| `fetch("/docs/x.md")` in client code                      | No           | Build the URL from `SITE.basePath`.                                                      |

### Links in authored content

Content and data are written for the English site. `resolveLink(href, SITE)` in `config.mjs` classifies a link target for a site in another locale:

| Target                                                         | Kind       | Rendered as                              |
| -------------------------------------------------------------- | ---------- | ---------------------------------------- |
| `/docs/nitro`, `/pricing#plans`                                | `page`     | `next/link`, inside the site             |
| `https://chillicream.com/services/support`, the English origin | `page`     | `next/link` to `/services/support`       |
| `/images/a.png`, `https://chillicream.com/resources/a.png`     | `file`     | Plain `<a>` to the file at the site root |
| Any other URL                                                  | `external` | Unchanged                                |

- The design-system `Link` applies it in every build of a locale other than English. Markdown links and reference definitions render through `Link`. A raw `<a>` element written in MDX does not, so content links use Markdown syntax. The English build keeps its links as authored.
- A component that renders a link from data (a path or URL in a variable) uses the design-system `Link` or calls `resolveLink`.
- Absolute URLs for metadata and structured data come from `toAbsoluteUrl(path)`. It resolves a page path against `SITE_URL` and a `public/` path against `SITE_ORIGIN`.
- A new top-level directory in `public/` is added to `SHARED_PUBLIC_DIRECTORIES` in `config.mjs`. The Chinese build and `npm run test:i18n` fail until it is.
- The root page of a prefixed site is `https://chillicream.com/zh-cn`, without a trailing slash, in links, canonical URLs and the sitemap. Its files are `out/zh-cn/index.html` and `out/zh-cn/index.md`.

## UI strings

A string set is a module that sits next to the component that uses it and exports one object of strings.

```text
src/components/Footer.tsx
src/components/Footer.strings.ts          English, the source
src/components/Footer.strings.zh-cn.ts    Chinese
```

```ts
// Footer.strings.ts
export default {
  company: "Company",
  rights: "© {year} ChilliCream, Inc. ・ All Rights Reserved",
  terms: "By using this site you accept our <link>Terms of Service</link>.",
};
```

```ts
// Footer.strings.zh-cn.ts
// sourceHash: 3f1c9a0b7d2e4856
import type source from "./Footer.strings";

export default {
  company: "公司",
  rights: "© {year} ChilliCream, Inc. ・ 保留所有权利",
  terms: "使用本网站即表示你接受我们的<link>服务条款</link>。",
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

How it works:

- A component always imports `./Name.strings`. The English build uses that module as it is.
- A build of another locale sends every `*.strings.ts` module through `src/i18n/stringsLoader.mjs` (a Turbopack loader rule in `next.config.ts`). For a set whose translation is live, the loader replaces the module with a re-export of `Name.strings.zh-cn.ts`. Every other set stays English. `liveStringSets()` in `src/i18n/translations.mjs` supplies the live sets. The existence of a Chinese file alone does not put it into a build.
- A build holds one locale's file of a set. A page's client JavaScript holds the strings it renders and not the other locale's.
- `satisfies typeof source` makes the type check fail when a Chinese set misses a key or has one the source does not have. `next build` runs that type check.
- Storybook, node tests and editors use the English file.
- The live sets are computed when the build or the dev server starts. A dev server is restarted after a Chinese string set is added.

Syntax of a string:

| Syntax             | Meaning                                    | Rendered by                               |
| ------------------ | ------------------------------------------ | ----------------------------------------- |
| `{name}`           | Placeholder                                | `format(text, values)` or `<Rich values>` |
| `<name>...</name>` | Part of the sentence wrapped in an element | `<Rich tags>`                             |
| `<br/>`            | Line break                                 | `<Rich>`, built in                        |

`format` returns a string and is for attributes and metadata. `Rich` returns React nodes and is for element content. Both throw when a string names a placeholder or tag that has no value, which fails the static export.

Rules:

- English is the source. Change the English string first, then the Chinese one, then run `npm run i18n:stamp` on the Chinese file.
- One string set per component file, named after it. A page's own set is `page.strings.ts` next to `page.tsx`. It holds at least the metadata title and description, and it is added when all copy of the page and of its components is in string sets.
- There is no shared catalog and no index of string sets. Adding a string set touches only the component's own files.
- A string set file has no imports except the type import in the Chinese file, and no logic. Values are strings or nested objects of strings. Do not use arrays.
- A sentence is one string. Do not build a sentence from several keys or by concatenation. Use a placeholder or a tag.
- Render interpolated element content with `Rich`. It produces the same text nodes as the JSX expression it replaces, so the English HTML does not change.
- Only `*.strings.zh-cn.ts` files use the locale suffix. Behavior that differs by locale branches on `LOCALE`.
- The translation carries the same placeholders and tags as the source. `npm run i18n:check` verifies that.

## Translated content

Translated Markdown lives in `website/content-zh-cn/`, a sibling of `website/content/` with the same relative paths and file names.

```text
content/docs/fusion/v16/index.md             English
content-zh-cn/docs/fusion/v16/index.md       Chinese
content/docs/fusion/structure.yaml
content-zh-cn/docs/fusion/structure.yaml
```

The tree covers `docs` (with `structure.yaml`), `blog`, `comparison`, `legal`, `licensing` and `videos`. `content-zh-cn/GLOSSARY.md` is the glossary and style guide. The loaders read only the collection directories, so files at the top of `content-zh-cn/` are not content.

How the loaders use it:

- The English tree defines the routes, slugs, order and sidebar structure. The translated tree never adds, removes or renames a route.
- `readFrontmatter()` and `compileDoc()` take the English path and read the live translation when the build's locale has one, and the English file otherwise. Every loader goes through these two. They never test for files themselves: `liveTranslation(file, locale)` in `translations.mjs` decides.
- `readSourceFrontmatter()` always reads the English file. The items of a fallback archive use it, and so do the share-card routes (`opengraph-image`), because the vendored share-card font in `src/og/fonts` has no Chinese glyphs. Share cards of Chinese pages carry the English title.
- A translated `structure.yaml` supplies titles only. The loader matches its items to the English items by `path` and keeps the English title where the translation has none.
- Links and images in a translated file are resolved as if the file sat at its English path. Keep every link target and image path identical to the English source. Links then stay inside the Chinese site, and images are the files the English page uses.

Heading ids:

- A translated document keeps the heading ids of its English source. The id of its n-th heading is the id `extractToc` derives for the n-th heading of the English file. Ids are never derived from translated text.
- The translation has the same number of headings at the same levels in the same order as the source. `i18n:check` fails otherwise.
- A link with a fragment (`./index.md#how-skills-load`) therefore resolves on the English page, on a translated page and on a fallback page.

Frontmatter of a translated file:

- `title`, `description` and `metaTitle` are translated. Every other key has the same value as in the English source.
- `sourceHash` records the English source the translation was made from: the first 16 hexadecimal digits of the SHA-256 of the English file, with line endings normalized to LF. In `structure.yaml` it is a top-level key. In a Chinese string set it is the comment `// sourceHash: <hash>` on the first line.

```bash
npm run i18n:stamp -- content-zh-cn/docs/fusion/v16/index.md   # write sourceHash
npm run i18n:check                                             # verify everything
```

`i18n:check` exits with 1 for a malformed translation (unknown or changed frontmatter key, changed link target, different heading outline, missing or malformed `sourceHash`, different placeholders or tags) and for an orphaned one (the English file is gone). It lists missing and stale translations and exits with 0 for them. An English change never fails the check on its own.

## Translation status

### Live translations

A build uses a translation only when it is live. `website/src/i18n/translations.mjs` decides that for files, and nothing else tests whether a translated file exists.

- A translated document or `structure.yaml` is live when its `sourceHash` equals the hash of the English file. A stale translation is not live: the route falls back to English until the translation is refreshed and stamped.
- A Chinese string set is live when its `sourceHash` matches and, for a body set, when the rule for page routes below holds.

### Chrome, body and references

| Part       | What it is                                                                                                                                | Language                                                      |
| ---------- | ----------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------- |
| Chrome     | Header, footer, 404, language switcher, notice, the templates around a document or a list (docs sidebar, toolbar, page meta), UI controls | The site's locale, wherever it is rendered                    |
| Body       | What the route exists to show: the document, the list of an archive, the copy of a page                                                   | One language per route: Chinese when translated, else English |
| References | Titles and summaries of other documents shown outside a body: sidebar entries, breadcrumbs, similar and adjacent posts, teasers           | The referenced document's own, with `lang="en"` when English  |

A string set that is reachable through static imports from `app/layout.tsx`, `app/not-found.tsx` or the route files of a document or archive route is a chrome set. Every other string set is a body set. A chrome set without a live translation renders English and is listed by `i18n:check`.

### Route kinds

`website/src/i18n/routes.ts` is the registry of route kinds and the one place that answers whether a route is translated. It builds on `translations.mjs`.

| Kind     | Routes                                                                              | Body sources                                | Translated when                                                                  |
| -------- | ----------------------------------------------------------------------------------- | ------------------------------------------- | -------------------------------------------------------------------------------- |
| Document | Docs pages, blog posts, comparison articles, videos, legal and licensing pages      | Its Markdown file                           | The translation is live                                                          |
| Archive  | `/blog`, `/blog/<n>`, `/blog/tags/...`, `/comparison`, `/comparison/<n>`, `/videos` | The documents listed on that page           | Every listed document has a live translation                                     |
| Page     | Every other `page.tsx`                                                              | The body string sets its `page.tsx` reaches | `page.strings.ts` exists and every body source has a fresh Chinese file (closed) |

The rule for page routes is closed over shared components: a body string set is live only when every page route that reaches it is translated, and a page route is translated only when every body string set it reaches is live. `translations.mjs` computes the largest set that satisfies both. A Chinese file for a shared section can be committed at any time. It enters the build when the last route that uses the section is complete.

Consequences:

- The body of a translated route is rendered from Chinese sources only, and the body of a fallback route from English sources only. A fallback archive renders every item from English, also the items that have a translation.
- Status is per concrete path for documents and archives, and per `page.tsx` for pages.
- `i18n:check` lists, for every page route that is not translated, the string sets and routes that hold it back.

The status drives the fallback notice, the body language, the canonical URL, `hreflang`, `og:locale`, `inLanguage`, the Chinese sitemap, the Chinese RSS feed and the Markdown sidecars.

## Fallback pages

Every English route exists in the Chinese site. A route that is not translated:

- renders its body from English sources inside the Chinese chrome. The body element carries `lang="en"`: the article of a document, the list of an archive, the `<main>` of a page,
- shows a notice in Chinese that the page is not translated yet, marked with `data-translation-notice`, present in the static HTML. The root layout renders it between the header and the page, from the translation status of the current path,
- has its canonical URL on the English page,
- has no `hreflang` links, and the English page does not advertise it,
- is not in the Chinese sitemap and has no Markdown sidecar.

## SEO

A page states three things, and they are tracked separately:

| Input           | Meaning                             | Default  |
| --------------- | ----------------------------------- | -------- |
| `path`          | The route that is rendered.         | required |
| `canonicalPath` | The route the page consolidates to. | `path`   |
| `index`         | Whether the page may be indexed.    | `true`   |

The benchmark variants (`canonicalPath` is the main benchmark page, `index` is `false`) and the tag archives (`index` is `false`) keep these values in both locales.

- Canonical: the Chinese URL of `canonicalPath` when that route is translated, the English URL of `canonicalPath` otherwise. The status of `canonicalPath` decides, not the status of `path`.
- `hreflang` (`en`, `zh-CN`, `x-default` on the English URL): only on a page with `index` true and `canonicalPath` equal to `path`, whose route is translated, while the other locale is published. Both locales emit the same three links.
- `robots` meta: unchanged in both locales.

| Signal               | English page                                 | Translated Chinese page    | Fallback Chinese page        |
| -------------------- | -------------------------------------------- | -------------------------- | ---------------------------- |
| `<html lang>`        | `en`                                         | `zh-CN`                    | `zh-CN`, body in `lang="en"` |
| `og:locale`          | `en_US` when translated, unchanged otherwise | `zh_CN`, alternate `en_US` | `en_US`                      |
| JSON-LD `inLanguage` | `en`                                         | `zh-CN`                    | `en`                         |
| Sitemap              | `/sitemap.xml`                               | `/zh-cn/sitemap.xml`       | Not listed                   |
| Markdown sidecar     | Yes                                          | Yes                        | No                           |

- `robots.txt` exists once per origin. With a prefixed Chinese site, the English `robots.txt` lists both sitemaps. A standalone Chinese site has its own.
- The Chinese blog feed is `/zh-cn/blog/rss.xml`. It lists translated posts only and declares `zh-CN`. Chinese pages advertise it only while it has at least one post.
- `llms.txt` and `llms-full.txt` are English catalogs and list English pages only.
- Markdown sidecars follow the sitemap in both locales. The scripts map a URL to its files through one helper (`scripts/i18n/output-paths.mjs`), which knows that the root of a prefixed site is `index.html` and `index.md` inside its directory.
- The docs action that copies a page as Markdown reads the sidecar of the page on a translated page. On a fallback page it reads the English sidecar when the English site has the same origin, and copies the English Markdown source embedded in the page otherwise. It never fetches from another origin.
- The IndexNow manifest of an origin lists the URLs of all sitemaps of that origin, and `indexnow:submit-all` reads the same sitemaps. Submission for a standalone Chinese origin is not wired: its output carries the manifest and the key file only.

## Typography

- Chinese rules are scoped with `:lang(zh-CN)` in `app/globals.css`. Rules without that scope are English and do not change.
- Chinese text uses a system font stack for Simplified Chinese. No font is requested from a third party at runtime. Josefin Sans stays self-hosted by `next/font` for Latin text.
- An English body or reference on a Chinese page is inside `lang="en"` and keeps the English type scale.

## Third parties and search on the Chinese site

The Chinese site does not wait for a host that is blocked or unreliable in mainland China, and no layout depends on its response.

- Cookiebot and Google Tag Manager are not loaded, and their preconnect hints are not rendered.
- A YouTube video renders a poster served by this site and a link to the video. The player is not loaded.
- The GitHub star count is not fetched in the browser.
- Search uses a separate Algolia index, named by `NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN`. The search control is rendered on the Chinese site only when that variable is set. The index holds translated pages only (the Chinese sitemap), so a result is a Chinese page. English search keeps its index and its code path.
- A result URL carries the site's base path. The search component removes `SITE.basePath` before it hands the path to the router.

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

`npm run build` runs these steps in order:

| Step                         | Result                                                                          |
| ---------------------------- | ------------------------------------------------------------------------------- |
| `validate:benchmarks`        | Unchanged.                                                                      |
| `build:en`                   | English site in `out/`. Recreates `out/`.                                       |
| `generate:llms`              | English catalogs and sidecars.                                                  |
| `validate:llms`              | Unchanged.                                                                      |
| `build:zh-cn`                | Chinese site in the output directory of its origin. Skipped when not published. |
| `generate:indexnow-manifest` | Manifest of the English origin.                                                 |

- The English build always runs first, because it recreates `out/`. `build:zh-cn` fails for a prefixed site when `out/index.html` is missing.
- Both builds use `.next/` for build artifacts and cannot run at the same time.
- With `NEXT_PUBLIC_SITE_URL_ZH_CN=https://chillicream.cn` the same command writes two outputs: `out/` for the English origin and `out-zh-cn/` for the Chinese origin, each a complete site. `NEXT_PUBLIC_SITE_URL` stays the English origin, so alternate links point at it.
- Each output directory is finalized on its own: sidecars, IndexNow manifest and the checks run once per origin, against that directory and its sitemaps. Slice 4 gives the generators the output directory as a parameter.

### Comparing the English output

`node scripts/i18n/compare-english-output.mjs <baseline out> [<out>] [--additions]` compares the English pages of `out/` with an earlier build.

- Without `--additions`, for a build that does not publish Chinese: a page is identical after masking the build id and hashed asset names, or it has the same rendered markup and the same React payload rows in another order. Next.js emits head tags and payload rows in the order they resolve, so two builds of one source differ in that order on some pages.
- With `--additions`, for a build that publishes Chinese: the markup listed in `ALLOWED_ADDITIONS` is removed before the markup is compared, and the payload is not compared.
- A page that differs only in the token spans of highlighted code with the same text is listed as a warning. Shiki loads embedded grammars on demand, and the result depends on the order in which a build worker renders pages.

### Development

```bash
npm run dev          # English, http://localhost:3002
npm run dev:zh-cn    # Chinese, http://localhost:3003
```

The Chinese dev server serves a standalone site at the root of its port, so `public/` files resolve. It keeps its state in `.next-zh-cn/`, so both servers can run at once.

### Tests and CI

`npm run test:i18n` runs the node tests in `tests/i18n/`. CI runs them in the website job.

CI builds both modes. One job builds with the switch off, which is what production publishes until the switch is turned on. A second job builds with the switch on, runs the output, navigation and nginx checks for both locales, then builds once more with the switch off in the same workspace and verifies that no Chinese output and no reference to it remains.

## nginx and Docker

The image serves one output directory, which is one origin. For a prefixed locale the configuration repeats, under `/zh-cn/`, what it does at the root:

- immutable caching for `/zh-cn/_next/static/`,
- the page locations with revalidation, `Vary: Accept` and Markdown negotiation,
- the prerendered 404 pages: `/zh-cn/docs/<product>/404.html`, `/zh-cn/docs/404.html`, `/zh-cn/blog/404.html`, `/zh-cn/comparison/404.html` and `/zh-cn/404.html` for every other path under `/zh-cn/`,
- the root page `/zh-cn`, served from `/zh-cn/index.html` without a redirect, with `/zh-cn/index.md` as its sidecar.

The canonical `Link` header of a negotiated Markdown response names the page the sidecar belongs to, with the origin taken from configuration and not written into the location blocks. A fallback page has no sidecar, so nginx sends no such header for it.

Redirects in `redirects.conf` apply to English paths. A redirect that must also hold in Chinese is added for the `/zh-cn/` path.
