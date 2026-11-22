# Website internationalization

<!-- spell-checker:ignore docsearch googletagmanager Hiragino hreflang indexnow Josefin llms noindex Noto opengraph prerendered sidecar sidecars stargazers Turbopack ytimg -->

The website in `website/` is built once per locale. English is the source locale and stays at the root of the site. Simplified Chinese is the second locale. This document is the contract for maintainers and translators and describes what is built: the chrome is converted and each mechanism is proven with a few translations, and moving the marketing copy into string sets and translating the content is later work. The steps for translators and English authors are in [`website/README.md`](../website/README.md#translations), and the glossary and style guide for Simplified Chinese is `website/content-zh-cn/GLOSSARY.md`.

## Status

| Part                                                                                                                                                                           | State |
| ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ | ----- |
| Locale selection, site URLs, base path, one output directory per origin, the switch, dev server per locale                                                                     | Built |
| String sets: `format`, `Rich`, `richTextProblem`, `textLanguage`, `i18n:sync`, the sets of the chrome, the author biographies, the blog index, the feed and the thank-you page | Built |
| Translated Markdown and `structure.yaml`: `i18n:start`, `i18n:finish`, `i18n:pin`, links, images, heading ids, `i18n:check`                                                    | Built |
| `isTranslated`, `RouteBody`, notice, language of a block, language switcher, `check-hydration`                                                                                 | Built |
| Canonical URLs, `hreflang`, `og:locale`, `inLanguage`, sitemaps, robots, RSS, English share cards, `i18n:check-output`                                                         | Built |
| nginx, Dockerfile, workflows, `check-nginx`, English output comparison                                                                                                         | Built |
| Chinese typography, third parties, search, `i18n:check-reachability`                                                                                                           | Built |
| Glossary and style guide, README, this document                                                                                                                                | Built |

## Locales

| Locale id | URL segment | Language tag | `og:locale` | Site in production              |
| --------- | ----------- | ------------ | ----------- | ------------------------------- |
| `en`      | none        | `en`         | `en_US`     | `https://chillicream.com`       |
| `zh-cn`   | `zh-cn`     | `zh-CN`      | `zh_CN`     | `https://chillicream.com/zh-cn` |

- The locale id is lower case and is what file names, directories, URLs, environment variables and code use. The language tag is what `lang`, `hreflang` and `inLanguage` use. Read it from `LANGUAGE_TAG` or `LOCALES[locale].languageTag`, never write `zh-CN` by hand.
- `LOCALES` in `website/src/i18n/config.mjs` is the registry.

## How a build selects its locale

The locale is a constant of the build. One `next build` renders one locale. The route tree in `app/` exists once and is built again for each locale. Nothing passes a locale through props, params or context, and no route file is duplicated per locale.

| Variable                             | Meaning                                                                | Default                         |
| ------------------------------------ | ---------------------------------------------------------------------- | ------------------------------- |
| `NEXT_PUBLIC_SITE_LOCALE`            | Locale this build renders. Set by the build script, not by hand.       | `en`                            |
| `NEXT_PUBLIC_SITE_URL`               | Origin of the English site.                                            | `https://chillicream.com`       |
| `NEXT_PUBLIC_SITE_URL_ZH_CN`         | Base URL of the Chinese site.                                          | `<NEXT_PUBLIC_SITE_URL>/zh-cn`  |
| `NEXT_PUBLIC_PUBLISH_ZH_CN`          | `true` publishes the Chinese locale. This is the only switch for that. | not published                   |
| `NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN`    | Algolia index of the Chinese site. It is no part of the site's URLs.   | the Chinese site has no search  |
| `NEXT_PUBLIC_ALGOLIA_SITE_URL_ZH_CN` | Base URL of the site the Chinese index is crawled from.                | `https://chillicream.com/zh-cn` |

- The variables come from the shell or from the `.env` files Next.js reads. A variable of the shell wins. Every script that resolves the site calls `loadEnvironment()` from `scripts/i18n/outputs.mjs` first.
- `resolveSite()` in `src/i18n/config.mjs` turns the variables into a `Site`: `locale`, `urls` (base URL per locale, `null` for a locale that is not published), `url`, `origin`, `basePath` and `outputDirectory`. `config.mjs` has no imports, so `next.config.ts`, client code and node scripts can load it.
- App code reads `SITE`, `LOCALE` and `LANGUAGE_TAG` from `@/src/i18n/locale`, and `SITE_URL`, `SITE_ORIGIN` and `toAbsoluteUrl()` from `@/src/helpers/siteUrl`.
- Builds and dev servers start through `scripts/i18n/locale.mjs` (`npm run build`, `build:en`, `build:zh-cn`, `dev`, `dev:zh-cn`). Do not run `next build` or `next dev` for another locale by hand.
- There is no middleware, no server runtime and no redirect by geography or `Accept-Language`. A visitor changes language through the language switcher.

While `NEXT_PUBLIC_PUBLISH_ZH_CN` is not `true`, `npm run build` skips the Chinese build and removes Chinese output of an earlier build, and `SITE.urls["zh-cn"]` is `null`. Everything that advertises Chinese (language switcher, `hreflang`, `og:locale`, the second sitemap line in `robots.txt`) is rendered only when that URL is not `null`, so the English output is the same as before this work.

Publishing and unpublishing Chinese in production. The publish workflow reads the switch from the repository variable `NEXT_PUBLIC_PUBLISH_ZH_CN`, and a change of a repository variable starts no run. Both directions therefore take two steps:

1. Set the variable to `true` to publish, or to anything else (or delete it) to take the Chinese site down.
2. Run the workflow "Publish Website" by hand on `main` (Actions, Publish Website, Run workflow, or `gh workflow run publish-website.yml --ref main`). It builds and deploys `main` with the new value. A run that is started on another branch does nothing. The runs on `main` are one concurrency group, and a newer run cancels the one before it, so a run that was started before the variable changed cannot deploy after the run that applies the change.

Until that run has deployed, production serves the previous state: the Chinese pages stay live after the variable is turned off, and stay absent after it is turned on. The same two steps apply to `NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN`.

## Site layouts

The Chinese site URL is either `/zh-cn` of the English origin or an origin of its own without a path. `resolveSite()` rejects every other URL.

| Layout     | Example                         | `basePath` | Output directory | `public/` files                | Sitemap              |
| ---------- | ------------------------------- | ---------- | ---------------- | ------------------------------ | -------------------- |
| Root       | `https://chillicream.com`       | none       | `out/`           | In `out/`                      | `/sitemap.xml`       |
| Prefixed   | `https://chillicream.com/zh-cn` | `/zh-cn`   | `out/zh-cn/`     | Shared, served from the origin | `/sitemap-zh-cn.xml` |
| Standalone | `https://chillicream.cn`        | none       | `out-zh-cn/`     | In `out-zh-cn/`                | `/sitemap.xml`       |

- Every origin has one output directory, and one directory holds one origin. `removeObsoleteOutput()` deletes the output of a layout that is no longer configured.
- After the build of a prefixed site, `finishPrefixedSite()` removes the files of `public/` and `robots.txt` from `out/zh-cn/` and moves its sitemap to `out/sitemap-zh-cn.xml`. It removes the files `public/` holds and the directories that are empty without them, and nothing else: `/resources` is a route as well as a directory of `public/`, and its share card and payloads stay in `out/zh-cn/resources/`. `sitemapUrl()` returns the public URL. The images are therefore in the output once.
- `SHARED_PUBLIC_DIRECTORIES` and `SHARED_PUBLIC_FILES` in `config.mjs` are the inventory of the top level of `public/`: its directories and its files. `isSharedPublicPath()` reads it, and link validation, link resolution and this cleanup all decide with it what a file of `public/` is. A new top-level directory or file is added to it. The Chinese build and `npm run test:i18n` fail until it is, and so does the build for a link to a file that is not listed. A hidden file (`.DS_Store`) is no file of the site and is only removed.
- The web manifest of a prefixed site (`app/manifest.ts`) has the prefix as its `start_url` and as its `scope`. Without a scope it would be the directory of the start URL, which is the root of the origin and takes in the English site. The manifest of a root or standalone site names no scope.

What gets the prefix in a prefixed build:

| Reference                                                                      | Prefixed     | Rule                                                             |
| ------------------------------------------------------------------------------ | ------------ | ---------------------------------------------------------------- |
| `next/link`, `useRouter()`                                                     | Yes, by Next | Use these for every link to a page.                              |
| `/_next/static/...` assets, file-convention routes (`opengraph-image`, `icon`) | Yes, by Next | Each locale has its own.                                         |
| Files of `public/` (`/images/...`, `/_optimized/...`)                          | No           | Write the path as it is in `src`, `srcSet` and plain `<a href>`. |
| A raw `<a href="/pricing">`                                                    | No           | Not allowed for pages. `i18n:check-output` fails for it.         |
| `fetch("/docs/x.md")` in client code                                           | No           | Not allowed in a build of another locale.                        |

Content and data are written for the English site. `resolveLink(href, SITE)` classifies a link target for a site in another locale: a root-relative path or a URL on the English origin is a `page` (rendered with `next/link`, inside the site), a path into `public/` is a `file` (plain `<a>` at the origin root), anything else is `external`. A URL on the English origin is an absolute one (`https://chillicream.com/docs/nitro`) or a protocol-relative one (`//chillicream.com/docs/nitro`), on the origin of the English site or on one of `SOURCE_ORIGINS`. `sitePath()` is that rule on its own, and the Markdown link resolver uses it as well.

- The design-system `Link` applies it in every build of a locale other than English. Markdown links render through `Link`. A raw `<a>` written in MDX does not, so content links use Markdown syntax.
- A component that renders a link from data uses the design-system `Link`, `next/link` or `resolveLink`.
- Canonical, `og:url`, `hreflang`, sitemap and structured-data URLs are absolute and come from `toAbsoluteUrl(path)`. It resolves a page path against `SITE_URL` and a `public/` path against `SITE_ORIGIN`. `toAbsoluteUrl(path, SITE.urls.en)` addresses the English page.
- The root page of a prefixed site is `https://chillicream.com/zh-cn`, without a trailing slash.

## Translations

A translation is used when its file exists. Nothing registers it and no file lists translations. The translation of `src/components/Footer.strings.ts` is `Footer.strings.zh-cn.ts` next to it, and the translation of `content/docs/nitro/workspaces.md` or `content/docs/nitro/structure.yaml` is the file at the same path below `content-zh-cn/`.

- English is the source. Change the English text first.
- A translation records the hash of the English source it was made from (`sourceHash`: the first 16 hexadecimal digits of the SHA-256, line endings normalized to LF). The hash is for reporting. It decides nothing in a build.
- A Chinese page may show English parts while translation is incomplete: an untranslated component inside a translated page, English posts next to Chinese ones in a list.
- One agent works on one file at a time. No translation task edits a file shared with another task. The glossary is read-only for a translation task: a missing term is named in the report of the task, and the owner of the glossary applies the proposals between two waves of translations (`GLOSSARY.md`, Adding a term).

| State     | Meaning                                          | Build            | `i18n:check`   |
| --------- | ------------------------------------------------ | ---------------- | -------------- |
| Current   | The recorded hash is the one of the English file | Used             | Exit 0         |
| Stale     | The recorded hash differs                        | Used             | Listed, exit 0 |
| Missing   | No translation                                   | English is shown | Listed, exit 0 |
| Malformed | The translation breaks a rule below              | Fails            | Exit 1         |
| Orphaned  | The English source is gone                       | Fails            | Exit 1         |

`npm run build` and `npm run build:zh-cn` run `i18n:check` first, so a malformed or orphaned translation never reaches a build. Malformed is:

- a string set without a `// sourceHash: <hash>` first line, that is not typed against its source, that is no tree of string literals (see the rules for English files below), that cannot be loaded, or with a string that `richTextProblem` rejects (see UI strings). Typed means: the default export is an object literal with `satisfies typeof <name>`, and `<name>` is the default type import of `./Name.strings`. `isTypedAgainstSource()` reads the syntax tree with the TypeScript parser, so formatting does not matter and the same text in a comment does not count,
- a string set whose keys differ from its source. Keys are compared object by object, so a key named `"links.home"` is not the key `home` of an object `links`. A value is an object where the source has one and a string everywhere else,
- a Markdown translation without a well-formed `sourceHash`, with a frontmatter key other than `title`, `metaTitle`, `description` and `sourceHash`, with one of those that is not a non-empty string, without a `title` its source has, or, when it is current, without a `metaTitle` or `description` its source has,
- a Markdown translation whose body is empty while its source has one, or equals the English body once the heading ids are removed (a scaffold nobody touched). This is not a measure of coverage,
- a Markdown translation with a heading that has no id or with an id used twice, or, when it is current, without one of the anchors (ids and aliases) of its source,
- a Markdown translation with a link or an image that the build rejects, or with a link whose fragment is no anchor of the page it leads to, unless the fragment is missing only because the translation of that page is stale (see Translated content),
- a `structure.yaml` translation without a well-formed `sourceHash`, with a `title` that is not a non-empty string, with `items` that is not a list, with an item whose `path` or `title` is not a non-empty string, with a `path` listed twice, or, when it is current, with a `path` its source does not have,
- a file with the locale suffix that is not a string set (`Name.zh-cn.ts`). The Chinese build would load it in place of `Name.ts`.

Orphaned is a string set translation without its `Name.strings.ts`, and a file below a directory of `content-zh-cn/` without a file at the same path in `content/`. Files at the top of `content-zh-cn/` are not content and are ignored.

These rules apply to English files, with or without a translation unless a rule says otherwise, and `i18n:check` fails for them as well:

- An English string set is one `export default { ... }` and nothing else, and every value is a string literal or an object literal of them (`stringSetProblem()` in `scripts/i18n/string-set.mjs`). An array, a number or a computed value has no translation the tools could compare with it. `i18n:start` and `i18n:sync` reject such a file before they write anything.
- A link of an English Markdown file names an anchor that the English page it leads to has: its own page for a link that is a fragment alone, the document of the route otherwise. A translation keeps the links of its source, so a fragment that is broken in English would be found again by every translator.
- An English Markdown file passes the link resolver of the build (see Link targets).

- An English Markdown file that has a translation, current or stale, carries an id on every heading (see Heading ids). The message names `npm run i18n:pin -- <file>`, which writes the ids. A command that a message names is printed as a shell reads it (`npmCommand()` in `scripts/i18n/commands.mjs`), with quotes around a path that has a route group or a space.
- The `opengraph-image.tsx` next to a `page.strings.ts` does not read its title from `./page`, and no `opengraph-image.tsx` imports a string set without the extension `.ts` (see Share cards).

`npm run i18n:check` (`scripts/i18n/check-translations.mjs`) prints the number of current, stale and missing translations of string sets, Markdown files and `structure.yaml` files, the number of strings marked `// untranslated`, each stale source with the anchors its translation lacks, each missing source, the `page.tsx` files of TSX routes that have no `page.strings.ts` yet, and under "Broken links" each link whose fragment a stale translation does not have yet. Such a link is a warning: it exits 0 and takes neither translation out of use. CI runs it before the build.

### Starting and updating a translation

`npm run i18n:start -- <English source>...` reads the English file once and writes that text to a snapshot outside the repository (below the temporary directory, in a directory named after the checkout and the hash, at the path of the source). The translator works from the snapshot and from what the command prints, never from the English file in the checkout. For a Markdown file the command first writes the id of every heading into the English file (see Heading ids), and that change is committed with the translation. The snapshot is the text with the ids, taken from the same read. When the English file was saved by somebody else between that read and the write, the command writes nothing and asks to be run again.

- New translation: the command creates it from the snapshot with the hash of the snapshot, ready to be translated in place: a string set with every string marked `// untranslated`, a Markdown file with the translated frontmatter keys and the English body, a `structure.yaml` as a copy.
- Update: the command does not touch the translation. It prints the hash of the snapshot, the diff from the source the translation records to the snapshot, and for Markdown the headings of the snapshot with their ids and the ids the source lost. The recorded source is the snapshot with the recorded hash when this checkout still has it, which is the exact text the translator read, also when that text was never committed. Otherwise it is found in the git history by its hash. The history is followed through renames, a staged `git mv` included, and each revision is read at the path it had. When the translation is in line with the snapshot, `npm run i18n:finish -- <English source> <hash>` records that hash. It does not read the English file, and it refuses a hash that has no snapshot of that source in that checkout: the hash printed for one `index.md` does not finish another. An update that is abandoned stays stale.
- A translation records the hash of its source from the moment it is created, so a current hash does not say that the work is done. When the source did not change, the command prints the path of the snapshot again and says whether the translation is still a scaffold: strings marked `// untranslated`, a body that is the English body, or titles of a `structure.yaml` that are the English ones. An interrupted translation is resumed from that output.
- Never write or change a `sourceHash` by hand.

## UI strings

A string set is a module that exports one object of strings and sits next to the module that uses it.

```ts
// DocPageMeta.strings.ts
export default {
  maintained: "Maintained by ChilliCream. ",
  updated: "Last updated on <date>{date}</date> by <author>{author}</author>",
};
```

```ts
// DocPageMeta.strings.zh-cn.ts, created by i18n:start
// sourceHash: 1c632fffd3d4df66
import type source from "./DocPageMeta.strings";

export default {
  maintained: "由 ChilliCream 维护。",
  updated: "由 <author>{author}</author> 最后更新于 <date>{date}</date>",
} satisfies typeof source;
```

```tsx
// DocPageMeta.tsx, a server component. A client component reads its set the same way.
import strings from "./DocPageMeta.strings";

<span {...textLanguage(strings.updated)}>
  <Rich text={strings.updated} values={{ date, author }} tags={tags} />
</span>;
```

`textLanguage` comes from `@/src/i18n/locale` and `Rich` from `@/src/i18n/Rich`. `tags` maps the name of a tag to a function from its children to an element: `{ author: (children) => <strong>{children}</strong>, date: ... }`.

| Syntax             | Meaning                                    | Rendered by                               |
| ------------------ | ------------------------------------------ | ----------------------------------------- |
| `{name}`           | Placeholder                                | `format(text, values)` or `<Rich values>` |
| `<name>...</name>` | Part of the sentence wrapped in an element | `<Rich tags>`                             |
| `<br/>`            | Line break                                 | `<Rich>`, built in                        |

`format` from `@/src/i18n/richText` returns a string and is for attributes and metadata (`format(strings.stargazers, { count })` for an `aria-label`). `Rich` returns React nodes and is for element content. Both throw when a string names a placeholder or tag that has no value, which fails the static export.

- The syntax applies to a string that is rendered with `format` or `Rich`. There is no escape: literal braces or angle brackets reach such a string through a placeholder value (`"Use <code>{type}</code>"` with the value `List<T>`). A string that is rendered as it is may contain any text.
- `richTextProblem(source, translation)` is the rule for a translated string, used by `i18n:check` and `i18n:sync`. The translation has the tokens of its source (`{name}`, `<name>`, `</name>`, `<name/>`), with repeats. When the source is well-formed rich text, the translation is too and nests the same placeholders and tags inside the same tags, in any order of siblings. A tag that wraps text in the source wraps text in the translation: `参见<link></link>详情。` for `See <link>details</link>.` is rejected, because it renders a link without a label. A source that is not well-formed (`List<T>`) is a plain string, and its literal syntax stays in the translation as tokens.

Where copy lives:

| Copy                                                                    | String set                                                                                    |
| ----------------------------------------------------------------------- | --------------------------------------------------------------------------------------------- |
| A component, a layout, `app/manifest.ts`, `src/helpers/site.ts`         | `Name.strings.ts` next to the module                                                          |
| A page: its metadata and the copy written in `page.tsx`                 | `page.strings.ts` next to it. Its translation makes the route translated                      |
| A component that Markdown renders (`Admonition`, `PackageInstallation`) | `Admonition.strings.ts` next to the component                                                 |
| A data module (`src/data/authors.ts`, `components/header/navData`)      | A string set next to the module with one key per record, read as `strings["<record id>"].bio` |
| `src/data/products.ts` (descriptions in the product selector)           | Not extracted yet. The descriptions stay English and carry `lang="en"`                        |

How a build picks the file:

- A module always imports `./Name.strings`. The English build uses that file.
- A build of another locale lists `.zh-cn.ts` first in the resolve extensions of Turbopack (`next.config.ts`). The import resolves to `Name.strings.zh-cn.ts` when that file exists and to `Name.strings.ts` otherwise. This holds for every importer: pages, layouts, client components, data modules, `manifest.ts`.
- A build holds one locale's file of a set, so a page's client JavaScript carries the strings it renders and not the other locale's.
- TypeScript, Storybook, node tests and editors resolve the English file. A dev server picks up a translation that is added or removed without a restart.
- An import with the extension (`./page.strings.ts`) names the English file in every build, because the resolution of the locale only completes a specifier without one. Share cards use it (see Share cards). `allowImportingTsExtensions` in `tsconfig.json` permits the specifier.
- `i18n:check-output` reads the client JavaScript each site ships (`_next/static/**/*.js`) and fails unless it has the strings of `MobileDrawer.strings.ts` in the language of its own site and not in the other one. The HTML alone would not show a build that bundled both files.

Keeping a Chinese string set valid:

- `satisfies typeof source` makes the type check fail when a Chinese set misses a key or has one the source does not have. `next build` runs that type check.
- An English change that only edits text needs nothing else. The Chinese set is stale and stays in use.
- An English change that adds, removes or renames a key, or changes the placeholders or tags of a string, runs `npm run i18n:sync -- <English file>...` (`scripts/i18n/sync-strings.mjs`). It removes dropped keys and writes the English text with the comment `// untranslated` for new keys and for strings that `richTextProblem` rejects. A renamed key is a new key. It does not touch the hash, so the set stays stale. Nobody has to translate to make an English change.
- `i18n:sync` writes the whole file again: the line of the hash, the import of the source type, and the strings in the order of the source. It keeps the marker of a string that has one and drops every other comment. `i18n:start` writes a new translation with the same printer.
- A translator removes `// untranslated` from a string when it is translated. `i18n:check` counts the marked strings.

Chrome string sets: `CHROME_STRING_SETS` in `src/i18n/translations.mjs` lists the string sets of the chrome every page shares: the root layout and the site title, the web manifest, header and navigation, footer, search, the 404 body, the docs chrome (sidebar, toolbar, table of contents, page meta, edit link, page actions, heading tags, the label of a heading's permalink), the notice, and the components that Markdown renders (admonitions, package installation, tabs, the copy button of a code block, the link of a video on the Chinese site). `scripts/i18n/locale.mjs` fails the build of a locale that misses the translation of one of them and names the file. A change that converts chrome adds its sets to the list. No `page.strings.ts` is in the list.

Rules:

- `page.strings.ts` holds the copy of the TSX routes its `page.tsx` renders and nothing else, because its translation states that those routes are translated. Copy of a 404 branch or of the frame around a document lives in the string set of the component that renders it.
- One string set per module, named after it. There is no shared catalog. A data module that several translators would work on at once is split into modules first.
- A string set has no imports except the type import in the Chinese file, and no logic. Values are string literals or nested objects of them. Do not use arrays: a list has one key per item. `i18n:check` fails for an English set that breaks this, also while it has no translation.
- A sentence is one string. Do not build a sentence from several keys or by concatenation.
- Render interpolated element content with `Rich`. It produces the children of the JSX expression it replaces, except that text is split only at a placeholder or a tag (see Comparing the English output). A value that is rendered next to text keeps its own place: `"{version}+"` with `Rich`, not `format`, where the JSX was `{since}+`.
- An attribute that only a build of another locale renders is spread from an object (`{...textLanguage(strings.title)}`). A prop with the value `undefined` is written into the React payload and changes the English page.
- Behavior that differs by locale branches on `LOCALE` or on a property of `LOCALES[LOCALE]`. `DocPageMeta` writes the date of the last change with `Intl.DateTimeFormat(LANGUAGE_TAG)` in a build of another locale, and the edit link of a docs page opens the translated file when the document is translated.
- A date is written in the language of the element that holds it. `formatDate(date, options, language)` takes the language tag and writes en-US without one. The latest post in the header passes the language of the post (`post.lang`). The dates of the teasers in the content area are still en-US in every locale.
- A client component gets a label from a page through a prop (`SidebarDrawer`, `DocsToolbar`, `BlogSidebar`). The page reads the label from the string set of that component and needs no string set of its own.
- A design-system component that renders a label it is given takes the language of that label: `Tabs`, `IconButton` and `DropdownItem` call `textLanguage` on it, and `SolidButton`, `OutlineButton` and `Tag` take a `lang` prop that the caller spreads from `textLanguage`. `PageHero` marks the eyebrow, the title, the subtitle and the teaser it is given as strings. The thank-you page (`app/(content)/services/support/thank-you/page.tsx`) is the pattern for a page: every string of its set reaches an element that carries the language of that string, so a key that `i18n:sync` added in English is announced and typeset as English.

## Translated content

Translated Markdown lives in `website/content-zh-cn/`, a sibling of `website/content/` with the same relative paths and file names. It covers `docs` (with `structure.yaml`), `blog`, `comparison`, `legal`, `licensing` and `videos`. The loaders read only those collection directories, so `content-zh-cn/GLOSSARY.md` is not content.

- The English tree defines the routes, slugs, order, tags and sidebar structure. The translated tree never adds, removes or renames a route.
- `readFrontmatter()` and `compileDoc()` take the English path and are the only places that read a translated Markdown file. `compileDoc()` returns the text it compiled as `source`, for what is derived from the text that is shown: the reading time and `wordCount` of an article, where each Han character counts as a word, and the Markdown a docs page copies.
- Frontmatter: a translation carries `title`, `metaTitle` and `description` where its source has them, and `sourceHash`. Every other key is read from the English file, also for a stale translation. `readSourceFrontmatter()` reads the English file in every locale, for what stays English.
- A translated `structure.yaml` supplies titles only. `readMeta()` in `src/helpers/buildContentTree.ts` matches its items to the English items by `path` (`withTranslatedTitles()`), keeps the English title where the translation has none and ignores a path the source does not have. Sidebars, breadcrumbs and the product name in a docs title all read it.
- Links and images are resolved as if the translation sat at its English path. Keep every link target and image path as it is in the source. An image resolves to the same file the English page uses, and a link to the same route inside the Chinese site.

Link targets. `src/remark/rewriteMdLinks.mjs` is the one resolver, for English content, for translations and for `i18n:check` (`resolveLinks`). It resolves and checks inline links, images and reference definitions, and keeps the query and the fragment:

- A relative link to a Markdown file of any collection (`docs`, `blog`, `comparison`, `videos`, `legal`, `licensing`) becomes the route the file is the document of. A Markdown file that is no document of a route is rejected.
- A root-relative link names a route that exists: the document of a collection, or a page in `app/`. Which file is the document of which route is one mapping, `src/i18n/documents.mjs`, which the content loaders, the translation status and this resolver share. `/comparison/graphql-federation-vs-individual-apis` is therefore a route although a catch-all page renders it, and below a collection only its documents and its pages without a dynamic segment are link targets: an archive page (`/blog/2`) or a tag archive is none. Elsewhere a page with a dynamic segment is a link target for the routes it is exported for and for no other path it matches (`routePage()`, see Translation status): `/authors/michael-staib` is one, `/authors/never-exported` is not.
- An absolute or protocol-relative URL that leads into the site (`sitePath()`) is checked like its path and stays as it is written. It may also name a route that nginx redirects to a page (`nginx/conf.d/redirects.conf`), which nginx answers in both locales. Its fragment is then checked on the page the redirects lead to, with the fragment of the redirect in place of the one of the link when the redirect has one. Every other URL is external and is not checked.
- An image that is written as such a URL (`https://chillicream.com/images/a.png`) is a file of `public/`. A build of another locale renders it with its root-relative path, so a Chinese site on an origin of its own loads its own copy and asks the English host for nothing. The English build keeps the URL as it is written.
- A root-relative or relative path into `public/`, of a link or of an image, names a file that exists. A root-relative image path is always a file of `public/`.
- Every other relative target is rejected: `![Diagram](missing.png)` or `[setup](./setup)` would be resolved by the browser against the URL of the page, which is not where the file lies.

- A reference definition (`[shot]: /images/a.webp`) is resolved as what uses it: as an image when only images name it, as a link otherwise. A root-relative link to a file of `public/` (`isSharedPublicPath()`) is a link to that file and is not looked up as a page.
- Fragments are checked by `i18n:check`. For an English file the anchor has to exist on the English page the link leads to. For a translation it has to exist on the page a Chinese reader gets: the translation of the target when it has one, the English file otherwise. A link that is a fragment alone names an anchor of its own translation. A link to an id that only the translation still carries passes. A fragment that the page lacks is malformed, with one exception: when the English file has the anchor and the translation that is rendered is stale, the section is only not translated yet. The link opens the page at its top, `i18n:check` lists it under "Broken links" and exits 0, and neither translation is taken out of use. The fragment of a link to a TSX page or to another site is not checked. The build does not check fragments, in either language.
- In a translation, a relative link to a Markdown file that no longer exists follows the redirects of its old route in `nginx/conf.d/redirects.conf` until it reaches a route that has a page. A stale translation therefore keeps building after its target moved, as long as the move has a redirect. The link keeps its query and its fragment as a browser does when it follows the redirect: a fragment of the redirect target replaces the one of the link (`./v14/node.md#node` leads to `/docs/fusion/entities-and-lookups#graphql-global-object-identification`), and the queries are joined.
- When no rule matches, when the redirects end at a route without a page, or when they run in a circle, the link is broken and the build fails, as it does for English content. Whoever removes a file under `content/`, or moves or removes one under `public/`, repairs the paths in `content-zh-cn/` in the same commit. Paths are the same in both trees, so this needs no Chinese. The error names the translated file.
- A translation moves with its source (`git mv` in both trees). Otherwise it is orphaned.

Heading ids. An id is the identity of a section. It follows neither the text nor the position of its heading.

- A heading that ends with `{/* #id */}` has that id. More ids in the marker are aliases: `## Installation {/* #installation #setup */}` answers both anchors. The marker is not rendered.
- A heading without a marker gets the slug of its text, numbered when the text repeats. It never gets an id that a marker of the document carries or that a heading above it has, so `Setup`, `Setup`, `Setup 2` are `setup`, `setup-2` and `setup-2-2`. Such an id changes when the text changes or when a heading with the same text is added before it.
- HTML comments are removed before a document is compiled (`src/remark/htmlComments.mjs`), and the tools read headings from the same text: `## Set<!-- note -->up` has the id `setup`, on the page and in the marker `i18n:pin` writes after it.
- An English file that has a translation therefore has a marker on every heading. `i18n:start` writes the markers with the ids the page has at that moment, so the rendered page does not change. `npm run i18n:pin -- <file>` writes them for headings that are added later. From then on a section keeps its id when its heading is renamed, moved, or joined by another heading with the same text.
- A heading that is added later never gets an id that the translation of the file, or the source that translation records, carries. Such an id names a section the source lost, and the translation, which stays live, still answers it: after the section `#setup-2` is removed, a new heading `Setup` becomes `#setup-3`. A heading whose marker was removed by hand gets a new id for the same reason, so a lost marker is restored from the history and not pinned again.
- Pinning writes nothing unless every heading ends up with an id in a marker the site reads. A heading without a letter or a digit (`## ++`) and a heading without text (an image alone, or nothing) have no id to derive, and the command asks for one written by hand. Such a heading is rendered without an id in an English file that has no translation, fails `i18n:check` in an English file that has one, and fails the build in a translation.
- `scripts/generate-git-metadata.mjs` skips a commit that only writes ids as markers when it looks for the last change of a Markdown file, so the date and the author in the page meta, `dateModified` and `article:modified_time` stay those of the last editorial change. A commit is skipped only when both revisions are the same text once every heading carries the id the site gives it. A commit that changes an id, adds an alias or changes any other text, marker-shaped text in a code block included, is a change of the page.
- To give a section a new id, write the new id first and keep the old one as an alias. Nothing can check an id that is changed by hand without an alias.
- Every heading of a translation ends with the marker of its English heading. The translator keeps it. Ids are never derived from translated text. When an update finds that the source lost an id, the translator keeps it as an alias where the section still exists, so links from pages that are still stale keep working. The tools check that ids exist and are unique, not that each one sits on the right section. That is part of the review of a translation.
- A current translation has every anchor of its source, so every anchor that works on the English page works on the Chinese page. A stale translation can lack the anchor of a section the source gained. A link to it opens the Chinese page at its top.

Share cards. The share-card fonts have no Chinese glyphs, so a share card (`opengraph-image.tsx`, `src/og`) carries English text in every locale. A card of a Markdown document reads its title with `readSourceFrontmatter()`: `app/docs-og` for docs pages, `createDocumentShareCardImage("legal/privacy-policy.md")` for a page that `createStaticPage` renders. `createPageShareCardImage(page)` reads the title from the metadata of `./page`, which is Chinese in a Chinese build once it comes from a string set. The card of a page that has a `page.strings.ts` therefore imports the English file itself, with its extension, and passes the title on: `import strings from "./page.strings.ts"` and `createSectionShareCardImage(strings.title)`. The title is written once, and the commit that adds the string set changes the card. `i18n:check` fails for a card that imports a string set without the extension, and `i18n:check-output` fails unless the Chinese site has every share card of the English site as the same file.

Linting. markdownlint covers `content/` and `content-zh-cn/`. `website/.markdownlint.yml` extends the configuration of the repository and turns off MD037 for the website, because the rule reads the marker of a heading id as emphasis with spaces inside. cspell checks `content/` only, with `website/cspell.json`, which imports the configuration of the repository and skips the markers (`ignoreRegExpList`), so an id never needs a dictionary entry.

## Translation status

`isTranslated(routePath)` in `@/src/i18n/translated` (server only) answers whether this build renders a route in its own language. It is the single source for the notice, the canonical URL, `hreflang`, structured data and sitemap membership. `isTranslatedRoute(routePath, locale, projectRoot)` in `translations.mjs` is the same function for scripts and for asking about another locale.

| Route                                                                            | Translated when                                                       |
| -------------------------------------------------------------------------------- | --------------------------------------------------------------------- |
| Any route of the English build                                                   | Always                                                                |
| A Markdown document: docs page, blog post, comparison article, video, legal page | Its file exists in `content-zh-cn/`                                   |
| A TSX page, including list pages (`/blog`, `/blog/2`, `/blog/tags/x`, `/videos`) | `page.strings.zh-cn.ts` exists next to the `page.tsx` that renders it |

- A route is a document when the loader of its collection renders a Markdown file for it. `routeDocument()` in `src/i18n/documents.mjs` is that mapping, per collection, and the loaders themselves resolve their files with it (`resolveFile()` for docs, `resolveCollectionFile()` for blog and comparison, `createStaticPage()` for legal and licensing, the stem of a video). `routeSource()` asks it first. Every other route belongs to the `page.tsx` that renders it (`routePage()` in `src/i18n/routes.mjs`): `content/docs/index.md` would not make `/docs` a document, because the docs loader renders no file for that route. A path that no document or page renders throws.
- A page with a dynamic segment matches any path, so `routePage()` answers for it only with the routes it is exported for. `DYNAMIC_PAGES` in `src/i18n/routes.mjs` lists them per `page.tsx`, from the files and constants its `generateStaticParams` reads: the archive pages by the number of documents and `ARCHIVE_PAGE_SIZE`, the tag archives by the tags in the frontmatter of the posts, the 404 documents of the sections by `NOT_FOUND_SEGMENT` and the products of the docs, and the author pages by the records in `src/data/authors.json`, which `src/data/authors.ts` builds its profiles from. `/blog/never-exported`, `/blog/tags/no-such-tag` and `/authors/never-exported` have no page. A new page with a dynamic segment is added to the list, and the lookup throws until it is.
- `listRoutes()` in the same module is the whole inventory. `i18n:check-output` fails unless the English site has exactly these routes and the 404 document of its root, so the inventory cannot drift from what `generateStaticParams` exports.
- A list page renders each item in the item's own language, whatever the status of the list page.
- The 404 documents and routes that redirect have no status of their own. They are not in a sitemap and nothing shows a notice for them.

### Pages that are not translated

Every English route exists in the Chinese site. `RouteBody` in `src/i18n/RouteBody.tsx` wraps the body of every page and takes the route path. For a translated route, and for every route of the English build, it returns its children as they are. For a route that is not translated it renders the notice in Chinese that the page is not translated yet (`src/i18n/TranslationNotice.tsx`, a chrome string set, with a link to the English page, marked `data-translation-notice`, in the static HTML), and then the body inside `<div lang="en" class="contents" data-untranslated-body>`, which adds no box to the layout. The attribute names the element for `i18n:check-output`.

- A TSX page wraps what it returns: `<RouteBody path={PAGE.path}>` in place of the fragment around its sections. `createStaticPage` and `BenchmarkPage` wrap for the pages they render, and each benchmark variant passes its own path.
- A page that renders a document inside a frame of its own (docs pages, blog posts, comparison articles) wraps its `<article>` element, so the notice sits above the reading column and the sidebar, toolbar and table of contents stay outside.
- `RouteBody` takes the place of the fragment a page returns, or wraps exactly one element. Around several children of another element it regroups them in the React payload and changes the English page.
- The notice comes from the page and not from a layout, so a 404 document shows none. A branch that renders `NotFoundContent` and a route of `REDIRECT_ROUTES` do not use `RouteBody`.

### Language of a block

Text carries the `lang` of what it is, at the element that renders it, whatever the status of the route around it. The English build renders none of these attributes.

- The body of a route that is not translated: `lang="en"` from `RouteBody`.
- An item of a list (a teaser of a post, a video or an article): `{...languageAttribute(item.lang)}` on the root element of the teaser, the item's own language.
- Any other text that can differ in language from what surrounds it (a string of a string set, a sidebar or table-of-contents title, an author biography): `{...textLanguage(text)}` on the element that renders exactly that text, `zh-CN` when it has a Chinese character and `en` otherwise.
- The loaders set `lang` on each item they list: `listCollectionSummaries()` (blog posts and comparison articles) and `listVideos()` spread `routeLanguage(href)` into the summary. A teaser reads it from the item, because `routeLanguage` is server only and the teaser components also render in Storybook. A client component that receives the item writes `lang={item.lang}`.
- `routeLanguageTag(routePath)` in `@/src/i18n/translated` returns the tag of a route as this build renders it, `zh-CN` or `en`, for `inLanguage`.
- `textLanguage` takes the text as it is rendered: the strings the element shows, after `format`, never the whole string set and never the template. An entry that `i18n:sync` added in English is then marked as English inside a set that is otherwise Chinese.
- Both directions occur. Chinese text inside an English body carries `zh-CN`: the label of an admonition in an English document, an author biography on a page that is not translated. English text inside a Chinese page carries `en`: a sidebar title without a translation.
- The attribute goes on the element that holds the text, not on an element that also holds other content of the page.

## SEO

`listIndexableRoutes()` in `src/helpers/indexableRoutes.ts` is the one inventory of the routes that are indexable and their own canonical target: the home page, the docs hub, the pages of the `(content)` route group except those it excludes, docs pages, blog and comparison archives and articles, videos and authors. `app/sitemap.ts` is built from it: the English sitemap lists all of them, the Chinese sitemap those that are translated, and it is empty when none is. `<lastmod>` of an English document is its `updated` frontmatter or the last commit that changed it. `<lastmod>` of a translated document in the Chinese sitemap is the last commit that changed the translation, because that is when the Chinese page changed: `generate-git-metadata` tracks `content-zh-cn/` as well. A page of the `(content)` group that renders a Markdown document (legal, licensing) names that document as `document`. The English sitemap gives such a page no date, as before this work, and the Chinese sitemap dates a translated one by its translation. Every other route without a document has no `<lastmod>`.

The page itself states the same date. `getLastModifiedFromGit()` and `getGitMetadata()` in `src/helpers/gitMetadata.ts` take the English path and read the entry of the file the build renders, the translation when there is one. `article:modified_time`, JSON-LD `dateModified` and the line with the date and the author of the last change of a translated docs page, blog post, comparison article or video are therefore those of the translation, as in the sitemap. An `updated` frontmatter date belongs to the English text and is not used for a translated page. The English build reads the English entry as before.

`routeAlternates(routePath, { canonicalPath })` in `@/src/helpers/pageMetadata` builds `alternates` for the metadata of every page, and `og:url` is its `canonical`. `routePath` is the rendered route and decides the status. `canonicalPath` is the route the page consolidates to (the benchmark variants name their parent) and defaults to the rendered route. `pageMetadata({ path, canonicalPath })` passes both on. Pages do not write canonical URLs or `hreflang` themselves. The decisions are `canonicalTarget()` and `languageAlternates()` in `translations.mjs`, which scripts use as well. A route that is not translated has the English URL of its canonical target. A translated route has the Chinese URL of its canonical target when that target is translated as well, and its own Chinese URL otherwise. `canonicalUrl(routePath, canonicalPath)` in `@/src/i18n/translated` is that URL, for the canonical link and for the structured data alike.

| Signal               | English page                         | Translated Chinese page    | Chinese page that is not translated |
| -------------------- | ------------------------------------ | -------------------------- | ----------------------------------- |
| `<html lang>`        | `en`                                 | `zh-CN`                    | `zh-CN`, body in `lang="en"`        |
| Canonical            | Own URL                              | Own URL                    | URL of the English page             |
| `hreflang`           | When the Chinese route is translated | Yes                        | None                                |
| `og:locale`          | `en_US` while Chinese is published   | `zh_CN`, alternate `en_US` | `en_US`                             |
| JSON-LD `inLanguage` | `en`                                 | `zh-CN`                    | `en`                                |
| Sitemap              | `/sitemap.xml`                       | The Chinese sitemap        | Not listed                          |

- `hreflang` is `en`, `zh-CN` and `x-default` (the English URL), the same three absolute URLs on both locales, also when the Chinese site is on an origin of its own. `languageAlternates()` returns them when all of this holds: Chinese is published, the deployment is indexed, the rendered route is in `listIndexableRoutes()`, and the route is translated in Chinese. These are exactly the routes of the Chinese sitemap. A page outside the inventory (tag archives, the thank-you page, the benchmark variants, 404 documents) never has it.
- A preview deployment (`NEXT_PUBLIC_NOINDEX=true`) has no `hreflang` on any page, and its `robots.txt` disallows everything and names no sitemap. Canonical URLs follow the same rules as in a public build. `npm run build` stops at `generate:llms` for such a deployment, because that script rejects a sitemap page that is marked `noindex`, as it did before this work. A preview is built with `npm run build:en` and `npm run build:zh-cn`.
- `og:locale` comes from `routeOpenGraphLocale(routePath)` in `@/src/helpers/pageMetadata`, which `pageMetadata` and the templates that build `openGraph` themselves (docs pages, blog posts, comparison articles, videos) spread into it. A 404 document has the locale of the build from the root layout. While Chinese is not published no page has `og:locale`.
- `inLanguage` is per node, and each node has the language of the route it describes (`routeLanguageTag(path)`): the page node that of the rendered route, also where the node has the URL of another route (`PageStructuredData` takes `path` and `canonicalPath`, and a benchmark variant passes its own path and the path of its parent), an article node that of its document, a collection node that of its index page, and an entry of a list that of its own document. The site node in the root layout has `LANGUAGE_TAG`. A `VideoObject` has the language of the recording, which is English.
- The page node has the URL of the canonical link, and its `@id` and the `@id` of its breadcrumb are built on it (`createPageGraph()`). `schemaId(path, fragment)` builds the id of every other node of a route on `canonicalUrl(path)`, so a node and the references to it name the same page. The structured data of a page that is not translated therefore describes the English page it consolidates to, and a translated benchmark variant whose parent is not translated describes itself, as its canonical link does. `i18n:check-output` fails for structured data without a page node, for a page node without `inLanguage`, and for a page node whose `url` or `@id` is not the canonical URL.
- `robots.txt` exists once per origin and lists the sitemaps of the published sites on that origin (`originSitemapUrls()` in `config.mjs`): two lines on an origin with a Chinese site under a prefix, one line on each origin of a standalone setup.
- The Chinese blog feed is `/zh-cn/blog/rss.xml`. It lists translated posts only (`listBlogFeedPosts()`), declares `zh-CN`, takes its title and description from `app/blog/rss.xml/route.strings.ts`, and exists without an item while no post is translated. The Chinese blog index links to the feed while it has an item, and the root layout advertises a feed in the English build only.
- `llms.txt`, `llms-full.txt` and the Markdown sidecars are English and exist only in the English output. The IndexNow manifest lists the English sitemap, so Chinese pages are not submitted. Share cards of Chinese pages carry the English title (see Share cards). The docs action that copies a page as Markdown copies the text the docs page rendered in a build of another locale. The page passes that text and no sidecar URL, so nothing is fetched there.

## 404 documents and the language switcher

nginx serves a prerendered 404 document (`/404`, `/docs/404`, `/docs/<product>/404`, `/blog/404`, `/comparison/404`) at URLs other than the one it was rendered for.

- `usePathname()` returns the prerendered path on the server and the path of the address bar during hydration. Rendering anything from it in the chrome is a hydration error on a 404 document, so nothing that is rendered reads it. `MobileDrawer` reads it in an effect, to close itself after a navigation.
- `useSelectedLayoutSegments()` returns the route tree of the prerendered document on the server and during hydration. `routePathFromSegments()` in `src/i18n/routePath.ts`, a module without imports, builds the path of the page from it: route groups are dropped and the value of a catch-all segment is split.
- The language switcher (`src/components/LanguageSwitcher.tsx`) is a client component in the header, in the mobile navigation drawer and in the footer. It links to that path on the site of each other published locale (`OTHER_LOCALES` in `@/src/i18n/locale`) with a plain `<a>` that carries `hrefLang`, `lang` and `data-language-switcher`, labeled with `LOCALES[locale].name`. The target is an absolute URL, so it is right for a site under a prefix and for a site on an origin of its own.
- On a 404 document the target is the parent section: the `404` segment is dropped (`/docs/fusion/404` leads to `/docs/fusion`), and the root 404 (`/_not-found`) links to the home page.
- The switcher is rendered only when another locale is published. A server component (`Header`, `Footer`) decides that itself and renders the element it had before when there is none. A child that renders nothing would still be written into the React payload of the English page.
- `node scripts/i18n/check-hydration.mjs <base URL> [--standalone]` checks this against a running container. On each site it loads two unknown URLs (one below the docs of a product, one elsewhere), the home page and a docs page in Chromium. It fails when React reports an error, when a link of the switcher in the served HTML differs from the one React renders after hydration, or when it does not lead to the same page of the other site. The header and the footer are checked each on its own, so two links in one of them do not stand for the other. The link React renders is read from the props React keeps on the element, not from the DOM: in production React leaves an attribute that differs as it was served and reports no error. The navigation drawer renders its switcher in the browser once it is opened, so on each of the two 404 documents the check opens the drawer at a mobile viewport and compares where its switcher leads. The decisions of this check and of `check-nginx` are in `scripts/i18n/container-checks.mjs`, and `tests/i18n/container-checks.test.mjs` has a failing case for each. The first page whose client component renders two links from one string is added to `pagesOf()` in the script.

## Routes that redirect

- A page that only redirects (`app/(content)/platform/continuous-integration/page.tsx`) is exported in both locales. `REDIRECT_ROUTES` in `src/i18n/translations.mjs` lists these routes. They are not in a sitemap, do not use `RouteBody` and have no translation status.
- nginx answers every redirect of `nginx/conf.d/redirects.conf` under `/zh-cn/` as well, to the target under `/zh-cn/`. A rule whose target is `/` goes to `/zh-cn`. A rule whose target is a file of `public/` keeps its target, because those files are served from the root of the origin.
- The prefixed rules are generated from that file with `nginx/zh-cn/redirects.sed` when the image is built with a Chinese site in the web root, and are included before `redirects.conf`. `redirects.conf` stays the only file to edit. Every rule in it starts with `^/` and targets a root-relative path, and a target ends in a file extension exactly when it is a file of `public/`, which is how the generator tells the two apart. `npm run test:i18n` checks both and the generated rules. The build reads the same file for links of translations.
- `/zh-cn/` redirects permanently to `/zh-cn`, the one URL of the Chinese home page.

## Typography

All of it is in `app/typography-zh-cn.css`, and every rule in it is scoped with `:lang(zh-CN)`. `app/globals.css` is English and did not change.

- Only the Chinese build loads the stylesheet, after `globals.css`. The root layout requires `app/typography-zh-cn.ts`, which imports it, inside `if (process.env.NEXT_PUBLIC_SITE_LOCALE === "zh-cn")`. The bundler drops the branch from the English build. An import in every build would change the English pages.
- `:lang(zh-CN)` matches every element whose language is Chinese: a page of the Chinese site outside its `lang="en"` blocks. It sets the names of the theme again, so every utility that reads them (`text-h1`, `font-heading`, `font-mono`) gets the Chinese value on such an element.
- Fonts: `--font-cjk` is the system stack for Simplified Chinese (`"PingFang SC", "Hiragino Sans GB", "Microsoft YaHei", "Noto Sans CJK SC", "Source Han Sans SC"`). The body uses it, a heading puts Josefin Sans in front of it for its Latin text, and code falls back to it after the monospace fonts. No font is requested from another host: Josefin Sans stays self-hosted by `next/font`.
- Scale: the display sizes are smaller (hero 4.5rem, h1 3.5rem, h2 2.75rem, h3 2.125rem) and no line height is below 1.25. Body text has a line height of 1.75. `letter-spacing` is 0, and Chinese text has no uppercase transform and no italics. Emphasis shows as weight.
- `:lang(zh-CN) :lang(en)` gives English text inside Chinese text the English values back, name by name. A change to the English scale in `@theme` is repeated in that block, and a name that the theme derives from another name (`--font-sans`, `--default-font-family`, `--default-mono-font-family`) is stated in both blocks.
- `tests/i18n/typography.test.mjs` checks all of this. It fails when a name that `:lang(zh-CN)` changes is not restored to the English value, when a derived name is missing in a block, when a Chinese line height is below 1.25, when a stylesheet names another host, when `globals.css` has a `:lang()` rule, or when the layout imports the Chinese stylesheet in another way.

## Third parties and search on the Chinese site

In mainland China the hosts of other parties are blocked or unreliable. `LOCALES[locale].restrictedNetwork` says that the readers of a locale's site are there. It is `true` for `zh-cn`, and app code reads it as `RESTRICTED_NETWORK` from `@/src/i18n/locale`. Such a site asks no other host for anything while a page loads, so nothing blocks, hangs or shifts because a host does not answer.

| On the English site                                                                                                  | On the Chinese site                                                                                                                              |
| -------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------ |
| Cookiebot and Google Tag Manager, with their hints in the `<head>`                                                   | Not rendered (`AnalyticsScripts`, `app/layout.tsx`). Nothing sets a cookie that needs consent, and nothing is measured.                          |
| A YouTube video: the poster, and the player after consent                                                            | The poster as a link that opens the video on YouTube in a new tab (`YouTubeVideo`). No player. The structured data of a video has no `embedUrl`. |
| A poster without a self-hosted copy: the thumbnail from `ytimg.com`                                                  | A neutral fill of the same box (`IMAGE_PLACEHOLDER_SRC`), and the share card of the site as `thumbnailUrl` and `og:image` (`videoPosterUrl`).    |
| The GitHub star count, fetched in the browser                                                                        | Not fetched (`useGitHubStarCount`). The star button and the pill of the ecosystem page render as they do before a count arrives.                 |
| The Nitro release manifest, fetched in the browser                                                                   | Not fetched (`NitroDownload`). The button offers the web version, as it does where no operating system is detected.                              |
| An author image (`src/data/authors.ts`, blog frontmatter) or a contributor avatar of the ecosystem page, from GitHub | The self-hosted copy of the image pipeline, or the neutral fill at the same size when there is none, as for every contributor avatar.            |

- `reachableImageSrc(src)` in `src/image-optimization/manifest.ts` is the one place that decides the `src` of a remote image. A data module calls it where it states the URL.
- The image pipeline reads no manifest in development, so `npm run dev:zh-cn` shows the neutral fill for every remote image.
- Links to other hosts stay links. A reader who cannot reach the host gets the error of the browser after a click, and the page is not affected.

Search and checks:

- Each locale has an Algolia index of its own. The Chinese site reads `NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN`, next to the `NEXT_PUBLIC_ALGOLIA_APP_ID` and `NEXT_PUBLIC_ALGOLIA_API_KEY` both sites share. Without an index the Chinese site has no search: no button, no keyboard shortcut and no import of the modal. The English site without an index shows the disabled button, as before.
- An index holds the URLs of the site it was crawled from, which is the site of production also when a preview or a dev server searches it. `resolveSearchUrls()` in `config.mjs` returns that site per locale: `https://chillicream.com` for English, and `NEXT_PUBLIC_ALGOLIA_SITE_URL_ZH_CN` for Chinese, which is `https://chillicream.com/zh-cn` when unset. A Chinese site on an origin of its own sets it to that origin.
- `searchHitPath(url, locale, crawledUrls)` maps the URL of a hit to a path inside the site, or `null`. The hit has to be on the origin its index is crawled from (a `www.` in front of the host is the same site) and at or below the path of that site, which is removed. A hit of the English index is never at or below `/zh-cn`: the segment of another locale is reserved on the English origin whatever site the Chinese index is crawled from, so a record that the English index still holds from the time before the Chinese site moved to an origin of its own is dropped. The path is right on every site of the locale: under the prefix in production, where Next.js adds the base path, and at the root of a dev server. With the Chinese site on an origin of its own, neither site takes a hit of the other.
- `Search.tsx` uses it in `transformItems` (a hit with `null` is dropped), for the `href` of a hit and in `navigator.navigate`, so a click and the Enter key lead to the same path. A hit with `null` is never a link and is never navigated to.
- DocSearch keeps recent and pinned hits in the browser by index name and shows them without `transformItems`. The site the Chinese index is crawled from is configured and can move to an origin of its own, which would leave stored hits of the old site behind. A site of another locale than English therefore stores none (`disableUserPersonalization`). The English index is always crawled from the same site, and the English site keeps its recent searches.
- A blocked host never answers, and the search client would wait for each of its hosts in turn. On a site on a restricted network every query has a deadline of `RESTRICTED_SEARCH_DEADLINE` (5 seconds, `config.mjs`). A query that fails, or that is not answered by then, ends without hits, which replaces the hits of the query before it, and the screen for a query without hits says, with the string `unanswered` of `Search.strings.ts`, that search did not answer. The next query starts without that message. DocSearch 5.2 has an error screen, but the autocomplete it bundles sets the state back to idle after every failed query, so that screen is never shown and the site states the failure itself.
- The header renders a search button for each layout and hides one of them with CSS, and both instances listen for the shortcut (Ctrl or Cmd with K, or `/`). Only the instance whose button is shown opens its modal, so a shortcut opens one modal and sends each query once.
- `i18n:check-output` fails when a page of a site on a restricted network loads from another origin through its markup: a `src`, `srcset` or `poster`, the `data` of an `<object>`, or the `href` of a `<link>` that loads or connects (`stylesheet`, `preload`, `preconnect`, `icon` and the like). The URL is parsed and its origin compared, so no list of hosts has to be kept. A link to click, a URL in text or in a code example and the React payload are not requests and are not looked at. What a script requests is not visible in the markup and is covered by the check in a browser below.
- `npm run i18n:check-reachability -- <base URL> [--standalone]` (`scripts/i18n/check-reachability.mjs`) loads the Chinese site of a running container in Chromium and never answers a request to another host. The home page, a video, a docs page, the ecosystem page, an author page and a blog post each reach `load` within 5 seconds, log no error, do not shift after `load` and ask no other host. With `NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN` and the two shared variables set as for the build, it opens search with the shortcut and expects one modal. It then answers a query with a hit and expects the hit, answers the next query with an error and expects the Chinese text of `unanswered` from `Search.strings.zh-cn.ts` well before the deadline and no hit of the query before, holds the request of a third query open and expects that text once the deadline has passed and not earlier, and closes search with Escape. Without the variables it expects no search button and that the shortcuts open nothing. CI runs both: the first against the build with the Chinese site under `/zh-cn`, the second against the build of the standalone Chinese site, which names no index.

Open for the business:

- The Chinese site keeps no recent or pinned searches (see Search and checks). Whether it should, once the origin its index is crawled from is final, is to be decided.
- The Algolia crawler is configured outside this repository. The Chinese site needs an index of its own that is fed from the Chinese sitemap (`/sitemap-zh-cn.xml`, or `/sitemap.xml` of an origin of its own), and the crawler of the English index has to exclude `/zh-cn`. Until both are done, `NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN` stays unset. When the Chinese index is crawled from an origin of its own, `NEXT_PUBLIC_ALGOLIA_SITE_URL_ZH_CN` names that origin in every build that searches it. The code assumes that the English index holds URLs on `https://chillicream.com` (with or without `www.`), which the owner of the crawler has to confirm. Whether Algolia answers reliably in mainland China is not known and decides whether the Chinese site gets search at all.
- The Chinese site has no analytics and no consent banner. A service that works in mainland China, and what consent it needs, is to be chosen.
- Videos open on YouTube, which readers in mainland China cannot reach. A host for the videos that they can reach is to be chosen.
- The header, the footer and the ecosystem page link to GitHub, Slack, X, LinkedIn and YouTube, and the contact form posts to `forms.chillicream.com`. Which of these channels the Chinese site offers, and whether the hosts of ChilliCream itself (`nitro.chillicream.com`, `cdn.chillicream.com`, `forms.chillicream.com`, `slack.chillicream.com`, `store.chillicream.com`) answer there, is to be decided and measured.
- The contributor avatars of the ecosystem page and the Nitro download buttons are replaced by a neutral fill and the web version. Self-hosting the avatars and the release manifest would bring both back.
- Whether the legal pages are translated at all is open: `content-zh-cn/legal/cookie-policy.md` exists as proof of the loader for static pages. No native speaker has reviewed the Chinese texts, and the glossary is a draft until its owner signs it off.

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

`npm run build` runs, in this order: `validate:benchmarks`, `i18n:check`, `build:en` (the English site in `out/`, which it recreates), `generate:llms` and `validate:llms` (English catalogs and sidecars), the Chinese build (the Chinese site in the output directory of its origin, skipped when not published) and `generate:indexnow-manifest` (the manifest of the English origin).

- The English build always runs first, because it recreates `out/`. The Chinese build fails for a prefixed site when `out/index.html` is missing, and for a missing chrome string set.
- `npm run build:zh-cn` is `i18n:check` followed by the Chinese build, so a build that is started on its own checks the translations as well. `npm run build` has checked them already and starts the Chinese build without the check.
- The Chinese build on its own rebuilds the Chinese site and nothing else. The English pages advertise that site (language switcher, `hreflang`, `robots.txt`), so the build stops, before it removes or writes anything, unless the English site in `out/` was built for the same sites: `partialBuildProblem()` in `scripts/i18n/outputs.mjs` reads the canonical link and the language switcher of `out/index.html` and compares them with the configured URLs. Turning Chinese on or off, or moving it to another URL, takes `npm run build`.
- `next build` type-checks with `tsconfig.build.json`, which extends `tsconfig.json` and leaves out `.next-*`. The Chinese dev server keeps its generated route types in `.next-zh-cn/`, and Next.js filters only the dev types below `.next/` out of a build, so a route that was renamed or removed since that dev server ran would otherwise fail the type check of a local build.
- Both builds use `.next/` for build artifacts and cannot run at the same time. Each one prints how long it took (`[i18n] Built the "zh-cn" site into out/zh-cn/ in 16.7 s.`), and CI lists both durations in its job summary.
- With `NEXT_PUBLIC_SITE_URL_ZH_CN=https://chillicream.cn` the same command writes `out/` for the English origin and `out-zh-cn/` for the Chinese origin, each a complete site.

`npm run i18n:check-output` (`scripts/i18n/check-output.mjs`) reads the built output and fails when it differs from what this document states. It loads the `.env` files like the build and takes directories, sitemaps and URLs from `resolveSite()`, so it checks the prefixed and the standalone layout alike. The publish workflow runs it between the build and the image.

- Chinese not published: no output of either Chinese layout exists, and the English sitemap and every English page name no path under `/zh-cn`, no `hreflang`, no `og:locale` and no language switcher.
- Always: the English site has exactly the routes of `listRoutes()` (see Translation status) and the 404 document of its root.
- Chinese published: no output of the layout that is not configured exists, and the Chinese site has exactly the routes of the English site (`listSiteRoutes()` in `scripts/built-pages.mjs`).
- Per page: `<html lang>`, the notice and the one element with `data-untranslated-body` and `lang="en"` of a route that is not translated (another English element, such as a link of the language switcher, does not stand for it), the canonical URL, sitemap membership, the three `hreflang` links on both sites, `og:locale`, and the page node of the structured data with its `inLanguage` and the canonical URL as its `url` and in its `@id`, as the tables in SEO give them. A page without structured data of its own, such as a 404 document, has no page node to check. A route of `REDIRECT_ROUTES` is a redirect page and is exempt. A 404 document is checked for its language, its links and its hosts only.
- A page of a site under a prefix, 404 documents included, has no `href` that starts with `/` and is outside the prefix, unless it addresses a file of `public/` (`isSharedPublicPath`) or `/_next/`. This is what finds a raw `<a>` to a page.
- Per site: the sitemaps that the `robots.txt` of its origin lists, the Chinese feed and the pages that link to it, no `llms*.txt` and no `.md` file in the Chinese output outside the directories of `public/`, no Chinese page in `out/indexnow-manifest.json`, the `start_url` and the `scope` of the web manifest, the strings of a client component in the client JavaScript of each site in its own language only, every share card of the English site as the same file in the Chinese site, and nothing that a page of a site on a restricted network loads from another origin. In a preview deployment (`NEXT_PUBLIC_NOINDEX=true`) no page carries `hreflang` and no `robots.txt` names a sitemap, and everything else is checked as in a public build.

Comparing the English output. `node scripts/i18n/compare-english-output.mjs <baseline out> [<out>] [--additions]` compares the English pages of a build with a build of `main`. It is a tool for a change to the foundation and is not part of CI. Without `--additions` (Chinese not published) a page must be the same page once build ids and hashed asset names are masked. With `--additions` the markup that advertises Chinese (`hreflang` links, `og:locale`, the language switcher) is removed first. It tolerates what the conversion to string sets changes on purpose: adjacent pieces of text count as one text, because `Rich` does not split a sentence where JSX wrote `{" "}`, and an element with a root-relative `href` counts as a link whatever renders it and in any order of its attributes.

### Development and tests

`npm run dev` serves the English site at `http://localhost:3002` and `npm run dev:zh-cn` the Chinese site at `http://localhost:3003`. Both start through `scripts/i18n/locale.mjs` and resolve the same two origins (`devEnvironment()` in `scripts/i18n/outputs.mjs`), whatever site URLs the `.env` files configure: each server serves its locale at the root of its port, so `public/` files resolve, and the language switcher of one leads to the other. `DEV_PORT_EN` and `DEV_PORT_ZH_CN` move the servers. Both servers read both variables (`devPorts()`), so set them for both: in `.env.development.local`, or in the shell of each command, for example `DEV_PORT_EN=3110 DEV_PORT_ZH_CN=3111 npm run dev` and the same two variables in front of `npm run dev:zh-cn`.

- The Chinese dev server turns the switch on for its own process. The English dev server advertises Chinese (language switcher, `hreflang`) only with `NEXT_PUBLIC_PUBLISH_ZH_CN=true`, from the shell or a `.env` file.
- The Chinese dev server keeps its state in `.next-zh-cn/`, so both servers can run at once. A translation that is added, edited or removed shows on the next request.

`npm run test:i18n` runs the node tests in `tests/i18n/`. The job `website-tests` in `.github/workflows/ci.yml` runs them and `i18n:check`, and builds three times in one workspace:

1. With the Chinese site under `/zh-cn`: `npm run build`, `i18n:check-output`, the image, and `validate:structured-data`, `check-nginx`, `check-hydration` and `i18n:check-reachability` against its container. The build and the reachability check of this phase name an Algolia index that does not exist, so the Chinese site has search and the check can open it.
2. With the Chinese site on an origin of its own (`NEXT_PUBLIC_SITE_URL_ZH_CN=https://chillicream.cn`) and without an index: `npm run build`, which has to remove `out/zh-cn/`, `i18n:check-output`, the image of `out-zh-cn/` with `MARKDOWN_SIDECARS=off`, and `check-nginx`, `check-hydration` and `i18n:check-reachability`, each with `--standalone`, against its container. The reachability check expects a site without search here.
3. With the switch off: `npm run build` and `i18n:check-output`, which proves that the `out-zh-cn/` of the second build is removed. The image of this output is checked with `validate:structured-data` and `check-nginx`, and the visual tests run as before.

`validate:structured-data` covers the English routes, and `i18n:check-output`, `check-nginx`, `check-hydration` and `i18n:check-reachability` cover the Chinese ones. The origin and the indexing policy (`NEXT_PUBLIC_SITE_URL`, `NEXT_PUBLIC_NOINDEX`) are set for the whole job, and the switch and the URL of the Chinese site for every step of a phase, so a build and every check after it resolve the same site. The job summary lists the duration of each locale's build and the size of both images. The publish workflow sets `NEXT_PUBLIC_SITE_URL`, `NEXT_PUBLIC_SITE_URL_ZH_CN`, `NEXT_PUBLIC_NOINDEX`, and from the repository variables of the same names `NEXT_PUBLIC_PUBLISH_ZH_CN` and `NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN`, for the whole job. It runs on a push to `main` that changes the website and when it is started by hand on `main` (`workflow_dispatch`), which is how a changed repository variable is deployed (see How a build selects its locale).

## nginx and Docker

The image serves one output directory, which is one origin. The Dockerfile takes two build arguments: `OUTPUT_DIRECTORY` (default `out`) is the output directory that becomes the web root, and `MARKDOWN_SIDECARS` (default `on`) is `off` for a site without sidecars, where nginx probes none and sends no canonical or discovery `Link` header and no `Vary: Accept`.

```bash
docker build -f Dockerfile -t website .
docker build -f Dockerfile -t website-zh-cn --build-arg OUTPUT_DIRECTORY=out-zh-cn --build-arg MARKDOWN_SIDECARS=off .
```

The first image is the English origin, with the Chinese site under `/zh-cn` when `out/` has it. The second is the Chinese site on an origin of its own.

- `nginx/conf.d/default.conf` holds the server and the locations of the site at the root, and `nginx/conf.d/redirects.conf` the redirects. It is the only file to edit for a redirect.
- `nginx/markdown-sidecars/on.conf` sets the variables of Markdown negotiation (the probed suffix, the canonical and discovery `Link` values, `Vary`) and `off.conf` leaves them empty. The image build copies one of the two.
- `nginx/zh-cn/locations.conf` holds the locations of the Chinese site under `/zh-cn`, and `nginx/zh-cn/redirects.sed` derives its redirects from `redirects.conf`. The image build runs the script when the web root has `zh-cn/` and removes the locations when it has not.
- `default.conf` includes the two files of the Chinese site with a mask, so an image without `zh-cn/` has neither and answers every path as before this work. The image build ends with `nginx -t`, so a rule that does not parse fails the build of the image.
- A header that depends on sidecars is written with a variable (`add_header Link $md_canonical_link always;`). nginx omits a header whose value is empty.

For the prefixed site, `nginx/zh-cn/locations.conf` repeats, under `/zh-cn/`, what `default.conf` does at the root:

- the same caching and content types: immutable for `/zh-cn/_next/static/` and other assets, revalidation for pages, the manifest type for `/zh-cn/manifest.webmanifest`, `noindex` for the `.txt` payloads and `__next.*` segment files of client navigation,
- the redirects (see Routes that redirect),
- the prerendered 404 documents: `/zh-cn/docs/<product>/404.html`, then `/zh-cn/docs/404.html`, then `/zh-cn/404.html` for docs, `/zh-cn/blog/404.html` and `/zh-cn/comparison/404.html` for those sections, and `/zh-cn/404.html` for every other path under `/zh-cn/`, including a missing asset or payload,
- the root page `/zh-cn`, served from `/zh-cn/index.html` without a redirect, and its payload `/zh-cn.txt`, served from `/zh-cn/index.txt` with the headers of every other payload. Next.js asks for the payload of the root page next to the prefix when a reader follows a link to the Chinese home page.

Chinese paths are never negotiated to Markdown and get no canonical `Link` header, because the Chinese site has no sidecars. A change to a location of `default.conf` that applies to pages, payloads or assets is repeated in `locations.conf`.

`node scripts/i18n/check-nginx.mjs <base URL> [--standalone]` checks a running container. It resolves the sites from the environment like the build and reads the output on disk for what to request and what to expect. Without `--standalone` the container serves `out/`, with it `out-zh-cn/` of a Chinese site on an origin of its own. It makes direct requests and never follows a redirect: pages, the manifest, a payload and a segment file, an asset and an image, each 404 document (the body must be the file of the output), redirects of every section of `redirects.conf` with their `Location`, and `Accept: text/markdown` on a docs page. A response has no `Link` header unless the check names one, so a Chinese site sends none.

- Chinese coverage: every URL of the Chinese sitemap answers 200 with itself as canonical URL, and every `hreflang` link of that page answers 200 without a redirect. A sample of pages that are not translated names an English URL as canonical, and that page answers 200. A page of the English site that the container does not serve must exist in `out/`.
- Client navigation in Chromium from the root page of each site: a click on a header link and back, then a fresh load of that other page and a click on its link to the root page, which is what fetches the payload of the root page. Every `.txt` and `__next.` response has status 200, the document is not replaced, and the address is the root page again.
