import type { ReactNode } from "react";
import { Fragment, jsx, jsxs } from "react/jsx-runtime";
import { parseRichText, type RichNode } from "./richText";

interface RichProps {
  /** A UI string with `{name}` placeholders and `<name>…</name>` tags. */
  readonly text: string;
  /** The node rendered in place of each placeholder. */
  readonly values?: Readonly<Record<string, ReactNode>>;
  /** The element each tag renders around its content. `<br/>` is built in. */
  readonly tags?: Readonly<Record<string, (children: ReactNode) => ReactNode>>;
}

/**
 * Renders a UI string that carries placeholders, links, emphasis or line
 * breaks. Works in server and client components. Throws when the string names
 * a placeholder or tag that has no value, which fails the static export.
 */
export function Rich({ text, values = {}, tags = {} }: RichProps): ReactNode {
  const render = (nodes: readonly RichNode[]): ReactNode => {
    const children = nodes.map((node) => {
      if (node.type === "text") {
        return node.value;
      }
      if (node.type === "placeholder") {
        if (!Object.hasOwn(values, node.name)) {
          throw new Error(`No value for {${node.name}} in "${text}".`);
        }
        return values[node.name];
      }
      if (node.name === "br" && !Object.hasOwn(tags, "br")) {
        return jsx("br", {});
      }
      if (!Object.hasOwn(tags, node.name)) {
        throw new Error(`No element for <${node.name}> in "${text}".`);
      }
      return tags[node.name](render(node.children));
    });
    // One node is passed as it is, and several as the static children of a
    // fragment. That is what the JSX this string replaces compiles to, so the
    // markup and the React payload of the English site stay the same.
    return children.length === 1 ? children[0] : jsxs(Fragment, { children });
  };

  return render(parseRichText(text));
}
