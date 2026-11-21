import { Tag } from "@/src/design-system/Tag";
import { textLanguage } from "@/src/i18n/locale";
import { Rich } from "@/src/i18n/Rich";
import strings from "./HeadingTags.strings";

/** Tags an author declared for a heading, in markdown or via frontmatter. */
export type PageTags = {
  /** Product version that introduced the feature the heading describes. */
  readonly since?: string;
  /** Lowest self-hosted Nitro backend version the feature works with. */
  readonly requiresNitro?: string;
};

type HeadingTagsProps = PageTags;

/**
 * Renders the tag line of a docs heading (see the `Since:` / `Nitro:`
 * markdown convention). Tags always render in the same order, no matter how
 * the author ordered them in the source.
 */
export function HeadingTags({ since, requiresNitro }: HeadingTagsProps) {
  if (!since && !requiresNitro) {
    return null;
  }

  return (
    <span className="ml-2 inline-flex flex-wrap items-center gap-2 text-base leading-none font-normal">
      {since ? (
        <Tag title={strings.sinceTitle} {...textLanguage(strings.sinceTitle)}>
          <Rich text={strings.since} values={{ version: since }} />
        </Tag>
      ) : null}
      {requiresNitro ? (
        // Native tooltips render the newline of the title, keeping the
        // caveat on its own line.
        <Tag title={strings.nitroTitle} {...textLanguage(strings.nitroTitle)}>
          <Rich text={strings.nitro} values={{ version: requiresNitro }} />
        </Tag>
      ) : null}
    </span>
  );
}
