# website

The ChilliCream website and documentation, built on Next.js (MDX-based docs).

> [!NOTE]
> This is **not** the Next.js you may know from training data. APIs, conventions,
> and file structure may differ. Read the relevant guide in
> `node_modules/next/dist/docs/` before writing app/build code.

## Development

Use npm:

```bash
npm ci
npm run dev
```

## Visual tests

Install the website dependencies with `npm ci` and start Docker Desktop (or a
Linux Docker Engine). Visual tests require a running Linux-container daemon;
there is no host-browser fallback. Run these commands from `website`:

```bash
npm run test:visual
npm run test:visual -- --grep 'Button|Card' --workers=2
npm run test:visual:update -- --grep 'Button'
node --test scripts/visual-tests-docker.test.mjs
```

Both visual scripts build static Storybook on the host, then run the static
server, Chromium and screenshots in the same Docker renderer used by GitHub
Actions. Arguments after `--` are forwarded unchanged to Playwright. Direct
`npx playwright test` execution is rejected by the configuration guard.

The renderer is always `linux/amd64`, including on Apple Silicon. The official
Playwright 1.65.0 Noble image is pinned by digest in
`scripts/visual-tests.Dockerfile`; its only customization is npm 11.21.1 to
satisfy the repository's npm contract. A Playwright dependency upgrade must also
update and verify the image digest, runner version and configuration guard.
The runner logs the image, platform, Node, npm, Playwright and Chromium versions.

Each invocation stages a finite, read-only set of inputs into an owned Linux
worktree volume before installing dependencies. The host checkout, including its
`node_modules`, is never mounted during installation or capture. Staged inputs
are the website package/configuration, visual tests, built Storybook, and the
local Mocha visualizer package files needed by its `file:` dependency. The
worktree volume is removed on completion or interruption; the
workspace/runtime/lockfile-specific npm cache volume persists between invocations.

The test container has writable host mounts only for baselines in
`tests/visual/__screenshots__`, test artifacts in `test-results`, and CI HTML
reports in `playwright-report`. Those directories are created as the caller, so
written files retain the caller's UID/GID; Docker Desktop handles ownership on
Windows. Playwright `--output` paths must be relative paths within `test-results`
or `playwright-report`, which preserves artifacts without exposing another
checkout path for writes.

Ordinary comparisons do not update baselines, including missing images, unless
an explicit snapshot-update argument is supplied. Review screenshot diffs before
accepting updates: the shared renderer prevents OS, font and browser drift, but
does not add missing baselines or fix unintended UI changes.

Stories tagged `visual-reduced-motion` capture their authored static state with
`prefers-reduced-motion: reduce` applied before navigation; untagged stories keep
the default media preference. InsightsWindow and ProtectWindow opt in to capture
complete telemetry and static publish verdicts.

## Authoring Markdown Content

Docs live in `content/docs/<product>/...` as Markdown (`.md`) files and are
compiled with a custom MDX pipeline (`src/mdx-plugins.ts`). The rules below are
specific to this repo. Following them keeps the build green (several of these are
enforced at build time and will fail the build if violated).

### File layout

```text
content/docs/<product>/<section>/<page>.md
content/docs/<product>/<section>/structure.yaml   # sidebar for that directory
content/docs/<product>/index.md                   # the product/section landing page
```

