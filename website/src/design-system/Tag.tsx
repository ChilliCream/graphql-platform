import Link from "next/link";
import type { ReactNode } from "react";
import { languageAttribute } from "@/src/i18n/locale";

type CommonProps = {
  children: ReactNode;
  className?: string;
  /** Native browser tooltip shown on hover. */
  title?: string;
  /** Language of the tooltip when it is not the one of the content around it. */
  lang?: string;
};

type LinkTagProps = CommonProps & {
  href: string;
};

type StaticTagProps = CommonProps & {
  href?: undefined;
};

export type TagProps = LinkTagProps | StaticTagProps;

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
