import { textLanguage } from "@/src/i18n/locale";
import { DocsPageActions } from "./DocsPageActions";
import { TocActive } from "./TocActive";
import strings from "./TableOfContents.strings";
import { TocDrawer } from "./TocDrawer";

export type HeadingItem = {
  id: string;
  text: string;
  depth: 2 | 3 | 4;
};

type SubtreeNode = {
  h3: HeadingItem;
  h4s: HeadingItem[];
};

export type TocSection = {
  h2: HeadingItem;
  subtree: SubtreeNode[];
};

interface TableOfContentsProps {
  readonly fallbackMarkdown?: string;
  readonly items: HeadingItem[];
  readonly markdownUrl?: string;
  readonly title?: string;
}

export function TableOfContents({
  fallbackMarkdown,
  items,
  markdownUrl,
  title,
}: TableOfContentsProps) {
  const hasActions =
    (markdownUrl !== undefined || fallbackMarkdown !== undefined) &&
    title !== undefined;
  if (items.length === 0 && !hasActions) {
    return null;
  }

  const sections = buildSections(items);

  return (
    <>
      <aside className="cc-content-dark hidden 2xl:block">
        <div className="sticky top-18 flex max-h-[calc(100vh-4.5rem-var(--docs-rail-bottom,0px))] flex-col px-5 pt-8">
          {hasActions ? (
            <div className="border-cc-card-border mb-5 border-b pb-5">
              <DocsPageActions
                fallbackMarkdown={fallbackMarkdown}
                markdownUrl={markdownUrl}
                title={title}
              />
            </div>
          ) : null}
          {sections.length > 0 ? (
            <>
              <TocHeader />
              <div
                data-toc-scroll
                className="min-h-0 flex-1 overflow-x-hidden overflow-y-auto pb-8"
              >
                <TocNav sections={sections} />
              </div>
            </>
          ) : null}
        </div>
      </aside>
      <TocDrawer>
        {hasActions ? (
          <div className="border-cc-card-border mb-5 border-b pb-5">
            <DocsPageActions
              fallbackMarkdown={fallbackMarkdown}
              markdownUrl={markdownUrl}
              title={title}
            />
          </div>
        ) : null}
        {sections.length > 0 ? (
          <>
            <TocHeader />
            <TocNav sections={sections} />
          </>
        ) : null}
      </TocDrawer>
      {sections.length > 0 ? (
        <TocActive sections={sections.map(toSectionMap)} />
      ) : null}
    </>
  );
}

function TocHeader() {
  return (
    <p
      className="text-cc-ink-dim mb-3 text-xs font-semibold tracking-widest uppercase"
      {...textLanguage(strings.onThisPage)}
    >
      {strings.onThisPage}
    </p>
  );
}

export function TocNav({ sections }: { sections: TocSection[] }) {
  return (
    <nav>
      <ul className="border-cc-card-border space-y-1 border-l text-sm">
        {sections.map((section) => (
          <li
            key={section.h2.id}
            data-toc-section={section.h2.id}
            className="group/section"
          >
            <a
              href={`#${section.h2.id}`}
              data-toc-link={section.h2.id}
              className="text-cc-nav-text hover:text-cc-white block border-l-2 border-transparent py-1 pl-3 transition-colors"
              {...textLanguage(section.h2.text)}
            >
              {section.h2.text}
            </a>
            {section.subtree.length > 0 && (
              <ul className="space-y-1">
                {section.subtree.map((node) => (
                  <li
                    key={node.h3.id}
                    data-toc-subtree={node.h3.id}
                    className="group/subtree"
                  >
                    <a
                      href={`#${node.h3.id}`}
                      data-toc-link={node.h3.id}
                      className="text-cc-nav-text hover:text-cc-white block border-l-2 border-transparent py-1 pl-6 transition-colors"
                      {...textLanguage(node.h3.text)}
                    >
                      {node.h3.text}
                    </a>
                    {node.h4s.length > 0 && (
                      <ul className="hidden space-y-1 group-data-[subtree-active=true]/subtree:block">
                        {node.h4s.map((h4) => (
                          <li key={h4.id}>
                            <a
                              href={`#${h4.id}`}
                              data-toc-link={h4.id}
                              className="text-cc-nav-text hover:text-cc-white block border-l-2 border-transparent py-1 pl-9 transition-colors"
                              {...textLanguage(h4.text)}
                            >
                              {h4.text}
                            </a>
                          </li>
                        ))}
                      </ul>
                    )}
                  </li>
                ))}
              </ul>
            )}
          </li>
        ))}
      </ul>
    </nav>
  );
}

function buildSections(items: HeadingItem[]): TocSection[] {
  const sections: TocSection[] = [];
  let orphans: HeadingItem[] | null = null;

  for (const item of items) {
    if (item.depth === 2) {
      sections.push({ h2: item, subtree: [] });
      continue;
    }
    if (sections.length === 0) {
      // Sub-heading appears before any h2; surface it as a synthetic section
      // so it stays visible (rare, but possible when authors skip h2).
      orphans ??= [];
      orphans.push(item);
      continue;
    }
    const section = sections[sections.length - 1];
    if (item.depth === 3) {
      section.subtree.push({ h3: item, h4s: [] });
      continue;
    }
    // depth === 4
    if (section.subtree.length === 0) {
      section.subtree.push({ h3: item, h4s: [] });
      continue;
    }
    section.subtree[section.subtree.length - 1].h4s.push(item);
  }

  if (orphans) {
    return [
      ...orphans.map<TocSection>((h) => ({ h2: h, subtree: [] })),
      ...sections,
    ];
  }
  return sections;
}

function toSectionMap(section: TocSection): {
  id: string;
  childIds: string[];
  subtrees: { id: string; childIds: string[] }[];
} {
  const childIds: string[] = [];
  const subtrees: { id: string; childIds: string[] }[] = [];
  for (const node of section.subtree) {
    childIds.push(node.h3.id);
    const h4Ids = node.h4s.map((h4) => h4.id);
    childIds.push(...h4Ids);
    subtrees.push({ id: node.h3.id, childIds: h4Ids });
  }
  return { id: section.h2.id, childIds, subtrees };
}
