"use client";

import { useLayoutEffect, useRef, type ReactNode } from "react";

interface SidebarNavProps {
  readonly currentPath: string;
  readonly children: ReactNode;
}

// The sidebar mounts again on every docs page, so its position lives out here.
let lastScrollTop = 0;

/** The scrolling part of the sidebar. The current page's link is always in view. */
export function SidebarNav({ currentPath, children }: SidebarNavProps) {
  const ref = useRef<HTMLElement>(null);

  useLayoutEffect(() => {
    const nav = ref.current;
    const link = nav?.querySelector('[aria-current="page"]');
    if (!nav || !link) {
      return;
    }
    nav.scrollTop = lastScrollTop;
    const scroller = findScroller(nav);
    if (!scroller) {
      return;
    }
    const view = scroller.getBoundingClientRect();
    const { top, bottom } = link.getBoundingClientRect();
    if (top < view.top || bottom > view.bottom) {
      scroller.scrollTop += (top + bottom - view.top - view.bottom) / 2;
    }
  }, [currentPath]);

  return (
    <nav
      ref={ref}
      onScroll={(event) => {
        lastScrollTop = event.currentTarget.scrollTop;
      }}
      className="min-h-0 flex-1 overflow-x-hidden overflow-y-auto"
    >
      {children}
    </nav>
  );
}

/** The nav scrolls itself in the rail. In the drawer, the panel around it does. */
function findScroller(nav: HTMLElement): HTMLElement | null {
  for (
    let element: HTMLElement | null = nav;
    element;
    element = element.parentElement
  ) {
    if (
      element.scrollHeight > element.clientHeight &&
      getComputedStyle(element).overflowY === "auto"
    ) {
      return element;
    }
  }
  return null;
}
