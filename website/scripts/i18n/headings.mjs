// Headings of a Markdown body as the site's pipeline sees them, for the
// scripts that write and check translations.
import { serialize } from "next-mdx-remote/serialize";
import remarkGfm from "remark-gfm";
import demoteHeadings from "../../src/remark/demoteHeadings.mjs";
import extractToc from "../../src/remark/extractToc.mjs";
import inlineCodeLanguage from "../../src/remark/inlineCodeLanguage.mjs";

const COMMENT = /<!--[\s\S]*?-->/g;

/**
 * The headings of a Markdown body without frontmatter, in document order,
 * with the ids the site gives them.
 *
 * @param {string} body
 * @param {{ translation?: boolean }} [options] `translation` requires an id
 *   marker on every heading, as the build does for a translation.
 * @returns {Promise<{ id: string, text: string, end: number }[]>} `end` is
 *   the offset in `body` where the content of the heading ends.
 */
export async function listHeadings(body, { translation = false } = {}) {
  let headings = [];
  const mark = () => (_tree, file) => {
    file.data.translation = translation;
  };
  const capture = () => (_tree, file) => {
    headings = file.data.headings;
  };
  // MDX rejects HTML comments, and the site removes them before it compiles.
  // Here they are blanked instead, so the offsets stay those of `body`.
  const source = body.replace(COMMENT, (comment) =>
    comment.replace(/[^\n]/g, " "),
  );
  await serialize(source, {
    blockJS: false,
    mdxOptions: {
      remarkPlugins: [
        mark,
        remarkGfm,
        inlineCodeLanguage,
        demoteHeadings,
        extractToc,
        capture,
      ],
    },
  });
  return headings;
}

/**
 * The body with the id of every heading written at its end as
 * `{/* #id *\/}`, which is how a translation keeps the English anchors.
 *
 * @param {string} body
 */
export async function withHeadingIds(body) {
  const headings = await listHeadings(body);
  return headings
    .toSorted((left, right) => right.end - left.end)
    .reduce(
      (text, { id, end }) =>
        `${text.slice(0, end)} {/* #${id} */}${text.slice(end)}`,
      body,
    );
}
