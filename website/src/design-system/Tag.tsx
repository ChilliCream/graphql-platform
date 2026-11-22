import Link from "next/link";
import type { ReactNode } from "react";
import { languageAttribute } from "@/src/i18n/locale";

interface TagProps {
  readonly children: ReactNode;
  readonly className?: string;
  /** Destination. With one the tag is a link. */
  readonly href?: string;
  /** Native browser tooltip shown on hover. */
  readonly title?: string;
  /** Language of the tooltip when it is not the one of the content around it. */
  readonly lang?: string;
}

const BASE_CLASSES =
  "inline-flex items-center rounded-full border border-cc-card-border bg-cc-hover px-3 py-1 text-xs font-medium text-cc-ink-dim no-underline transition-colors";
const INTERACTIVE_CLASSES =
  "hover:border-cc-accent-hover hover:bg-cc-accent/10 hover:text-cc-accent-hover";

export function Tag(props: TagProps) {
  const { children, className, title } = props;
  const language = languageAttribute(props.lang);
  const cls = [
    BASE_CLASSES,
    props.href ? INTERACTIVE_CLASSES : "",
    className ?? "",
  ]
    .filter(Boolean)
    .join(" ");

  if (props.href) {
    return (
      <Link
        href={props.href}
        prefetch={false}
        className={cls}
        title={title}
        {...language}
      >
        {children}
      </Link>
    );
  }
  return (
    <span className={cls} title={title} {...language}>
      {children}
    </span>
  );
}
