import Link from "next/link";
import type { ArticleSummary } from "@/src/helpers/contentCollection";
import { languageAttribute, textLanguage } from "@/src/i18n/locale";
import strings from "./BlogSidebar.strings";

interface BlogSidebarProps {
  readonly posts: ArticleSummary[];
  readonly currentHref: string;
  /** Heading above the list. Defaults to the blog wording. */
  readonly label?: string;
}

/**
 * Left rail for blog posts mirroring the docs sidebar, listing the most recent
 * posts (newest first) so readers can jump between articles. The post matching
 * `currentHref` is highlighted as active.
 */
export function BlogSidebar({
  posts,
  currentHref,
  label = strings.latestPosts,
}: BlogSidebarProps) {
  return (
    <div className="flex min-h-0 flex-1 flex-col gap-2 px-5 py-6 text-sm">
      <p
        className="text-cc-ink-dim px-3 text-xs font-semibold tracking-widest uppercase"
        {...textLanguage(label)}
      >
        {label}
      </p>
      <nav className="min-h-0 flex-1 overflow-x-hidden overflow-y-auto">
        <ul className="flex flex-col gap-1">
          {posts.map((post) => {
            const isActive = post.href === currentHref;
            return (
              <li key={post.stem}>
                <Link
                  href={post.href}
                  prefetch={false}
                  aria-current={isActive ? "page" : undefined}
                  className={`block rounded px-3 py-1.5 transition-colors ${
                    isActive
                      ? "bg-cc-white/10 text-cc-white font-medium"
                      : "text-cc-nav-text hover:bg-cc-white/5 hover:text-cc-white"
                  }`}
                  {...languageAttribute(post.lang)}
                >
                  {post.title}
                </Link>
              </li>
            );
          })}
        </ul>
      </nav>
    </div>
  );
}
