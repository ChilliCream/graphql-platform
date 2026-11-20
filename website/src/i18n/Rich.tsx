import { Fragment, type ReactNode } from "react";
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
export function Rich({ text, values = {}, tags = {} }: RichProps) {
  const render = (nodes: readonly RichNode[]): ReactNode[] =>
    nodes.map((node, index) => {
      if (node.type === "text") {
        return node.value;
      }
      if (node.type === "placeholder") {
        if (!Object.hasOwn(values, node.name)) {
          throw new Error(`No value for {${node.name}} in "${text}".`);
        }
        return <Fragment key={index}>{values[node.name]}</Fragment>;
      }
      if (node.name === "br" && !Object.hasOwn(tags, "br")) {
        return <br key={index} />;
      }
      if (!Object.hasOwn(tags, node.name)) {
        throw new Error(`No element for <${node.name}> in "${text}".`);
      }
      return (
        <Fragment key={index}>
          {tags[node.name](render(node.children))}
        </Fragment>
      );
    });

  return <>{render(parseRichText(text))}</>;
}
