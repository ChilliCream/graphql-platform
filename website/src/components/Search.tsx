"use client";

import type {
  DocSearchHit,
  InternalDocSearchHit,
  StoredDocSearchHit,
} from "@docsearch/react";
import { useDocSearchKeyboardEvents } from "@docsearch/react/useDocSearchKeyboardEvents";
import Link from "next/link";
import { useRouter } from "next/navigation";
import {
  useCallback,
  useEffect,
  useRef,
  useState,
  type ReactNode,
} from "react";
import { createPortal } from "react-dom";
import { PRODUCTS } from "@/src/data/products";
import { sendAnalyticsEvent } from "@/src/helpers/analytics";
import { SearchIcon } from "@/src/icons/Search";
import {
  DEFAULT_LOCALE,
  resolveSearchUrls,
  searchHitPath,
} from "@/src/i18n/config.mjs";
import { LOCALE, type Locale, textLanguage } from "@/src/i18n/locale";
import strings from "./Search.strings";

// The DocSearch modal (and its ~120 KB of JS plus CSS) is code-split into its
// own chunk and loaded on demand, so it stays out of every page's first load.
//
// It is loaded manually rather than via `next/dynamic` on purpose. On iOS the
// modal focuses its input from a mount effect, and iOS only raises the keyboard
// when that focus runs within the same task as the opening tap. `next/dynamic`
// resolves its import through a promise and renders a fallback tick on the
// modal's first mount, which pushes the focus past that window, so the keyboard
// does not appear the first time it is opened (re-opening "works" only because
// the component is resolved by then and mounts synchronously). By resolving the
// module ourselves during idle and keeping the resolved component, the first
// open renders it synchronously, exactly like the working re-open.
type SearchModalComponent = (typeof import("./SearchModal"))["default"];

let loadedModal: SearchModalComponent | null = null;
let modalImport: Promise<SearchModalComponent> | undefined;

function loadSearchModal(): Promise<SearchModalComponent> {
  modalImport ??= import("./SearchModal").then((module) => {
    loadedModal = module.default;
    return module.default;
  });
  return modalImport;
}

// Each locale searches an index of its own pages.
const INDEX_NAMES: Record<Locale, string | undefined> = {
  en: process.env.NEXT_PUBLIC_ALGOLIA_INDEX,
  "zh-cn": process.env.NEXT_PUBLIC_ALGOLIA_INDEX_ZH_CN,
};

const APP_ID = process.env.NEXT_PUBLIC_ALGOLIA_APP_ID;
const API_KEY = process.env.NEXT_PUBLIC_ALGOLIA_API_KEY;
const INDEX_NAME = INDEX_NAMES[LOCALE];
const IS_CONFIGURED = Boolean(APP_ID && API_KEY && INDEX_NAME);
const CRAWLED_URLS = resolveSearchUrls();

const PRODUCT_TITLES_BY_SLUG = new Map(
  PRODUCTS.map(({ slug, title }) => [slug, title] as const),
);
const PRODUCT_TITLES = new Set(PRODUCT_TITLES_BY_SLUG.values());
const DOCS_PATH_PATTERN = /^\/docs\/([^/]+)/;

type ProductSearchHit = Pick<DocSearchHit, "url" | "hierarchy">;

/**
 * Path of a hit inside this site, or `null` for a hit that is not one of its
 * pages. Results, their links and keyboard navigation all go through it.
 */
function hitPath(url: string): string | null {
  return searchHitPath(url, LOCALE, CRAWLED_URLS);
}

function getProduct(hit: ProductSearchHit): string {
  const productSlug = DOCS_PATH_PATTERN.exec(
    hitPath(hit.url) ?? "",
  )?.[1]?.toLowerCase();
  const product = productSlug && PRODUCT_TITLES_BY_SLUG.get(productSlug);

  if (product) {
    return product;
  }

  const category = hit.hierarchy?.lvl0?.trim() ?? "";
  return PRODUCT_TITLES.has(category) ? category : "";
}

function joinProductContext(pageTitle: string, product: string): string {
  if (!pageTitle) {
    return product;
  }

  if (!product) {
    return pageTitle;
  }

  return `${pageTitle} · ${product}`;
}

function transformHits(items: DocSearchHit[]): DocSearchHit[] {
  return addProductContext(items.filter((hit) => hitPath(hit.url) !== null));
}

function addProductContext(items: DocSearchHit[]): DocSearchHit[] {
  return items.map((hit) => {
    const product = getProduct(hit);

    if (!product) {
      return hit;
    }

    if (hit.type === "lvl1") {
      return {
        ...hit,
        content: product,
        _snippetResult: {
          ...hit._snippetResult,
          content: {
            value: product,
            matchLevel: "none",
          },
        },
      };
    }

    if (hit.type === "lvl0" || hit.type === "askAI") {
      return hit;
    }

    const highlightedPageTitle = hit._snippetResult?.hierarchy?.lvl1;
    const pageTitleValue = highlightedPageTitle?.value || hit.hierarchy.lvl1;

    return {
      ...hit,
      _snippetResult: {
        ...hit._snippetResult,
        hierarchy: {
          ...hit._snippetResult?.hierarchy,
          lvl1: {
            ...highlightedPageTitle,
            value: joinProductContext(pageTitleValue, product),
            matchLevel: highlightedPageTitle?.matchLevel ?? "none",
          },
        },
      },
    };
  });
}

