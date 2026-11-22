import "server-only";
import fs from "node:fs/promises";
import path from "node:path";
import { compileMDX } from "next-mdx-remote/rsc";
import type { VFile } from "vfile";
import { rehypePlugins, remarkPlugins } from "@/src/mdx-plugins";
import { useMDXComponents as getMDXComponents } from "@/mdx-components";
import type { HeadingItem } from "@/src/components/TableOfContents";
import type { PageTags } from "@/src/components/HeadingTags";
import { readFrontmatter } from "@/src/helpers/readFrontmatter";
import { translatedFile } from "@/src/i18n/translated";
import { HTML_COMMENT } from "@/src/remark/htmlComments.mjs";

type Frontmatter = {
  title?: string;
  description?: string;
  [key: string]: unknown;
};

export type CompiledDoc<T extends Frontmatter = Frontmatter> = {
  content: React.ReactElement;
  /** Text of the file that was compiled: the translation when there is one. */
  source: string;
  frontmatter: T;
  toc: HeadingItem[];
  tags: PageTags;
};

export async function compileDoc<T extends Frontmatter = Frontmatter>(
  absPath: string,
): Promise<CompiledDoc<T>> {
  // MDX 3 rejects HTML comments (`<!-- ... -->`). They survive on disk for
  // tooling that reads them (e.g. cspell `<!-- spell-checker:ignore ... -->`)
  // but get stripped before MDX compilation.
  const translation = translatedFile(absPath);
  const source = await fs.readFile(translation ?? absPath, "utf-8");
  const captured: { toc: HeadingItem[]; tags: PageTags } = {
    toc: [],
    tags: {},
  };

  const capturePageData = () => (_tree: unknown, file: VFile) => {
    const data = file.data as { toc?: HeadingItem[]; headingTags?: PageTags };
    captured.toc = data.toc ?? [];
    captured.tags = data.headingTags ?? {};
  };

  // compileMDX builds the VFile from a raw string, so it has no path. Inject
  // the real source path up front so link-rewriting plugins can resolve
  // relative references (./foo.md, ../../../public/img.png) against it. A
  // translation gets the path of its English source, so its links and images
  // resolve to the same targets.
  const setSourcePath = () => (_tree: unknown, file: VFile) => {
    file.path = absPath;
    file.data.translation = translation !== null;
  };

  const { content, frontmatter } = await compileMDX<T>({
    source: source.replace(HTML_COMMENT, ""),
    options: {
      parseFrontmatter: true,
      blockJS: false,
      mdxOptions: {
        remarkPlugins: [setSourcePath, ...remarkPlugins, capturePageData],
        rehypePlugins: [...rehypePlugins],
      },
    },
    components: getMDXComponents(),
  }).catch((error: unknown) => {
    if (translation === null) {
      throw error;
    }
    // The plugins report the English path they resolve against. Name the
    // file that has to change.
    throw new Error(
      `${path.relative(process.cwd(), translation)}: ${error instanceof Error ? error.message : String(error)}`,
      { cause: error },
    );
  });

  return {
    content,
    source,
    frontmatter: translation ? (readFrontmatter(absPath) as T) : frontmatter,
    toc: captured.toc,
    tags: captured.tags,
  };
}
