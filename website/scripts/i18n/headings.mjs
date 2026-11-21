// Headings and links of a Markdown body as the site's pipeline sees them,
// for the scripts that write and check translations.
import { serialize } from "next-mdx-remote/serialize";
import remarkGfm from "remark-gfm";
import demoteHeadings from "../../src/remark/demoteHeadings.mjs";
import extractToc from "../../src/remark/extractToc.mjs";
import inlineCodeLanguage from "../../src/remark/inlineCodeLanguage.mjs";
import rewriteMdLinks from "../../src/remark/rewriteMdLinks.mjs";

const COMMENT = /<!--[\s\S]*?-->/g;

/**
 * MDX rejects HTML comments, and the site removes them before it compiles.
 * Here they are blanked instead, so the offsets stay those of the body.
 *
 * @param {string} body
 */
function withoutComments(body) {
  return body.replace(COMMENT, (comment) => comment.replace(/[^\n]/g, " "));
}

/**
 * Compiles a body with the given plugins. A failure is thrown with the
 * reason alone, without the frame next-mdx-remote puts around it.
 *
 * @param {string} body
 * @param {unknown[]} remarkPlugins
 */
async function compile(body, remarkPlugins) {
  try {
    await serialize(withoutComments(body), {
      blockJS: false,
      mdxOptions: { remarkPlugins },
    });
  } catch (error) {
    const reason = String(error?.message ?? error)
      .replace(/^\[next-mdx-remote\] error compiling MDX:\n/, "")
      .replace(/\n+More information: \S+\s*$/, "");
    throw new Error(reason, { cause: error });
  }
}

/**
 * The headings of a Markdown body without frontmatter, in document order,
 * with the ids the site gives them.
 *
 * @param {string} body
 * @param {{ translation?: boolean }} [options] `translation` requires an id
 *   marker on every heading, as the build does for a translation.
 * @returns {Promise<{ id: string, aliases: string[], text: string, end: number, explicit: boolean }[]>}
 *   `end` is the offset in `body` where the content of the heading ends,
 *   `explicit` whether the heading carries its id in a marker.
 */
export async function listHeadings(body, { translation = false } = {}) {
  let headings = [];
  const mark = () => (_tree, file) => {
    file.data.translation = translation;
  };
  const capture = () => (_tree, file) => {
    headings = file.data.headings;
  };
  await compile(body, [
    mark,
    remarkGfm,
    inlineCodeLanguage,
    demoteHeadings,
    extractToc,
    capture,
  ]);
  return headings;
}

/**
 * The body with the id of every heading written at its end as
 * `{/* #id *\/}`, which is how a translation keeps the English anchors. A
 * heading that carries a marker already keeps it.
 *
 * @param {string} body
 */
export async function withHeadingIds(body) {
  const headings = await listHeadings(body);
  return headings
    .filter((heading) => !heading.explicit)
    .toSorted((left, right) => right.end - left.end)
    .reduce(
      (text, { id, end }) =>
        `${text.slice(0, end)} {/* #${id} */}${text.slice(end)}`,
      body,
    );
}

/**
 * Every anchor of a Markdown body: the ids of its headings and their aliases.
 *
 * @param {string} body
 * @param {{ translation?: boolean }} [options]
 * @returns {Promise<string[]>}
 */
export async function listAnchors(body, options) {
  return (await listHeadings(body, options)).flatMap(({ id, aliases }) => [
    id,
    ...aliases,
  ]);
}

/**
 * The targets of the links, images and reference definitions of a Markdown
 * body, resolved by the plugin the build uses. Rejects with the message of
 * the first target the build would reject.
 *
 * @param {string} body
 * @param {object} options
 * @param {string} options.sourcePath Absolute path of the English file the
 *   body belongs to. A translation resolves against the path of its source.
 * @param {string} options.projectRoot
 * @param {boolean} [options.translation]
 * @returns {Promise<string[]>}
 */
export async function resolveLinks(
  body,
  { sourcePath, projectRoot, translation = false },
) {
  const targets = [];
  const place = () => (_tree, file) => {
    file.path = sourcePath;
    file.cwd = projectRoot;
    file.data.translation = translation;
  };
  const capture = () => (tree) => {
    const visit = (node) => {
      if (["link", "image", "definition"].includes(node.type)) {
        targets.push(node.url);
      }
      node.children?.forEach(visit);
    };
    visit(tree);
  };
  await compile(body, [place, remarkGfm, rewriteMdLinks, capture]);
  return targets;
}