type HitProps = {
  hit: InternalDocSearchHit | StoredDocSearchHit;
  children: ReactNode;
};

interface SearchProps {
  readonly className?: string;
  readonly ariaLabel?: string;
}

/**
 * The search button and its modal. Without an index the site of another
 * locale has no search at all, because it is published before its index
 * exists. The English site shows the button disabled.
 */
export function Search(props: SearchProps) {
  if (IS_CONFIGURED) {
    return <ConfiguredSearch {...props} />;
  }
  return LOCALE === DEFAULT_LOCALE ? <UnavailableSearch {...props} /> : null;
}

function UnavailableSearch({
  className,
  ariaLabel = strings.label,
}: SearchProps) {
  return (
    <button
      type="button"
      aria-label={ariaLabel}
      aria-disabled
      title={strings.unavailable}
      className={className}
    >
      <SearchIcon className="h-5 w-5 fill-current" aria-hidden="true" />
    </button>
  );
}

function ConfiguredSearch({
  className,
  ariaLabel = strings.label,
}: SearchProps) {
  const [open, setOpen] = useState(false);
  const [initialScrollY, setInitialScrollY] = useState(0);
  // Seed from the module-level cache so later instances (and re-renders) start
  // with the already-resolved component.
  const [ModalComponent, setModalComponent] =
    useState<SearchModalComponent | null>(() => loadedModal);
  const router = useRouter();
  const searchButtonRef = useRef<HTMLButtonElement>(null);

  // Prefetch and resolve the modal once the page is idle so the first tap can
  // mount it synchronously and focus the input within the gesture's turn (see
  // note above). Runs after first paint, so it does not regress initial load.
  useEffect(() => {
    if (ModalComponent) {
      return;
    }
    const request = window.requestIdleCallback ?? ((cb) => setTimeout(cb, 1));
    const cancel = window.cancelIdleCallback ?? clearTimeout;
    const handle = request(() => {
      loadSearchModal().then((component) => setModalComponent(() => component));
    });
    return () => cancel(handle as number);
  }, [ModalComponent]);

  const onOpen = useCallback(() => {
    if (typeof window !== "undefined") {
      setInitialScrollY(window.scrollY);
    }
    // Mount the modal in this same (gesture) render when it is already loaded so
    // iOS keeps the keyboard up; otherwise load it and mount once it resolves.
    if (loadedModal) {
      setModalComponent(() => loadedModal);
    } else {
      loadSearchModal().then((component) => setModalComponent(() => component));
    }
    setOpen(true);
  }, []);

  const onClose = useCallback(() => {
    setOpen(false);
  }, []);

  useDocSearchKeyboardEvents({
    isOpen: open,
    onOpen,
    onClose,
    searchButtonRef,
    isAskAiActive: false,
    onAskAiToggle: () => {},
  });

  return (
    <>
      <button
        ref={searchButtonRef}
        type="button"
        aria-label={ariaLabel}
        onClick={onOpen}
        onPointerEnter={loadSearchModal}
        onPointerDown={loadSearchModal}
        onFocus={loadSearchModal}
        className={className}
        {...textLanguage(ariaLabel)}
      >
        <SearchIcon className="h-5 w-5 fill-current" aria-hidden="true" />
      </button>
      {open && ModalComponent && typeof document !== "undefined"
        ? createPortal(
            <ModalComponent
              appId={APP_ID!}
              apiKey={API_KEY!}
              indices={[INDEX_NAME!]}
              placeholder={strings.placeholder}
              translations={strings.modal}
              hitComponent={Hit}
              transformItems={transformHits}
              initialScrollY={initialScrollY}
              onClose={onClose}
              navigator={{
                navigate({ itemUrl }) {
                  const path = hitPath(itemUrl);
                  if (path === null) {
                    window.location.assign(itemUrl);
                  } else {
                    router.push(path);
                  }
                },
              }}
            />,
            document.body,
          )
        : null}
    </>
  );
}

function Hit({ hit, children }: HitProps) {
  const to = hitPath(hit.url);
  // A stored hit that is not a page of this site keeps the link to its URL.
  if (to === null) {
    return <a href={hit.url}>{children}</a>;
  }
  return (
    <Link
      href={to}
      onClick={() => {
        sendAnalyticsEvent("search_result_select", {
          result_path: to,
          result_product: getProduct(hit) || undefined,
          page_path: window.location.pathname,
        });
      }}
    >
      {children}
    </Link>
  );
}
