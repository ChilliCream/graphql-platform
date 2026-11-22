<!-- BEGIN:nextjs-agent-rules -->

## This is NOT the Next.js you know

This version has breaking changes — APIs, conventions, and file structure may all differ from your training data. Read the relevant guide in `node_modules/next/dist/docs/` (resolved from this file's directory; in monorepos the `next` package may not be visible from the repo root) before writing any code. Heed deprecation notices.

This block is written and re-added by `next dev` — verify at `node_modules/next/dist/server/lib/generate-agent-files.js`. Removing it from a diff only re-creates the uncommitted change; committing it with your work keeps the tree clean.

<!-- END:nextjs-agent-rules -->

# Authoring markdown content

When creating or editing content under `content/docs/` or `content/blog/`, follow
the conventions in [README.md → Authoring Markdown Content](./README.md#authoring-markdown-content).
It covers frontmatter, `structure.yaml` sidebars, links, images, YouTube videos,
admonitions, Mermaid diagrams, and MDX gotchas.

When creating or editing a video under `content/videos/`, also follow
[README.md → Videos](./README.md#videos) for the file name and frontmatter.

When translating, or when changing an English string set (`*.strings.ts`) or a
Markdown file that has a translation under `content-zh-cn/`, follow
[README.md → Translations](./README.md#translations). It covers the `i18n:*`
commands, heading ids, and what an English change has to keep in line.

# Components

This site is built to be extended agent-first: adding a page or component should
be mechanical and consistent. Keep the quality bar high; do not cut corners
because an agent is doing the work.

## Where code lives

- **Pages**: `app/` route segments. Content/marketing routes live under
  `app/(content)/`. Keep page files thin: compose section components, do not
  inline large markup.
- **Reusable components**: `src/components/`, one component per file
  (PascalCase filename).
- **Design-system primitives** (Button, Input, Image, Typography, ...):
  `src/design-system/`.
- **Icons and inline SVG art**: `src/icons/`, one per file.
- A component that is only a child of one parent and is not reused elsewhere may
  live in the parent's file. As soon as it is reused or is independently
  meaningful, move it to its own file under `src/components/`.

## Copy

User-visible copy goes into the string set next to the module
(`Name.strings.ts` next to `Name.tsx`, `page.strings.ts` next to `page.tsx`),
never into the TSX: JSX text, `aria-label`, `title`, `alt`, `placeholder`,
metadata, breadcrumb names and names in structured data. Render it on an
element that carries its language (`{...textLanguage(strings.key)}`, or a
shared component that marks its string props). `npm run lint` fails with
`i18n/no-hardcoded-copy` for copy in a file that has a string set. Follow
[README.md → Extracting copy from a TSX file](./README.md#extracting-copy-from-a-tsx-file).

## Props

- Declare props as an `interface` named `<Component>Props`.
- Every property is `readonly`.
- Do **not** export the props interface; it is the component's own
  implementation detail.

```tsx
interface ButtonProps {
  readonly label: string;
  readonly onClick?: () => void;
}

export function Button({ label, onClick }: ButtonProps) {
  // ...
}
```

## SVG and icons

- Add SVGs as inline React components in `src/icons/` that return `<svg>…</svg>`
  directly, so the markup is inlined into the HTML.
- Do **not** add raw `.svg` files to `public/` to load via `<img>` / `Image`:
  the image pipeline does not process SVG, and inlining lets icons inherit
  `currentColor` and be sized/positioned with CSS.
- Accept `className` (and `style` when the caller positions the icon). Default
  decorative icons to `aria-hidden="true"`.
- If the SVG uses element ids (e.g. gradient ids), prefix them per icon so
  several inlined icons on the same page do not collide.

## Typography

Use the type scale from `app/globals.css` (`@theme`): the `text-hero` /
`text-h1`…`text-h6` / `text-lead` / `text-body` / `text-caption` utilities (each
ships its line-height), the `font-heading` / `font-body` families (Tailwind
`font-sans` maps to the body voice), and the `.hero` / `.lead` / `.caption`
helper classes. Avoid ad-hoc `text-4xl`-style sizes for display headings.

## Before you finish

- Verify visually against the running dev server (`npm run dev`).
- `npx eslint <changed files>` must pass.
- Format the files you changed and run the check: `npx prettier --write <files>`
  and then `npm run format:check`, which writes nothing and must pass (Prettier
  formatting, including Tailwind class sorting, is enforced in CI).
  `npm run format` formats every file of the checkout. Use it only in a
  checkout that no other task works in. In a shared checkout, such as a wave of
  translations, it would rewrite the files of the other tasks, so format your
  own files only. When the check names a file that is not yours, leave it to
  its task.