A directory's `index.md` is its landing page. Images do **not** live next to docs
(see [Images](#images)).

### Frontmatter

Every doc starts with YAML frontmatter:

```markdown
---
title: "Page Title"
description: "One-sentence summary used for SEO and Open Graph."
---
```

- `title` is rendered by the page layout as the page's single `<h1>`.
- **Do not repeat the title as the first heading in the body.** The layout already
  shows it, so a `# Page Title` at the top produces a duplicate heading.
- Headings are **automatically demoted one level** at build time
  (`src/remark/demoteHeadings.mjs`): write `#` in source and it renders as `<h2>`,
  `##` renders as `<h3>`, and so on. So author your top-level sections with `#`.

### Sidebar (`structure.yaml`)

The sidebar is built by walking the directory tree
(`src/helpers/buildContentTree.ts`). **Every directory that appears in the
navigation must contain a `structure.yaml`.**

```yaml
title: Section Title
items:
  - path: index # resolves to ./index.md, used as the section landing page
    title: Overview
  - path: getting-started # resolves to ./getting-started.md
    title: Getting Started
  - path: guides # a subdirectory -> must have its own structure.yaml
    title: Guides
```

- `items` is a **flat** list for the current directory only. Nesting is expressed
  through subdirectories, each with its own `structure.yaml`.
- A `path` resolves to `<path>.md` if that file exists, otherwise to the
  subdirectory `<path>/` (which must contain `index.md` to be linkable and a
  `structure.yaml`).
- A referenced item that doesn't exist on disk fails the build.

### Links

Link to other docs and blog pages directly by their target Markdown file using a
**relative filesystem path**. The `rewriteMdLinks` remark plugin rewrites these to
the correct route at build time, and **fails the build on broken links**.

```markdown
[Sibling page](./other-page.md)
[Sibling blog post](./2026-05-11-hot-chocolate-16.md)
[Page in another section](../guides/first-party-api.md)
[Cross-product page](../../hotchocolate/index.md)
[Deep link with anchor](./other-page.md#a-section)
[Same-page anchor](#a-section) <!-- just the hash, no file -->
```

- Always point at the `.md` file (e.g. `./cli.md`, not `/docs/.../cli`; and
  `./2026-05-11-hot-chocolate-16.md`, not `/blog/2026/05/11/hot-chocolate-16`).
- For a directory/section landing page, link to its `index.md`
  (e.g. `./guides/index.md`).
- Same-page anchors are just `#anchor` (no file path).
- Links to **product/marketing pages** (which have no Markdown source) use a
  **relative root-relative path**, e.g. `/products/nitro`, not an absolute
  `https://chillicream.com/products/nitro` URL.

### Images

Store images under a product namespace in `public/`, **not** next to the docs:

```text
public/images/<product>-docs/<name>.webp
```

Reference them with a relative path that resolves **into `public/`**; the
`rewriteMdLinks` plugin rewrites it to a rooted URL (`/images/...`) at build time:

```markdown
![Alt text](../../../public/images/fusion-docs/overview.webp)
```

(Use as many `../` as needed to reach the repo root from the doc's directory.) The
build fails if the referenced file does not exist.

### YouTube videos

Put a YouTube link **alone in its own paragraph**. The `youtubeEmbed` remark
plugin converts it into an embedded player; the link text becomes the play-button
label. A raw Markdown viewer (e.g. GitHub) still shows a clickable link.

```markdown
[Watch the video on YouTube](https://www.youtube.com/watch?v=VIDEO_ID)
```

A YouTube link inside surrounding prose is left as a normal inline link.

### Version badges

Put a `key: value` version line **alone in the paragraph directly below a
heading** to render version badges next to that heading. The `headingTags`
remark plugin picks it up; raw Markdown viewers still show a readable line.

```markdown
# `nitro fusion publish`

Since: 16.6.0, Nitro: 10.3.0
```

Supported keys (any subset, in any order, always rendered in the same order):

| Key     | Badge           | Meaning                                                                     |
| ------- | --------------- | --------------------------------------------------------------------------- |
| `Since` | `16.6.0+`       | Minimum package or tool version required for the documented feature.        |
| `Nitro` | `Nitro 10.3.0+` | Minimum self-hosted Nitro backend version (hovering the badge explains it). |

A paragraph is only converted when every pair uses a supported key, so ordinary
prose such as `Note: this is fine, really` is left alone.

The same line as the **first block of a document** (directly below the
frontmatter) puts the badges on the page title instead:

```markdown
---
title: "fusion Command"
---

Since: 16.6.0
```

### Admonitions

Use GitHub-style alert blockquotes. Supported kinds: `NOTE`, `TIP`, `WARNING`,
`CAUTION`, `EXPERIMENTAL`.

```markdown
> [!WARNING]
> This action cannot be undone.
```

### Code blocks

Use `shell` for command-line snippets. It is highlighted like Bash but renders
without a language label.

Use `sdl` for GraphQL type-system definitions and `graphql` for operations.

### Inline code highlighting

Inline code is not highlighted by default. Start it with a `#!lang` prefix
followed by a space to highlight it like a fenced block in the same language.
The prefix is removed from the rendered code.

```markdown
Declare it with `#!sdl directive @oneOf on INPUT_OBJECT`.
```

### Diagrams (Mermaid)

Prefer Mermaid over a static image for diagrams (flowcharts, sequence diagrams).
Use a fenced ```mermaid block. Styling (colors, rounded nodes, dimmed lines) is
applied automatically via the theme in `src/mdx-plugins.ts`, so don't hard-code
colors.

````markdown
```mermaid
flowchart LR
    Client --> Gateway["Fusion Gateway"]
    Gateway --> Service["Products Service"]
```
````

> [!IMPORTANT]
> Keep node labels on a **single line**. Multi-line (`<br/>`) or auto-wrapped
> labels are mis-measured during headless rendering and get clipped at the box
> edge. If a label is long, keep it concise rather than wrapping it.

### MDX gotchas

- **Escape literal curly braces.** Raw `{...}` is parsed as a JavaScript
  expression and breaks the build (e.g. format specifiers, placeholders). Write
  `\{` and `\}`, or wrap the value in backticks.
- HTML comments (`<!-- ... -->`) are stripped before compilation; don't rely on
  them rendering.
- A range of MDX components is available (e.g. `Tabs`, `ExampleTabs`,
  `PackageInstallation`); see `mdx-components.tsx` for the full set.

### Generated Markdown copies

Every published documentation page has a generated `.md` alternate used by the
**Copy as Markdown** action. The export is derived from the rendered article, so
it preserves headings, prose, links, lists, admonitions, tables, and code while
excluding frontmatter, navigation, buttons, forms, SVG/canvas diagrams, and
elements marked with `data-llms-ignore`. Interactive MDX components contribute
their rendered textual content; purely visual components are omitted.

## Videos

The `/videos` section lists ChilliCream TV episodes. Each video is one Markdown
file in `content/videos/`, named `YYYY-MM-DD-slug.md`. The date prefix is the
publish date and the file name is the URL slug (`/videos/YYYY-MM-DD-slug`). The
slug is lowercase and hyphenated.

```markdown
---
title: "How to Use State in DataLoader for Context-Aware Fetching"
description: "One sentence shown on the video card and used for SEO."
youtubeId: "4Mw2A548OGM"
duration: "15:51"
uploadDate: "2025-05-01T02:55:26-07:00"
example: "https://github.com/<org>/<repo>/tree/main/<folder>"
author: "michael-staib"
tags:
  - dataloader
  - hotchocolate
---

In this episode, we explore how to make your DataLoaders stateful.

Hot Chocolate version used in this video: [15.1.4](https://www.nuget.org/packages/HotChocolate/15.1.4)
```

| Field         | Required | Meaning                                                                                                                  |
| ------------- | -------- | ------------------------------------------------------------------------------------------------------------------------ |
| `title`       | yes      | Page title and card heading.                                                                                             |
| `description` | yes      | One sentence for the card, meta description, and Open Graph.                                                             |
| `youtubeId`   | yes      | The 11-character YouTube video id. Quote it, so YAML always reads a string.                                              |
| `duration`    | yes      | Running time as YouTube shows it, e.g. `"12:18"` or `"1:02:03"`.                                                         |
| `uploadDate`  | yes      | The `uploadDate` from the YouTube watch page's HTML (`<meta itemprop="uploadDate">`). Its date must match the file name. |
| `example`     | no       | `https://` link to the example source code. Adds the **Example source** button.                                          |
| `author`      | no       | Slug of a presenter in `src/data/authors.ts`.                                                                            |
| `tags`        | no       | Lowercase, hyphenated topics. They become the filter chips on `/videos`.                                                 |

- The body is the video description, rendered below the player. It follows the
  same Markdown rules as docs and blog posts (links, images, admonitions, MDX
  gotchas).
- The poster image is the YouTube thumbnail. `npm run optimize-images`
  self-hosts it.
- An invalid file name or frontmatter fails the build with a message naming the
  file.

## Translations

The site is built once per locale. English is the source, and Simplified Chinese
(`zh-cn`) is the second locale. A translation is a file of its own that is used
as soon as it exists. Nothing registers it. The architecture and every rule a
check enforces are in [docs/website-i18n.md](../docs/website-i18n.md).

| English source                      | Translation                               |
| ----------------------------------- | ----------------------------------------- |
| `src/components/Footer.strings.ts`  | `src/components/Footer.strings.zh-cn.ts`  |
| `app/blog/page.strings.ts`          | `app/blog/page.strings.zh-cn.ts`          |
| `content/docs/nitro/workspaces.md`  | `content-zh-cn/docs/nitro/workspaces.md`  |
| `content/docs/nitro/structure.yaml` | `content-zh-cn/docs/nitro/structure.yaml` |
| `content/blog/2023-08-15-fusion.md` | `content-zh-cn/blog/2023-08-15-fusion.md` |

`content-zh-cn/` mirrors `content/` for `docs`, `blog`, `comparison`, `legal`,
`licensing` and `videos`, with the same relative paths and file names. A
document is translated when its file exists there, and a TSX page when the
translation of the `page.strings.ts` next to its `page.tsx` exists. A route
without a translation shows the English body with a notice in Chinese.

### For translators

Read [content-zh-cn/GLOSSARY.md](./content-zh-cn/GLOSSARY.md) first. It is the
glossary and style guide: voice, punctuation, what stays English, and the terms.
Do not edit it in a translation task. Name a term that is missing, or that has
two translations in use, in the report of your task. The owner of the glossary
applies those proposals between two waves of translations.

Translate one file at a time, from `website/`:

```bash
npm run i18n:start -- content/docs/nitro/environments.md
npm run i18n:check
npm run dev:zh-cn
```

1. `npm run i18n:start -- <English source>...` takes a string set, a Markdown
   file or a `structure.yaml`. It writes the English text to a snapshot outside
   the repository and prints its path. **Work from the snapshot**, not from the
   English file in the checkout, which can change while you translate.
2. For a new translation the command creates the file with the hash of the
   snapshot (`sourceHash`). Translate it in place. For a Markdown file it also
   writes an id onto every heading of the English file. Commit that change
   with the translation.
3. `npm run i18n:check` lists what is current, stale and missing, and fails on a
   translation that is malformed or orphaned. It names the file and the rule.
4. `npm run dev:zh-cn` serves the Chinese site at `http://localhost:3003`. It
   runs next to `npm run dev`, and a translation that is added or edited shows
   on the next request. With `NEXT_PUBLIC_PUBLISH_ZH_CN=true`, the language
   switcher of `npm run dev` leads to it. `DEV_PORT_EN` and `DEV_PORT_ZH_CN`
   move the two servers. Set both for both commands, in the shell or in
   `.env.development.local`, so each server links to the other:
   `DEV_PORT_EN=3110 DEV_PORT_ZH_CN=3111 npm run dev:zh-cn`.
5. Format the files of your task and nothing else, for example
   `npx prettier --write content-zh-cn/docs/nitro/environments.md`, and then run
   `npm run format:check`, which writes nothing. Do not run `npm run format` in
   a checkout that other tasks share: it rewrites every file, theirs included.
   When the check names a file that is not yours, leave it to its task. This is
   the rule of [AGENTS.md](./AGENTS.md#before-you-finish) for every change.

To resume a translation that was interrupted, run `i18n:start` for its source
again. It prints the path of the snapshot and says whether the file is still
untranslated (strings marked `// untranslated`, an English body or English
titles). A translation records the hash of its source from the start, so a
current hash does not mean the work is done.

To update a translation that `i18n:check` lists as stale, run `i18n:start` for
its source again. It does not touch the translation. It prints the diff of the
English source since the translation was made, the headings with their ids, and
the hash of the new snapshot. Bring the translation in line with the snapshot,
then record that hash:

```bash
npm run i18n:finish -- content/docs/nitro/workspaces.md 89b49d8afe7d5012
```

Never write or change a `sourceHash` by hand. `i18n:finish` accepts only the
hash of a snapshot that `i18n:start` wrote for that source in this checkout.

String sets (`Name.strings.zh-cn.ts`):

- Translate the values. Keep every key, the `// sourceHash:` line, the import
  and `satisfies typeof source`.
- Keep every placeholder and tag of the English string: `{name}`,
  `<link>...</link>`, `<br/>`. They may move within the sentence, and a
  placeholder stays inside the tag that holds it in English. A tag that wraps
  text in English wraps the translated text: the label of a link stays inside
  `<link>...</link>`.
- A string that is marked `// untranslated` is still English. Remove the marker
  when you translate the string.
- A sentence is one string. Do not split it or join it with another.

Markdown:

- The frontmatter of a translation has `title`, `metaTitle` and `description`
  where the English file has them, and `sourceHash`. Do not add another key:
  every other value is read from the English file.
- Keep link targets and image paths exactly as they are in the English file,
  with their fragment. They resolve as if the translation sat at the English
  path. Translate the link text and the alternative text. `i18n:check` fails
  for a fragment that is no heading id of the page the link leads to, which is
  the translation of that page when it has one. When the English link is the
  one that is wrong, repair it in both files. A fragment that is missing only
  because the translation of the target is stale is listed as a broken link
  and fails nothing: it works again once that translation is updated.
- A link to another document is a relative link to its Markdown file, in every
  collection (`../comparison/graphql-federation-vs-bff.md`), or the
  root-relative route. A link into the site that is written as an absolute URL
  (`https://chillicream.com/docs/nitro`) is checked like its path, and an
  image path into `public/` has to name a file that exists. Any other relative
  target (`./setup`, `diagram.png`) is rejected.
- Keep the marker at the end of every heading: `# 参数 {/* #arguments */}`. It
  is the id of the section, so anchors that work on the English page work on the
  Chinese page. Never derive an id from the translated text.
- When an update reports that the source lost an id, keep that id as an alias
  after the new one where the section still exists:
  `# 安装 {/* #installation #setup */}`. Both anchors then work.
- Keep code, commands and MDX components as they are, and follow the
  [authoring rules](#authoring-markdown-content) of English content.
- A translated `structure.yaml` supplies titles only. Keep every `path`, each
  one once, and give every item a `title`.

### For English authors

You never have to write Chinese to change English. A translation whose source
changed is stale and stays in use until a translator updates it.

- A change to the text of a string or a document needs nothing else.
- A string set is one `export default { ... }` whose values are strings or
  nested objects of strings. Do not use an array, a number or a computed value:
  a list has one key per item. `i18n:check` fails for such a set, also while it
  has no translation.
- A link with a fragment (`./workspaces.md#apis`, `#setup`) names a heading id
  of the English page it leads to. `i18n:check` fails otherwise, so a
  translator does not find the broken link again.
- The share card of a page with a `page.strings.ts` reads its English title
  from that file: `import strings from "./page.strings.ts"`, with the
  extension, and `createSectionShareCardImage(strings.title)`.
- After adding, removing or renaming a key of a string set, or changing the
  placeholders or tags of a string, run
  `npm run i18n:sync -- src/components/Footer.strings.ts`. It brings the Chinese
  set in line and marks what is new as `// untranslated`.
- After adding a heading to a Markdown file that has a translation, run
  `npm run i18n:pin -- content/docs/nitro/workspaces.md`. It writes the id of
  the heading into the file, and `i18n:check` fails until it has run. A commit
  that only writes ids does not change the date or the author the page shows.
  The new heading never gets an id the translation still answers for a section
  that is gone, so do not remove a marker to have it written again: restore it
  from the history. A heading without a letter or a digit (`## ++`), or without
  text (an image alone), needs an id written by hand.
- When you change the text of a heading that carries an id
  (`# Arguments {/* #arguments */}`), keep the id. To change an id, write the
  new one first and keep the old one as an alias.
- Move a translation with its source: `git mv` the file in `content/` and in
  `content-zh-cn/`, or the string set and its `.zh-cn.ts` file. A translation
  without its source fails `i18n:check`.
- When a document moves, add a redirect from its old route to
  `nginx/conf.d/redirects.conf`. Links in translations that are still stale
  follow it.
- When you remove a file under `content/`, or move or remove one under
  `public/`, repair the links and image paths to it in `content-zh-cn/` in the
  same commit. Paths are the same in both trees, and the build names the file.
- A new file or directory at the top of `public/` is added to
  `SHARED_PUBLIC_FILES` or `SHARED_PUBLIC_DIRECTORIES` in
  `src/i18n/config.mjs`. The Chinese build and `npm run test:i18n` fail until
  it is.
- A change that adds a string set of the chrome adds it to `CHROME_STRING_SETS`
  in `src/i18n/translations.mjs` and creates its Chinese file with
  `npm run i18n:start -- <file>`. The file starts with the English texts marked
  `// untranslated`, and the Chinese build fails without it.
